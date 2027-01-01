using System.Windows;
using System.Windows.Interop;

namespace GlassDock.Native;

internal static class WindowBackdropHelper
{
    /// <summary>
    /// Marks a dock window as a non-activating tool window (excluded from Alt+Tab and Taskbar).
    /// </summary>
    public static void ConfigureDockWindowStyles(Window window, bool noActivate = true)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        long exStyle = Win32Interop.GetWindowLongPtr(hwnd, Win32Interop.GWL_EXSTYLE);
        exStyle |= Win32Interop.WS_EX_TOOLWINDOW;
        if (noActivate)
        {
            exStyle |= Win32Interop.WS_EX_NOACTIVATE;
        }
        else
        {
            exStyle &= ~Win32Interop.WS_EX_NOACTIVATE;
        }
        Win32Interop.SetWindowLongPtr(hwnd, Win32Interop.GWL_EXSTYLE, exStyle);
    }

    /// <summary>
    /// Applies Windows 11 native dark title bar, rounded corners, and Mica backdrop to the Settings window.
    /// Safe no-op on older Windows versions.
    /// </summary>
    public static void ApplyModernSettingsBackdrop(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int darkMode = 1;
            _ = Win32Interop.DwmSetWindowAttribute(hwnd, Win32Interop.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

            int cornerPref = Win32Interop.DWMWCP_ROUND;
            _ = Win32Interop.DwmSetWindowAttribute(hwnd, Win32Interop.DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

            if (Environment.OSVersion.Version.Build >= 22621)
            {
                int backdrop = Win32Interop.DWMSBT_MAINWINDOW;
                _ = Win32Interop.DwmSetWindowAttribute(hwnd, Win32Interop.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            }
        }
        catch
        {
            // Fallback gracefully on non-Win11 environments.
        }
    }

    /// <summary>
    /// Safely updates a window's topmost Z-order without stealing focus.
    /// </summary>
    public static void SetTopMostNoActivate(Window window, bool topmost)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        var insertAfter = topmost ? Win32Interop.HWND_TOPMOST : Win32Interop.HWND_NOTOPMOST;
        Win32Interop.SetWindowPos(
            hwnd,
            insertAfter,
            0, 0, 0, 0,
            Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOACTIVATE);
    }

    /// <summary>
    /// Optionally enables Windows 11 DWM Acrylic backdrop on transparent dock/Spotlight windows.
    /// Safe no-op on Windows 10 or layered windows that do not accept system backdrop attributes.
    /// </summary>
    public static void ApplyOptionalAcrylicBackdrop(Window window, bool enabled)
    {
        try
        {
            if (Environment.OSVersion.Version.Build < 22621) return;
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int cornerPref = Win32Interop.DWMWCP_ROUND;
            _ = Win32Interop.DwmSetWindowAttribute(hwnd, Win32Interop.DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

            int backdrop = enabled ? Win32Interop.DWMSBT_TRANSIENTWINDOW : 1 /* DWMSBT_NONE */;
            _ = Win32Interop.DwmSetWindowAttribute(hwnd, Win32Interop.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
        }
        catch
        {
            // Ignore gracefully on unsupported systems.
        }
    }
}
