using System.IO;

namespace GlassDock.Models;

public sealed class DockItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string WorkingDirectory { get; set; } = string.Empty;
    public string CustomIconPath { get; set; } = string.Empty;
    public DockItemKind Kind { get; set; } = DockItemKind.Application;
    public int Order { get; set; }

    public bool IsSeparator => Kind == DockItemKind.Separator;

    public DockItem Clone() => new()
    {
        Id = Id,
        Name = Name,
        TargetPath = TargetPath,
        Arguments = Arguments,
        WorkingDirectory = WorkingDirectory,
        CustomIconPath = CustomIconPath,
        Kind = Kind,
        Order = Order
    };

    public static DockItem CreateSeparator() => new()
    {
        Name = "── 分隔线 ──",
        TargetPath = "separator",
        Kind = DockItemKind.Separator
    };

    public static DockItemKind InferKind(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return DockItemKind.File;

        string trimmed = path.Trim();
        if (trimmed.Equals("separator", StringComparison.OrdinalIgnoreCase))
            return DockItemKind.Separator;

        if (trimmed.StartsWith("sys:", StringComparison.OrdinalIgnoreCase))
            return DockItemKind.SystemAction;

        if (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return DockItemKind.WebUrl;

        try
        {
            if (Directory.Exists(trimmed))
                return DockItemKind.Folder;

            var ext = Path.GetExtension(trimmed).ToLowerInvariant();
            return ext switch
            {
                ".exe" or ".lnk" or ".appref-ms" => DockItemKind.Application,
                ".bat" or ".cmd" or ".ps1" or ".msc" or ".cpl" => DockItemKind.Tool,
                _ => DockItemKind.File
            };
        }
        catch
        {
            return DockItemKind.File;
        }
    }
}
