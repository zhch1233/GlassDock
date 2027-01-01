using System.Diagnostics;
using System.IO;
using GlassDock.Native;

namespace GlassDock.Services;

/// <summary>
/// Tracks currently running desktop application processes and their top-level windows
/// so GlassDock can render macOS-style running indicator dots, activate an existing
/// window on click, or close an app cleanly from the dock context menu.
/// </summary>
public sealed class RunningProcessTrackerService
{
    private readonly object _sync = new();
    private HashSet<string> _runningProcessNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Refreshes the snapshot of running desktop processes that own at least one visible
    /// or minimized top-level window (plus any active background process names).
    /// </summary>
    public HashSet<string> RefreshRunningProcesses()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        uint ownPid = (uint)Environment.ProcessId;

        try
        {
            var pidSet = new HashSet<uint>();
            Win32Interop.EnumWindows((hWnd, _) =>
            {
                if (!Win32Interop.IsWindowVisible(hWnd) && !Win32Interop.IsIconic(hWnd))
                    return true;

                long exStyle = Win32Interop.GetWindowLongPtr(hWnd, Win32Interop.GWL_EXSTYLE);
                if ((exStyle & Win32Interop.WS_EX_TOOLWINDOW) != 0)
                    return true;

                if (Win32Interop.GetWindowTextLength(hWnd) <= 0)
                    return true;

                Win32Interop.GetWindowThreadProcessId(hWnd, out uint pid);
                if (pid != 0 && pid != ownPid)
                {
                    pidSet.Add(pid);
                }
                return true;
            }, IntPtr.Zero);

            foreach (uint pid in pidSet)
            {
                try
                {
                    using var proc = Process.GetProcessById((int)pid);
                    if (!string.IsNullOrWhiteSpace(proc.ProcessName))
                    {
                        names.Add(proc.ProcessName);
                    }
                }
                catch
                {
                    // Process exited during scan.
                }
            }
        }
        catch
        {
            // Ignore enumeration errors.
        }

        lock (_sync)
        {
            _runningProcessNames = names;
        }
        return names;
    }

    public bool IsTargetRunning(string targetPath)
    {
        string? procName = ExtractNormalizedProcessName(targetPath);
        if (string.IsNullOrWhiteSpace(procName)) return false;

        lock (_sync)
        {
            return _runningProcessNames.Contains(procName);
        }
    }

    /// <summary>
    /// Extracts the expected Windows process name (without .exe) for an executable or shortcut target.
    /// Returns null for folders, URLs, separators, and system actions.
    /// </summary>
    public static string? ExtractNormalizedProcessName(string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) return null;
        string trimmed = targetPath.Trim().Trim('"');
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("sys:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("separator", StringComparison.OrdinalIgnoreCase))
            return null;

        string ext = Path.GetExtension(trimmed);
        if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var resolved = ShellLinkResolver.Resolve(trimmed);
            if (!string.IsNullOrWhiteSpace(resolved?.TargetPath))
            {
                trimmed = resolved.TargetPath;
                ext = Path.GetExtension(trimmed);
            }
        }

        if (!ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
            return null;

        string name = Path.GetFileNameWithoutExtension(trimmed);
        if (string.IsNullOrWhiteSpace(name)) return null;

        // explorer.exe is always running as the Windows shell; don't mark folder shortcuts as "running app"
        if (name.Equals("explorer", StringComparison.OrdinalIgnoreCase))
            return null;

        return name;
    }

    /// <summary>
    /// Attempts to find and bring to foreground an already-running top-level window for the given target executable.
    /// </summary>
    public bool TryActivateExistingWindow(string targetPath)
    {
        string? procName = ExtractNormalizedProcessName(targetPath);
        if (string.IsNullOrWhiteSpace(procName)) return false;

        var handles = FindWindowsByProcessName(procName);
        if (handles.Count == 0) return false;

        return ActivateWindowHandle(handles[0]);
    }

    /// <summary>
    /// Activates a window belonging to a specific process ID (used by the Tray Apps drawer).
    /// </summary>
    public bool TryActivateByProcessId(int pid, string? fallbackExePath = null)
    {
        var handles = FindWindowsByProcessId(pid);
        if (handles.Count > 0 && ActivateWindowHandle(handles[0]))
            return true;

        if (!string.IsNullOrWhiteSpace(fallbackExePath))
        {
            if (TryActivateExistingWindow(fallbackExePath))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Gracefully requests closing top-level windows for the given target executable via WM_CLOSE.
    /// </summary>
    public int CloseRunningWindows(string targetPath)
    {
        string? procName = ExtractNormalizedProcessName(targetPath);
        if (string.IsNullOrWhiteSpace(procName)) return 0;

        var handles = FindWindowsByProcessName(procName);
        int closed = 0;
        foreach (IntPtr hwnd in handles)
        {
            if (Win32Interop.PostMessage(hwnd, Win32Interop.WM_CLOSE, IntPtr.Zero, IntPtr.Zero))
                closed++;
        }
        return closed;
    }

    private static bool ActivateWindowHandle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            if (Win32Interop.IsIconic(hwnd))
            {
                Win32Interop.ShowWindow(hwnd, Win32Interop.SW_RESTORE);
            }
            else
            {
                Win32Interop.ShowWindow(hwnd, Win32Interop.SW_SHOW);
            }
            _ = Win32Interop.AllowSetForegroundWindow(-1);
            _ = Win32Interop.BringWindowToTop(hwnd);
            _ = Win32Interop.SetForegroundWindow(hwnd);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static List<IntPtr> FindWindowsByProcessName(string procName)
    {
        var pids = new HashSet<uint>();
        try
        {
            foreach (var p in Process.GetProcessesByName(procName))
            {
                try { pids.Add((uint)p.Id); }
                finally { p.Dispose(); }
            }
        }
        catch { }

        if (pids.Count == 0) return [];
        return EnumerateTopLevelWindows(pids);
    }

    private static List<IntPtr> FindWindowsByProcessId(int pid)
    {
        if (pid <= 0) return [];
        return EnumerateTopLevelWindows([(uint)pid]);
    }

    private static List<IntPtr> EnumerateTopLevelWindows(HashSet<uint> targetPids)
    {
        var result = new List<IntPtr>();
        Win32Interop.EnumWindows((hWnd, _) =>
        {
            Win32Interop.GetWindowThreadProcessId(hWnd, out uint pid);
            if (!targetPids.Contains(pid))
                return true;

            if (!Win32Interop.IsWindowVisible(hWnd) && !Win32Interop.IsIconic(hWnd))
                return true;

            long exStyle = Win32Interop.GetWindowLongPtr(hWnd, Win32Interop.GWL_EXSTYLE);
            if ((exStyle & Win32Interop.WS_EX_TOOLWINDOW) != 0)
                return true;

            if (Win32Interop.GetWindowTextLength(hWnd) > 0)
                result.Add(hWnd);

            return true;
        }, IntPtr.Zero);
        return result;
    }
}
