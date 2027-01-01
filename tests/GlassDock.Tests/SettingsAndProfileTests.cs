using System.IO;
using GlassDock.Models;
using GlassDock.Services;
using Xunit;

namespace GlassDock.Tests;

public sealed class SettingsAndProfileTests
{
    [Fact]
    public void SettingsService_SavesLoadsAndRecoversFromCorruption()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "GlassDockTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new SettingsService(tempDir);
            var settings = AppSettings.CreateDefault();
            settings.Position = DockPosition.Left;
            settings.EnableAdaptiveEdgeSummon = true;
            settings.EnableMultiDock = true;
            settings.Opacity = 0.72;
            settings.Docks[1].IsEnabled = true;
            settings.Docks[1].ContentMode = DockContentMode.Custom;
            settings.Docks[1].CustomItems.Add(new DockItem { Name = "CustomTool", TargetPath = "calc.exe", Kind = DockItemKind.Tool });

            svc.Save(settings);
            var loaded = svc.Load();

            Assert.Equal(DockPosition.Left, loaded.Position);
            Assert.True(loaded.EnableAdaptiveEdgeSummon);
            Assert.True(loaded.EnableMultiDock);
            Assert.Equal(0.72, loaded.Opacity, 2);
            Assert.Equal(2, loaded.GetEffectiveDocks().Count);
            Assert.Single(loaded.ResolveItemsForDock(loaded.Docks[1]));
            Assert.Equal("CustomTool", loaded.ResolveItemsForDock(loaded.Docks[1])[0].Name);

            // Corrupt the JSON and verify graceful recovery + backup creation
            File.WriteAllText(svc.SettingsFilePath, "{ broken json !!!");
            var recovered = svc.Load();
            Assert.NotNull(recovered);
            Assert.NotEmpty(recovered.PinnedItems);
            Assert.Contains(Directory.GetFiles(tempDir), f => f.Contains("corrupted"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void LaunchProfile_OrdersItemsCorrectlyForLaunchAndFloatingPriority()
    {
        var profile = new LaunchProfile
        {
            Name = "Dev Workspace",
            Items =
            [
                new ProfileLaunchItem { Id = "a", Name = "Docs", LaunchOrder = 3, FloatingPriority = 2 },
                new ProfileLaunchItem { Id = "b", Name = "IDE", LaunchOrder = 1, FloatingPriority = 3 },
                new ProfileLaunchItem { Id = "c", Name = "Terminal", LaunchOrder = 2, FloatingPriority = 1 }
            ]
        };

        var launchSeq = profile.GetItemsInLaunchOrder().Select(i => i.Id).ToArray();
        Assert.Equal(["b", "c", "a"], launchSeq);

        // Back-to-front places lowest priority (3) first and Priority 1 last so Priority 1 ends up on top!
        var zOrderSeq = profile.GetItemsFromBackToFront().Select(i => i.Id).ToArray();
        Assert.Equal(["b", "a", "c"], zOrderSeq);
    }

    [Fact]
    public void FrequentItemsService_ScoresRecentAndHighFrequencyHigher()
    {
        var now = DateTime.UtcNow;
        double recentHigh = FrequentItemsService.ComputeScore(10, now.AddMinutes(-15), now, localWeightBonus: 2.0);
        double oldLow = FrequentItemsService.ComputeScore(1, now.AddDays(-7), now, localWeightBonus: 1.0);
        double recentLow = FrequentItemsService.ComputeScore(1, now.AddMinutes(-15), now, localWeightBonus: 1.0);

        Assert.True(recentHigh > recentLow);
        Assert.True(recentLow > oldLow);
    }

    [Fact]
    public void Normalize_ClampsOutOfRangeValues()
    {
        var settings = new AppSettings
        {
            IconSize = 999,
            Opacity = -5,
            CornerRadius = 100,
            FrequentMaxCount = 0,
            Trigger = new TriggerConfig { DoubleTapIntervalMs = 5, MouseClickCount = 99 }
        };

        settings.Normalize();

        Assert.Equal(84, settings.IconSize);
        Assert.Equal(0.20, settings.Opacity);
        Assert.Equal(36, settings.CornerRadius);
        Assert.Equal(1, settings.FrequentMaxCount);
        Assert.Equal(150, settings.Trigger.DoubleTapIntervalMs);
        Assert.Equal(5, settings.Trigger.MouseClickCount);
    }

    [Fact]
    public void MultiDock_SupportsSharedGlobalAndIndependentCustomListsSimultaneously()
    {
        var settings = AppSettings.CreateDefault();
        settings.EnableMultiDock = true;

        var dockShared = new DockInstanceConfig
        {
            Id = "d-top",
            Name = "顶部共享栏",
            IsEnabled = true,
            Position = DockPosition.Top,
            ContentMode = DockContentMode.SharedGlobal
        };

        var dockCustom = new DockInstanceConfig
        {
            Id = "d-left",
            Name = "左侧专属栏",
            IsEnabled = true,
            Position = DockPosition.Left,
            ContentMode = DockContentMode.Custom,
            CustomItems =
            [
                new DockItem { Name = "B-Second", TargetPath = "b.exe", Order = 1 },
                new DockItem { Name = "A-First", TargetPath = "a.exe", Order = 0 }
            ]
        };

        var dockDisabled = new DockInstanceConfig
        {
            Id = "d-right",
            Name = "禁用栏",
            IsEnabled = false,
            Position = DockPosition.Right
        };

        settings.Docks = [dockShared, dockCustom, dockDisabled];
        var effective = settings.GetEffectiveDocks();

        Assert.Equal(2, effective.Count);
        Assert.Equal(settings.PinnedItems.Count, settings.ResolveItemsForDock(dockShared).Count);

        var customResolved = settings.ResolveItemsForDock(dockCustom);
        Assert.Equal(2, customResolved.Count);
        Assert.Equal("A-First", customResolved[0].Name);
        Assert.Equal("B-Second", customResolved[1].Name);
    }

    [Fact]
    public void GlobalItemPresets_MigrateLegacyPinnedItems_SwitchAndCyclePersistently()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "GlassDockPresets_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new SettingsService(tempDir);

            // Simulate legacy settings without GlobalItemSets
            var legacy = new AppSettings
            {
                PinnedItems = [new DockItem { Name = "Explorer", TargetPath = "explorer.exe", Kind = DockItemKind.Tool }],
                GlobalItemSets = []
            };
            legacy.Normalize();
            Assert.Single(legacy.GlobalItemSets);
            Assert.Single(legacy.PinnedItems);

            // Add second & third display presets + enable hotkey switching
            var codingSet = new GlobalItemPreset
            {
                Id = "coding",
                Name = "开发工作",
                Items = [new DockItem { Name = "Terminal", TargetPath = "powershell.exe", Kind = DockItemKind.Tool }]
            };
            var mediaSet = new GlobalItemPreset
            {
                Id = "media",
                Name = "影音创作",
                Items = [new DockItem { Name = "Notes", TargetPath = "notepad.exe", Kind = DockItemKind.Tool }]
            };
            legacy.GlobalItemSets.Add(codingSet);
            legacy.GlobalItemSets.Add(mediaSet);
            legacy.EnablePresetSwitchTrigger = true;
            legacy.PresetSwitchTrigger = new TriggerConfig
            {
                TriggerType = ActiveTriggerType.KeyCombo,
                VirtualKeyCode = 0x09,
                RequireCtrl = true,
                RequireAlt = true
            };

            var next1 = legacy.CycleNextGlobalItemPreset();
            Assert.Equal("coding", next1!.Id);
            Assert.Equal("Terminal", legacy.PinnedItems[0].Name);

            var next2 = legacy.CycleNextGlobalItemPreset();
            Assert.Equal("media", next2!.Id);
            Assert.Equal("Notes", legacy.PinnedItems[0].Name);

            var wrap = legacy.CycleNextGlobalItemPreset();
            Assert.Equal("Explorer", legacy.PinnedItems[0].Name);

            // Save & reload round-trip
            legacy.SwitchToGlobalItemPreset("coding");
            svc.Save(legacy);
            var reloaded = svc.Load();

            Assert.Equal(3, reloaded.GlobalItemSets.Count);
            Assert.Equal("coding", reloaded.ActiveGlobalItemSetId);
            Assert.Single(reloaded.PinnedItems);
            Assert.Equal("Terminal", reloaded.PinnedItems[0].Name);
            Assert.True(reloaded.EnablePresetSwitchTrigger);
            Assert.Equal(PresetSwitchInputMode.HotkeyOrMouse, reloaded.PresetSwitchMode);
            Assert.Equal(0x09, reloaded.PresetSwitchTrigger.VirtualKeyCode);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void PresetSwitchPolicy_EnforcesDockVisibleOnlySettingAndPreviousCycle()
    {
        var settings = AppSettings.CreateDefault();
        settings.GlobalItemSets.Add(new GlobalItemPreset { Id = "work", Name = "开发", Items = [] });
        settings.GlobalItemSets.Add(new GlobalItemPreset { Id = "media", Name = "剪辑", Items = [] });
        settings.PresetSwitchMode = PresetSwitchInputMode.HotkeyAndDockWheel;
        settings.OnlySwitchPresetWhenDockVisible = true;
        settings.Mode = AppMode.Work;

        // Hidden dock blocks trigger-based switch when OnlySwitchPresetWhenDockVisible = true
        Assert.False(DockController.CanSwitchPresetNow(settings, anyDockCurrentlyVisible: false, invokedFromTrigger: true));
        // Visible dock allows trigger-based switch
        Assert.True(DockController.CanSwitchPresetNow(settings, anyDockCurrentlyVisible: true, invokedFromTrigger: true));
        // Manual switch (UI/tray) still works when dock is hidden
        Assert.True(DockController.CanSwitchPresetNow(settings, anyDockCurrentlyVisible: false, invokedFromTrigger: false));

        // When OnlySwitchPresetWhenDockVisible = false, hidden dock allows trigger switch
        settings.OnlySwitchPresetWhenDockVisible = false;
        Assert.True(DockController.CanSwitchPresetNow(settings, anyDockCurrentlyVisible: false, invokedFromTrigger: true));

        // Game mode always blocks switching
        settings.Mode = AppMode.Game;
        Assert.False(DockController.CanSwitchPresetNow(settings, anyDockCurrentlyVisible: true, invokedFromTrigger: true));
        Assert.False(DockController.CanSwitchPresetNow(settings, anyDockCurrentlyVisible: true, invokedFromTrigger: false));

        // Previous cycling wraps cleanly
        settings.SwitchToGlobalItemPreset(settings.GlobalItemSets[0].Id);
        var prev = settings.CyclePreviousGlobalItemPreset();
        Assert.Equal("media", prev!.Id);
    }

    [Fact]
    public void LiveWindowsIntegration_StartupScannerAndFrequentReaderRunWithoutThrowing()
    {
        var scanner = new StartupScannerService();
        var nonSystem = scanner.Scan(includeSystemApps: false);
        var allApps = scanner.Scan(includeSystemApps: true);

        Assert.NotNull(nonSystem);
        Assert.NotNull(allApps);
        Assert.All(nonSystem, app => Assert.False(app.IsSystemApp));
        Assert.True(allApps.Count >= nonSystem.Count);

        string tempUsageDir = Path.Combine(Path.GetTempPath(), "GlassDockUsage_" + Guid.NewGuid().ToString("N"));
        try
        {
            var freqSvc = new FrequentItemsService(tempUsageDir);
            freqSvc.RecordUsage("Notepad", "notepad.exe", DockItemKind.Tool);
            freqSvc.RecordUsage("Notepad", "notepad.exe", DockItemKind.Tool);
            var settings = AppSettings.CreateDefault();
            settings.FrequentMaxCount = 10;
            var items = freqSvc.GetFrequentItems(settings);
            Assert.NotNull(items);
            Assert.Contains(items, i => i.TargetPath.Equals("notepad.exe", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(tempUsageDir))
                Directory.Delete(tempUsageDir, recursive: true);
        }
    }
}
