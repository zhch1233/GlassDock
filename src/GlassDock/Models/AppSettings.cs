namespace GlassDock.Models;

public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 4;

    // Primary Position & Screen (kept synced with primary dock for simple single-dock usage)
    public DockPosition Position { get; set; } = DockPosition.Bottom;
    public int MonitorIndex { get; set; } = 0;
    public int EdgeOffsetPx { get; set; } = 10;

    /// <summary>
    /// Avoid overlapping the Windows native taskbar on whichever monitor edge (Top/Bottom/Left/Right)
    /// the taskbar currently occupies, using per-monitor WorkingArea + Win32 taskbar rect detection.
    /// </summary>
    public bool AvoidNativeTaskbar { get; set; } = true;

    /// <summary>
    /// Extra breathing gap (in px) kept between GlassDock and the Windows native taskbar when AvoidNativeTaskbar is enabled.
    /// </summary>
    public int TaskbarExtraGapPx { get; set; } = 8;

    /// <summary>
    /// Dedicated first-class toggle for keeping the toolbar persistently visible in Work Mode
    /// (still strictly hidden in Game Mode and exclusive D3D fullscreen).
    /// </summary>
    public bool AlwaysShowDock { get; set; } = false;

    // Standardized Custom Art Style / Theme Format (.gtheme.json)
    public string ActiveThemeId { get; set; } = "macos-dark-glass";
    public DockThemeDefinition? CustomTheme { get; set; }

    // First-run consent & startup automation
    public bool HasPromptedAutoStart { get; set; } = false;

    /// <summary>
    /// When true, profiles marked AutoLaunchOnStartup run both on Windows logon (--autostart)
    /// AND whenever GlassDock is launched normally. When false, they run only on --autostart logon.
    /// </summary>
    public bool RunStartupProfilesOnNormalLaunch { get; set; } = false;

    // Adaptive & Multi-Dock Configuration
    /// <summary>
    /// When enabled with edge hover (or active trigger), the dock dynamically spawns at whichever
    /// screen edge (Top/Bottom/Left/Right) and monitor the cursor approaches, aligned near the cursor!
    /// </summary>
    public bool EnableAdaptiveEdgeSummon { get; set; } = false;

    /// <summary>
    /// When adaptive spawn is active, align the dock along the edge near the cursor's coordinate
    /// (clamped within monitor bounds) instead of always centering on the edge.
    /// </summary>
    public bool AdaptiveFollowCursorPosition { get; set; } = true;

    /// <summary>
    /// Enables multiple simultaneous configurable docks across different screen edges/monitors.
    /// </summary>
    public bool EnableMultiDock { get; set; } = false;

    /// <summary>
    /// Configured dock instances used when EnableMultiDock is true (or synchronized with primary dock).
    /// </summary>
    public List<DockInstanceConfig> Docks { get; set; } = [];

    // Appearance (macOS-style transparent flat border)
    public double IconSize { get; set; } = 44;
    public double DockScale { get; set; } = 1.0;
    public int DockMaxWidthPercent { get; set; } = 92;
    public int DockMinLengthPx { get; set; } = 0;
    public int DockCrossPaddingPx { get; set; } = 0;
    public double Opacity { get; set; } = 0.88;
    public double GlassFillOpacity { get; set; } = 0.62;
    public double BorderOpacity { get; set; } = 0.34;
    public double CornerRadius { get; set; } = 18;
    public GlassTheme Theme { get; set; } = GlassTheme.DarkGlass;
    public bool ShowLabels { get; set; } = false;
    public bool EnableHoverZoom { get; set; } = true;
    public bool EnableFisheyeWaveZoom { get; set; } = true;
    public bool ShowRunningIndicators { get; set; } = true;
    public bool ActivateExistingWindowOnClick { get; set; } = true;
    public bool EnableWin11AcrylicBlur { get; set; } = false;

    /// <summary>
    /// Dynamically shows currently open (unpinned) desktop apps on GlassDock like a native taskbar/macOS dock.
    /// </summary>
    public bool ShowRunningAppsOnDock { get; set; } = false;

    /// <summary>
    /// Removes currently open app window buttons from the Windows native taskbar via ITaskbarList.DeleteTab
    /// (automatically restored via AddTab on exit, crash, Game Mode, or toggle OFF).
    /// </summary>
    public bool HideRunningAppsFromNativeTaskbar { get; set; } = false;

    // Native Windows System Tray Hiding & Dock Tray Widget
    public TrayIntegrationSettings TrayIntegration { get; set; } = new();

    // Smart Automation: Auto Game Mode & Context-Aware Auto-Preset & Quick Search
    public bool EnableAutoGameMode { get; set; } = false;
    public bool AutoGameModeOnExclusiveFullscreen { get; set; } = true;
    public List<string> AutoGameModeProcesses { get; set; } = [];

    public bool EnableContextAutoPreset { get; set; } = false;
    public List<ContextPresetRule> ContextPresetRules { get; set; } = [];

    public bool EnableQuickSearchTrigger { get; set; } = false;
    public TriggerConfig QuickSearchTrigger { get; set; } = new()
    {
        TriggerType = ActiveTriggerType.KeyCombo,
        VirtualKeyCode = 0x20, // Space
        RequireCtrl = false,
        RequireAlt = true,
        RequireShift = false,
        RequireWin = false
    };

    // Mode & Work Mode Behavior
    public AppMode Mode { get; set; } = AppMode.Work;

    /// <summary>
    /// In Work Mode: allows the dock to float topmost above non-fullscreen apps AND borderless fullscreen apps.
    /// Exclusive D3D fullscreen is always respected so it won't disrupt exclusive fullscreen apps.
    /// </summary>
    public bool AllowFloatAboveNonFullscreen { get; set; } = true;

    /// <summary>
    /// In Work Mode: specifically allow floating over borderless fullscreen windows when AllowFloatAboveNonFullscreen is enabled.
    /// </summary>
    public bool AllowFloatAboveBorderlessFullscreen { get; set; } = true;

    public SummonMode SummonMode { get; set; } = SummonMode.Both;
    public TriggerConfig Trigger { get; set; } = new();

    /// <summary>
    /// When enabled, pressing the active summon trigger toggles the dock into persistent (always-visible)
    /// display until pressed again (or unpinned).
    /// </summary>
    public bool PersistOnActiveSummon { get; set; } = false;

    /// <summary>
    /// Enables a dedicated hotkey/trigger to toggle AlwaysShowDock (persistent toolbar display) on/off anytime.
    /// </summary>
    public bool EnableAlwaysShowTrigger { get; set; } = false;

    /// <summary>
    /// Trigger configuration for toggling AlwaysShowDock (default: Ctrl + Alt + P).
    /// </summary>
    public TriggerConfig AlwaysShowTrigger { get; set; } = new()
    {
        TriggerType = ActiveTriggerType.KeyCombo,
        VirtualKeyCode = 0x50, // 'P'
        RequireCtrl = true,
        RequireAlt = true,
        RequireShift = false,
        RequireWin = false
    };

    /// <summary>
    /// Enables a configurable hotkey/trigger to quickly cycle between saved GlobalItemSets.
    /// Synchronized with PresetSwitchMode for backward compatibility.
    /// </summary>
    public bool EnablePresetSwitchTrigger { get; set; } = false;

    /// <summary>
    /// Selected input method for switching between multiple global toolbar item display presets.
    /// </summary>
    public PresetSwitchInputMode PresetSwitchMode { get; set; } = PresetSwitchInputMode.ManualOnly;

    /// <summary>
    /// When true, hotkey/mouse preset switching is ONLY allowed while the dock is currently summoned/visible.
    /// When false, switching works anytime in Work Mode (and briefly reveals the dock to preview the new preset).
    /// </summary>
    public bool OnlySwitchPresetWhenDockVisible { get; set; } = true;

    /// <summary>
    /// Trigger configuration for switching the active global toolbar item preset (default: Ctrl + Alt + Tab).
    /// </summary>
    public TriggerConfig PresetSwitchTrigger { get; set; } = new()
    {
        TriggerType = ActiveTriggerType.KeyCombo,
        VirtualKeyCode = 0x09, // Tab
        RequireCtrl = true,
        RequireAlt = true,
        RequireShift = false,
        RequireWin = false
    };

    // Edge hover behavior
    public int EdgeTriggerThicknessPx { get; set; } = 6;
    public int EdgeHoverDelayMs { get; set; } = 120;
    public int AutoHideDelayMs { get; set; } = 650;

    // System integration
    public bool AutoStartWithWindows { get; set; } = false;
    public bool StartMinimizedToTray { get; set; } = false;
    public bool AutoCheckUpdatesOnStartup { get; set; } = true;

    // Auto-read frequent items
    public bool EnableFrequentItems { get; set; } = true;
    public int FrequentMaxCount { get; set; } = 5;
    public bool FrequentIncludeApps { get; set; } = true;
    public bool FrequentIncludeFolders { get; set; } = true;
    public bool FrequentIncludeFiles { get; set; } = true;

    // Shared global shortcuts (active preset synced into PinnedItems) & multi-preset sets
    public string ActiveGlobalItemSetId { get; set; } = "default-set";
    public List<GlobalItemPreset> GlobalItemSets { get; set; } = [];
    public List<DockItem> PinnedItems { get; set; } = [];
    public List<LaunchProfile> LaunchProfiles { get; set; } = [];

    public GlobalItemPreset GetActiveGlobalItemPreset()
    {
        var active = GlobalItemSets.FirstOrDefault(s => s.Id.Equals(ActiveGlobalItemSetId, StringComparison.OrdinalIgnoreCase))
                     ?? GlobalItemSets.FirstOrDefault();
        if (active is null)
        {
            active = new GlobalItemPreset { Id = "default-set", Name = "默认显示方案", Items = PinnedItems };
            GlobalItemSets.Add(active);
            ActiveGlobalItemSetId = active.Id;
        }
        return active;
    }

    public GlobalItemPreset? SwitchToGlobalItemPreset(string presetId)
    {
        var target = GlobalItemSets.FirstOrDefault(s => s.Id.Equals(presetId, StringComparison.OrdinalIgnoreCase));
        if (target is null) return null;
        ActiveGlobalItemSetId = target.Id;
        PinnedItems = target.Items;
        return target;
    }

    public GlobalItemPreset? CycleNextGlobalItemPreset()
    {
        if (GlobalItemSets.Count <= 1)
            return GlobalItemSets.FirstOrDefault();

        int idx = GlobalItemSets.FindIndex(s => s.Id.Equals(ActiveGlobalItemSetId, StringComparison.OrdinalIgnoreCase));
        int nextIdx = (idx + 1) % GlobalItemSets.Count;
        var next = GlobalItemSets[nextIdx];
        ActiveGlobalItemSetId = next.Id;
        PinnedItems = next.Items;
        return next;
    }

    public GlobalItemPreset? CyclePreviousGlobalItemPreset()
    {
        if (GlobalItemSets.Count <= 1)
            return GlobalItemSets.FirstOrDefault();

        int idx = GlobalItemSets.FindIndex(s => s.Id.Equals(ActiveGlobalItemSetId, StringComparison.OrdinalIgnoreCase));
        int prevIdx = idx <= 0 ? GlobalItemSets.Count - 1 : idx - 1;
        var prev = GlobalItemSets[prevIdx];
        ActiveGlobalItemSetId = prev.Id;
        PinnedItems = prev.Items;
        return prev;
    }

    public bool IsPresetSwitchHotkeyEnabled() =>
        PresetSwitchMode is PresetSwitchInputMode.HotkeyOrMouse or PresetSwitchInputMode.HotkeyAndDockWheel;

    public bool IsPresetSwitchWheelEnabled() =>
        PresetSwitchMode is PresetSwitchInputMode.DockWheel or PresetSwitchInputMode.HotkeyAndDockWheel;

    /// <summary>
    /// Returns the effective active dock instances based on EnableMultiDock.
    /// </summary>
    public List<DockInstanceConfig> GetEffectiveDocks()
    {
        if (EnableMultiDock && Docks.Any(d => d.IsEnabled))
        {
            return Docks.Where(d => d.IsEnabled).ToList();
        }

        // Single-dock mode uses the primary Position/MonitorIndex/EdgeOffsetPx and shared global items.
        return
        [
            new DockInstanceConfig
            {
                Id = "primary",
                Name = "主工具栏",
                IsEnabled = true,
                Position = Position,
                MonitorIndex = MonitorIndex,
                EdgeOffsetPx = EdgeOffsetPx,
                EdgeAlignmentRatio = 0.5,
                ContentMode = DockContentMode.SharedGlobal,
                ShowFrequentItems = EnableFrequentItems,
                ShowLaunchProfiles = true,
                ShowSystemTrayWidget = TrayIntegration.ShowTrayWidgetOnDock,
                ShowRunningApps = ShowRunningAppsOnDock
            }
        ];
    }

    public List<DockItem> ResolveItemsForDock(DockInstanceConfig dock)
    {
        if (dock.ContentMode == DockContentMode.Custom)
        {
            return dock.CustomItems.OrderBy(i => i.Order).ToList();
        }
        return PinnedItems.OrderBy(i => i.Order).ToList();
    }

    public void Normalize()
    {
        IconSize = Math.Clamp(IconSize, 28, 84);
        DockScale = Math.Clamp(DockScale, 0.7, 1.6);
        DockMaxWidthPercent = Math.Clamp(DockMaxWidthPercent, 25, 100);
        DockMinLengthPx = Math.Clamp(DockMinLengthPx, 0, 1400);
        DockCrossPaddingPx = Math.Clamp(DockCrossPaddingPx, -4, 24);
        Opacity = Math.Clamp(Opacity, 0.20, 1.0);
        GlassFillOpacity = Math.Clamp(GlassFillOpacity, 0.12, 0.95);
        BorderOpacity = Math.Clamp(BorderOpacity, 0.05, 0.90);
        CornerRadius = Math.Clamp(CornerRadius, 0, 36);
        EdgeOffsetPx = Math.Clamp(EdgeOffsetPx, 0, 48);
        TaskbarExtraGapPx = Math.Clamp(TaskbarExtraGapPx, 0, 48);
        EdgeTriggerThicknessPx = Math.Clamp(EdgeTriggerThicknessPx, 2, 24);
        EdgeHoverDelayMs = Math.Clamp(EdgeHoverDelayMs, 0, 1500);
        AutoHideDelayMs = Math.Clamp(AutoHideDelayMs, 150, 5000);
        FrequentMaxCount = Math.Clamp(FrequentMaxCount, 1, 16);
        MonitorIndex = Math.Max(0, MonitorIndex);

        if (string.IsNullOrWhiteSpace(ActiveThemeId))
            ActiveThemeId = "macos-dark-glass";

        CustomTheme?.Normalize();

        if (SummonMode == SummonMode.AlwaysVisible)
            AlwaysShowDock = true;

        Trigger ??= new TriggerConfig();
        Trigger.Normalize();

        AlwaysShowTrigger ??= new TriggerConfig
        {
            TriggerType = ActiveTriggerType.KeyCombo,
            VirtualKeyCode = 0x50,
            RequireCtrl = true,
            RequireAlt = true
        };
        AlwaysShowTrigger.Normalize();

        PresetSwitchTrigger ??= new TriggerConfig
        {
            TriggerType = ActiveTriggerType.KeyCombo,
            VirtualKeyCode = 0x09,
            RequireCtrl = true,
            RequireAlt = true
        };
        PresetSwitchTrigger.Normalize();

        // Backward compatibility sync between legacy EnablePresetSwitchTrigger and PresetSwitchMode
        if (EnablePresetSwitchTrigger && PresetSwitchMode == PresetSwitchInputMode.ManualOnly)
        {
            PresetSwitchMode = PresetSwitchInputMode.HotkeyOrMouse;
        }
        EnablePresetSwitchTrigger = IsPresetSwitchHotkeyEnabled();

        QuickSearchTrigger ??= new TriggerConfig
        {
            TriggerType = ActiveTriggerType.KeyCombo,
            VirtualKeyCode = 0x20,
            RequireAlt = true
        };
        QuickSearchTrigger.Normalize();

        TrayIntegration ??= new TrayIntegrationSettings();
        AutoGameModeProcesses ??= [];
        AutoGameModeProcesses = AutoGameModeProcesses
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        ContextPresetRules ??= [];
        foreach (var rule in ContextPresetRules)
        {
            if (string.IsNullOrWhiteSpace(rule.Id))
                rule.Id = Guid.NewGuid().ToString("N");
            rule.ProcessName = (rule.ProcessName ?? string.Empty).Trim();
        }

        PinnedItems ??= [];
        GlobalItemSets ??= [];

        if (GlobalItemSets.Count == 0)
        {
            GlobalItemSets.Add(new GlobalItemPreset
            {
                Id = string.IsNullOrWhiteSpace(ActiveGlobalItemSetId) ? "default-set" : ActiveGlobalItemSetId,
                Name = "默认显示方案",
                Items = PinnedItems.Select(x => x.Clone()).ToList()
            });
        }

        foreach (var set in GlobalItemSets)
        {
            set.Normalize();
        }

        var activeSet = GlobalItemSets.FirstOrDefault(s => s.Id.Equals(ActiveGlobalItemSetId, StringComparison.OrdinalIgnoreCase))
                        ?? GlobalItemSets[0];
        ActiveGlobalItemSetId = activeSet.Id;
        PinnedItems = activeSet.Items;

        Docks ??= [];
        if (Docks.Count == 0)
        {
            Docks.Add(new DockInstanceConfig
            {
                Id = "dock-bottom-main",
                Name = "底部主工具栏",
                IsEnabled = true,
                Position = Position,
                MonitorIndex = MonitorIndex,
                EdgeOffsetPx = EdgeOffsetPx,
                EdgeAlignmentRatio = 0.5,
                ContentMode = DockContentMode.SharedGlobal,
                ShowFrequentItems = true,
                ShowLaunchProfiles = true
            });
        }

        foreach (var dock in Docks)
        {
            dock.Normalize();
        }

        LaunchProfiles ??= [];
        foreach (var profile in LaunchProfiles)
        {
            if (string.IsNullOrWhiteSpace(profile.Id))
                profile.Id = Guid.NewGuid().ToString("N");
            profile.StartupDelaySeconds = Math.Clamp(profile.StartupDelaySeconds, 0, 120);
            profile.Items ??= [];
            foreach (var item in profile.Items)
            {
                if (string.IsNullOrWhiteSpace(item.Id))
                    item.Id = Guid.NewGuid().ToString("N");
                item.LaunchOrder = Math.Max(1, item.LaunchOrder);
                item.FloatingPriority = Math.Max(1, item.FloatingPriority);
                item.DelayAfterMs = Math.Clamp(item.DelayAfterMs, 0, 10000);
            }
        }
    }

    public AppSettings Clone()
    {
        var copy = new AppSettings
        {
            SchemaVersion = SchemaVersion,
            Position = Position,
            MonitorIndex = MonitorIndex,
            EdgeOffsetPx = EdgeOffsetPx,
            AvoidNativeTaskbar = AvoidNativeTaskbar,
            TaskbarExtraGapPx = TaskbarExtraGapPx,
            AlwaysShowDock = AlwaysShowDock,
            ActiveThemeId = ActiveThemeId,
            CustomTheme = CustomTheme?.Clone(),
            HasPromptedAutoStart = HasPromptedAutoStart,
            RunStartupProfilesOnNormalLaunch = RunStartupProfilesOnNormalLaunch,
            EnableAdaptiveEdgeSummon = EnableAdaptiveEdgeSummon,
            AdaptiveFollowCursorPosition = AdaptiveFollowCursorPosition,
            EnableMultiDock = EnableMultiDock,
            Docks = Docks.Select(d => d.Clone()).ToList(),
            IconSize = IconSize,
            DockScale = DockScale,
            DockMaxWidthPercent = DockMaxWidthPercent,
            DockMinLengthPx = DockMinLengthPx,
            DockCrossPaddingPx = DockCrossPaddingPx,
            Opacity = Opacity,
            GlassFillOpacity = GlassFillOpacity,
            BorderOpacity = BorderOpacity,
            CornerRadius = CornerRadius,
            Theme = Theme,
            ShowLabels = ShowLabels,
            EnableHoverZoom = EnableHoverZoom,
            EnableFisheyeWaveZoom = EnableFisheyeWaveZoom,
            ShowRunningIndicators = ShowRunningIndicators,
            ActivateExistingWindowOnClick = ActivateExistingWindowOnClick,
            EnableWin11AcrylicBlur = EnableWin11AcrylicBlur,
            ShowRunningAppsOnDock = ShowRunningAppsOnDock,
            HideRunningAppsFromNativeTaskbar = HideRunningAppsFromNativeTaskbar,
            TrayIntegration = TrayIntegration.Clone(),
            EnableAutoGameMode = EnableAutoGameMode,
            AutoGameModeOnExclusiveFullscreen = AutoGameModeOnExclusiveFullscreen,
            AutoGameModeProcesses = AutoGameModeProcesses.ToList(),
            EnableContextAutoPreset = EnableContextAutoPreset,
            ContextPresetRules = ContextPresetRules.Select(r => r.Clone()).ToList(),
            EnableQuickSearchTrigger = EnableQuickSearchTrigger,
            QuickSearchTrigger = QuickSearchTrigger.Clone(),
            Mode = Mode,
            AllowFloatAboveNonFullscreen = AllowFloatAboveNonFullscreen,
            AllowFloatAboveBorderlessFullscreen = AllowFloatAboveBorderlessFullscreen,
            SummonMode = SummonMode,
            Trigger = Trigger.Clone(),
            PersistOnActiveSummon = PersistOnActiveSummon,
            EnableAlwaysShowTrigger = EnableAlwaysShowTrigger,
            AlwaysShowTrigger = AlwaysShowTrigger.Clone(),
            EnablePresetSwitchTrigger = EnablePresetSwitchTrigger,
            PresetSwitchMode = PresetSwitchMode,
            OnlySwitchPresetWhenDockVisible = OnlySwitchPresetWhenDockVisible,
            PresetSwitchTrigger = PresetSwitchTrigger.Clone(),
            EdgeTriggerThicknessPx = EdgeTriggerThicknessPx,
            EdgeHoverDelayMs = EdgeHoverDelayMs,
            AutoHideDelayMs = AutoHideDelayMs,
            AutoStartWithWindows = AutoStartWithWindows,
            StartMinimizedToTray = StartMinimizedToTray,
            AutoCheckUpdatesOnStartup = AutoCheckUpdatesOnStartup,
            EnableFrequentItems = EnableFrequentItems,
            FrequentMaxCount = FrequentMaxCount,
            FrequentIncludeApps = FrequentIncludeApps,
            FrequentIncludeFolders = FrequentIncludeFolders,
            FrequentIncludeFiles = FrequentIncludeFiles,
            ActiveGlobalItemSetId = ActiveGlobalItemSetId,
            GlobalItemSets = GlobalItemSets.Select(s => s.Clone()).ToList(),
            PinnedItems = PinnedItems.Select(x => x.Clone()).ToList(),
            LaunchProfiles = LaunchProfiles.Select(p => p.Clone()).ToList()
        };
        copy.Normalize();
        return copy;
    }

    public static AppSettings CreateDefault()
    {
        var settings = new AppSettings();
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var downloads = System.IO.Path.Combine(userProfile, "Downloads");

        settings.PinnedItems =
        [
            new DockItem
            {
                Name = "文件资源管理器",
                TargetPath = "explorer.exe",
                Kind = DockItemKind.Tool,
                Order = 0
            },
            new DockItem
            {
                Name = "桌面",
                TargetPath = desktop,
                Kind = DockItemKind.Folder,
                Order = 1
            },
            new DockItem
            {
                Name = "下载",
                TargetPath = System.IO.Directory.Exists(downloads) ? downloads : userProfile,
                Kind = DockItemKind.Folder,
                Order = 2
            },
            new DockItem
            {
                Name = "记事本",
                TargetPath = "notepad.exe",
                Kind = DockItemKind.Tool,
                Order = 3
            },
            new DockItem
            {
                Name = "终端",
                TargetPath = "powershell.exe",
                Kind = DockItemKind.Tool,
                Order = 4
            }
        ];

        settings.Docks =
        [
            new DockInstanceConfig
            {
                Id = "dock-bottom-main",
                Name = "底部主工具栏",
                IsEnabled = true,
                Position = DockPosition.Bottom,
                MonitorIndex = 0,
                EdgeOffsetPx = 10,
                EdgeAlignmentRatio = 0.5,
                ContentMode = DockContentMode.SharedGlobal,
                ShowFrequentItems = true,
                ShowLaunchProfiles = true
            },
            new DockInstanceConfig
            {
                Id = "dock-right-tools",
                Name = "右侧快捷工具栏",
                IsEnabled = false,
                Position = DockPosition.Right,
                MonitorIndex = 0,
                EdgeOffsetPx = 10,
                EdgeAlignmentRatio = 0.5,
                ContentMode = DockContentMode.SharedGlobal,
                ShowFrequentItems = false,
                ShowLaunchProfiles = true
            }
        ];

        settings.LaunchProfiles =
        [
            new LaunchProfile
            {
                Name = "日常办公方案",
                Description = "按顺序打开桌面文件夹与记事本，并按悬浮优先级排序窗口层级",
                AccentColor = "#4DA3FF",
                ShowOnDock = true,
                Items =
                [
                    new ProfileLaunchItem
                    {
                        Name = "桌面文件夹",
                        TargetPath = desktop,
                        Kind = DockItemKind.Folder,
                        LaunchOrder = 1,
                        FloatingPriority = 2,
                        PinTopMost = false,
                        DelayAfterMs = 400
                    },
                    new ProfileLaunchItem
                    {
                        Name = "记事本",
                        TargetPath = "notepad.exe",
                        Kind = DockItemKind.Tool,
                        LaunchOrder = 2,
                        FloatingPriority = 1,
                        PinTopMost = false,
                        DelayAfterMs = 300
                    }
                ]
            }
        ];

        settings.Normalize();
        return settings;
    }
}
