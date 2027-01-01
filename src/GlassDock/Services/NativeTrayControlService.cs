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
/// (TrayNotifyWnd + Windows 11 DesktopWindowContentBridge region clip) while keeping
/// the rest of the taskbar untouched. Always restores automatically on Dispose, Game Mode,
/// or toggle OFF so the user's taskbar is never left altered.
/// </summary>
public sealed class NativeTrayControlService : IDisposable
{
    private readonly object _sync = new();
    private readonly HashSet<IntPtr> _hiddenNotifyWindows = [];
    private readonly HashSet<IntPtr> _clippedBridgeWindows = [];
    private bool _isHidden;
    private bool _disposed;

    public bool IsNativeTrayHidden
    {
        get { lock (_sync) return _isHidden; }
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
            {
                return new TrayClipRect(0, 0, leftSpan, bh);
            }
            if (rightSpan > 0)
            {
                return new TrayClipRect(relNotifyRight, 0, bw, bh);
            }
        }
        else
        {
            int topSpan = relNotifyTop;
            int bottomSpan = bh - relNotifyBottom;
            if (topSpan >= bottomSpan && topSpan > 0)
            {
                return new TrayClipRect(0, 0, bw, topSpan);
            }
            if (bottomSpan > 0)
            {
                return new TrayClipRect(0, relNotifyBottom, bw, bh);
            }
        }

        return default;
    }

    /// <summary>
    /// Synchronizes native tray visibility according to desired state.
    /// </summary>
    public bool SetNativeTrayHidden(bool hide)
    {
        lock (_sync)
        {
            if (_disposed) return false;

            if (!hide)
            {
                RestoreNativeTrayLocked();
                return true;
            }

            return HideNativeTrayLocked();
        }
    }

    /// <summary>
    /// Re-applies the clip region if Explorer refreshed or resized the taskbar while hidden.
    /// </summary>
    public void RefreshIfHidden()
    {
        lock (_sync)
        {
            if (_disposed || !_isHidden) return;
            HideNativeTrayLocked();
        }
    }

    public void RestoreNativeTray()
    {
        lock (_sync)
        {
            RestoreNativeTrayLocked();
        }
    }

    private bool HideNativeTrayLocked()
    {
        try
        {
            bool anyApplied = false;

            // Primary taskbar (Windows 10 & Windows 11)
            IntPtr primaryTaskbar = Win32Interop.FindWindow("Shell_TrayWnd", null);
            if (primaryTaskbar != IntPtr.Zero)
            {
                anyApplied |= ApplyHideToTaskbar(primaryTaskbar, "TrayNotifyWnd");
            }

            // Secondary monitor taskbars (Windows 11)
            IntPtr sec = IntPtr.Zero;
            while ((sec = Win32Interop.FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
            {
                anyApplied |= ApplyHideToTaskbar(sec, "ClockButton");
            }

            _isHidden = anyApplied;
            return anyApplied;
        }
        catch
        {
            return false;
        }
    }

    private bool ApplyHideToTaskbar(IntPtr taskbarHwnd, string notifyClassName)
    {
        IntPtr notifyHwnd = Win32Interop.FindWindowEx(taskbarHwnd, IntPtr.Zero, notifyClassName, null);
        if (notifyHwnd == IntPtr.Zero)
            return false;

        if (!Win32Interop.GetWindowRect(notifyHwnd, out var notifyRect))
            return false;

        // Hide classic notify container
        Win32Interop.ShowWindow(notifyHwnd, Win32Interop.SW_HIDE);
        _hiddenNotifyWindows.Add(notifyHwnd);

        // On Windows 11, clip the XAML DesktopWindowContentBridge so the rendered tray icons & clock are cleanly hidden
        IntPtr bridgeHwnd = FindTaskbarXamlBridge(taskbarHwnd);
        if (bridgeHwnd != IntPtr.Zero && Win32Interop.GetWindowRect(bridgeHwnd, out var bridgeRect))
        {
            var keep = ComputeBridgeKeepRegion(
                bridgeRect.Left, bridgeRect.Top, bridgeRect.Right, bridgeRect.Bottom,
                notifyRect.Left, notifyRect.Top, notifyRect.Right, notifyRect.Bottom);

            if (keep.IsValid)
            {
                IntPtr rgn = Win32Interop.CreateRectRgn(keep.Left, keep.Top, keep.Right, keep.Bottom);
                if (rgn != IntPtr.Zero)
                {
                    int res = Win32Interop.SetWindowRgn(bridgeHwnd, rgn, true);
                    if (res == 0)
                    {
                        Win32Interop.DeleteObject(rgn);
                    }
                    else
                    {
                        _clippedBridgeWindows.Add(bridgeHwnd);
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

    private void RestoreNativeTrayLocked()
    {
        try
        {
            foreach (IntPtr bridge in _clippedBridgeWindows)
            {
                if (bridge != IntPtr.Zero)
                {
                    Win32Interop.SetWindowRgn(bridge, IntPtr.Zero, true);
                }
            }
            _clippedBridgeWindows.Clear();

            foreach (IntPtr notify in _hiddenNotifyWindows)
            {
                if (notify != IntPtr.Zero)
                {
                    Win32Interop.ShowWindow(notify, Win32Interop.SW_SHOW);
                }
            }
            _hiddenNotifyWindows.Clear();

            // Defensive restore even if handles were recreated by Explorer
            IntPtr primaryTaskbar = Win32Interop.FindWindow("Shell_TrayWnd", null);
            if (primaryTaskbar != IntPtr.Zero)
            {
                RestoreTaskbarSafely(primaryTaskbar, "TrayNotifyWnd");
            }

            IntPtr sec = IntPtr.Zero;
            while ((sec = Win32Interop.FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
            {
                RestoreTaskbarSafely(sec, "ClockButton");
            }
        }
        catch
        {
            // Never throw during cleanup/exit.
        }
        finally
        {
            _isHidden = false;
        }
    }

    private static void RestoreTaskbarSafely(IntPtr taskbarHwnd, string notifyClassName)
    {
        IntPtr bridgeHwnd = FindTaskbarXamlBridge(taskbarHwnd);
        if (bridgeHwnd != IntPtr.Zero)
        {
            Win32Interop.SetWindowRgn(bridgeHwnd, IntPtr.Zero, true);
        }

        IntPtr notifyHwnd = Win32Interop.FindWindowEx(taskbarHwnd, IntPtr.Zero, notifyClassName, null);
        if (notifyHwnd != IntPtr.Zero)
        {
            Win32Interop.ShowWindow(notifyHwnd, Win32Interop.SW_SHOW);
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
            RestoreNativeTrayLocked();
        }
    }
}
