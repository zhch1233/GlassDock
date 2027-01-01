using System.Diagnostics;
using System.IO;
using GlassDock.Models;
using GlassDock.Native;

namespace GlassDock.Services;

/// <summary>
/// Launches apps, tools, files, folders, web URLs, and built-in Windows system actions
/// through Windows ShellExecute and logs usage frequency.
/// </summary>
public sealed class ItemLauncherService
{
    private readonly FrequentItemsService _frequentItems;
    private readonly SystemTrayStatusService? _trayStatusService;

    public static readonly IReadOnlyList<(string Id, string Name, string Description)> BuiltInSystemActions =
    [
        ("sys:recyclebin", "回收站", "打开 Windows 回收站"),
        ("sys:taskmgr", "任务管理器", "打开任务管理器"),
        ("sys:settings", "系统设置", "打开 Windows 系统设置"),
        ("sys:screenshot", "截图工具", "启动 Windows 截图工具"),
        ("sys:mute", "静音切换", "快速切换系统主音量静音状态"),
        ("sys:lock", "锁定屏幕", "立即锁定当前 Windows 会话"),
        ("sys:sleep", "休眠/睡眠", "使电脑进入睡眠模式")
    ];

    public ItemLauncherService(
        FrequentItemsService frequentItems,
        SystemTrayStatusService? trayStatusService = null)
    {
        _frequentItems = frequentItems;
        _trayStatusService = trayStatusService;
    }

    public (bool Success, Process? Process, string? Error) Launch(
        string name,
        string targetPath,
        string? arguments = null,
        string? workingDirectory = null,
        DockItemKind? kind = null)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            return (false, null, "目标路径为空。");

        try
        {
            string expandedTarget = Environment.ExpandEnvironmentVariables(targetPath.Trim().Trim('"'));
            var effectiveKind = kind ?? DockItem.InferKind(expandedTarget);

            if (effectiveKind == DockItemKind.Separator)
                return (true, null, null);

            if (effectiveKind == DockItemKind.SystemAction ||
                expandedTarget.StartsWith("sys:", StringComparison.OrdinalIgnoreCase))
            {
                return ExecuteSystemAction(expandedTarget);
            }

            if (effectiveKind == DockItemKind.WebUrl ||
                expandedTarget.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                expandedTarget.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (!Uri.TryCreate(expandedTarget, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    return (false, null, "仅支持 http:// 或 https:// 网址。");
                }

                var webProc = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                return (true, webProc, null);
            }

            var psi = new ProcessStartInfo
            {
                FileName = expandedTarget,
                Arguments = arguments ?? string.Empty,
                UseShellExecute = true
            };

            if (!string.IsNullOrWhiteSpace(workingDirectory))
            {
                string expandedWorkDir = Environment.ExpandEnvironmentVariables(workingDirectory.Trim().Trim('"'));
                if (Directory.Exists(expandedWorkDir))
                    psi.WorkingDirectory = expandedWorkDir;
            }
            else if (File.Exists(expandedTarget))
            {
                string? parent = Path.GetDirectoryName(expandedTarget);
                if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
                    psi.WorkingDirectory = parent;
            }

            var proc = Process.Start(psi);
            _frequentItems.RecordUsage(name, expandedTarget, effectiveKind);
            return (true, proc, null);
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
    }

    private (bool Success, Process? Process, string? Error) ExecuteSystemAction(string actionId)
    {
        string normalized = actionId.Trim().ToLowerInvariant();
        try
        {
            switch (normalized)
            {
                case "sys:recyclebin":
                    return (true, Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true }), null);

                case "sys:taskmgr":
                    return (true, Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }), null);

                case "sys:settings":
                    return (true, Process.Start(new ProcessStartInfo("ms-settings:") { UseShellExecute = true }), null);

                case "sys:screenshot":
                    return (true, Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true }), null);

                case "sys:mute":
                    var audio = _trayStatusService ?? new SystemTrayStatusService();
                    audio.ToggleMute();
                    return (true, null, null);

                case "sys:lock":
                    Win32Interop.LockWorkStation();
                    return (true, null, null);

                case "sys:sleep":
                    System.Windows.Forms.Application.SetSuspendState(
                        System.Windows.Forms.PowerState.Suspend,
                        force: false,
                        disableWakeEvent: false);
                    return (true, null, null);

                default:
                    return (false, null, $"未知的系统快捷动作: {actionId}");
            }
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
    }

    public (bool Success, string? Error) OpenContainingFolder(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            return (false, "目标路径为空。");

        try
        {
            string expanded = Environment.ExpandEnvironmentVariables(targetPath.Trim().Trim('"'));
            if (expanded.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                expanded.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                expanded.StartsWith("sys:", StringComparison.OrdinalIgnoreCase))
            {
                return (false, "此项目类型没有本地所在文件夹。");
            }

            if (Directory.Exists(expanded))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{expanded}\"") { UseShellExecute = true });
                return (true, null);
            }

            if (File.Exists(expanded))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{expanded}\"") { UseShellExecute = true });
                return (true, null);
            }

            return (false, "目标文件或文件夹不存在。");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
