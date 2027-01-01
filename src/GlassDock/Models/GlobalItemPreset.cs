namespace GlassDock.Models;

/// <summary>
/// A named display preset of global toolbar items (shortcuts to tools, apps, files, folders).
/// Users can create multiple presets (e.g., Default, Coding, Creative) and switch between them
/// via Settings, Tray, Dock quick-switch, or a configurable hotkey/mouse trigger.
/// </summary>
public sealed class GlobalItemPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "默认方案";
    public List<DockItem> Items { get; set; } = [];

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id))
            Id = Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(Name))
            Name = "未命名方案";
        Items ??= [];
        for (int i = 0; i < Items.Count; i++)
        {
            Items[i].Order = i;
            if (string.IsNullOrWhiteSpace(Items[i].Id))
                Items[i].Id = Guid.NewGuid().ToString("N");
        }
    }

    public GlobalItemPreset Clone() => new()
    {
        Id = Id,
        Name = Name,
        Items = Items.Select(x => x.Clone()).ToList()
    };

    public string DisplaySummary => $"{Name} ({Items.Count} 项)";
}
