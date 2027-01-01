using GlassDock.Models;

namespace GlassDock.Services;

/// <summary>
/// Pure, unit-testable evaluator for v2.0.0 smart automation rules:
/// 1) Auto Game Mode (matching foreground/running game process names or exclusive D3D fullscreen)
/// 2) Context-Aware Auto-Preset Switching (mapping active foreground process to a GlobalItemPreset)
/// </summary>
public static class AutoModeAndContextEvaluator
{
    public static string NormalizeProcessToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string token = raw.Trim().Trim('"');
        int slash = token.LastIndexOfAny(['\\', '/']);
        if (slash >= 0 && slash < token.Length - 1)
            token = token[(slash + 1)..];
        if (token.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            token = token[..^4];
        return token.Trim();
    }

    /// <summary>
    /// Determines whether Auto Game Mode should be active right now.
    /// </summary>
    public static bool ShouldAutoEnterGameMode(
        AppSettings settings,
        string? foregroundProcessName,
        IReadOnlyCollection<string> runningProcessNames,
        bool isExclusiveFullscreen)
    {
        if (!settings.EnableAutoGameMode)
            return false;

        if (settings.AutoGameModeOnExclusiveFullscreen && isExclusiveFullscreen)
            return true;

        if (settings.AutoGameModeProcesses.Count == 0)
            return false;

        string fgNorm = NormalizeProcessToken(foregroundProcessName);
        foreach (string rawEntry in settings.AutoGameModeProcesses)
        {
            string entry = NormalizeProcessToken(rawEntry);
            if (string.IsNullOrWhiteSpace(entry)) continue;

            if (!string.IsNullOrWhiteSpace(fgNorm) &&
                fgNorm.Equals(entry, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (runningProcessNames.Contains(entry, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Finds the target GlobalItemPreset ID when Context-Aware Auto-Preset switching matches
    /// the current foreground process. Returns null if no rule matches or feature is disabled.
    /// </summary>
    public static string? ResolveContextPresetId(
        AppSettings settings,
        string? foregroundProcessName)
    {
        if (!settings.EnableContextAutoPreset || settings.ContextPresetRules.Count == 0)
            return null;

        string fgNorm = NormalizeProcessToken(foregroundProcessName);
        if (string.IsNullOrWhiteSpace(fgNorm))
            return null;

        foreach (var rule in settings.ContextPresetRules)
        {
            if (!rule.IsEnabled || string.IsNullOrWhiteSpace(rule.TargetPresetId))
                continue;

            string ruleProc = NormalizeProcessToken(rule.ProcessName);
            if (string.IsNullOrWhiteSpace(ruleProc))
                continue;

            if (fgNorm.Equals(ruleProc, StringComparison.OrdinalIgnoreCase))
            {
                bool presetExists = settings.GlobalItemSets.Any(p =>
                    p.Id.Equals(rule.TargetPresetId, StringComparison.OrdinalIgnoreCase));
                if (presetExists)
                    return rule.TargetPresetId;
            }
        }

        return null;
    }
}
