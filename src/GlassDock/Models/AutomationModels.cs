namespace GlassDock.Models;

/// <summary>
/// Configuration for hiding the Windows native system tray (TrayNotifyWnd) and displaying
/// a native-feel System Tray Widget directly on GlassDock at the user's chosen position.
/// </summary>
public sealed class TrayIntegrationSettings
{
    /// <summary>
    /// Hides the Windows native right-side notification tray area while GlassDock is in Work Mode.
    /// Automatically restored on exit, crash, or when switching to Game Mode!
    /// </summary>
    public bool HideNativeWindowsTray { get; set; } = false;

    /// <summary>
    /// Displays the integrated System Tray Widget (overflow tray apps, IME, network, volume, battery, clock) on the dock.
    /// </summary>
    public bool ShowTrayWidgetOnDock { get; set; } = false;

    /// <summary>
    /// Where the tray widget appears on the dock (Start, AfterPinned, or End).
    /// </summary>
    public DockTrayWidgetPosition Position { get; set; } = DockTrayWidgetPosition.End;

    public bool ShowOverflowAppsButton { get; set; } = true;

    /// <summary>
    /// Whether to display inline mini tray app icons directly beside the '^' overflow button.
    /// Defaults to false to keep the dock clean; user can toggle on anytime.
    /// </summary>
    public bool ShowInlineTrayAppIcons { get; set; } = false;

    public bool ShowImeIndicator { get; set; } = true;
    public bool ShowNetworkIcon { get; set; } = true;
    public bool ShowVolumeControl { get; set; } = true;
    public bool ShowBatteryStatus { get; set; } = true;
    public bool ShowClockAndDate { get; set; } = true;
    public bool ShowCpuRamPill { get; set; } = false;

    public TrayIntegrationSettings Clone() => new()
    {
        HideNativeWindowsTray = HideNativeWindowsTray,
        ShowTrayWidgetOnDock = ShowTrayWidgetOnDock,
        Position = Position,
        ShowOverflowAppsButton = ShowOverflowAppsButton,
        ShowInlineTrayAppIcons = ShowInlineTrayAppIcons,
        ShowImeIndicator = ShowImeIndicator,
        ShowNetworkIcon = ShowNetworkIcon,
        ShowVolumeControl = ShowVolumeControl,
        ShowBatteryStatus = ShowBatteryStatus,
        ShowClockAndDate = ShowClockAndDate,
        ShowCpuRamPill = ShowCpuRamPill
    };
}

/// <summary>
/// Rule mapping a foreground process name to automatically activate a GlobalItemPreset.
/// </summary>
public sealed class ContextPresetRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ProcessName { get; set; } = string.Empty; // e.g. "Code" or "Photoshop" (without .exe)
    public string TargetPresetId { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;

    [System.Text.Json.Serialization.JsonIgnore]
    public string PresetNameSnapshot { get; set; } = string.Empty;

    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplaySummary =>
        $"当【{ProcessName}】在前台时 → 切换至「{(string.IsNullOrWhiteSpace(PresetNameSnapshot) ? TargetPresetId : PresetNameSnapshot)}」";

    public ContextPresetRule Clone() => new()
    {
        Id = Id,
        ProcessName = ProcessName,
        TargetPresetId = TargetPresetId,
        IsEnabled = IsEnabled,
        PresetNameSnapshot = PresetNameSnapshot
    };
}
