using System.IO;
using GlassDock.Models;
using GlassDock.Native;
using Microsoft.Win32;

namespace GlassDock.Services;

public sealed class InstalledAppInfo
{
    public string Name { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string WorkingDirectory { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public DockItemKind Kind { get; set; } = DockItemKind.Application;
}

/// <summary>
/// Fast, Windows-native installed application discovery scanning Start Menu shortcuts,
/// Registry App Paths, and Registry Uninstall DisplayIcon entries.
/// </summary>
public sealed class InstalledAppsScannerService
{
    private static readonly string[] NoiseKeywords =
    [
        "uninstall", "卸载", "help", "帮助", "readme", "自述", "manual", "手册",
        "license", "许可", "website", "官网", "主页", "documentation", "文档",
        "release notes", "changelog", "更新日志", "repair", "修复", "setup", "installer"
    ];

    public Task<List<InstalledAppInfo>> ScanAsync(CancellationToken ct = default)
    {
        return Task.Run(() => Scan(ct), ct);
    }

    public List<InstalledAppInfo> Scan(CancellationToken ct = default)
    {
        var results = new List<InstalledAppInfo>();
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Start Menu Programs (Current User + All Users) — highest quality app shortcuts
        ScanStartMenuFolder(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "开始菜单 (当前用户)", results, seenTargets, seenNames, ct);
        ScanStartMenuFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "开始菜单 (所有用户)", results, seenTargets, seenNames, ct);

        if (ct.IsCancellationRequested) return SortResults(results);

        // 2. Registry App Paths (clean registered executables like chrome, msedge, code, etc.)
        ScanAppPathsKey(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths", "注册表 App Paths", results, seenTargets, seenNames);
        ScanAppPathsKey(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths", "注册表 App Paths", results, seenTargets, seenNames);

        if (ct.IsCancellationRequested) return SortResults(results);

        // 3. Registry Uninstall entries with valid .exe DisplayIcon
        ScanUninstallKey(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", "已安装应用", results, seenTargets, seenNames);
        ScanUninstallKey(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", "已安装应用", results, seenTargets, seenNames);
        ScanUninstallKey(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", "已安装应用 (用户)", results, seenTargets, seenNames);

        return SortResults(results);
    }

    private static List<InstalledAppInfo> SortResults(List<InstalledAppInfo> list) =>
        list.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();

    private static void ScanStartMenuFolder(
        string rootDir,
        string sourceLabel,
        List<InstalledAppInfo> results,
        HashSet<string> seenTargets,
        HashSet<string> seenNames,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
            return;

        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                MaxRecursionDepth = 4
            };

            foreach (var lnkFile in Directory.EnumerateFiles(rootDir, "*.lnk", opts))
            {
                if (ct.IsCancellationRequested) break;

                string name = Path.GetFileNameWithoutExtension(lnkFile).Trim();
                if (string.IsNullOrWhiteSpace(name) || IsNoiseShortcutName(name))
                    continue;

                var resolved = ShellLinkResolver.Resolve(lnkFile);
                if (resolved is null || string.IsNullOrWhiteSpace(resolved.TargetPath))
                    continue;

                string target = resolved.TargetPath.Trim().Trim('"');
                if (!File.Exists(target))
                    continue;

                string ext = Path.GetExtension(target).ToLowerInvariant();
                if (ext is not (".exe" or ".bat" or ".cmd" or ".msc"))
                    continue;

                string fileName = Path.GetFileName(target);
                if (IsNoiseShortcutName(fileName))
                    continue;

                string dedupeTarget = $"{target}|{resolved.Arguments}".ToLowerInvariant();
                if (!seenTargets.Add(dedupeTarget))
                    continue;

                seenNames.Add(name);
                results.Add(new InstalledAppInfo
                {
                    Name = name,
                    TargetPath = target,
                    Arguments = resolved.Arguments,
                    WorkingDirectory = resolved.WorkingDirectory,
                    Source = sourceLabel,
                    Kind = DockItem.InferKind(target)
                });
            }
        }
        catch
        {
            // Ignore restricted folders safely.
        }
    }

    private static void ScanAppPathsKey(
        RegistryKey root,
        string subKeyPath,
        string sourceLabel,
        List<InstalledAppInfo> results,
        HashSet<string> seenTargets,
        HashSet<string> seenNames)
    {
        try
        {
            using var key = root.OpenSubKey(subKeyPath, writable: false);
            if (key is null) return;

            foreach (var appSub in key.GetSubKeyNames())
            {
                try
                {
                    using var sub = key.OpenSubKey(appSub, writable: false);
                    var rawPath = sub?.GetValue(null)?.ToString()?.Trim().Trim('"');
                    if (string.IsNullOrWhiteSpace(rawPath)) continue;

                    string expanded = Environment.ExpandEnvironmentVariables(rawPath);
                    if (!File.Exists(expanded) || !expanded.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string name = Path.GetFileNameWithoutExtension(appSub);
                    if (string.IsNullOrWhiteSpace(name) || IsNoiseShortcutName(name))
                        continue;

                    string dedupeTarget = $"{expanded}|".ToLowerInvariant();
                    if (!seenTargets.Add(dedupeTarget))
                        continue;

                    seenNames.Add(name);
                    results.Add(new InstalledAppInfo
                    {
                        Name = name,
                        TargetPath = expanded,
                        Source = sourceLabel,
                        Kind = DockItemKind.Application
                    });
                }
                catch { }
            }
        }
        catch { }
    }

    private static void ScanUninstallKey(
        RegistryKey root,
        string subKeyPath,
        string sourceLabel,
        List<InstalledAppInfo> results,
        HashSet<string> seenTargets,
        HashSet<string> seenNames)
    {
        try
        {
            using var key = root.OpenSubKey(subKeyPath, writable: false);
            if (key is null) return;

            foreach (var subName in key.GetSubKeyNames())
            {
                try
                {
                    using var sub = key.OpenSubKey(subName, writable: false);
                    if (sub is null) continue;

                    if (sub.GetValue("SystemComponent") is int sysComp && sysComp == 1)
                        continue;

                    string displayName = sub.GetValue("DisplayName")?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(displayName) || IsNoiseShortcutName(displayName) || seenNames.Contains(displayName))
                        continue;

                    string displayIcon = sub.GetValue("DisplayIcon")?.ToString()?.Trim() ?? string.Empty;
                    string exePath = ExtractExeFromDisplayIcon(displayIcon);
                    if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                        continue;

                    if (IsNoiseShortcutName(Path.GetFileName(exePath)))
                        continue;

                    string dedupeTarget = $"{exePath}|".ToLowerInvariant();
                    if (!seenTargets.Add(dedupeTarget))
                        continue;

                    seenNames.Add(displayName);
                    results.Add(new InstalledAppInfo
                    {
                        Name = displayName,
                        TargetPath = exePath,
                        Source = sourceLabel,
                        Kind = DockItemKind.Application
                    });
                }
                catch { }
            }
        }
        catch { }
    }

    /// <summary>
    /// Extracts a clean .exe path from Registry DisplayIcon strings (e.g. "\"C:\App\app.exe\",0").
    /// </summary>
    public static string ExtractExeFromDisplayIcon(string displayIcon)
    {
        if (string.IsNullOrWhiteSpace(displayIcon))
            return string.Empty;

        string s = Environment.ExpandEnvironmentVariables(displayIcon.Trim());
        int comma = s.LastIndexOf(',');
        if (comma > 0)
        {
            string afterComma = s[(comma + 1)..].Trim();
            if (int.TryParse(afterComma, out _))
            {
                s = s[..comma].Trim();
            }
        }

        s = s.Trim('"').Trim();
        return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s : string.Empty;
    }

    /// <summary>
    /// Filters out uninstallers, help docs, readmes, and setup utilities.
    /// </summary>
    public static bool IsNoiseShortcutName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return true;

        foreach (var kw in NoiseKeywords)
        {
            if (name.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
