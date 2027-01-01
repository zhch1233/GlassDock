using System.Diagnostics;
using System.IO;
using GlassDock.Native;

namespace GlassDock.Services;

public sealed record RunningAppWindowInfo(
    IntPtr Handle,
    int ProcessId,
    string ProcessName,
    string DisplayName,
    string WindowTitle,
    string ExecutablePath,
    bool IsMinimized,
    bool IsForeground);

public sealed record RunningAppsSnapshot(
    HashSet<string> AllRunningProcessNames,
    IReadOnlyList<RunningAppWindowInfo> OpenWindows);

/// <summary>
/// Tracks ALL currently running processes (including multi-process / tray-hosted apps like Steam, QQ, WeChat)
/// as well as taskbar-eligible open desktop application windows for GlassDock's running indicator dots,
/// Running Apps Strip (taskbar takeover), click-to-activate/minimize, and window closing.
/// </summary>
public sealed class RunningProcessTrackerService
{
    private static readonly HashSet<string> ShellClassesToIgnore = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "ApplicationManager_DesktopShellWindow",
        "EdgeUiInputTopWndClass",
        "NativeHWNDHost"
    };

    private static readonly HashSet<string> SystemProcessNoise = new(StringComparer.OrdinalIgnoreCase)
    {
        "TextInputHost",
        "SearchHost",
        "StartMenuExperienceHost",
        "ShellExperienceHost",
        "LockApp",
        "SystemSettingsBroker",
        "ApplicationFrameHost"
    };

    private readonly object _sync = new();
    private HashSet<string> _allRunningProcessNames = new(StringComparer.OrdinalIgnoreCase);
    private List<RunningAppWindowInfo> _openWindows = [];

    /// <summary>
    /// Captures both:
    /// 1) All active process names on the system (so tray/multi-process apps like steam.exe always light up blue dots)
    /// 2) Taskbar-eligible open top-level desktop windows (for the Dock Running Apps Strip &amp; native taskbar takeover)
    /// </summary>
    public RunningAppsSnapshot RefreshSnapshot()
    {
        var allNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pidMap = new Dictionary<int, (string ProcessName, string ExecutablePath)>();
        int ownPid = Environment.ProcessId;

        try
        {
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    if (proc.Id == ownPid || string.IsNullOrWhiteSpace(proc.ProcessName))
                        continue;

                    allNames.Add(proc.ProcessName);
                    string exe = string.Empty;
                    try { exe = proc.MainModule?.FileName ?? string.Empty; } catch { }
                    pidMap[proc.Id] = (proc.ProcessName, exe);
                }
                catch { }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch { }

        var openWindows = EnumerateTaskbarEligibleWindows(pidMap, ownPid);

        lock (_sync)
        {
            _allRunningProcessNames = allNames;
            _openWindows = openWindows;
        }

        return new RunningAppsSnapshot(allNames, openWindows);
    }

    public HashSet<string> RefreshRunningProcesses() => RefreshSnapshot().AllRunningProcessNames;

    public bool IsTargetRunning(string targetPath)
    {
        lock (_sync)
        {
            return IsProcessNameRunning(ExtractNormalizedProcessName(targetPath), _allRunningProcessNames);
        }
    }

    /// <summary>
    /// Pure helper checking whether a normalized target process name (e.g. "steam") matches
    /// any currently running process (exact match or well-known child host like "steamwebhelper").
    /// </summary>
    public static bool IsProcessNameRunning(string? normalizedProcessName, IReadOnlySet<string> runningProcessNames)
    {
        if (string.IsNullOrWhiteSpace(normalizedProcessName) || runningProcessNames.Count == 0)
            return false;

        if (runningProcessNames.Contains(normalizedProcessName))
            return true;

        // Handle multi-process launcher hosts (e.g. steam -> steamwebhelper, epicgameslauncher -> epicwebhelper)
        string webHelper = normalizedProcessName + "webhelper";
        if (runningProcessNames.Contains(webHelper))
            return true;

        return false;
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

    public enum WindowClickAction
    {
        LaunchNew,
        Activate,
        Minimize
    }

    /// <summary>
    /// Pure decision logic for native-taskbar-like click behavior (unit-testable).
    /// </summary>
    public static WindowClickAction DecideWindowClickAction(
        IReadOnlyList<IntPtr> candidateWindows,
        IntPtr foregroundWindow,
        bool isForegroundMinimized)
    {
        if (candidateWindows.Count == 0)
            return WindowClickAction.LaunchNew;

        if (foregroundWindow != IntPtr.Zero &&
            !isForegroundMinimized &&
            candidateWindows.Contains(foregroundWindow))
        {
            return WindowClickAction.Minimize;
        }

        return WindowClickAction.Activate;
    }

    /// <summary>
    /// Native Windows-taskbar click behavior for a pinned app shortcut:
    /// - If the app's window is currently the active foreground window (and not minimized), minimize it.
    /// - Otherwise, restore and bring its existing window to the foreground.
    /// - Returns false if no existing window for the target process is open (caller should launch it).
    /// </summary>
    public bool TryActivateOrMinimizeExistingWindow(string targetPath)
    {
        string? procName = ExtractNormalizedProcessName(targetPath);
        if (string.IsNullOrWhiteSpace(procName)) return false;

        var handles = FindWindowsByProcessNameOrFamily(procName);
        IntPtr fg = Win32Interop.GetForegroundWindow();
        bool fgMin = fg != IntPtr.Zero && Win32Interop.IsIconic(fg);
        var action = DecideWindowClickAction(handles, fg, fgMin);

        if (action == WindowClickAction.LaunchNew)
            return false;

        if (action == WindowClickAction.Minimize)
        {
            Win32Interop.ShowWindow(fg, Win32Interop.SW_MINIMIZE);
            return true;
        }

        // Prefer a non-minimized window first, otherwise restore the first found handle
        IntPtr target = handles.FirstOrDefault(h => !Win32Interop.IsIconic(h));
        if (target == IntPtr.Zero) target = handles[0];
        return ActivateWindowHandle(target);
    }

    /// <summary>
    /// Attempts to find and bring to foreground an already-running top-level window for the given target executable,
    /// including multi-process child windows (e.g. steam.exe -> steamwebhelper.exe).
    /// </summary>
    public bool TryActivateExistingWindow(string targetPath)
    {
        string? procName = ExtractNormalizedProcessName(targetPath);
        if (string.IsNullOrWhiteSpace(procName)) return false;

        var handles = FindWindowsByProcessNameOrFamily(procName);
        if (handles.Count == 0) return false;

        return ActivateWindowHandle(handles[0]);
    }

    /// <summary>
    /// Windows-taskbar-like click behavior for an open app window:
    /// if it (or a sibling window of the same process) is already focused &amp; visible, minimize it;
    /// otherwise restore &amp; activate it.
    /// </summary>
    public bool ToggleActivateOrMinimizeWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Win32Interop.IsWindow(hwnd))
            return false;

        try
        {
            IntPtr fg = Win32Interop.GetForegroundWindow();
            if (fg != IntPtr.Zero && !Win32Interop.IsIconic(fg))
            {
                if (fg == hwnd)
                {
                    Win32Interop.ShowWindow(fg, Win32Interop.SW_MINIMIZE);
                    return true;
                }

                Win32Interop.GetWindowThreadProcessId(hwnd, out uint targetPid);
                Win32Interop.GetWindowThreadProcessId(fg, out uint fgPid);
                if (targetPid != 0 && targetPid == fgPid &&
                    !Win32Interop.GetWindowClassName(hwnd).Equals("CabinetWClass", StringComparison.OrdinalIgnoreCase))
                {
                    Win32Interop.ShowWindow(fg, Win32Interop.SW_MINIMIZE);
                    return true;
                }
            }
            return ActivateWindowHandle(hwnd);
        }
        catch
        {
            return false;
        }
    }

    public bool MinimizeWindowHandle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Win32Interop.IsWindow(hwnd)) return false;
        return Win32Interop.ShowWindow(hwnd, Win32Interop.SW_MINIMIZE);
    }

    public bool CloseWindowHandle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Win32Interop.IsWindow(hwnd)) return false;
        return Win32Interop.PostMessage(hwnd, Win32Interop.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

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

    private static readonly HashSet<string> ProtectedSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "csrss", "wininit", "winlogon", "lsass", "services",
        "smss", "svchost", "System", "Idle", "Registry", "GlassDock", "sihost",
        "taskhostw", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost"
    };

    public static bool IsProtectedSystemProcess(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return true;
        string norm = AutoModeAndContextEvaluator.NormalizeProcessToken(processName);
        return string.IsNullOrWhiteSpace(norm) || ProtectedSystemProcesses.Contains(norm);
    }

    /// <summary>
    /// Exits a background tray application cleanly: attempts WM_CLOSE / CloseMainWindow first,
    /// then terminates tray-resident processes that stay hidden in the tray. Refuses to kill critical OS processes.
    /// </summary>
    public async Task<bool> ExitTrayAppAsync(int processId, string? executablePath = null, bool entireProcessTree = false)
    {
        var targetPids = new HashSet<int>();
        if (processId > 0 && processId != Environment.ProcessId)
            targetPids.Add(processId);

        string? procName = ExtractNormalizedProcessName(executablePath);
        if (targetPids.Count == 0 && !string.IsNullOrWhiteSpace(procName))
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(procName))
                {
                    try
                    {
                        if (p.Id != Environment.ProcessId) targetPids.Add(p.Id);
                    }
                    finally { p.Dispose(); }
                }
            }
            catch { }
        }

        if (targetPids.Count == 0)
            return false;

        bool anyStopped = false;
        foreach (int pid in targetPids)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                if (IsProtectedSystemProcess(proc.ProcessName))
                    continue;

                // 1. Try graceful close on all windows belonging to this process
                var handles = FindWindowsByProcessId(pid);
                foreach (var h in handles)
                {
                    Win32Interop.PostMessage(h, Win32Interop.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                }
                try { proc.CloseMainWindow(); } catch { }

                // Wait briefly for graceful exit
                bool exited = await Task.Run(() =>
                {
                    try { return proc.WaitForExit(450); }
                    catch { return true; }
                });

                if (!exited)
                {
                    proc.Kill(entireProcessTree);
                    await Task.Run(() =>
                    {
                        try { proc.WaitForExit(800); } catch { }
                    });
                }

                anyStopped = true;
            }
            catch
            {
                // Process already exited or access denied (elevated process).
            }
        }

        return anyStopped;
    }

    public int CloseRunningWindows(string targetPath)
    {
        string? procName = ExtractNormalizedProcessName(targetPath);
        if (string.IsNullOrWhiteSpace(procName)) return 0;

        var handles = FindWindowsByProcessNameOrFamily(procName);
        int closed = 0;
        foreach (IntPtr hwnd in handles)
        {
            if (Win32Interop.PostMessage(hwnd, Win32Interop.WM_CLOSE, IntPtr.Zero, IntPtr.Zero))
                closed++;
        }
        return closed;
    }

    private static List<RunningAppWindowInfo> EnumerateTaskbarEligibleWindows(
        Dictionary<int, (string ProcessName, string ExecutablePath)> pidMap,
        int ownPid)
    {
        var result = new List<RunningAppWindowInfo>();
        IntPtr shellHwnd = Win32Interop.GetShellWindow();
        IntPtr fgHwnd = Win32Interop.GetForegroundWindow();

        Win32Interop.EnumWindows((hWnd, _) =>
        {
            if (hWnd == shellHwnd || !Win32Interop.IsWindowVisible(hWnd))
                return true;

            Win32Interop.GetWindowThreadProcessId(hWnd, out uint rawPid);
            int pid = unchecked((int)rawPid);
            if (pid == 0 || pid == ownPid)
                return true;

            long exStyle = Win32Interop.GetWindowLongPtr(hWnd, Win32Interop.GWL_EXSTYLE);
            bool isToolWindow = (exStyle & Win32Interop.WS_EX_TOOLWINDOW) != 0;
            bool isAppWindow = (exStyle & Win32Interop.WS_EX_APPWINDOW) != 0;
            if (isToolWindow && !isAppWindow)
                return true;

            IntPtr owner = Win32Interop.GetWindow(hWnd, Win32Interop.GW_OWNER);
            if (owner != IntPtr.Zero && !isAppWindow)
                return true;

            // Skip cloaked UWP / virtual desktop hidden windows
            if (Win32Interop.DwmGetWindowAttribute(hWnd, Win32Interop.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 &&
                cloaked != 0)
                return true;

            string cls = Win32Interop.GetWindowClassName(hWnd);
            if (ShellClassesToIgnore.Contains(cls))
                return true;

            string title = Win32Interop.GetWindowTitle(hWnd);
            if (string.IsNullOrWhiteSpace(title))
                return true;

            if (!pidMap.TryGetValue(pid, out var pInfo))
                return true;

            if (SystemProcessNoise.Contains(pInfo.ProcessName))
                return true;

            // For explorer.exe, only include real File Explorer folder windows (CabinetWClass)
            if (pInfo.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
                !cls.Equals("CabinetWClass", StringComparison.OrdinalIgnoreCase))
                return true;

            string displayName = pInfo.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)
                ? title
                : (pInfo.ProcessName.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase)
                    ? "Steam"
                    : pInfo.ProcessName);

            result.Add(new RunningAppWindowInfo(
                hWnd,
                pid,
                pInfo.ProcessName,
                displayName,
                title,
                pInfo.ExecutablePath,
                Win32Interop.IsIconic(hWnd),
                hWnd == fgHwnd));

            return true;
        }, IntPtr.Zero);

        return result;
    }

    private static bool ActivateWindowHandle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            if (Win32Interop.IsIconic(hwnd))
                Win32Interop.ShowWindow(hwnd, Win32Interop.SW_RESTORE);
            else
                Win32Interop.ShowWindow(hwnd, Win32Interop.SW_SHOW);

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

    private static List<IntPtr> FindWindowsByProcessNameOrFamily(string procName)
    {
        var pids = new HashSet<uint>();
        try
        {
            foreach (var p in Process.GetProcessesByName(procName))
            {
                try { pids.Add((uint)p.Id); }
                finally { p.Dispose(); }
            }

            // Also check multi-process child hosts (e.g. steam -> steamwebhelper)
            foreach (var p in Process.GetProcessesByName(procName + "webhelper"))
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
