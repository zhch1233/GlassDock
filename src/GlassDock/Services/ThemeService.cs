using System.IO;
using GlassDock.Models;

namespace GlassDock.Services;

/// <summary>
/// Manages built-in and user-customized GlassDock theme files (.gtheme.json).
/// </summary>
public sealed class ThemeService
{
    public string ThemesDirectory { get; }

    public ThemeService(string? customDirectory = null)
    {
        ThemesDirectory = string.IsNullOrWhiteSpace(customDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GlassDock", "themes")
            : customDirectory;
    }

    public List<DockThemeDefinition> LoadAllThemes()
    {
        var result = DockThemeDefinition.CreateBuiltInPresets();
        var ids = result.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        try
        {
            if (Directory.Exists(ThemesDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(ThemesDirectory, "*.gtheme.json"))
                {
                    try
                    {
                        var theme = DockThemeDefinition.FromJson(File.ReadAllText(file));
                        if (theme is null) continue;
                        theme.IsBuiltIn = false;
                        if (ids.Contains(theme.Id))
                        {
                            // User override of a theme id
                            int idx = result.FindIndex(t => t.Id.Equals(theme.Id, StringComparison.OrdinalIgnoreCase));
                            if (idx >= 0) result[idx] = theme;
                        }
                        else
                        {
                            ids.Add(theme.Id);
                            result.Add(theme);
                        }
                    }
                    catch
                    {
                        // Skip invalid theme file safely.
                    }
                }
            }
        }
        catch
        {
            // Ignore unreadable directory errors.
        }

        return result;
    }

    public DockThemeDefinition ResolveActiveTheme(AppSettings settings)
    {
        if (settings.CustomTheme is not null)
        {
            var copy = settings.CustomTheme.Clone();
            copy.Normalize();
            return copy;
        }

        var all = LoadAllThemes();
        var found = all.FirstOrDefault(t => t.Id.Equals(settings.ActiveThemeId, StringComparison.OrdinalIgnoreCase));
        if (found is not null)
            return found.Clone();

        // Fallback mapping for legacy GlassTheme enum
        string legacyId = settings.Theme switch
        {
            GlassTheme.LightGlass => "macos-light-frost",
            GlassTheme.MidnightFrost => "midnight-cyber",
            _ => "macos-dark-glass"
        };
        return (all.FirstOrDefault(t => t.Id == legacyId) ?? all[0]).Clone();
    }

    public string SaveUserTheme(DockThemeDefinition theme)
    {
        theme.IsBuiltIn = false;
        theme.Normalize();
        Directory.CreateDirectory(ThemesDirectory);

        string safeId = string.Concat(theme.Id.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        if (string.IsNullOrWhiteSpace(safeId))
            safeId = "theme_" + Guid.NewGuid().ToString("N")[..8];

        string canonicalDir = Path.GetFullPath(ThemesDirectory);
        string filePath = Path.GetFullPath(Path.Combine(canonicalDir, safeId + ".gtheme.json"));
        if (!filePath.StartsWith(canonicalDir, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("非法主题文件路径。");

        string tmp = filePath + ".tmp";
        File.WriteAllText(tmp, theme.ToFormattedJson());
        File.Move(tmp, filePath, overwrite: true);
        return filePath;
    }

    public DockThemeDefinition? ImportThemeFile(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return null;

        // Guard against excessively large files when importing theme JSON
        var fi = new FileInfo(sourcePath);
        if (fi.Length > 256 * 1024)
            return null;

        var theme = DockThemeDefinition.FromJson(File.ReadAllText(sourcePath));
        if (theme is null) return null;

        // Avoid colliding with built-in IDs if user imports an edited built-in
        if (DockThemeDefinition.CreateBuiltInPresets().Any(b => b.Id.Equals(theme.Id, StringComparison.OrdinalIgnoreCase)))
        {
            theme.Id += "-custom";
        }
        SaveUserTheme(theme);
        return theme;
    }

    public void ExportThemeFile(DockThemeDefinition theme, string destinationPath)
    {
        var copy = theme.Clone();
        copy.IsBuiltIn = false;
        copy.Normalize();
        File.WriteAllText(destinationPath, copy.ToFormattedJson());
    }

    public bool DeleteUserTheme(string themeId)
    {
        try
        {
            if (!Directory.Exists(ThemesDirectory)) return false;
            foreach (var file in Directory.EnumerateFiles(ThemesDirectory, "*.gtheme.json"))
            {
                var parsed = DockThemeDefinition.FromJson(File.ReadAllText(file));
                if (parsed is not null && parsed.Id.Equals(themeId, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(file);
                    return true;
                }
            }
        }
        catch { }
        return false;
    }
}
