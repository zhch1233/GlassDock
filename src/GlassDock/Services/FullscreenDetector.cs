using System.Runtime.InteropServices;
using GlassDock.Models;
using GlassDock.Native;

namespace GlassDock.Services;

/// <summary>
/// Distinguishes desktop/normal windows, borderless fullscreen windows, and exclusive D3D fullscreen apps.
/// </summary>
public sealed class FullscreenDetector
{
    private static readonly HashSet<string> ShellWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "DV2ControlHost",
        "Windows.UI.Core.CoreWindow"
    };

    /// <summary>
    /// Evaluates the current foreground window on Windows.
    /// </summary>
    public ForegroundWindowState DetectCurrentState(IEnumerable<IntPtr> ignoredOwnWindowHandles)
    {
        try
        {
            // 1. Check Windows Shell exclusive D3D fullscreen state
            if (Win32Interop.SHQueryUserNotificationState(out int quns) == 0)
            {
                if (quns == Win32Interop.QUNS_RUNNING_D3D_FULL_SCREEN)
                {
                    return ForegroundWindowState.ExclusiveFullscreen;
                }
            }

            IntPtr fg = Win32Interop.GetForegroundWindow();
            if (fg == IntPtr.Zero ||
                fg == Win32Interop.GetShellWindow() ||
                fg == Win32Interop.GetDesktopWindow())
            {
                return ForegroundWindowState.DesktopOrNormal;
            }

            foreach (var own in ignoredOwnWindowHandles)
            {
                if (own != IntPtr.Zero && own == fg)
                    return ForegroundWindowState.DesktopOrNormal;
            }

            string className = Win32Interop.GetWindowClassName(fg);
            if (ShellWindowClasses.Contains(className))
            {
                return ForegroundWindowState.DesktopOrNormal;
            }

            Win32Interop.RECT windowRect;
            int hr = Win32Interop.DwmGetWindowAttribute(
                fg,
                Win32Interop.DWMWA_EXTENDED_FRAME_BOUNDS,
                out windowRect,
                Marshal.SizeOf<Win32Interop.RECT>());

            if (hr != 0)
            {
                if (!Win32Interop.GetWindowRect(fg, out windowRect))
                    return ForegroundWindowState.DesktopOrNormal;
            }

            IntPtr monitor = Win32Interop.MonitorFromWindow(fg, Win32Interop.MONITOR_DEFAULTTONEAREST);
            var monitorInfo = new Win32Interop.MONITORINFO { cbSize = Marshal.SizeOf<Win32Interop.MONITORINFO>() };
            if (!Win32Interop.GetMonitorInfo(monitor, ref monitorInfo))
                return ForegroundWindowState.DesktopOrNormal;

            uint style = unchecked((uint)Win32Interop.GetWindowLongPtr(fg, Win32Interop.GWL_STYLE));
            return ClassifyWindow(windowRect, monitorInfo.rcMonitor, style, isExclusiveD3D: false);
        }
        catch
        {
            return ForegroundWindowState.DesktopOrNormal;
        }
    }

    /// <summary>
    /// Pure classification logic suitable for deterministic unit testing.
    /// </summary>
    internal static ForegroundWindowState ClassifyWindow(
        Win32Interop.RECT windowRect,
        Win32Interop.RECT monitorRect,
        uint windowStyle,
        bool isExclusiveD3D)
    {
        if (isExclusiveD3D)
            return ForegroundWindowState.ExclusiveFullscreen;

        const int tolerancePx = 2;
        bool coversFullMonitor =
            windowRect.Left <= monitorRect.Left + tolerancePx &&
            windowRect.Top <= monitorRect.Top + tolerancePx &&
            windowRect.Right >= monitorRect.Right - tolerancePx &&
            windowRect.Bottom >= monitorRect.Bottom - tolerancePx &&
            windowRect.Width > 0 &&
            windowRect.Height > 0;

        if (!coversFullMonitor)
            return ForegroundWindowState.DesktopOrNormal;

        // A borderless fullscreen window covers the full monitor without a title bar caption.
        bool hasCaption = (windowStyle & Win32Interop.WS_CAPTION) == Win32Interop.WS_CAPTION;
        bool isPopup = (windowStyle & Win32Interop.WS_POPUP) != 0;

        if (!hasCaption || isPopup)
            return ForegroundWindowState.BorderlessFullscreen;

        return ForegroundWindowState.DesktopOrNormal;
    }

    /// <summary>
    /// Determines whether the dock is allowed to be shown / summoned given mode and foreground state.
    /// </summary>
    public static bool CanShowDock(AppSettings settings, ForegroundWindowState fgState)
    {
        // Game Mode NEVER allows the dock to appear under any circumstances
        if (settings.Mode == AppMode.Game)
            return false;

        // Exclusive D3D fullscreen always suppresses the floating dock
        if (fgState == ForegroundWindowState.ExclusiveFullscreen)
            return false;

        if (fgState == ForegroundWindowState.BorderlessFullscreen)
            return settings.AllowFloatAboveNonFullscreen && settings.AllowFloatAboveBorderlessFullscreen;

        return true;
    }

    /// <summary>
    /// Determines whether the dock should use HWND_TOPMOST in the current state.
    /// </summary>
    public static bool ShouldUseTopMost(AppSettings settings, ForegroundWindowState fgState, bool wasExplicitlySummoned)
    {
        if (settings.Mode == AppMode.Game)
            return false;

        if (fgState == ForegroundWindowState.ExclusiveFullscreen)
            return false;

        if (fgState == ForegroundWindowState.BorderlessFullscreen)
            return settings.AllowFloatAboveNonFullscreen && settings.AllowFloatAboveBorderlessFullscreen;

        // Non-fullscreen app: respect the user's "Allow floating above non-fullscreen apps" setting.
        // If explicitly summoned via hotkey/edge hover, temporarily allow topmost so user can click it.
        return settings.AllowFloatAboveNonFullscreen || wasExplicitlySummoned;
    }
}
