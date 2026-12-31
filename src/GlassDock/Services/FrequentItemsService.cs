using System.IO;
using System.Text.Json;
using GlassDock.Models;
using GlassDock.Native;

namespace GlassDock.Services;

/// <summary>
/// Auto-reads the user's most frequent folders, tools, apps, and files by combining
/// Windows native Recent shortcuts (%APPDATA%\Microsoft\Windows\Recent) with local usage tracking.
/// </summary>
public sealed class FrequentItemsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _sync = new();
    private readonly string _usageFilePath;
    private Dictionary<string, UsageRecord> _usageMap = new(StringComparer.OrdinalIgnoreCase);

    public sealed class UsageRecord
    {
        public string Name { get; set; } = string.Empty;
        public string TargetPath { get; set; } = string.Empty;
        public DockItemKind Kind { get; set; } = DockItemKind.File;
        public int LaunchCount { get; set; }
        public DateTime LastUsedUtc { get; set; }
    }

    public FrequentItemsService(string? customDirectory = null)
    {
        string dir = string.IsNullOrWhiteSpace(customDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GlassDock")
            : customDirectory;
        _usageFilePath = Path.Combine(dir, "usage-stats.json");
        LoadUsageMap();
    }

    public void RecordUsage(string name, string targetPath, DockItemKind kind)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            return;

        string normalized = NormalizePathKey(targetPath);
        lock (_sync)
        {
            if (!_usageMap.TryGetValue(normalized, out var rec))
            {
                rec = new UsageRecord
                {
                    Name = string.IsNullOrWhiteSpace(name) ? DeriveDisplayName(targetPath) : name,
                    TargetPath = targetPath,
                    Kind = kind
                };
                _usageMap[normalized] = rec;
            }

            rec.LaunchCount++;
            rec.LastUsedUtc = DateTime.UtcNow;
            if (!string.IsNullOrWhiteSpace(name))
                rec.Name = name;
            rec.Kind = kind;

            SaveUsageMap();
        }
    }

    public Task<List<FrequentItem>> GetFrequentItemsAsync(AppSettings settings, CancellationToken ct = default)
    {
        return Task.Run(() => GetFrequentItems(settings, ct), ct);
    }

    public List<FrequentItem> GetFrequentItems(AppSettings settings, CancellationToken ct = default)
    {
        var nowUtc = DateTime.UtcNow;
        var aggregated = new Dictionary<string, FrequentItem>(StringComparer.OrdinalIgnoreCase);

        // 1. Local launch history (highest personal relevance)
        lock (_sync)
        {
            foreach (var rec in _usageMap.Values)
            {
                if (!PathExistsOrSystemTool(rec.TargetPath))
                    continue;

                string key = NormalizePathKey(rec.TargetPath);
                double score = ComputeScore(rec.LaunchCount, rec.LastUsedUtc, nowUtc, localWeightBonus: 2.0);
                aggregated[key] = new FrequentItem
                {
                    Name = string.IsNullOrWhiteSpace(rec.Name) ? DeriveDisplayName(rec.TargetPath) : rec.Name,
                    TargetPath = rec.TargetPath,
                    Kind = rec.Kind,
                    AccessCount = rec.LaunchCount,
                    LastUsedUtc = rec.LastUsedUtc,
                    Score = score,
                    Source = "工具栏使用记录"
                };
            }
        }

        // 2. Windows Native Recent items (%APPDATA%\Microsoft\Windows\Recent)
        ScanWindowsRecentFolder(aggregated, nowUtc, ct);

        // 3. Filter by user category preferences & sort by score descending
        return aggregated.Values
            .Where(item => MatchesCategoryFilter(item.Kind, settings))
            .OrderByDescending(item => item.Score)
            .ThenByDescending(item => item.LastUsedUtc)
            .Take(Math.Clamp(settings.FrequentMaxCount, 1, 24))
            .ToList();
    }

    /// <summary>
    /// Computes a smooth recency-decayed frequency score (unit-testable).
    /// </summary>
    public static double ComputeScore(int accessCount, DateTime lastUsedUtc, DateTime nowUtc, double localWeightBonus = 1.0)
    {
        double ageHours = Math.Max(0, (nowUtc - lastUsedUtc).TotalHours);
        double recencyDecay = 1.0 / (1.0 + (ageHours / 36.0));
        double freqBoost = Math.Log2(Math.Max(1, accessCount) + 1.0);
        return Math.Round((freqBoost * 10.0 * recencyDecay) * localWeightBonus, 3);
    }

    private static bool MatchesCategoryFilter(DockItemKind kind, AppSettings settings) => kind switch
    {
        DockItemKind.Application or DockItemKind.Tool => settings.FrequentIncludeApps,
        DockItemKind.Folder => settings.FrequentIncludeFolders,
        DockItemKind.File => settings.FrequentIncludeFiles,
        _ => true
    };

    private static void ScanWindowsRecentFolder(
        Dictionary<string, FrequentItem> aggregated,
        DateTime nowUtc,
        CancellationToken ct)
    {
        try
        {
            string recentDir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
            if (string.IsNullOrWhiteSpace(recentDir) || !Directory.Exists(recentDir))
                return;

            var recentFiles = new DirectoryInfo(recentDir)
                .EnumerateFiles("*.lnk")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(120);

            foreach (var lnk in recentFiles)
            {
                if (ct.IsCancellationRequested) break;

                var resolved = ShellLinkResolver.Resolve(lnk.FullName);
                if (resolved is null || string.IsNullOrWhiteSpace(resolved.TargetPath))
                    continue;

                string target = resolved.TargetPath;
                // Skip network UNC paths to prevent slow SMB stalls
                if (target.StartsWith(@"\\", StringComparison.Ordinal))
                    continue;

                if (!File.Exists(target) && !Directory.Exists(target))
                    continue;

                var kind = DockItem.InferKind(target);
                string key = NormalizePathKey(target);
                DateTime lastUsed = lnk.LastWriteTimeUtc;

                if (aggregated.TryGetValue(key, out var existing))
                {
                    existing.AccessCount++;
                    if (lastUsed > existing.LastUsedUtc)
                        existing.LastUsedUtc = lastUsed;
                    existing.Score = ComputeScore(existing.AccessCount, existing.LastUsedUtc, nowUtc,
                        existing.Source.Contains("工具栏") ? 2.0 : 1.0);
                    if (!existing.Source.Contains("Windows 最近"))
                        existing.Source += " + Windows 最近使用";
                }
                else
                {
                    aggregated[key] = new FrequentItem
                    {
                        Name = DeriveDisplayName(target),
                        TargetPath = target,
                        Kind = kind,
                        AccessCount = 1,
                        LastUsedUtc = lastUsed,
                        Score = ComputeScore(1, lastUsed, nowUtc, localWeightBonus: 1.0),
                        Source = "Windows 最近使用"
                    };
                }
            }
        }
        catch
        {
            // Ignore unreadable Recent directory entries safely.
        }
    }

    private static bool PathExistsOrSystemTool(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (File.Exists(path) || Directory.Exists(path)) return true;
        // Allow simple system executables like notepad.exe / explorer.exe
        return !path.Contains('\\') && !path.Contains('/') && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePathKey(string path) =>
        path.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');

    private static string DeriveDisplayName(string path)
    {
        string trimmed = path.TrimEnd('\\', '/');
        string name = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(name))
            return trimmed;

        if (Directory.Exists(trimmed))
            return name;

        string withoutExt = Path.GetFileNameWithoutExtension(name);
        return string.IsNullOrWhiteSpace(withoutExt) ? name : withoutExt;
    }

    private void LoadUsageMap()
    {
        lock (_sync)
        {
            try
            {
                if (!File.Exists(_usageFilePath)) return;
                string json = File.ReadAllText(_usageFilePath);
                var list = JsonSerializer.Deserialize<List<UsageRecord>>(json, JsonOptions);
                if (list is null) return;

                _usageMap = new Dictionary<string, UsageRecord>(StringComparer.OrdinalIgnoreCase);
                foreach (var rec in list)
                {
                    if (!string.IsNullOrWhiteSpace(rec.TargetPath))
                    {
                        _usageMap[NormalizePathKey(rec.TargetPath)] = rec;
                    }
                }
            }
            catch
            {
                _usageMap = new Dictionary<string, UsageRecord>(StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    private void SaveUsageMap()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_usageFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            string json = JsonSerializer.Serialize(_usageMap.Values.ToList(), JsonOptions);
            string tmp = _usageFilePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _usageFilePath, overwrite: true);
        }
        catch
        {
            // Non-fatal persistence error.
        }
    }
}
