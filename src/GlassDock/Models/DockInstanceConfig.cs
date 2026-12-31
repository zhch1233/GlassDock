namespace GlassDock.Models;

/// <summary>
/// Configuration for a single dock instance on a specific monitor edge.
/// Multiple dock instances can coexist across Top/Bottom/Left/Right edges and monitors.
/// </summary>
public sealed class DockInstanceConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "主工具栏";
    public bool IsEnabled { get; set; } = true;
    public DockPosition Position { get; set; } = DockPosition.Bottom;
    public int MonitorIndex { get; set; } = 0;
    public int EdgeOffsetPx { get; set; } = 10;

    /// <summary>
    /// Normalized anchor position along the edge (0.0 = start, 0.5 = center, 1.0 = end).
    /// </summary>
    public double EdgeAlignmentRatio { get; set; } = 0.5;

    /// <summary>
    /// SharedGlobal = syncs items and order with the global PinnedItems list;
    /// Custom = uses CustomItems specific to this dock instance.
    /// </summary>
    public DockContentMode ContentMode { get; set; } = DockContentMode.SharedGlobal;

    public bool ShowFrequentItems { get; set; } = true;
    public bool ShowLaunchProfiles { get; set; } = true;

    /// <summary>
    /// Custom items used when ContentMode == DockContentMode.Custom.
    /// </summary>
    public List<DockItem> CustomItems { get; set; } = [];

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id))
            Id = Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(Name))
            Name = "工具栏";
        MonitorIndex = Math.Max(0, MonitorIndex);
        EdgeOffsetPx = Math.Clamp(EdgeOffsetPx, 0, 48);
        EdgeAlignmentRatio = Math.Clamp(EdgeAlignmentRatio, 0.0, 1.0);
        CustomItems ??= [];
        for (int i = 0; i < CustomItems.Count; i++)
        {
            CustomItems[i].Order = i;
            if (string.IsNullOrWhiteSpace(CustomItems[i].Id))
                CustomItems[i].Id = Guid.NewGuid().ToString("N");
        }
    }

    public DockInstanceConfig Clone() => new()
    {
        Id = Id,
        Name = Name,
        IsEnabled = IsEnabled,
        Position = Position,
        MonitorIndex = MonitorIndex,
        EdgeOffsetPx = EdgeOffsetPx,
        EdgeAlignmentRatio = EdgeAlignmentRatio,
        ContentMode = ContentMode,
        ShowFrequentItems = ShowFrequentItems,
        ShowLaunchProfiles = ShowLaunchProfiles,
        CustomItems = CustomItems.Select(x => x.Clone()).ToList()
    };

    public string PositionDisplay => Position switch
    {
        DockPosition.Bottom => "底部",
        DockPosition.Top => "顶部",
        DockPosition.Left => "左侧",
        DockPosition.Right => "右侧",
        _ => Position.ToString()
    };

    public string ContentModeDisplay => ContentMode == DockContentMode.SharedGlobal
        ? "同步全局排序"
        : $"独立自定义 ({CustomItems.Count} 项)";
}
