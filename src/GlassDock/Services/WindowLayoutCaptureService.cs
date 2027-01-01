using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using GlassDock.Models;
using GlassDock.Native;

namespace GlassDock.Services;

/// <summary>
/// Captures all visible non-system desktop application windows (executable path, Z-order,
/// normal/maximized bounds) so the user can save their current desktop layout into a LaunchProfile
/// with one click.
/// </summary>
public sealed class WindowLayoutCaptureService
{
    private static readonly HashSet<string> IgnoredProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "GlassDock",
        "ApplicationFrameHost",
        "TextInputHost",
        "SearchHost",
        "StartMenuExperienceHost",
        "ShellExperienceHost",
        "SystemSettings",
        "Taskmgr"
    };

    public List<ProfileLaunchItem> CaptureCurrentDesktopLayout()
    {
        var items = new List<ProfileLaunchItem>();
        var seenExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        uint ownPid = (uint)Environment.ProcessId;
        IntPtr shellHwnd = Win32Interop.GetShellWindow();
        int zIndex = 0;

        Win32Interop.EnumWindows((hWnd, _) =>
        {
            if (hWnd == shellHwnd || !Win32Interop.IsWindowVisible(hWnd) || Win32Interop.IsIconic(hWnd))
                return true;

            Win32Interop.GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0 || pid == ownPid)
                return true;

            long exStyle = Win32Interop.GetWindowLongPtr(hWnd, Win32Interop.GWL_EXSTYLE);
            if ((exStyle & Win32Interop.WS_EX_TOOLWINDOW) != 0)
                return true;

            string title = Win32Interop.GetWindowTitle(hWnd);
            if (string.IsNullOrWhiteSpace(title))
                return true;

            string? exePath = TryGetProcessExecutablePath((int)pid);
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                return true;

            string procName = Path.GetFileNameWithoutExtension(exePath);
            if (IgnoredProcessNames.Contains(procName))
                return true;

            // Skip explorer shell chrome, keep only actual desktop apps (dedupe by exe)
            if (procName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                return true;

            if (!seenExes.Add(exePath))
                return true;

            if (!Win32Interop.GetWindowRect(hWnd, out var rect))
                return true;

            if (rect.Width < 120 || rect.Height < 80)
                return true;

            var placement = new Win32Interop.WINDOWPLACEMENT
            {
                length = Marshal.SizeOf<Win32Interop.WINDOWPLACEMENT>()
            };
            bool isMaximized = Win32Interop.GetWindowPlacement(hWnd, ref placement) &&
                               placement.showCmd == Win32Interop.SW_MAXIMIZE;

            var boundsRect = isMaximized && placement.rcNormalPosition.Width > 100
                ? placement.rcNormalPosition
                : rect;

            bool isTopMost = (exStyle & Win32Interop.WS_EX_TOPMOST) != 0;
            zIndex++;

            items.Add(new ProfileLaunchItem
            {
                Name = procName,
                TargetPath = exePath,
                Kind = DockItemKind.Application,
                LaunchOrder = zIndex,
                FloatingPriority = zIndex, // EnumWindows enumerates top-to-bottom in Z-order (1 = frontmost)
                DelayAfterMs = 350,
                PinTopMost = isTopMost,
                RestoreWindowBounds = true,
                WindowX = boundsRect.Left,
                WindowY = boundsRect.Top,
                WindowWidth = boundsRect.Width,
                WindowHeight = boundsRect.Height,
                WindowMaximized = isMaximized
            });

            return items.Count < 16;
        }, IntPtr.Zero);

        return items;
    }

    private static string? TryGetProcessExecutablePath(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.MainModule?.FileName;
        }
        catch
        {
            return null;
        }
    }
}
