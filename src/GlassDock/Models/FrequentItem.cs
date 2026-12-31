namespace GlassDock.Models;

public sealed class FrequentItem
{
    public string Name { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public DockItemKind Kind { get; set; } = DockItemKind.File;
    public double Score { get; set; }
    public int AccessCount { get; set; }
    public DateTime LastUsedUtc { get; set; }
    public string Source { get; set; } = string.Empty;

    public string KindDisplay => Kind switch
    {
        DockItemKind.Application => "应用",
        DockItemKind.Folder => "文件夹",
        DockItemKind.Tool => "工具",
        _ => "文件"
    };

    public string LastUsedLocalDisplay => LastUsedUtc == default
        ? "-"
        : LastUsedUtc.ToLocalTime().ToString("MM-dd HH:mm");
}
