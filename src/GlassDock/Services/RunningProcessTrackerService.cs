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

    public sealed record WindowCandidateInfo(
        IntPtr Handle,
        bool IsVisible,
        bool IsMinimized,
        bool IsTopMost,
        int Width,
        int Height,
        string Title,
        string ClassName = "")
    {
        public long Area => (long)Math.Max(0, Width) * Math.Max(0, Height);

        /// <summary>
        /// Tauri/WebView2 apps (like Clash Verge) safely resume when their hidden 'Tauri Window' is shown via SW_SHOW,
        /// whereas Electron apps ('Chrome_WidgetWin_1' like QQNT) must wake via their single-instance exe IPC!
        /// </summary>
        public bool IsSafeDirectWakeWhenHidden =>
            !IsVisible && !IsTopMost && Width >= 400 && Height >= 300 &&
            ClassName.Equals("Tauri Window", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Pure helper selecting the real primary application window among multiple candidates
    /// (e.g. QQNT has tiny 32x37 helpers, 322x252 weather popups, and a 1120x784 main window).
    /// Prefers visible large windows, then minimized windows, then hidden-in-tray large main windows.
    /// </summary>
    public static IntPtr SelectBestMainWindow(IReadOnlyList<WindowCandidateInfo> candidates)
    {
        var realCandidates = candidates
            .Where(c => c.Handle != IntPtr.Zero && c.Width >= 200 && c.Height >= 150)
            .ToList();

        if (realCandidates.Count == 0)
            return IntPtr.Zero;

        // 1. Visible non-minimized non-topmost main window with largest area
        var visibleMain = realCandidates
            .Where(c => c.IsVisible && !c.IsMinimized && !c.IsTopMost)
            .OrderByDescending(c => c.Area)
            .FirstOrDefault();
        if (visibleMain is not null) return visibleMain.Handle;

        // 2. Any visible non-minimized window with largest area
        var visibleAny = realCandidates
            .Where(c => c.IsVisible && !c.IsMinimized)
            .OrderByDescending(c => c.Area)
            .FirstOrDefault();
        if (visibleAny is not null) return visibleAny.Handle;

        // 3. Minimized window
        var minimized = realCandidates
            .Where(c => c.IsMinimized)
            .OrderByDescending(c => c.Area)
            .FirstOrDefault();
        if (minimized is not null) return minimized.Handle;

        // 4. Hidden-in-tray main window (e.g. QQNT / WeChat / Electron closed-to-tray: Vis=False, Min=False, large area >= 400x300, non-topmost)
        var hiddenMain = realCandidates
            .Where(c => !c.IsVisible && !c.IsTopMost && c.Width >= 400 && c.Height >= 300)
            .OrderByDescending(c => c.Area)
            .FirstOrDefault();
        if (hiddenMain is not null) return hiddenMain.Handle;

        return realCandidates.OrderByDescending(c => c.Area).First().Handle;
    }

    /// <summary>
    /// Native Windows-taskbar click behavior for a pinned app shortcut:
    /// - If the app's window is currently the active foreground window (and not minimized), minimize it cleanly via WM_SYSCOMMAND SC_MINIMIZE.
    /// - If the app has a visible (background) or minimized window, restore and bring its main window to the foreground.
    /// - If the app is hidden in the system tray (Vis=False, Min=False, e.g. Electron/QQNT), return false so caller launches its single-instance exe
    ///   (avoiding raw ShowWindow(SW_SHOW) which bypasses Electron's compositor &amp; input resume!).
    /// </summary>
    public bool TryActivateOrMinimizeExistingWindow(string targetPath)
    {
        string? procName = ExtractNormalizedProcessName(targetPath);
        if (string.IsNullOrWhiteSpace(procName)) return false;

        var candidates = FindWindowCandidatesByProcessNameOrFamily(procName, includeHiddenMainWindows: true);
        // Only keep visible, minimized, or safe-direct-wake hidden windows (like Tauri/Clash Verge);
        // skip Electron hidden-in-tray Chrome_WidgetWin_1 (like QQNT) so they wake cleanly via single-instance exe!
        var actionable = candidates
            .Where(c => c.IsVisible || c.IsMinimized || c.IsSafeDirectWakeWhenHidden)
            .ToList();
        if (actionable.Count == 0) return false;

        var visibleOrMinHandles = actionable
            .Where(c => c.IsVisible || c.IsMinimized)
            .Select(c => c.Handle)
            .ToList();

        IntPtr fg = Win32Interop.GetForegroundWindow();
        bool fgMin = fg != IntPtr.Zero && Win32Interop.IsIconic(fg);
        var action = DecideWindowClickAction(visibleOrMinHandles, fg, fgMin);

        if (action == WindowClickAction.Minimize)
        {
            MinimizeWindowHandle(fg);
            return true;
        }

        IntPtr best = SelectBestMainWindow(actionable);
        if (best == IntPtr.Zero) return false;
        return ActivateWindowHandle(best, showHidden: !Win32Interop.IsWindowVisible(best));
    }

    /// <summary>
    /// Attempts to find and bring to foreground an already-open (visible or minimized) top-level window
    /// (or safe-direct-wake Tauri hidden window like Clash Verge).
    /// Returns false for Electron hidden-in-tray apps (like QQNT) so they wake cleanly via ShellExecute.
    /// </summary>
    public bool TryActivateExistingWindow(string targetPath)
    {
        string? procName = ExtractNormalizedProcessName(targetPath);
        if (string.IsNullOrWhiteSpace(procName)) return false;

        var candidates = FindWindowCandidatesByProcessNameOrFamily(procName, includeHiddenMainWindows: true)
            .Where(c => c.IsVisible || c.IsMinimized || c.IsSafeDirectWakeWhenHidden)
            .ToList();
        IntPtr best = SelectBestMainWindow(candidates);
        if (best == IntPtr.Zero) return false;

        return ActivateWindowHandle(best, showHidden: !Win32Interop.IsWindowVisible(best));
    }

    /// <summary>
    /// Windows-taskbar-like click behavior for an open app window:
    /// if it (or a sibling window of the same process) is already focused &amp; visible, minimize it cleanly via WM_SYSCOMMAND;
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
                    MinimizeWindowHandle(fg);
                    return true;
                }

                Win32Interop.GetWindowThreadProcessId(hwnd, out uint targetPid);
                Win32Interop.GetWindowThreadProcessId(fg, out uint fgPid);
                if (targetPid != 0 && targetPid == fgPid &&
                    !Win32Interop.GetWindowClassName(hwnd).Equals("CabinetWClass", StringComparison.OrdinalIgnoreCase))
                {
                    MinimizeWindowHandle(fg);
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
        // Send WM_SYSCOMMAND SC_MINIMIZE (identical to clicking the native title-bar minimize button)
        // so Electron/QQNT/WinUI apps process minimize state cleanly without freezing or breaking!
        return Win32Interop.PostMessage(hwnd, Win32Interop.WM_SYSCOMMAND, (IntPtr)Win32Interop.SC_MINIMIZE, IntPtr.Zero);
    }

    public bool CloseWindowHandle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Win32Interop.IsWindow(hwnd)) return false;
        return Win32Interop.PostMessage(hwnd, Win32Interop.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    public bool TryActivateByProcessId(int pid, string? fallbackExePath = null)
    {
        // Prefer activating an already-visible or minimized real main window across sibling PIDs;
        // if hidden-in-tray (e.g. QQNT), return false so DockController cleanly launches the single-instance exe.
        if (!string.IsNullOrWhiteSpace(fallbackExePath) && TryActivateExistingWindow(fallbackExePath))
            return true;

        var candidates = EnumerateWindowCandidates([(uint)pid], includeHiddenMainWindows: false);
        IntPtr best = SelectBestMainWindow(candidates);
        if (best != IntPtr.Zero && ActivateWindowHandle(best))
            return true;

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
    /// Exits a background tray application cleanly across ALL sibling processes sharing its process name
    /// (critical for multi-process Electron apps like QQNT, Discord, Steam, Clash Verge):
    /// attempts WM_CLOSE / CloseMainWindow first, then terminates remaining processes cleanly.
    /// Refuses to kill critical OS processes.
    /// </summary>
    public async Task<bool> ExitTrayAppAsync(int processId, string? executablePath = null, bool entireProcessTree = false)
    {
        var targetPids = new HashSet<int>();
        string? procName = ExtractNormalizedProcessName(executablePath);

        if (string.IsNullOrWhiteSpace(procName) && processId > 0)
        {
            try
            {
                using var p = Process.GetProcessById(processId);
                procName = p.ProcessName;
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(procName))
        {
            if (IsProtectedSystemProcess(procName))
                return false;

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

                // Also include webhelper child hosts (e.g. steam -> steamwebhelper)
                foreach (var p in Process.GetProcessesByName(procName + "webhelper"))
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
        else if (processId > 0 && processId != Environment.ProcessId)
        {
            targetPids.Add(processId);
        }

        if (targetPids.Count == 0)
            return false;

        // 1. Try graceful close first across all target windows
        foreach (int pid in targetPids)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                if (IsProtectedSystemProcess(proc.ProcessName)) continue;

                var handles = FindWindowsByProcessId(pid);
                foreach (var h in handles)
                {
                    Win32Interop.PostMessage(h, Win32Interop.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                }
                try { proc.CloseMainWindow(); } catch { }
            }
            catch { }
        }

        await Task.Delay(450);

        // 2. Terminate any remaining tray-resident / Electron multi-process workers that stayed alive
        bool anyStopped = false;
        foreach (int pid in targetPids)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                if (IsProtectedSystemProcess(proc.ProcessName)) continue;

                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree);
                    await Task.Run(() =>
                    {
                        try { proc.WaitForExit(600); } catch { }
                    });
                }
                anyStopped = true;
            }
            catch (ArgumentException)
            {
                // Already exited cleanly during graceful WM_CLOSE!
                anyStopped = true;
            }
            catch { }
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

            // Skip tiny helper/overlay windows (e.g. QQNT 32x37 / 46x37 Chrome_WidgetWin_1 helpers)
            if (!Win32Interop.IsIconic(hWnd) && Win32Interop.GetWindowRect(hWnd, out var wRect))
            {
                if (wRect.Width < 120 || wRect.Height < 80)
                    return true;
            }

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

    private static bool ActivateWindowHandle(IntPtr hwnd, bool showHidden = false)
    {
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            if (Win32Interop.IsIconic(hwnd))
            {
                Win32Interop.PostMessage(hwnd, Win32Interop.WM_SYSCOMMAND, (IntPtr)Win32Interop.SC_RESTORE, IntPtr.Zero);
                Win32Interop.ShowWindow(hwnd, Win32Interop.SW_RESTORE);
            }
            else if (showHidden)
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

    private static List<WindowCandidateInfo> FindWindowCandidatesByProcessNameOrFamily(string procName, bool includeHiddenMainWindows)
    {
        var pids = new HashSet<uint>();
        try
        {
            foreach (var p in Process.GetProcessesByName(procName))
            {
                try { pids.Add((uint)p.Id); }
                finally { p.Dispose(); }
            }

            foreach (var p in Process.GetProcessesByName(procName + "webhelper"))
            {
                try { pids.Add((uint)p.Id); }
                finally { p.Dispose(); }
            }
        }
        catch { }

        if (pids.Count == 0) return [];
        return EnumerateWindowCandidates(pids, includeHiddenMainWindows);
    }

    private static List<WindowCandidateInfo> EnumerateWindowCandidates(HashSet<uint> targetPids, bool includeHiddenMainWindows)
    {
        var result = new List<WindowCandidateInfo>();
        Win32Interop.EnumWindows((hWnd, _) =>
        {
            Win32Interop.GetWindowThreadProcessId(hWnd, out uint pid);
            if (!targetPids.Contains(pid))
                return true;

            bool visible = Win32Interop.IsWindowVisible(hWnd);
            bool iconic = Win32Interop.IsIconic(hWnd);
            if (!visible && !iconic && !includeHiddenMainWindows)
                return true;

            long exStyle = Win32Interop.GetWindowLongPtr(hWnd, Win32Interop.GWL_EXSTYLE);
            if ((exStyle & Win32Interop.WS_EX_TOOLWINDOW) != 0)
                return true;

            if (!visible && (exStyle & Win32Interop.WS_EX_NOACTIVATE) != 0)
                return true;

            string title = Win32Interop.GetWindowTitle(hWnd);
            if (string.IsNullOrWhiteSpace(title))
                return true;

            if (!Win32Interop.GetWindowRect(hWnd, out var rect))
                return true;

            // Ignore 0x0 / 1x1 / tiny helper windows (e.g. QQNT 32x37 helpers, GDI+ hooks)
            if (!iconic && (rect.Width < 200 || rect.Height < 150))
                return true;

            bool isTopMost = (exStyle & Win32Interop.WS_EX_TOPMOST) != 0;
            string cls = Win32Interop.GetWindowClassName(hWnd);
            result.Add(new WindowCandidateInfo(
                hWnd,
                visible,
                iconic,
                isTopMost,
                iconic ? Math.Max(rect.Width, 640) : rect.Width,
                iconic ? Math.Max(rect.Height, 480) : rect.Height,
                title,
                cls));

            return true;
        }, IntPtr.Zero);

        return result;
    }

    private static List<IntPtr> FindWindowsByProcessNameOrFamily(string procName) =>
        FindWindowCandidatesByProcessNameOrFamily(procName, includeHiddenMainWindows: false)
            .Select(c => c.Handle)
            .ToList();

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
