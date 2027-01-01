using System.IO;
using GlassDock.Models;
using GlassDock.Services;
using GlassDock.UI;
using Xunit;

namespace GlassDock.Tests;

public sealed class V2FeaturesTests
{
    [Fact]
    public void NativeTrayClip_BottomTaskbar_RightNotifyTray_ClipsRightSideCleanly()
    {
        // Verified Windows 11 layout: Bridge [0..1463, 773..821], Notify [1136..1463, 773..821]
        var keep = NativeTrayControlService.ComputeBridgeKeepRegion(
            bridgeLeft: 0, bridgeTop: 773, bridgeRight: 1463, bridgeBottom: 821,
            notifyLeft: 1136, notifyTop: 773, notifyRight: 1463, notifyBottom: 821);

        Assert.True(keep.IsValid);
        Assert.Equal(0, keep.Left);
        Assert.Equal(0, keep.Top);
        Assert.Equal(1136, keep.Right);
        Assert.Equal(48, keep.Bottom);
    }

    [Fact]
    public void NativeTrayClip_HorizontalRtl_LeftNotifyTray_KeepsRightSpan()
    {
        var keep = NativeTrayControlService.ComputeBridgeKeepRegion(
            bridgeLeft: 0, bridgeTop: 0, bridgeRight: 1920, bridgeBottom: 48,
            notifyLeft: 0, notifyTop: 0, notifyRight: 300, notifyBottom: 48);

        Assert.True(keep.IsValid);
        Assert.Equal(300, keep.Left);
        Assert.Equal(0, keep.Top);
        Assert.Equal(1920, keep.Right);
        Assert.Equal(48, keep.Bottom);
    }

    [Fact]
    public void NativeTrayClip_VerticalTaskbar_BottomNotifyTray_KeepsTopSpan()
    {
        var keep = NativeTrayControlService.ComputeBridgeKeepRegion(
            bridgeLeft: 0, bridgeTop: 0, bridgeRight: 64, bridgeBottom: 1080,
            notifyLeft: 0, notifyTop: 880, notifyRight: 64, notifyBottom: 1080);

        Assert.True(keep.IsValid);
        Assert.Equal(0, keep.Left);
        Assert.Equal(0, keep.Top);
        Assert.Equal(64, keep.Right);
        Assert.Equal(880, keep.Bottom);
    }

    [Fact]
    public void NativeTrayClip_InvalidBounds_ReturnsInvalid()
    {
        var keep = NativeTrayControlService.ComputeBridgeKeepRegion(
            0, 0, 0, 48,
            0, 0, 100, 48);

        Assert.False(keep.IsValid);

        // Verify DPI-independent UIA TaskListButton rect mapping into bridge local coordinates
        var mapped = NativeTrayControlService.MapRectToBridgeLocal(
            screenLeft: 173, screenTop: 1516, screenRight: 640, screenBottom: 1600,
            frameLeft: 0, frameTop: 1516, frameWidth: 2560, frameHeight: 84,
            bridgeWidth: 2560, bridgeHeight: 84);
        Assert.True(mapped.IsValid);
        Assert.Equal(173, mapped.Left);
        Assert.Equal(640, mapped.Right);
        Assert.Equal(0, mapped.Top);
        Assert.Equal(84, mapped.Bottom);
    }

    [Fact]
    public void TriggerConflictDetector_DetectsDuplicateComboAcrossTriggers()
    {
        var settings = new AppSettings
        {
            SummonMode = SummonMode.Both,
            EnableQuickSearchTrigger = true,
            EnableAlwaysShowTrigger = true,
            PresetSwitchMode = PresetSwitchInputMode.ManualOnly,
            Trigger = new TriggerConfig
            {
                TriggerType = ActiveTriggerType.KeyCombo,
                VirtualKeyCode = 0x20, // Space
                RequireAlt = true
            },
            QuickSearchTrigger = new TriggerConfig
            {
                TriggerType = ActiveTriggerType.KeyCombo,
                VirtualKeyCode = 0x20, // Space
                RequireAlt = true
            },
            AlwaysShowTrigger = new TriggerConfig
            {
                TriggerType = ActiveTriggerType.KeyCombo,
                VirtualKeyCode = 0x50, // P
                RequireCtrl = true,
                RequireAlt = true
            }
        };

        var conflicts = TriggerConflictDetector.FindConflicts(settings);
        Assert.Single(conflicts);
        Assert.Equal("主动唤出工具栏", conflicts[0].FirstName);
        Assert.Equal("快捷搜索指令栏", conflicts[0].SecondName);
    }

    [Fact]
    public void TriggerConflictDetector_IgnoresDisabledTriggers()
    {
        var settings = new AppSettings
        {
            SummonMode = SummonMode.EdgeHover,
            EnableQuickSearchTrigger = false,
            EnableAlwaysShowTrigger = false,
            PresetSwitchMode = PresetSwitchInputMode.DockWheel
        };
        settings.QuickSearchTrigger = settings.Trigger.Clone();

        var conflicts = TriggerConflictDetector.FindConflicts(settings);
        Assert.Empty(conflicts);
    }

    [Fact]
    public void AutoGameMode_MatchesProcessListAndExclusiveFullscreen()
    {
        var settings = new AppSettings
        {
            EnableAutoGameMode = true,
            AutoGameModeOnExclusiveFullscreen = true,
            AutoGameModeProcesses = ["cs2.exe", @"C:\Games\GenshinImpact.exe"]
        };

        Assert.True(AutoModeAndContextEvaluator.ShouldAutoEnterGameMode(settings, "notepad", [], isExclusiveFullscreen: true));
        Assert.True(AutoModeAndContextEvaluator.ShouldAutoEnterGameMode(settings, "CS2", [], isExclusiveFullscreen: false));
        Assert.True(AutoModeAndContextEvaluator.ShouldAutoEnterGameMode(settings, "chrome", ["GenshinImpact"], isExclusiveFullscreen: false));
        Assert.False(AutoModeAndContextEvaluator.ShouldAutoEnterGameMode(settings, "chrome", ["Code"], isExclusiveFullscreen: false));

        settings.EnableAutoGameMode = false;
        Assert.False(AutoModeAndContextEvaluator.ShouldAutoEnterGameMode(settings, "cs2", ["cs2"], isExclusiveFullscreen: true));
    }

    [Fact]
    public void ContextAutoPreset_ResolvesMatchingEnabledRuleOnly()
    {
        var devPreset = new GlobalItemPreset { Id = "preset-dev", Name = "开发模式" };
        var designPreset = new GlobalItemPreset { Id = "preset-design", Name = "设计模式" };
        var settings = new AppSettings
        {
            EnableContextAutoPreset = true,
            GlobalItemSets = [devPreset, designPreset],
            ActiveGlobalItemSetId = devPreset.Id,
            ContextPresetRules =
            [
                new ContextPresetRule { ProcessName = "Code.exe", TargetPresetId = devPreset.Id, IsEnabled = true },
                new ContextPresetRule { ProcessName = "Photoshop", TargetPresetId = designPreset.Id, IsEnabled = false },
                new ContextPresetRule { ProcessName = "Blender", TargetPresetId = "nonexistent-id", IsEnabled = true }
            ]
        };

        Assert.Equal("preset-dev", AutoModeAndContextEvaluator.ResolveContextPresetId(settings, "code"));
        Assert.Null(AutoModeAndContextEvaluator.ResolveContextPresetId(settings, "Photoshop")); // disabled
        Assert.Null(AutoModeAndContextEvaluator.ResolveContextPresetId(settings, "Blender")); // nonexistent preset
        Assert.Null(AutoModeAndContextEvaluator.ResolveContextPresetId(settings, "notepad"));
    }

    [Fact]
    public void RunningProcessTracker_ExtractsOnlyRealAppExeNames()
    {
        Assert.Equal("Code", RunningProcessTrackerService.ExtractNormalizedProcessName(@"C:\Apps\Code.exe"));
        Assert.Null(RunningProcessTrackerService.ExtractNormalizedProcessName("explorer.exe"));
        Assert.Null(RunningProcessTrackerService.ExtractNormalizedProcessName("https://github.com"));
        Assert.Null(RunningProcessTrackerService.ExtractNormalizedProcessName("sys:lock"));
        Assert.Null(RunningProcessTrackerService.ExtractNormalizedProcessName("separator"));
        Assert.Null(RunningProcessTrackerService.ExtractNormalizedProcessName(@"C:\Docs\notes.txt"));
    }

    [Fact]
    public void DockItem_InferKind_SupportsWebUrlSystemActionAndSeparator()
    {
        Assert.Equal(DockItemKind.Separator, DockItem.InferKind("separator"));
        Assert.True(DockItem.CreateSeparator().IsSeparator);
        Assert.Equal(DockItemKind.SystemAction, DockItem.InferKind("sys:recyclebin"));
        Assert.Equal(DockItemKind.SystemAction, DockItem.InferKind("sys:lock"));
        Assert.Equal(DockItemKind.WebUrl, DockItem.InferKind("https://github.com"));
        Assert.Equal(DockItemKind.WebUrl, DockItem.InferKind("http://localhost:8080"));
    }

    [Fact]
    public void QuickSearch_RanksExactPrefixSubstringAndFuzzyCorrectly()
    {
        var eExact = new QuickSearchEntry("Code", "", "应用", null, 1, () => { });
        var ePrefix = new QuickSearchEntry("CodeRunner", "", "应用", null, 1, () => { });
        var eSub = new QuickSearchEntry("VSCode", "", "应用", null, 1, () => { });
        var eFuzzy = new QuickSearchEntry("CloudDrive", "", "应用", null, 1, () => { });
        var eNone = new QuickSearchEntry("Notepad", "", "应用", null, 1, () => { });

        int sExact = QuickSearchWindow.ComputeMatchScore(eExact, "code");
        int sPrefix = QuickSearchWindow.ComputeMatchScore(ePrefix, "code");
        int sSub = QuickSearchWindow.ComputeMatchScore(eSub, "code");
        int sFuzzy = QuickSearchWindow.ComputeMatchScore(eFuzzy, "cd");
        int sNone = QuickSearchWindow.ComputeMatchScore(eNone, "code");

        Assert.True(sExact > sPrefix);
        Assert.True(sPrefix > sSub);
        Assert.True(sSub > 0);
        Assert.True(sFuzzy > 0);
        Assert.Equal(0, sNone);
    }

    [Fact]
    public void SettingsService_ExportAndImportBackup_RoundTripsAllV2Fields()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "GlassDock_V2Test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var svc = new SettingsService(tempDir);
            var original = AppSettings.CreateDefault();
            original.EnableFisheyeWaveZoom = false;
            original.ShowRunningIndicators = true;
            original.ActivateExistingWindowOnClick = false;
            original.EnableWin11AcrylicBlur = true;
            original.DockMinLengthPx = 640;
            original.DockMaxWidthPercent = 75;
            original.DockCrossPaddingPx = 8;
            original.TrayIntegration.HideNativeWindowsTray = true;
            original.TrayIntegration.ShowTrayWidgetOnDock = true;
            original.TrayIntegration.ShowInlineTrayAppIcons = true;
            original.TrayIntegration.Position = DockTrayWidgetPosition.AfterPinned;
            original.TrayIntegration.ShowCpuRamPill = true;
            original.EnableAutoGameMode = true;
            original.AutoGameModeProcesses = ["cs2", "dota2"];
            original.EnableContextAutoPreset = true;
            original.ContextPresetRules =
            [
                new ContextPresetRule { ProcessName = "Code", TargetPresetId = original.ActiveGlobalItemSetId, IsEnabled = true }
            ];
            original.LaunchProfiles[0].Items[0].RestoreWindowBounds = true;
            original.LaunchProfiles[0].Items[0].WindowX = 120;
            original.LaunchProfiles[0].Items[0].WindowY = 80;
            original.LaunchProfiles[0].Items[0].WindowWidth = 1280;
            original.LaunchProfiles[0].Items[0].WindowHeight = 720;
            original.LaunchProfiles[0].Items[0].WindowMaximized = true;

            string backupPath = Path.Combine(tempDir, "backup.json");
            svc.ExportBackup(original, backupPath);

            var imported = svc.ImportBackup(backupPath);
            Assert.NotNull(imported);
            Assert.False(imported!.EnableFisheyeWaveZoom);
            Assert.True(imported.EnableWin11AcrylicBlur);
            Assert.Equal(640, imported.DockMinLengthPx);
            Assert.Equal(75, imported.DockMaxWidthPercent);
            Assert.Equal(8, imported.DockCrossPaddingPx);
            Assert.True(imported.TrayIntegration.HideNativeWindowsTray);
            Assert.True(imported.TrayIntegration.ShowTrayWidgetOnDock);
            Assert.True(imported.TrayIntegration.ShowInlineTrayAppIcons);
            Assert.Equal(DockTrayWidgetPosition.AfterPinned, imported.TrayIntegration.Position);
            Assert.True(imported.TrayIntegration.ShowCpuRamPill);
            Assert.True(imported.EnableAutoGameMode);
            Assert.Contains("cs2", imported.AutoGameModeProcesses);
            Assert.Single(imported.ContextPresetRules);
            Assert.True(imported.LaunchProfiles[0].Items[0].RestoreWindowBounds);
            Assert.Equal(1280, imported.LaunchProfiles[0].Items[0].WindowWidth);
            Assert.True(imported.LaunchProfiles[0].Items[0].WindowMaximized);
            Assert.Contains("最大化", imported.LaunchProfiles[0].Items[0].LayoutSummary);

            // Corrupt/invalid backup returns null safely
            string badFile = Path.Combine(tempDir, "bad.json");
            File.WriteAllText(badFile, "{not valid json");
            Assert.Null(svc.ImportBackup(badFile));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LiveWindowsTelemetry_SystemTrayStatusService_CapturesCleanSnapshot()
    {
        var svc = new SystemTrayStatusService();
        var snap = svc.CaptureSnapshot(includeTrayApps: true, includeSystemStats: true);

        // Respects host OS locale ShortTimePattern / ShortDatePattern (e.g. "1:36" on zh-CN or "5:48 PM" on en-US)
        Assert.Matches(@"\d{1,2}:\d{2}", snap.TimeText);
        Assert.Matches(@"\d", snap.DateText);
        Assert.False(string.IsNullOrWhiteSpace(snap.DateText));
        Assert.InRange(snap.VolumePercent, 0, 100);
        Assert.InRange(snap.RamPercent, 0, 100);
        Assert.False(string.IsNullOrWhiteSpace(snap.ImeLabel));
        Assert.NotNull(snap.ActiveTrayApps);

        // Verify virtual/proxy TUN adapter filtering & Win11 native IME parser
        Assert.True(SystemTrayStatusService.IsVirtualOrTunnelAdapter((System.Net.NetworkInformation.NetworkInterfaceType)53, "Mihomo", "Meta Tunnel"));
        Assert.True(SystemTrayStatusService.IsVirtualOrTunnelAdapter(System.Net.NetworkInformation.NetworkInterfaceType.Tunnel, "VPN", "Wintun Userspace Tunnel"));
        Assert.False(SystemTrayStatusService.IsVirtualOrTunnelAdapter(System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211, "WLAN", "Intel(R) Wi-Fi 6 AX201"));

        Assert.Equal("中", SystemTrayStatusService.ParseNativeImeIndicatorText("任务栏输入指示 中文模式  单击右键以查看更多选项"));
        Assert.Equal("英", SystemTrayStatusService.ParseNativeImeIndicatorText("任务栏输入指示 英语模式"));
        Assert.Null(SystemTrayStatusService.ParseNativeImeIndicatorText("时钟 1:36"));
    }

    [Fact]
    public void SystemFlyoutBackend_CapturesAudioNetworkAndPowerSnapshotsCleanly()
    {
        var traySvc = new SystemTrayStatusService();
        var backend = new SystemFlyoutBackendService(traySvc);

        var (vol, _) = backend.GetMasterVolume();
        Assert.InRange(vol, 0, 100);

        var sessions = backend.GetActiveAudioSessions();
        Assert.NotNull(sessions);

        var net = backend.CaptureNetworkSnapshot();
        Assert.NotNull(net.WifiNetworks);
        Assert.False(string.IsNullOrWhiteSpace(net.DownloadSpeedText));
        Assert.False(string.IsNullOrWhiteSpace(net.UploadSpeedText));

        var pwr = backend.CapturePowerSnapshot();
        Assert.InRange(pwr.BatteryPercent, 0, 100);
        Assert.False(string.IsNullOrWhiteSpace(pwr.StatusSummary));

        Assert.Equal("512 KB/s", SystemFlyoutBackendService.FormatBytesPerSecond(512 * 1024));
        Assert.Equal("2.5 MB/s", SystemFlyoutBackendService.FormatBytesPerSecond(2.5 * 1024 * 1024));
    }

    [Fact]
    public void RunningProcessTracker_MatchesSteamAndMultiProcessWebHelperFamily()
    {
        var runningOnlyWebHelper = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "steamwebhelper" };
        var runningMain = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "steam" };

        Assert.True(RunningProcessTrackerService.IsProcessNameRunning("steam", runningMain));
        Assert.True(RunningProcessTrackerService.IsProcessNameRunning("steam", runningOnlyWebHelper));
        Assert.False(RunningProcessTrackerService.IsProcessNameRunning("discord", runningOnlyWebHelper));

        var tracker = new RunningProcessTrackerService();
        var snap = tracker.RefreshSnapshot();
        Assert.NotEmpty(snap.AllRunningProcessNames);
        Assert.NotNull(snap.OpenWindows);
    }

    [Fact]
    public void WindowClickDecision_MatchesNativeWindowsTaskbarToggleMinimizeBehavior()
    {
        IntPtr w1 = new(101);
        IntPtr w2 = new(202);
        IntPtr other = new(999);

        // No open windows -> launch new
        Assert.Equal(
            RunningProcessTrackerService.WindowClickAction.LaunchNew,
            RunningProcessTrackerService.DecideWindowClickAction([], other, isForegroundMinimized: false));

        // Open but another app is foreground -> activate
        Assert.Equal(
            RunningProcessTrackerService.WindowClickAction.Activate,
            RunningProcessTrackerService.DecideWindowClickAction([w1, w2], other, isForegroundMinimized: false));

        // Open and currently foreground (not minimized) -> minimize on second click!
        Assert.Equal(
            RunningProcessTrackerService.WindowClickAction.Minimize,
            RunningProcessTrackerService.DecideWindowClickAction([w1, w2], w2, isForegroundMinimized: false));

        // Foreground handle is already minimized -> restore/activate
        Assert.Equal(
            RunningProcessTrackerService.WindowClickAction.Activate,
            RunningProcessTrackerService.DecideWindowClickAction([w1], w1, isForegroundMinimized: true));

        // Critical OS processes must never be terminated by tray exit helper
        Assert.True(RunningProcessTrackerService.IsProtectedSystemProcess("explorer.exe"));
        Assert.True(RunningProcessTrackerService.IsProtectedSystemProcess("dwm"));
        Assert.True(RunningProcessTrackerService.IsProtectedSystemProcess("GlassDock"));
        Assert.False(RunningProcessTrackerService.IsProtectedSystemProcess("QQ"));
        Assert.False(RunningProcessTrackerService.IsProtectedSystemProcess("steam.exe"));

        // QQNT multi-window ranking: must pick 1120x784 main window over 32x37 helper, 322x252 weather, 322x436 profile card
        var qqCandidates = new List<RunningProcessTrackerService.WindowCandidateInfo>
        {
            new(new IntPtr(1), IsVisible: false, IsMinimized: false, IsTopMost: true, Width: 32, Height: 37, Title: "QQ"),
            new(new IntPtr(2), IsVisible: false, IsMinimized: false, IsTopMost: true, Width: 322, Height: 436, Title: "资料卡"),
            new(new IntPtr(3), IsVisible: false, IsMinimized: false, IsTopMost: true, Width: 322, Height: 252, Title: "天气"),
            new(new IntPtr(4), IsVisible: false, IsMinimized: false, IsTopMost: false, Width: 1120, Height: 784, Title: "QQ"),
            new(new IntPtr(5), IsVisible: false, IsMinimized: false, IsTopMost: false, Width: 800, Height: 600, Title: "QQ")
        };
        Assert.Equal(new IntPtr(4), RunningProcessTrackerService.SelectBestMainWindow(qqCandidates));

        // Verify Tauri/Clash Verge hidden main window is safe direct wake, while Electron QQNT hidden window wakes via single-instance exe
        var clashHidden = new RunningProcessTrackerService.WindowCandidateInfo(
            new IntPtr(10), IsVisible: false, IsMinimized: false, IsTopMost: false, Width: 1088, Height: 837, Title: "Clash Verge", ClassName: "Tauri Window");
        var qqHidden = new RunningProcessTrackerService.WindowCandidateInfo(
            new IntPtr(11), IsVisible: false, IsMinimized: false, IsTopMost: false, Width: 1120, Height: 784, Title: "QQ", ClassName: "Chrome_WidgetWin_1");
        Assert.True(clashHidden.IsSafeDirectWakeWhenHidden);
        Assert.False(qqHidden.IsSafeDirectWakeWhenHidden);
    }

    [Fact]
    public void MultiDock_PerDockTrayAndRunningAppsOptions_PersistAndDisplayCorrectly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "GlassDock_V22Test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var svc = new SettingsService(tempDir);
            var settings = AppSettings.CreateDefault();
            settings.ShowRunningAppsOnDock = true;
            settings.HideRunningAppsFromNativeTaskbar = true;
            settings.EnableMultiDock = true;
            settings.Docks[1].IsEnabled = true;
            settings.Docks[1].ContentMode = DockContentMode.Custom;
            settings.Docks[1].ShowSystemTrayWidget = true;
            settings.Docks[1].CustomTrayWidgetPosition = DockTrayWidgetPosition.Start;
            settings.Docks[1].ShowRunningApps = true;

            Assert.Contains("系统托盘", settings.Docks[1].ContentModeDisplay);
            Assert.Contains("运行中应用", settings.Docks[1].ContentModeDisplay);

            svc.Save(settings);
            var loaded = svc.Load();

            Assert.True(loaded.ShowRunningAppsOnDock);
            Assert.True(loaded.HideRunningAppsFromNativeTaskbar);
            Assert.True(loaded.Docks[1].ShowSystemTrayWidget);
            Assert.Equal(DockTrayWidgetPosition.Start, loaded.Docks[1].CustomTrayWidgetPosition);
            Assert.True(loaded.Docks[1].ShowRunningApps);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
