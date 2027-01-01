namespace GlassDock.Models;

public sealed class ProfileLaunchItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string WorkingDirectory { get; set; } = string.Empty;
    public DockItemKind Kind { get; set; } = DockItemKind.Application;

    /// <summary>
    /// 1-based execution order when launching the profile.
    /// </summary>
    public int LaunchOrder { get; set; } = 1;

    /// <summary>
    /// 1-based floating Z-order priority (1 = frontmost / highest priority).
    /// </summary>
    public int FloatingPriority { get; set; } = 1;

    /// <summary>
    /// If true, attempts to keep the launched window pinned on top (HWND_TOPMOST).
    /// </summary>
    public bool PinTopMost { get; set; }

    /// <summary>
    /// Delay in milliseconds before launching the next item in the profile.
    /// </summary>
    public int DelayAfterMs { get; set; } = 350;

    /// <summary>
    /// Optional saved window layout bounds restored automatically after launch.
    /// </summary>
    public bool RestoreWindowBounds { get; set; }
    public int WindowX { get; set; }
    public int WindowY { get; set; }
    public int WindowWidth { get; set; }
    public int WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }

    public string LayoutSummary => RestoreWindowBounds
        ? (WindowMaximized ? "最大化" : $"{WindowWidth}×{WindowHeight} @ ({WindowX},{WindowY})")
        : "默认位置";

    public ProfileLaunchItem Clone() => new()
    {
        Id = Id,
        Name = Name,
        TargetPath = TargetPath,
        Arguments = Arguments,
        WorkingDirectory = WorkingDirectory,
        Kind = Kind,
        LaunchOrder = LaunchOrder,
        FloatingPriority = FloatingPriority,
        PinTopMost = PinTopMost,
        DelayAfterMs = DelayAfterMs,
        RestoreWindowBounds = RestoreWindowBounds,
        WindowX = WindowX,
        WindowY = WindowY,
        WindowWidth = WindowWidth,
        WindowHeight = WindowHeight,
        WindowMaximized = WindowMaximized
    };
}

public sealed class LaunchProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "新方案";
    public string Description { get; set; } = string.Empty;
    public string AccentColor { get; set; } = "#4DA3FF";
    public bool ShowOnDock { get; set; } = true;

    /// <summary>
    /// If true, this profile automatically runs when GlassDock starts with Windows (or on app startup if configured).
    /// </summary>
    public bool AutoLaunchOnStartup { get; set; } = false;

    /// <summary>
    /// Optional delay in seconds before auto-launching this profile at startup.
    /// </summary>
    public int StartupDelaySeconds { get; set; } = 3;

    public List<ProfileLaunchItem> Items { get; set; } = [];

    public LaunchProfile Clone() => new()
    {
        Id = Id,
        Name = Name,
        Description = Description,
        AccentColor = AccentColor,
        ShowOnDock = ShowOnDock,
        AutoLaunchOnStartup = AutoLaunchOnStartup,
        StartupDelaySeconds = StartupDelaySeconds,
        Items = Items.Select(i => i.Clone()).ToList()
    };

    public string StartupBadge => AutoLaunchOnStartup
        ? $"⚡ 开机自启 (+{StartupDelaySeconds}s)"
        : "手动启动";

    /// <summary>
    /// Returns items sorted strictly by LaunchOrder ascending (stable tie-break by Id).
    /// </summary>
    public List<ProfileLaunchItem> GetItemsInLaunchOrder() =>
        Items.OrderBy(i => i.LaunchOrder).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Returns items sorted from lowest floating priority to highest floating priority
    /// so bringing them to front in this order places Priority 1 at the very top.
    /// </summary>
    public List<ProfileLaunchItem> GetItemsFromBackToFront() =>
        Items.OrderByDescending(i => i.FloatingPriority).ThenByDescending(i => i.LaunchOrder).ToList();
}
