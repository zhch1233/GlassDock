using GlassDock.Models;

namespace GlassDock.Services;

public sealed record TriggerConflict(string FirstName, string SecondName, string TriggerDisplay);

/// <summary>
/// Detects conflicting trigger bindings across all active GlassDock keyboard/mouse triggers.
/// </summary>
public static class TriggerConflictDetector
{
    public static List<TriggerConflict> FindConflicts(AppSettings settings)
    {
        var active = new List<(string Name, TriggerConfig Config)>();

        if (settings.SummonMode is SummonMode.ActiveTrigger or SummonMode.Both)
            active.Add(("主动唤出工具栏", settings.Trigger));

        if (settings.EnableAlwaysShowTrigger)
            active.Add(("切换常态显示", settings.AlwaysShowTrigger));

        if (settings.IsPresetSwitchHotkeyEnabled())
            active.Add(("切换全局项目方案", settings.PresetSwitchTrigger));

        if (settings.EnableQuickSearchTrigger)
            active.Add(("快捷搜索指令栏", settings.QuickSearchTrigger));

        var conflicts = new List<TriggerConflict>();
        for (int i = 0; i < active.Count; i++)
        {
            for (int j = i + 1; j < active.Count; j++)
            {
                if (AreTriggersEquivalent(active[i].Config, active[j].Config))
                {
                    conflicts.Add(new TriggerConflict(
                        active[i].Name,
                        active[j].Name,
                        active[i].Config.GetDisplayText()));
                }
            }
        }
        return conflicts;
    }

    public static bool AreTriggersEquivalent(TriggerConfig a, TriggerConfig b)
    {
        if (a.TriggerType != b.TriggerType)
            return false;

        return a.TriggerType switch
        {
            ActiveTriggerType.MouseMultiClick =>
                a.MouseButton == b.MouseButton && a.MouseClickCount == b.MouseClickCount,
            ActiveTriggerType.KeyCombo =>
                TriggerEvaluator.KeysMatch(a.VirtualKeyCode, b.VirtualKeyCode) &&
                a.RequireCtrl == b.RequireCtrl &&
                a.RequireAlt == b.RequireAlt &&
                a.RequireShift == b.RequireShift &&
                a.RequireWin == b.RequireWin,
            _ => TriggerEvaluator.KeysMatch(a.VirtualKeyCode, b.VirtualKeyCode)
        };
    }
}
