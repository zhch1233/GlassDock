using System.Diagnostics;
using System.IO;
using GlassDock.Models;
using GlassDock.Native;

namespace GlassDock.Services;

public sealed record ProfileExecutionResult(
    bool Success,
    int LaunchedCount,
    int ArrangedWindowCount,
    List<string> Errors);

/// <summary>
/// Executes a saved LaunchProfile in strict LaunchOrder and then arranges all resulting
/// application/folder windows in the user's configured FloatingPriority Z-order (1 = frontmost),
/// optionally pinning items marked PinTopMost via HWND_TOPMOST.
/// </summary>
public sealed class ProfileLauncherService
{
    private readonly ItemLauncherService _launcher;

    public ProfileLauncherService(ItemLauncherService launcher)
    {
        _launcher = launcher;
    }

    public async Task<ProfileExecutionResult> ExecuteProfileAsync(
        LaunchProfile profile,
        CancellationToken ct = default)
    {
        var errors = new List<string>();
        var orderedItems = profile.GetItemsInLaunchOrder();
        if (orderedItems.Count == 0)
        {
            return new ProfileExecutionResult(false, 0, 0, ["该方案中尚未添加任何项目。"]);
        }

        // Map each launched ProfileLaunchItem.Id -> captured top-level HWND(s)
        var capturedWindows = new Dictionary<string, List<IntPtr>>();
        int launchedCount = 0;

        foreach (var item in orderedItems)
        {
            if (ct.IsCancellationRequested) break;

            var beforeSnapshot = CaptureVisibleTopLevelWindows();
            var (ok, proc, err) = _launcher.Launch(
                item.Name,
                item.TargetPath,
                item.Arguments,
                item.WorkingDirectory,
                item.Kind);

            if (!ok)
            {
                errors.Add($"[{item.Name}] 启动失败: {err}");
                continue;
            }

            launchedCount++;

            // Wait briefly for the launched window to appear so we can track its HWND accurately
            List<IntPtr> handles;
            using (proc)
            {
                handles = await WaitForNewWindowsAsync(item, proc, beforeSnapshot, timeoutMs: 2600, ct);
            }
            if (handles.Count > 0)
            {
                capturedWindows[item.Id] = handles;
            }

            if (item.DelayAfterMs > 0)
            {
                await Task.Delay(item.DelayAfterMs, ct);
            }
        }

        // Arrange windows according to FloatingPriority (from back/lowest priority to front/Priority 1)
        int arrangedCount = ApplyFloatingPriorityOrder(profile, capturedWindows);

        return new ProfileExecutionResult(
            errors.Count == 0,
            launchedCount,
            arrangedCount,
            errors);
    }

    private static int ApplyFloatingPriorityOrder(
        LaunchProfile profile,
        Dictionary<string, List<IntPtr>> capturedWindows)
    {
        var backToFront = profile.GetItemsFromBackToFront();
        int arranged = 0;

        // First pass: regular (non-topmost) windows from lowest priority to highest priority
        foreach (var item in backToFront.Where(i => !i.PinTopMost))
        {
            if (!capturedWindows.TryGetValue(item.Id, out var handles))
                continue;

            foreach (var hwnd in handles)
            {
                ApplySavedWindowLayout(hwnd, item);
                if (BringWindowInOrder(hwnd, pinTopMost: false))
                    arranged++;
            }
        }

        // Second pass: PinTopMost windows from lowest priority to highest priority so Priority 1 topmost sits highest
        foreach (var item in backToFront.Where(i => i.PinTopMost))
        {
            if (!capturedWindows.TryGetValue(item.Id, out var handles))
                continue;

            foreach (var hwnd in handles)
            {
                ApplySavedWindowLayout(hwnd, item);
                if (BringWindowInOrder(hwnd, pinTopMost: true))
                    arranged++;
            }
        }

        // Give foreground focus to the single highest-priority window available
        var highest = profile.Items
            .OrderBy(i => i.FloatingPriority)
            .ThenBy(i => i.LaunchOrder)
            .FirstOrDefault(i => capturedWindows.ContainsKey(i.Id));

        if (highest is not null && capturedWindows.TryGetValue(highest.Id, out var topHandles) && topHandles.Count > 0)
        {
            IntPtr topHwnd = topHandles[0];
            _ = Win32Interop.AllowSetForegroundWindow(-1);
            _ = Win32Interop.SetForegroundWindow(topHwnd);
        }

        return arranged;
    }

    private static void ApplySavedWindowLayout(IntPtr hwnd, ProfileLaunchItem item)
    {
        if (!item.RestoreWindowBounds || hwnd == IntPtr.Zero)
            return;

        try
        {
            if (Win32Interop.IsIconic(hwnd))
            {
                Win32Interop.ShowWindow(hwnd, Win32Interop.SW_RESTORE);
            }

            if (item.WindowWidth >= 100 && item.WindowHeight >= 80)
            {
                Win32Interop.SetWindowPos(
                    hwnd,
                    IntPtr.Zero,
                    item.WindowX,
                    item.WindowY,
                    item.WindowWidth,
                    item.WindowHeight,
                    Win32Interop.SWP_NOZORDER | Win32Interop.SWP_NOACTIVATE);
            }

            if (item.WindowMaximized)
            {
                Win32Interop.ShowWindow(hwnd, Win32Interop.SW_MAXIMIZE);
            }
        }
        catch
        {
            // Ignore layout restore errors on restricted/elevated windows.
        }
    }

    private static bool BringWindowInOrder(IntPtr hwnd, bool pinTopMost)
    {
        if (hwnd == IntPtr.Zero || !Win32Interop.IsWindowVisible(hwnd))
            return false;

        try
        {
            if (Win32Interop.IsIconic(hwnd))
            {
                Win32Interop.ShowWindow(hwnd, Win32Interop.SW_RESTORE);
            }

            if (pinTopMost)
            {
                Win32Interop.SetWindowPos(
                    hwnd,
                    Win32Interop.HWND_TOPMOST,
                    0, 0, 0, 0,
                    Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE | Win32Interop.SWP_SHOWWINDOW);
            }
            else
            {
                // Ensure it is not stuck topmost, then raise it to the top of normal Z-order
                Win32Interop.SetWindowPos(
                    hwnd,
                    Win32Interop.HWND_NOTOPMOST,
                    0, 0, 0, 0,
                    Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOACTIVATE);

                Win32Interop.SetWindowPos(
                    hwnd,
                    Win32Interop.HWND_TOP,
                    0, 0, 0, 0,
                    Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE | Win32Interop.SWP_SHOWWINDOW);
            }

            Win32Interop.BringWindowToTop(hwnd);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<List<IntPtr>> WaitForNewWindowsAsync(
        ProfileLaunchItem item,
        Process? spawnedProcess,
        HashSet<IntPtr> beforeSnapshot,
        int timeoutMs,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        int targetPid = 0;
        try
        {
            if (spawnedProcess is not null && !spawnedProcess.HasExited)
                targetPid = spawnedProcess.Id;
        }
        catch
        {
            // Process may have handed off to a single-instance parent or Explorer.
        }

        string? expectedFolderName = item.Kind == DockItemKind.Folder
            ? Path.GetFileName(item.TargetPath.TrimEnd('\\', '/'))
            : null;

        while (sw.ElapsedMilliseconds < timeoutMs && !ct.IsCancellationRequested)
        {
            // 1. Direct main window handle from spawned process
            if (targetPid > 0)
            {
                var pidWindows = FindVisibleWindowsByPid(targetPid);
                if (pidWindows.Count > 0)
                    return pidWindows;
            }

            // 2. Newly appeared top-level windows (handles Explorer folder tabs/windows, UWP, and single-instance handoffs)
            var current = CaptureVisibleTopLevelWindows();
            var newlyOpened = current.Except(beforeSnapshot).ToList();
            if (newlyOpened.Count > 0)
            {
                return newlyOpened;
            }

            await Task.Delay(120, ct);
        }

        // Fallback: if single-instance app or existing Win11 Explorer tab window took focus, match by folder/window title or foreground window
        if (!string.IsNullOrWhiteSpace(expectedFolderName))
        {
            var matched = FindWindowsByTitleFragment(expectedFolderName);
            if (matched.Count > 0)
                return matched;
        }

        IntPtr fg = Win32Interop.GetForegroundWindow();
        if (fg != IntPtr.Zero && Win32Interop.IsWindowVisible(fg))
        {
            Win32Interop.GetWindowThreadProcessId(fg, out uint fgPid);
            if (fgPid != (uint)Environment.ProcessId)
            {
                string cls = Win32Interop.GetWindowClassName(fg);
                if (item.Kind == DockItemKind.Folder && cls.Equals("CabinetWClass", StringComparison.OrdinalIgnoreCase))
                    return [fg];
            }
        }

        return [];
    }

    private static HashSet<IntPtr> CaptureVisibleTopLevelWindows()
    {
        var set = new HashSet<IntPtr>();
        uint ownPid = (uint)Environment.ProcessId;

        Win32Interop.EnumWindows((hWnd, _) =>
        {
            if (!Win32Interop.IsWindowVisible(hWnd))
                return true;

            Win32Interop.GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == ownPid)
                return true;

            long exStyle = Win32Interop.GetWindowLongPtr(hWnd, Win32Interop.GWL_EXSTYLE);
            if ((exStyle & Win32Interop.WS_EX_TOOLWINDOW) != 0)
                return true;

            if (Win32Interop.GetWindowTextLength(hWnd) > 0)
                set.Add(hWnd);

            return true;
        }, IntPtr.Zero);

        return set;
    }

    private static List<IntPtr> FindVisibleWindowsByPid(int pid)
    {
        var list = new List<IntPtr>();
        Win32Interop.EnumWindows((hWnd, _) =>
        {
            if (!Win32Interop.IsWindowVisible(hWnd))
                return true;

            Win32Interop.GetWindowThreadProcessId(hWnd, out uint winPid);
            if (winPid == (uint)pid && Win32Interop.GetWindowTextLength(hWnd) > 0)
                list.Add(hWnd);

            return true;
        }, IntPtr.Zero);

        return list;
    }

    private static List<IntPtr> FindWindowsByTitleFragment(string fragment)
    {
        var list = new List<IntPtr>();
        uint ownPid = (uint)Environment.ProcessId;
        Win32Interop.EnumWindows((hWnd, _) =>
        {
            if (!Win32Interop.IsWindowVisible(hWnd))
                return true;

            Win32Interop.GetWindowThreadProcessId(hWnd, out uint winPid);
            if (winPid == ownPid)
                return true;

            string title = Win32Interop.GetWindowTitle(hWnd);
            if (!string.IsNullOrWhiteSpace(title) &&
                title.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                list.Add(hWnd);
            }

            return true;
        }, IntPtr.Zero);

        return list;
    }
}
