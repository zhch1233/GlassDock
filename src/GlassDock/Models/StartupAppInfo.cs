namespace GlassDock.Models;

public enum StartupSourceKind
{
    HkcuRun,
    HklmRun,
    HklmRun32,
    UserStartupFolder,
    CommonStartupFolder,
    ScheduledTask
}

public sealed class StartupAppInfo
{
    public string Name { get; set; } = string.Empty;
    public string EntryKey { get; set; } = string.Empty;
    public StartupSourceKind SourceKind { get; set; } = StartupSourceKind.HkcuRun;
    public string Command { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string RegistryLocation { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public bool IsSystemApp { get; set; }
    public string Publisher { get; set; } = string.Empty;
    public string ClassificationReason { get; set; } = string.Empty;

    public bool RequiresElevation => SourceKind is
        StartupSourceKind.HklmRun or
        StartupSourceKind.HklmRun32 or
        StartupSourceKind.CommonStartupFolder or
        StartupSourceKind.ScheduledTask;

    public string StatusDisplay => IsEnabled ? "● 已启用" : "○ 已禁用";
    public string CategoryDisplay => IsSystemApp ? "系统组件" : "第三方/用户程序";
    public string ToggleActionLabel => IsEnabled ? "禁用自启" : "恢复启用";
}
