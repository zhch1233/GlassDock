using System.Windows.Automation;
using GlassDock.Native;

namespace GlassDock.Services;

/// <summary>
/// Pure helper representing a local clipping rectangle inside a taskbar XAML bridge surface.
/// </summary>
public readonly record struct TrayClipRect(int Left, int Top, int Right, int Bottom)
{
    public bool IsValid => Right > Left && Bottom > Top;
}

/// <summary>
/// Safely hides and restores the Windows native taskbar notification/system tray area
/// AND/OR the native taskbar running app buttons strip using pure visual region clipping
/// (SetWindowRgn + CombineRgn RGN_DIFF on DesktopWindowContentBridge).
/// NEVER touches ITaskbarList.DeleteTab or application window styles, so Windows native
/// Alt+Tab, Win+Tab, Snap Assist, and window thumbnails remain 100% intact!
/// Always restores automatically on Dispose, Game Mode, crash, or toggle OFF.
/// </summary>
public sealed class NativeTrayControlService : IDisposable
{
    private readonly object _sync = new();
    private readonly HashSet<IntPtr> _hiddenChildWindows = [];
    private readonly HashSet<IntPtr> _clippedBridgeWindows = [];
    private bool _hideTray;
    private bool _hideTaskbarApps;
    private bool _disposed;

    public bool IsNativeTrayHidden
    {
        get { lock (_sync) return _hideTray; }
    }

    public bool IsNativeTaskbarAppsHidden
    {
        get { lock (_sync) return _hideTaskbarApps; }
    }

    /// <summary>
    /// Computes the remaining visible local rectangle of the taskbar bridge surface
    /// after excluding the notification tray rectangle. Supports horizontal (Bottom/Top)
    /// and vertical (Left/Right) taskbars as well as RTL layouts.
    /// </summary>
    public static TrayClipRect ComputeBridgeKeepRegion(
        int bridgeLeft, int bridgeTop, int bridgeRight, int bridgeBottom,
        int notifyLeft, int notifyTop, int notifyRight, int notifyBottom)
    {
        int bw = bridgeRight - bridgeLeft;
        int bh = bridgeBottom - bridgeTop;
        if (bw <= 0 || bh <= 0)
            return default;

        int relNotifyLeft = Math.Clamp(notifyLeft - bridgeLeft, 0, bw);
        int relNotifyTop = Math.Clamp(notifyTop - bridgeTop, 0, bh);
        int relNotifyRight = Math.Clamp(notifyRight - bridgeLeft, 0, bw);
        int relNotifyBottom = Math.Clamp(notifyBottom - bridgeTop, 0, bh);

        bool isHorizontal = bw >= bh;
        if (isHorizontal)
        {
            int leftSpan = relNotifyLeft;
            int rightSpan = bw - relNotifyRight;
            if (leftSpan >= rightSpan && leftSpan > 0)
                return new TrayClipRect(0, 0, leftSpan, bh);
            if (rightSpan > 0)
                return new TrayClipRect(relNotifyRight, 0, bw, bh);
        }
        else
        {
            int topSpan = relNotifyTop;
            int bottomSpan = bh - relNotifyBottom;
            if (topSpan >= bottomSpan && topSpan > 0)
                return new TrayClipRect(0, 0, bw, topSpan);
            if (bottomSpan > 0)
                return new TrayClipRect(0, relNotifyBottom, bw, bh);
        }

        return default;
    }

    /// <summary>
    /// Maps a screen-space rectangle (e.g. from UIA TaskListButton bounds) into local bridge coordinates,
    /// handling any DPI coordinate scaling cleanly.
    /// </summary>
    public static TrayClipRect MapRectToBridgeLocal(
        double screenLeft, double screenTop, double screenRight, double screenBottom,
        double frameLeft, double frameTop, double frameWidth, double frameHeight,
        int bridgeWidth, int bridgeHeight)
    {
        if (frameWidth <= 0 || frameHeight <= 0 || bridgeWidth <= 0 || bridgeHeight <= 0)
            return default;

        double sx = bridgeWidth / frameWidth;
        double sy = bridgeHeight / frameHeight;

        int l = Math.Clamp((int)Math.Floor((screenLeft - frameLeft) * sx), 0, bridgeWidth);
        int t = Math.Clamp((int)Math.Floor((screenTop - frameTop) * sy), 0, bridgeHeight);
        int r = Math.Clamp((int)Math.Ceiling((screenRight - frameLeft) * sx), 0, bridgeWidth);
        int b = Math.Clamp((int)Math.Ceiling((screenBottom - frameTop) * sy), 0, bridgeHeight);

        return new TrayClipRect(l, t, r, b);
    }

    public bool SetNativeTrayHidden(bool hide) => ApplyTaskbarVisualClip(hide, _hideTaskbarApps);

    /// <summary>
    /// Synchronizes visual clipping for both the native system tray area and the native taskbar app buttons area
    /// without ever touching ITaskbarList (preserving 100% native Alt+Tab!).
    /// </summary>
    public bool ApplyTaskbarVisualClip(bool hideNativeTray, bool hideNativeTaskbarApps)
    {
        lock (_sync)
        {
            if (_disposed) return false;

            _hideTray = hideNativeTray;
            _hideTaskbarApps = hideNativeTaskbarApps;

            if (!hideNativeTray && !hideNativeTaskbarApps)
            {
                RestoreNativeTrayLocked();
                return true;
            }

            return ApplyHideLocked(hideNativeTray, hideNativeTaskbarApps);
        }
    }

    public void RefreshIfHidden()
    {
        lock (_sync)
        {
            if (_disposed || (!_hideTray && !_hideTaskbarApps)) return;
            ApplyHideLocked(_hideTray, _hideTaskbarApps);
        }
    }

    public void RestoreNativeTray()
    {
        lock (_sync)
        {
            _hideTray = false;
            _hideTaskbarApps = false;
            RestoreNativeTrayLocked();
        }
    }

    private bool ApplyHideLocked(bool hideTray, bool hideApps)
    {
        try
        {
            bool anyApplied = false;

            IntPtr primaryTaskbar = Win32Interop.FindWindow("Shell_TrayWnd", null);
            if (primaryTaskbar != IntPtr.Zero)
            {
                anyApplied |= ApplyClipToTaskbar(primaryTaskbar, "TrayNotifyWnd", hideTray, hideApps);
            }

            IntPtr sec = IntPtr.Zero;
            while ((sec = Win32Interop.FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
            {
                anyApplied |= ApplyClipToTaskbar(sec, "ClockButton", hideTray, hideApps);
            }

            return anyApplied;
        }
        catch
        {
            return false;
        }
    }

    private bool ApplyClipToTaskbar(IntPtr taskbarHwnd, string notifyClassName, bool hideTray, bool hideApps)
    {
        IntPtr notifyHwnd = Win32Interop.FindWindowEx(taskbarHwnd, IntPtr.Zero, notifyClassName, null);
        IntPtr rebarHwnd = Win32Interop.FindWindowEx(taskbarHwnd, IntPtr.Zero, "ReBarWindow32", null);
        IntPtr taskSwHwnd = rebarHwnd != IntPtr.Zero
            ? Win32Interop.FindWindowEx(rebarHwnd, IntPtr.Zero, "MSTaskSwWClass", null)
            : IntPtr.Zero;

        // Classic Win10 containers
        if (notifyHwnd != IntPtr.Zero)
        {
            Win32Interop.ShowWindow(notifyHwnd, hideTray ? Win32Interop.SW_HIDE : Win32Interop.SW_SHOW);
            if (hideTray) _hiddenChildWindows.Add(notifyHwnd);
            else _hiddenChildWindows.Remove(notifyHwnd);
        }

        if (taskSwHwnd != IntPtr.Zero)
        {
            Win32Interop.ShowWindow(taskSwHwnd, hideApps ? Win32Interop.SW_HIDE : Win32Interop.SW_SHOW);
            if (hideApps) _hiddenChildWindows.Add(taskSwHwnd);
            else _hiddenChildWindows.Remove(taskSwHwnd);
        }

        // Windows 11 XAML DesktopWindowContentBridge region clipping (visual-only, zero Alt+Tab impact!)
        IntPtr bridgeHwnd = FindTaskbarXamlBridge(taskbarHwnd);
        if (bridgeHwnd != IntPtr.Zero && Win32Interop.GetWindowRect(bridgeHwnd, out var bridgeRect))
        {
            int bw = bridgeRect.Width;
            int bh = bridgeRect.Height;
            if (bw > 0 && bh > 0)
            {
                var exclusions = new List<TrayClipRect>();

                if (hideTray && notifyHwnd != IntPtr.Zero && Win32Interop.GetWindowRect(notifyHwnd, out var nr))
                {
                    exclusions.Add(new TrayClipRect(
                        Math.Clamp(nr.Left - bridgeRect.Left, 0, bw),
                        Math.Clamp(nr.Top - bridgeRect.Top, 0, bh),
                        Math.Clamp(nr.Right - bridgeRect.Left, 0, bw),
                        Math.Clamp(nr.Bottom - bridgeRect.Top, 0, bh)));
                }

                if (hideApps)
                {
                    var appsRect = FindWin11TaskListBoundsInBridgeLocal(taskbarHwnd, bw, bh);
                    if (appsRect.IsValid)
                    {
                        exclusions.Add(appsRect);
                    }
                }

                if (exclusions.Count == 0)
                {
                    Win32Interop.SetWindowRgn(bridgeHwnd, IntPtr.Zero, true);
                    _clippedBridgeWindows.Remove(bridgeHwnd);
                }
                else
                {
                    IntPtr keepRgn = Win32Interop.CreateRectRgn(0, 0, bw, bh);
                    if (keepRgn != IntPtr.Zero)
                    {
                        foreach (var ex in exclusions)
                        {
                            if (!ex.IsValid) continue;
                            IntPtr cut = Win32Interop.CreateRectRgn(ex.Left, ex.Top, ex.Right, ex.Bottom);
                            if (cut != IntPtr.Zero)
                            {
                                _ = Win32Interop.CombineRgn(keepRgn, keepRgn, cut, Win32Interop.RGN_DIFF);
                                Win32Interop.DeleteObject(cut);
                            }
                        }

                        int res = Win32Interop.SetWindowRgn(bridgeHwnd, keepRgn, true);
                        if (res == 0)
                        {
                            Win32Interop.DeleteObject(keepRgn);
                        }
                        else
                        {
                            _clippedBridgeWindows.Add(bridgeHwnd);
                        }
                    }
                }
            }
        }

        Win32Interop.RedrawWindow(
            taskbarHwnd,
            IntPtr.Zero,
            IntPtr.Zero,
            Win32Interop.RDW_INVALIDATE | Win32Interop.RDW_ALLCHILDREN | Win32Interop.RDW_UPDATENOW);

        return true;
    }

    private static TrayClipRect FindWin11TaskListBoundsInBridgeLocal(IntPtr taskbarHwnd, int bridgeW, int bridgeH)
    {
        try
        {
            var root = AutomationElement.FromHandle(taskbarHwnd);
            if (root is null) return default;

            var frameRect = root.Current.BoundingRectangle;
            if (frameRect.IsEmpty || frameRect.Width <= 0 || frameRect.Height <= 0)
                return default;

            // Clip the ENTIRE app-list strip between left system buttons (Start/Search/TaskView)
            // and right system tray icons, so newly opened or minimized apps (like QQ) can NEVER poke out!
            double leftSystemMaxRight = frameRect.Left;
            double rightTrayMinLeft = frameRect.Right;
            double appMinLeft = double.MaxValue;
            bool foundSystemLeft = false;
            bool foundAnyApp = false;

            var allButtons = root.FindAll(
                TreeScope.Descendants,
                new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox)));
            if (allButtons is null) return default;

            foreach (AutomationElement btn in allButtons)
            {
                try
                {
                    var r = btn.Current.BoundingRectangle;
                    if (r.IsEmpty || r.Width <= 0 || r.Height <= 0) continue;

                    string aid = btn.Current.AutomationId ?? string.Empty;
                    string cls = btn.Current.ClassName ?? string.Empty;

                    if (aid.Equals("StartButton", StringComparison.OrdinalIgnoreCase) ||
                        aid.Equals("SearchButton", StringComparison.OrdinalIgnoreCase) ||
                        aid.Equals("TaskViewButton", StringComparison.OrdinalIgnoreCase))
                    {
                        foundSystemLeft = true;
                        if (r.Right > leftSystemMaxRight) leftSystemMaxRight = r.Right;
                    }
                    else if (aid.Equals("SystemTrayIcon", StringComparison.OrdinalIgnoreCase) ||
                             aid.Equals("NotifyItemIcon", StringComparison.OrdinalIgnoreCase))
                    {
                        if (r.Left < rightTrayMinLeft) rightTrayMinLeft = r.Left;
                    }
                    else if (cls.Equals("Taskbar.TaskListButtonAutomationPeer", StringComparison.OrdinalIgnoreCase))
                    {
                        foundAnyApp = true;
                        if (r.Left < appMinLeft) appMinLeft = r.Left;
                    }
                }
                catch { }
            }

            double clipLeft = foundSystemLeft
                ? leftSystemMaxRight + 1
                : (foundAnyApp ? appMinLeft - 2 : frameRect.Left);
            double clipRight = rightTrayMinLeft - 2;

            if (clipRight <= clipLeft + 4)
                return default;

            return MapRectToBridgeLocal(
                clipLeft, frameRect.Top, clipRight, frameRect.Bottom,
                frameRect.Left, frameRect.Top, frameRect.Width, frameRect.Height,
                bridgeW, bridgeH);
        }
        catch
        {
            return default;
        }
    }

    private void RestoreNativeTrayLocked()
    {
        try
        {
            foreach (IntPtr bridge in _clippedBridgeWindows)
            {
                if (bridge != IntPtr.Zero)
                    Win32Interop.SetWindowRgn(bridge, IntPtr.Zero, true);
            }
            _clippedBridgeWindows.Clear();

            foreach (IntPtr child in _hiddenChildWindows)
            {
                if (child != IntPtr.Zero)
                    Win32Interop.ShowWindow(child, Win32Interop.SW_SHOW);
            }
            _hiddenChildWindows.Clear();

            IntPtr primaryTaskbar = Win32Interop.FindWindow("Shell_TrayWnd", null);
            if (primaryTaskbar != IntPtr.Zero)
                RestoreTaskbarSafely(primaryTaskbar, "TrayNotifyWnd");

            IntPtr sec = IntPtr.Zero;
            while ((sec = Win32Interop.FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                RestoreTaskbarSafely(sec, "ClockButton");
        }
        catch { }
    }

    private static void RestoreTaskbarSafely(IntPtr taskbarHwnd, string notifyClassName)
    {
        IntPtr bridgeHwnd = FindTaskbarXamlBridge(taskbarHwnd);
        if (bridgeHwnd != IntPtr.Zero)
            Win32Interop.SetWindowRgn(bridgeHwnd, IntPtr.Zero, true);

        IntPtr notifyHwnd = Win32Interop.FindWindowEx(taskbarHwnd, IntPtr.Zero, notifyClassName, null);
        if (notifyHwnd != IntPtr.Zero)
            Win32Interop.ShowWindow(notifyHwnd, Win32Interop.SW_SHOW);

        IntPtr rebarHwnd = Win32Interop.FindWindowEx(taskbarHwnd, IntPtr.Zero, "ReBarWindow32", null);
        if (rebarHwnd != IntPtr.Zero)
        {
            IntPtr taskSwHwnd = Win32Interop.FindWindowEx(rebarHwnd, IntPtr.Zero, "MSTaskSwWClass", null);
            if (taskSwHwnd != IntPtr.Zero)
                Win32Interop.ShowWindow(taskSwHwnd, Win32Interop.SW_SHOW);
        }

        Win32Interop.RedrawWindow(
            taskbarHwnd,
            IntPtr.Zero,
            IntPtr.Zero,
            Win32Interop.RDW_INVALIDATE | Win32Interop.RDW_ALLCHILDREN | Win32Interop.RDW_UPDATENOW);
    }

    private static IntPtr FindTaskbarXamlBridge(IntPtr taskbarHwnd)
    {
        IntPtr found = IntPtr.Zero;
        Win32Interop.EnumChildWindows(taskbarHwnd, (child, _) =>
        {
            string cls = Win32Interop.GetWindowClassName(child);
            if (cls.Equals("Windows.UI.Composition.DesktopWindowContentBridge", StringComparison.OrdinalIgnoreCase))
            {
                found = child;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _hideTray = false;
            _hideTaskbarApps = false;
            RestoreNativeTrayLocked();
        }
    }
}
