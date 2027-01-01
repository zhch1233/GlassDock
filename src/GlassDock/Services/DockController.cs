using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using GlassDock.Models;
using GlassDock.Native;
using GlassDock.UI;
using GlassDock.UI.Dialogs;
using Microsoft.Win32;

namespace GlassDock.Services;

/// <summary>
/// Central application orchestrator managing single/multi-dock windows, adaptive cursor-edge summoning,
/// Work/Game Mode transitions (manual + Auto Game Mode), Context-Aware Auto-Preset switching,
/// Native Windows System Tray integration, Spotlight Quick Search, running process indicators,
/// frequent items, launch profiles with window layout capture/restore, and system tray.
/// </summary>
public sealed class DockController : IDisposable
{
    private readonly IconService _iconService;
    private readonly FullscreenDetector _fullscreenDetector;
    private readonly EdgeHoverService _edgeHoverService;
    private readonly TrayIconService _trayService;
    private readonly ProfileLauncherService _profileLauncher;
    private readonly DispatcherTimer _foregroundPolicyTimer;
    private readonly DispatcherTimer _frequentRefreshTimer;
    private readonly DispatcherTimer _trayTelemetryTimer;
    private readonly DispatcherTimer _automationTimer;

    private readonly Dictionary<string, DockWindow> _dockWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _runningProfiles = new(StringComparer.OrdinalIgnoreCase);
    private SettingsWindow? _settingsWindow;
    private QuickSearchWindow? _quickSearchWindow;
    private TrayAppsPopupWindow? _trayAppsPopup;
    private SystemFlyoutWindow? _systemFlyoutWindow;
    private List<FrequentItem> _cachedFrequentItems = [];
    private List<InstalledAppInfo> _cachedInstalledApps = [];
    private RunningAppsSnapshot _cachedRunningSnapshot = new(new HashSet<string>(StringComparer.OrdinalIgnoreCase), Array.Empty<RunningAppWindowInfo>());
    private bool _activeSummonPersisting;
    private bool _autoEnteredGameMode;
    private string? _lastContextProcessName;
    private int _trayTelemetryTicks;
    private string _lastTaskbarClipWindowSig = string.Empty;
    private bool _disposed;

    public AppSettings CurrentSettings { get; private set; }
    public bool IsDisposed => _disposed;
    public SettingsService SettingsService { get; }
    public ThemeService ThemeService { get; }
    public UpdateService UpdateService { get; }
    public GlobalTriggerService TriggerService { get; }
    public AutoStartService AutoStartService { get; }
    public StartupScannerService StartupScannerService { get; }
    public InstalledAppsScannerService InstalledAppsService { get; }
    public FrequentItemsService FrequentItemsService { get; }
    public ItemLauncherService LauncherService { get; }
    public NativeTrayControlService NativeTrayControl { get; }
    public NativeTaskbarAppsService NativeTaskbarApps { get; }
    public SystemTrayStatusService SystemTrayStatus { get; }
    public SystemFlyoutBackendService SystemFlyoutBackend { get; }
    public RunningProcessTrackerService RunningProcessTracker { get; }
    public WindowLayoutCaptureService WindowLayoutCapture { get; }

    public bool IsAlwaysVisible =>
        CurrentSettings.AlwaysShowDock || CurrentSettings.SummonMode == SummonMode.AlwaysVisible;

    private bool IsEffectivelyPersistent => IsAlwaysVisible || _activeSummonPersisting;

    public DockController()
    {
        SettingsService = new SettingsService();
        ThemeService = new ThemeService(Path.Combine(SettingsService.SettingsDirectory, "themes"));
        UpdateService = new UpdateService();
        _iconService = new IconService();
        _fullscreenDetector = new FullscreenDetector();
        _edgeHoverService = new EdgeHoverService();
        _trayService = new TrayIconService();
        TriggerService = new GlobalTriggerService();
        AutoStartService = new AutoStartService();
        StartupScannerService = new StartupScannerService();
        InstalledAppsService = new InstalledAppsScannerService();
        FrequentItemsService = new FrequentItemsService(SettingsService.SettingsDirectory);
        NativeTrayControl = new NativeTrayControlService();
        NativeTaskbarApps = new NativeTaskbarAppsService();
        SystemTrayStatus = new SystemTrayStatusService();
        SystemFlyoutBackend = new SystemFlyoutBackendService(SystemTrayStatus);
        RunningProcessTracker = new RunningProcessTrackerService();
        WindowLayoutCapture = new WindowLayoutCaptureService();
        LauncherService = new ItemLauncherService(FrequentItemsService, SystemTrayStatus);
        _profileLauncher = new ProfileLauncherService(LauncherService);

        CurrentSettings = SettingsService.Load();

        _foregroundPolicyTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(450)
        };
        _foregroundPolicyTimer.Tick += ForegroundPolicyTimer_Tick;

        _frequentRefreshTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMinutes(3)
        };
        _frequentRefreshTimer.Tick += async (_, _) => await RefreshFrequentItemsAsync();

        _trayTelemetryTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _trayTelemetryTimer.Tick += TrayTelemetryTimer_Tick;

        _automationTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1500)
        };
        _automationTimer.Tick += AutomationTimer_Tick;

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        WireEvents();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            foreach (var win in _dockWindows.Values)
            {
                win.RepositionToActiveEdge();
            }
            NativeTrayControl.RefreshIfHidden();
        });
    }

    private void WireEvents()
    {
        TriggerService.TriggerActivated += () =>
        {
            Application.Current?.Dispatcher.BeginInvoke(OnActiveTriggerActivated);
        };

        TriggerService.AlwaysShowTriggerActivated += () =>
        {
            Application.Current?.Dispatcher.BeginInvoke(OnAlwaysShowTriggerActivated);
        };

        TriggerService.PresetSwitchTriggerActivated += () =>
        {
            Application.Current?.Dispatcher.BeginInvoke(() => CycleGlobalItemPreset(step: 1, invokedFromTrigger: true));
        };

        TriggerService.QuickSearchTriggerActivated += () =>
        {
            Application.Current?.Dispatcher.BeginInvoke(OpenQuickSearch);
        };

        _edgeHoverService.ConfiguredDockEdgeHovered += dockId =>
        {
            Application.Current?.Dispatcher.BeginInvoke(() => OnConfiguredDockEdgeHovered(dockId));
        };

        _edgeHoverService.AdaptiveEdgeHovered += hit =>
        {
            Application.Current?.Dispatcher.BeginInvoke(() => OnAdaptiveEdgeHovered(hit));
        };

        _trayService.OpenSettingsRequested += () =>
        {
            Application.Current?.Dispatcher.BeginInvoke(() => OpenSettingsWindow());
        };

        _trayService.OpenUpdatesRequested += () =>
        {
            Application.Current?.Dispatcher.BeginInvoke(() => OpenSettingsWindow(openUpdatesTab: true));
        };

        _trayService.ToggleDockVisibilityRequested += () =>
        {
            Application.Current?.Dispatcher.BeginInvoke(() => ToggleAllDocksVisibility(forceShow: false));
        };

        _trayService.ToggleAlwaysShowRequested += alwaysOn =>
        {
            Application.Current?.Dispatcher.BeginInvoke(() => SetAlwaysShowDock(alwaysOn));
        };

        _trayService.SwitchModeRequested += mode =>
        {
            Application.Current?.Dispatcher.BeginInvoke(() => SwitchMode(mode, isAutomatic: false));
        };

        _trayService.SwitchGlobalPresetRequested += presetId =>
        {
            Application.Current?.Dispatcher.BeginInvoke(() => SwitchGlobalItemPreset(presetId));
        };

        _trayService.RunProfileRequested += profileId =>
        {
            Application.Current?.Dispatcher.BeginInvoke(async () => await RunProfileByIdAsync(profileId));
        };

        _trayService.ExitRequested += () =>
        {
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                Dispose();
                Application.Current?.Shutdown();
            });
        };
    }

    public async Task InitializeAsync(bool startedViaAutostart = false, bool skipFirstRunPrompt = false)
    {
        await RefreshFrequentItemsAsync();
        _cachedRunningSnapshot = RunningProcessTracker.RefreshSnapshot();
        // Heal any tabs previously hidden by earlier versions so Alt+Tab is immediately intact
        NativeTaskbarApps.HealAllOpenWindowTabs(_cachedRunningSnapshot.OpenWindows);
        RebuildAndConfigureAllDocks();
        ApplyRuntimeServices();
        RefreshTrayTelemetryOnce();

        // Warm installed apps cache in background for fast Spotlight Quick Search
        _ = Task.Run(() =>
        {
            try { _cachedInstalledApps = InstalledAppsService.Scan(); }
            catch { }
        });

        if (!skipFirstRunPrompt && !startedViaAutostart && !CurrentSettings.HasPromptedAutoStart)
        {
            PromptAutoStartOnFirstRun();
        }

        if (CurrentSettings.Mode == AppMode.Game)
        {
            HideAllDocksImmediate();
        }
        else
        {
            bool shouldStartHidden = CurrentSettings.StartMinimizedToTray || startedViaAutostart;
            if (!shouldStartHidden || IsAlwaysVisible)
            {
                ShowAllDocksIfAllowed(wasExplicitlySummoned: false);
            }
        }

        if (startedViaAutostart || CurrentSettings.RunStartupProfilesOnNormalLaunch)
        {
            _ = ExecuteAutoStartupProfilesAsync();
        }

        if (CurrentSettings.AutoCheckUpdatesOnStartup)
        {
            _ = CheckUpdatesSilentlyAsync();
        }
    }

    public void RestoreNativeTrayImmediately()
    {
        if (CurrentSettings.TrayIntegration.HideNativeWindowsTray)
        {
            CurrentSettings.TrayIntegration.HideNativeWindowsTray = false;
            SettingsService.Save(CurrentSettings);
            _settingsWindow?.SyncExternalSettings(CurrentSettings);
        }
        NativeTrayControl.ApplyTaskbarVisualClip(
            hideNativeTray: false,
            hideNativeTaskbarApps: CurrentSettings.Mode == AppMode.Work && CurrentSettings.HideRunningAppsFromNativeTaskbar);
    }

    public void RestoreNativeTaskbarAppsImmediately()
    {
        NativeTaskbarApps.HealAllOpenWindowTabs(_cachedRunningSnapshot.OpenWindows);
        if (CurrentSettings.HideRunningAppsFromNativeTaskbar)
        {
            CurrentSettings.HideRunningAppsFromNativeTaskbar = false;
            SettingsService.Save(CurrentSettings);
            _settingsWindow?.SyncExternalSettings(CurrentSettings);
        }
        NativeTrayControl.ApplyTaskbarVisualClip(
            hideNativeTray: CurrentSettings.Mode == AppMode.Work && CurrentSettings.TrayIntegration.HideNativeWindowsTray,
            hideNativeTaskbarApps: false);
    }

    public void OpenQuickSearch()
    {
        if (_disposed || CurrentSettings.Mode == AppMode.Game)
            return;

        if (_quickSearchWindow is null)
        {
            _quickSearchWindow = new QuickSearchWindow();
        }

        if (_quickSearchWindow.IsVisible)
        {
            _quickSearchWindow.Dismiss();
            return;
        }

        var entries = BuildQuickSearchEntries();
        _quickSearchWindow.OpenWithEntries(entries);
    }

    private List<QuickSearchEntry> BuildQuickSearchEntries()
    {
        var entries = new List<QuickSearchEntry>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Active Pinned Items
        foreach (var item in CurrentSettings.PinnedItems.Where(i => !i.IsSeparator))
        {
            var captured = item;
            seenPaths.Add(captured.TargetPath);
            entries.Add(new QuickSearchEntry(
                captured.Name,
                captured.TargetPath,
                "工具栏项目",
                _iconService.GetIcon(captured.TargetPath, captured.Kind, captured.CustomIconPath),
                Priority: 1,
                Execute: () => LaunchDockItem(captured, forceNewInstance: false)));
        }

        // 2. Launch Profiles
        foreach (var profile in CurrentSettings.LaunchProfiles)
        {
            string pid = profile.Id;
            entries.Add(new QuickSearchEntry(
                profile.Name,
                $"一键有序启动 {profile.Items.Count} 个项目 · {profile.Description}",
                "启动方案",
                _iconService.GetIcon("sys:taskmgr", DockItemKind.SystemAction),
                Priority: 2,
                Execute: () => _ = RunProfileByIdAsync(pid)));
        }

        // 3. Global Display Presets
        if (CurrentSettings.GlobalItemSets.Count > 1)
        {
            foreach (var preset in CurrentSettings.GlobalItemSets)
            {
                string pid = preset.Id;
                entries.Add(new QuickSearchEntry(
                    $"切换到方案：{preset.Name}",
                    $"包含 {preset.Items.Count} 个快捷项目",
                    "项目方案",
                    _iconService.GetIcon("sys:settings", DockItemKind.SystemAction),
                    Priority: 3,
                    Execute: () => SwitchGlobalItemPreset(pid)));
            }
        }

        // 4. Frequent Items
        foreach (var freq in _cachedFrequentItems)
        {
            if (!seenPaths.Add(freq.TargetPath)) continue;
            var captured = freq;
            entries.Add(new QuickSearchEntry(
                captured.Name,
                $"{captured.Source} · {captured.TargetPath}",
                "常用推荐",
                _iconService.GetIcon(captured.TargetPath, captured.Kind),
                Priority: 4,
                Execute: () =>
                {
                    var (_, proc, _) = LauncherService.Launch(captured.Name, captured.TargetPath, kind: captured.Kind);
                    proc?.Dispose();
                    _ = RefreshFrequentItemsAsync();
                }));
        }

        // 5. Built-in System Actions
        foreach (var (id, name, desc) in ItemLauncherService.BuiltInSystemActions)
        {
            string actionId = id;
            string actionName = name;
            entries.Add(new QuickSearchEntry(
                actionName,
                desc,
                "系统动作",
                _iconService.GetIcon(actionId, DockItemKind.SystemAction),
                Priority: 5,
                Execute: () =>
                {
                    var (_, proc, _) = LauncherService.Launch(actionName, actionId, kind: DockItemKind.SystemAction);
                    proc?.Dispose();
                }));
        }

        // 6. Cached Installed Apps on PC
        foreach (var app in _cachedInstalledApps.Take(120))
        {
            if (string.IsNullOrWhiteSpace(app.TargetPath) || !seenPaths.Add(app.TargetPath))
                continue;
            var captured = app;
            entries.Add(new QuickSearchEntry(
                captured.Name,
                captured.TargetPath,
                "本机应用",
                _iconService.GetIcon(captured.TargetPath, DockItemKind.Application),
                Priority: 6,
                Execute: () =>
                {
                    var (_, proc, _) = LauncherService.Launch(captured.Name, captured.TargetPath, captured.Arguments, captured.WorkingDirectory, DockItemKind.Application);
                    proc?.Dispose();
                }));
        }

        return entries;
    }

    private void OpenTrayAppsDrawer(Point screenAnchorDip)
    {
        if (_disposed) return;

        _systemFlyoutWindow?.Dismiss();

        if (_trayAppsPopup is null)
        {
            _trayAppsPopup = new TrayAppsPopupWindow(
                _iconService,
                onAppClicked: ActivateTrayApp,
                onRestoreNativeTray: RestoreNativeTrayImmediately,
                onOpenFlyout: OpenSystemFlyout,
                onExitTrayApp: ExitTrayAppAndRefreshAsync,
                onPinTrayApp: PinTrayAppToDock,
                onOpenFolder: path => LauncherService.OpenContainingFolder(path));
        }

        if (_trayAppsPopup.IsVisible)
        {
            _trayAppsPopup.Dismiss();
            return;
        }

        var activeApps = SystemTrayStatus.RefreshActiveTrayAppsNow();
        _trayAppsPopup.ShowNearAnchor(activeApps, screenAnchorDip, NativeTrayControl.IsNativeTrayHidden);
    }

    private void OpenSystemFlyout(SystemFlyoutKind kind, Point screenAnchorDip)
    {
        if (_disposed) return;

        _trayAppsPopup?.Dismiss();

        if (_systemFlyoutWindow is null)
        {
            _systemFlyoutWindow = new SystemFlyoutWindow(
                SystemFlyoutBackend,
                _iconService,
                onAudioChanged: RefreshTrayTelemetryOnce);
        }

        if (_systemFlyoutWindow.IsVisible && _systemFlyoutWindow.ActiveKind == kind)
        {
            _systemFlyoutWindow.Dismiss();
            return;
        }

        _systemFlyoutWindow.ShowForKind(kind, screenAnchorDip);
    }

    private void OpenNativeTrayOverflowOrFallback(Point screenAnchorDip)
    {
        if (_disposed) return;

        _systemFlyoutWindow?.Dismiss();
        _trayAppsPopup?.Dismiss();

        // Invoke Windows 11's REAL native '^' overflow popup (100% live sync + authentic Clash Verge / QQ / Steam right-click menus!)
        if (SystemTrayStatus.InvokeNativeTrayButton(NativeTrayButtonKind.OverflowChevron, screenAnchorDip))
            return;

        // Graceful fallback on Windows 10 or if Shell UIA is unavailable
        OpenTrayAppsDrawer(screenAnchorDip);
    }

    private void ActivateTrayApp(ActiveTrayAppInfo app)
    {
        // Try invoking real native Win11 promoted tray icon first
        if (app.IsPromoted && SystemTrayStatus.InvokePromotedNativeTrayIcon(app.Name))
            return;

        if (RunningProcessTracker.TryActivateByProcessId(app.ProcessId, app.ExecutablePath))
            return;

        if (!string.IsNullOrWhiteSpace(app.ExecutablePath) && File.Exists(app.ExecutablePath))
        {
            var (_, proc, _) = LauncherService.Launch(app.Name, app.ExecutablePath, kind: DockItemKind.Application);
            proc?.Dispose();
        }
    }

    private async Task<IReadOnlyList<ActiveTrayAppInfo>> ExitTrayAppAndRefreshAsync(ActiveTrayAppInfo app, bool entireProcessTree)
    {
        bool stopped = await RunningProcessTracker.ExitTrayAppAsync(app.ProcessId, app.ExecutablePath, entireProcessTree);
        if (!stopped)
        {
            _trayService.ShowBalloon("无法关闭该托盘应用", $"{app.Name} 可能是系统保护进程或需要管理员权限。");
        }

        _cachedRunningSnapshot = RunningProcessTracker.RefreshSnapshot();
        foreach (var d in _dockWindows.Values)
            d.UpdateRunningAppsSnapshot(_cachedRunningSnapshot);

        var refreshed = SystemTrayStatus.RefreshActiveTrayAppsNow();
        RefreshTrayTelemetryOnce();
        return refreshed;
    }

    private void PinTrayAppToDock(ActiveTrayAppInfo app)
    {
        if (string.IsNullOrWhiteSpace(app.ExecutablePath)) return;
        if (!CurrentSettings.PinnedItems.Any(p => p.TargetPath.Equals(app.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
        {
            CurrentSettings.PinnedItems.Add(new DockItem
            {
                Name = app.Name,
                TargetPath = app.ExecutablePath,
                Kind = DockItemKind.Application,
                Order = CurrentSettings.PinnedItems.Count
            });
            ApplyUpdatedSettings(CurrentSettings, persist: true);
            _settingsWindow?.SyncExternalSettings(CurrentSettings);
        }
    }

    private async Task CheckUpdatesSilentlyAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            if (_disposed) return;

            var res = await UpdateService.CheckForUpdatesAsync();
            if (!_disposed && res.Success && res.HasUpdate)
            {
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    if (_disposed) return;
                    _trayService.ShowBalloon(
                        $"GlassDock 发现新版本 {res.LatestVersion}",
                        $"当前版本 {res.CurrentVersion}，请打开【设置 → 检查更新】查看更新说明并决定是否更新。");
                });
            }
        }
        catch { }
    }

    private void PromptAutoStartOnFirstRun()
    {
        try
        {
            var dlg = new FirstRunAutoStartDialog();
            bool? res = dlg.ShowDialog();
            bool allow = res == true && dlg.AllowAutoStart;

            CurrentSettings.HasPromptedAutoStart = true;
            CurrentSettings.AutoStartWithWindows = allow;
            SettingsService.Save(CurrentSettings);
            AutoStartService.SetEnabled(allow);
            _settingsWindow?.SyncExternalSettings(CurrentSettings);
        }
        catch
        {
            CurrentSettings.HasPromptedAutoStart = true;
            SettingsService.Save(CurrentSettings);
        }
    }

    private async Task ExecuteAutoStartupProfilesAsync()
    {
        var profilesToRun = CurrentSettings.LaunchProfiles
            .Where(p => p.AutoLaunchOnStartup && p.Items.Count > 0)
            .OrderBy(p => p.StartupDelaySeconds)
            .ToList();

        if (profilesToRun.Count == 0)
            return;

        int elapsedSec = 0;
        foreach (var profile in profilesToRun)
        {
            if (_disposed) return;

            int waitSec = Math.Max(0, profile.StartupDelaySeconds - elapsedSec);
            if (waitSec > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(waitSec));
                elapsedSec += waitSec;
            }

            if (_disposed) return;
            await RunProfileByIdAsync(profile.Id);
        }
    }

    public void SwitchGlobalItemPreset(string presetId)
    {
        if (_disposed) return;
        if (CurrentSettings.ActiveGlobalItemSetId.Equals(presetId, StringComparison.OrdinalIgnoreCase))
            return;

        var switched = CurrentSettings.SwitchToGlobalItemPreset(presetId);
        if (switched is null) return;

        ApplyUpdatedSettings(CurrentSettings, persist: true);
        _settingsWindow?.SyncExternalSettings(CurrentSettings);
    }

    public static bool CanSwitchPresetNow(AppSettings settings, bool anyDockCurrentlyVisible, bool invokedFromTrigger)
    {
        if (settings.Mode == AppMode.Game)
            return false;

        if (settings.GlobalItemSets.Count <= 1)
            return false;

        if (invokedFromTrigger && settings.OnlySwitchPresetWhenDockVisible && !anyDockCurrentlyVisible)
            return false;

        return true;
    }

    public void CycleNextGlobalItemPreset() => CycleGlobalItemPreset(step: 1, invokedFromTrigger: false);

    public void CycleGlobalItemPreset(int step, bool invokedFromTrigger)
    {
        if (_disposed) return;

        bool anyDockVisible = _dockWindows.Values.Any(w => w.IsCurrentlyShown);
        if (!CanSwitchPresetNow(CurrentSettings, anyDockVisible, invokedFromTrigger))
            return;

        var switched = step >= 0
            ? CurrentSettings.CycleNextGlobalItemPreset()
            : CurrentSettings.CyclePreviousGlobalItemPreset();
        if (switched is null) return;

        ApplyUpdatedSettings(CurrentSettings, persist: true);
        _settingsWindow?.SyncExternalSettings(CurrentSettings);

        if (anyDockVisible || !CurrentSettings.OnlySwitchPresetWhenDockVisible)
        {
            ShowAllDocksIfAllowed(wasExplicitlySummoned: true, initialGraceMs: 2200);
        }
        _trayService.ShowBalloon("已切换全局工具栏项目方案", $"当前显示方案：{switched.Name}（{switched.Items.Count} 项）");
    }

    public void SetAlwaysShowDock(bool alwaysShow)
    {
        if (_disposed) return;
        _activeSummonPersisting = false;
        CurrentSettings.AlwaysShowDock = alwaysShow;
        if (!alwaysShow && CurrentSettings.SummonMode == SummonMode.AlwaysVisible)
        {
            CurrentSettings.SummonMode = SummonMode.Both;
        }
        ApplyUpdatedSettings(CurrentSettings, persist: true);
        _settingsWindow?.SyncExternalSettings(CurrentSettings);
    }

    private void OnAlwaysShowTriggerActivated()
    {
        if (_disposed || CurrentSettings.Mode == AppMode.Game)
            return;

        bool nextState = !IsEffectivelyPersistent;
        SetAlwaysShowDock(nextState);

        if (nextState)
        {
            ShowAllDocksIfAllowed(wasExplicitlySummoned: true);
        }
        else
        {
            foreach (var win in _dockWindows.Values)
            {
                win.IsAutoHideEnabled = true;
                win.HideDockAnimated();
            }
        }
    }

    public void ApplyUpdatedSettings(AppSettings updated, bool persist = true)
    {
        if (_disposed) return;
        updated.Normalize();
        CurrentSettings = updated;

        if (persist)
        {
            SettingsService.Save(CurrentSettings);
        }

        RebuildAndConfigureAllDocks();
        ApplyRuntimeServices();
        RefreshTrayTelemetryOnce();

        if (CurrentSettings.Mode == AppMode.Game)
        {
            HideAllDocksImmediate();
        }
        else if (IsAlwaysVisible)
        {
            ShowAllDocksIfAllowed(wasExplicitlySummoned: false);
        }
    }

    public void SwitchMode(AppMode mode, bool isAutomatic = false)
    {
        if (_disposed || CurrentSettings.Mode == mode) return;
        CurrentSettings.Mode = mode;

        if (!isAutomatic)
        {
            _autoEnteredGameMode = false;
            SettingsService.Save(CurrentSettings);
        }
        else
        {
            _autoEnteredGameMode = (mode == AppMode.Game);
        }

        ApplyRuntimeServices();
        _settingsWindow?.SyncExternalModeChange(mode);

        if (mode == AppMode.Game)
        {
            _activeSummonPersisting = false;
            HideAllDocksImmediate();
            _quickSearchWindow?.Dismiss();
            _trayAppsPopup?.Dismiss();
            _systemFlyoutWindow?.Dismiss();
            _trayService.ShowBalloon(
                isAutomatic ? "自动游戏模式已生效" : "GlassDock 已切换至游戏模式",
                "所有工具栏已静默隐藏在托盘，原生任务栏托盘已自动恢复。");
        }
        else
        {
            ShowAllDocksIfAllowed(wasExplicitlySummoned: !isAutomatic);
            _trayService.ShowBalloon(
                isAutomatic ? "游戏已退出 · 自动恢复工作模式" : "GlassDock 已切换至工作模式",
                "工具栏悬浮与唤出功能已恢复。");
        }
    }

    public void OpenSettingsWindow(bool openUpdatesTab = false)
    {
        if (_disposed) return;
        if (_settingsWindow is not null && _settingsWindow.IsLoaded)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
                _settingsWindow.WindowState = WindowState.Normal;
            if (openUpdatesTab)
                _settingsWindow.NavigateToUpdatesTab();
            _settingsWindow.Activate();
            _settingsWindow.Topmost = true;
            _settingsWindow.Topmost = false;
            return;
        }

        _settingsWindow = new SettingsWindow(this, openUpdatesTab);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    public void ToggleAllDocksVisibility(bool forceShow, int? initialGraceMs = null)
    {
        if (_disposed) return;
        if (CurrentSettings.Mode == AppMode.Game)
        {
            HideAllDocksImmediate();
            return;
        }

        bool anyShown = _dockWindows.Values.Any(w => w.IsCurrentlyShown);
        if (anyShown && !forceShow && !IsAlwaysVisible)
        {
            _activeSummonPersisting = false;
            foreach (var w in _dockWindows.Values)
            {
                w.IsAutoHideEnabled = true;
                w.HideDockAnimated();
            }
            return;
        }

        ShowAllDocksIfAllowed(wasExplicitlySummoned: true, initialGraceMs);
    }

    public async Task RefreshFrequentItemsAsync()
    {
        if (_disposed) return;

        List<FrequentItem> latest;
        if (!CurrentSettings.EnableFrequentItems)
        {
            latest = [];
        }
        else
        {
            latest = await FrequentItemsService.GetFrequentItemsAsync(CurrentSettings);
        }

        if (_disposed) return;
        _cachedFrequentItems = latest;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;

        _ = dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            var effective = CurrentSettings.GetEffectiveDocks().ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);
            var resolvedTheme = ThemeService.ResolveActiveTheme(CurrentSettings);
            foreach (var (id, win) in _dockWindows)
            {
                if (effective.TryGetValue(id, out var cfg))
                {
                    win.Configure(CurrentSettings, cfg, _cachedFrequentItems, resolvedTheme);
                    win.UpdateRunningAppsSnapshot(_cachedRunningSnapshot);
                }
            }
        });
    }

    public async Task<ProfileExecutionResult> RunProfileByIdAsync(string profileId)
    {
        var profile = CurrentSettings.LaunchProfiles.FirstOrDefault(p => p.Id == profileId);
        if (profile is null)
            return new ProfileExecutionResult(false, 0, 0, ["未找到指定启动方案。"]);

        if (!_runningProfiles.Add(profileId))
            return new ProfileExecutionResult(false, 0, 0, ["该方案正在启动执行中，请稍候。"]);

        try
        {
            var result = await _profileLauncher.ExecuteProfileAsync(profile);
            _ = RefreshFrequentItemsAsync();
            return result;
        }
        finally
        {
            _runningProfiles.Remove(profileId);
        }
    }

    private void ApplyRuntimeServices()
    {
        TriggerService.ApplySettings(CurrentSettings);
        _edgeHoverService.ApplySettings(CurrentSettings);
        _trayService.RefreshMenu(CurrentSettings);

        // Native Windows Tray & Taskbar Apps visual clipping synchronization (Alt+Tab stays 100% intact; always restored in Game Mode!)
        bool shouldHideNativeTray =
            CurrentSettings.Mode == AppMode.Work &&
            CurrentSettings.TrayIntegration.HideNativeWindowsTray;
        bool shouldHideNativeTaskbarApps =
            CurrentSettings.Mode == AppMode.Work &&
            CurrentSettings.HideRunningAppsFromNativeTaskbar;
        NativeTrayControl.ApplyTaskbarVisualClip(shouldHideNativeTray, shouldHideNativeTaskbarApps);

        bool anyDockNeedsTray = CurrentSettings.EnableMultiDock
            ? CurrentSettings.Docks.Any(d => d.IsEnabled && d.ShowSystemTrayWidget)
            : CurrentSettings.TrayIntegration.ShowTrayWidgetOnDock;

        if (CurrentSettings.Mode == AppMode.Game)
        {
            _foregroundPolicyTimer.Stop();
            _frequentRefreshTimer.Stop();
            _trayTelemetryTimer.Stop();
        }
        else
        {
            if (!_foregroundPolicyTimer.IsEnabled)
                _foregroundPolicyTimer.Start();

            if (CurrentSettings.EnableFrequentItems && !_frequentRefreshTimer.IsEnabled)
                _frequentRefreshTimer.Start();
            else if (!CurrentSettings.EnableFrequentItems && _frequentRefreshTimer.IsEnabled)
                _frequentRefreshTimer.Stop();

            if (anyDockNeedsTray && !_trayTelemetryTimer.IsEnabled)
                _trayTelemetryTimer.Start();
            else if (!anyDockNeedsTray && _trayTelemetryTimer.IsEnabled)
                _trayTelemetryTimer.Stop();
        }

        // Automation timer runs whenever running indicators, running apps strip, native taskbar hiding, Auto Game Mode, or Context Auto-Preset are enabled
        bool anyDockNeedsRunningApps = CurrentSettings.EnableMultiDock
            ? CurrentSettings.Docks.Any(d => d.IsEnabled && d.ShowRunningApps)
            : CurrentSettings.ShowRunningAppsOnDock;

        bool needAutomation =
            CurrentSettings.ShowRunningIndicators ||
            anyDockNeedsRunningApps ||
            CurrentSettings.HideRunningAppsFromNativeTaskbar ||
            CurrentSettings.EnableAutoGameMode ||
            CurrentSettings.EnableContextAutoPreset;
        if (needAutomation && !_automationTimer.IsEnabled)
            _automationTimer.Start();
        else if (!needAutomation && _automationTimer.IsEnabled)
            _automationTimer.Stop();
    }

    private void TrayTelemetryTimer_Tick(object? sender, EventArgs e)
    {
        if (_disposed || CurrentSettings.Mode == AppMode.Game) return;
        RefreshTrayTelemetryOnce();

        _trayTelemetryTicks++;
        if (_trayTelemetryTicks % 5 == 0 &&
            (CurrentSettings.TrayIntegration.HideNativeWindowsTray || CurrentSettings.HideRunningAppsFromNativeTaskbar))
        {
            NativeTrayControl.RefreshIfHidden();
        }
    }

    private void RefreshTrayTelemetryOnce()
    {
        bool anyDockNeedsTray = CurrentSettings.EnableMultiDock
            ? CurrentSettings.Docks.Any(d => d.IsEnabled && d.ShowSystemTrayWidget)
            : CurrentSettings.TrayIntegration.ShowTrayWidgetOnDock;
        if (!anyDockNeedsTray)
            return;

        var snap = SystemTrayStatus.CaptureSnapshot(
            includeTrayApps: CurrentSettings.TrayIntegration.ShowOverflowAppsButton,
            includeSystemStats: CurrentSettings.TrayIntegration.ShowCpuRamPill);

        foreach (var win in _dockWindows.Values)
        {
            win.UpdateSystemTraySnapshot(snap);
        }
    }

    private void AutomationTimer_Tick(object? sender, EventArgs e)
    {
        if (_disposed) return;

        bool anyDockNeedsRunningApps = CurrentSettings.EnableMultiDock
            ? CurrentSettings.Docks.Any(d => d.IsEnabled && d.ShowRunningApps)
            : CurrentSettings.ShowRunningAppsOnDock;

        // 1. Refresh running desktop processes & taskbar-eligible open windows
        if (CurrentSettings.ShowRunningIndicators || anyDockNeedsRunningApps ||
            CurrentSettings.HideRunningAppsFromNativeTaskbar || CurrentSettings.EnableAutoGameMode)
        {
            _cachedRunningSnapshot = RunningProcessTracker.RefreshSnapshot();
            if (CurrentSettings.Mode == AppMode.Work)
            {
                foreach (var win in _dockWindows.Values)
                {
                    win.UpdateRunningAppsSnapshot(_cachedRunningSnapshot);
                }

                if (CurrentSettings.HideRunningAppsFromNativeTaskbar)
                {
                    string sig = string.Join(",", _cachedRunningSnapshot.OpenWindows.Select(w => w.Handle.ToInt64()));
                    if (sig != _lastTaskbarClipWindowSig)
                    {
                        _lastTaskbarClipWindowSig = sig;
                        _ = Task.Run(() => NativeTrayControl.RefreshIfHidden());
                    }
                }
            }
        }

        string? fgProc = GetForegroundProcessName();

        // 2. Auto Game Mode (detect configured games or exclusive D3D fullscreen)
        if (CurrentSettings.EnableAutoGameMode)
        {
            bool isExclusiveFs = CurrentSettings.AutoGameModeOnExclusiveFullscreen &&
                                 GetCurrentForegroundState() == ForegroundWindowState.ExclusiveFullscreen;

            bool shouldBeGame = AutoModeAndContextEvaluator.ShouldAutoEnterGameMode(
                CurrentSettings,
                fgProc,
                _cachedRunningSnapshot.AllRunningProcessNames,
                isExclusiveFs);

            if (shouldBeGame && CurrentSettings.Mode == AppMode.Work)
            {
                SwitchMode(AppMode.Game, isAutomatic: true);
                return;
            }
            if (!shouldBeGame && CurrentSettings.Mode == AppMode.Game && _autoEnteredGameMode)
            {
                SwitchMode(AppMode.Work, isAutomatic: true);
                return;
            }
        }

        // 3. Context-Aware Auto-Preset Switching (Work Mode only)
        if (CurrentSettings.Mode == AppMode.Work &&
            CurrentSettings.EnableContextAutoPreset &&
            !string.IsNullOrWhiteSpace(fgProc) &&
            !fgProc.Equals(_lastContextProcessName, StringComparison.OrdinalIgnoreCase))
        {
            _lastContextProcessName = fgProc;
            string? targetPresetId = AutoModeAndContextEvaluator.ResolveContextPresetId(CurrentSettings, fgProc);
            if (!string.IsNullOrWhiteSpace(targetPresetId) &&
                !targetPresetId.Equals(CurrentSettings.ActiveGlobalItemSetId, StringComparison.OrdinalIgnoreCase))
            {
                SwitchGlobalItemPreset(targetPresetId);
            }
        }
    }

    private static string? GetForegroundProcessName()
    {
        try
        {
            IntPtr fg = Win32Interop.GetForegroundWindow();
            if (fg == IntPtr.Zero) return null;
            Win32Interop.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId) return null;
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    private void RebuildAndConfigureAllDocks()
    {
        var effectiveDocks = CurrentSettings.GetEffectiveDocks();
        var neededIds = effectiveDocks.Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var staleId in _dockWindows.Keys.Where(id => !neededIds.Contains(id)).ToList())
        {
            if (_dockWindows.Remove(staleId, out var staleWin))
            {
                staleWin.AllowClose = true;
                staleWin.HideDockImmediate();
                staleWin.Close();
            }
        }

        var resolvedTheme = ThemeService.ResolveActiveTheme(CurrentSettings);
        foreach (var cfg in effectiveDocks)
        {
            if (!_dockWindows.TryGetValue(cfg.Id, out var win))
            {
                win = CreateDockWindow();
                _dockWindows[cfg.Id] = win;
            }
            win.ResetToConfiguredPlacement();
            win.Configure(CurrentSettings, cfg, _cachedFrequentItems, resolvedTheme);
            win.UpdateRunningAppsSnapshot(_cachedRunningSnapshot);
        }
    }

    private DockWindow CreateDockWindow()
    {
        var win = new DockWindow(_iconService);

        win.ItemLaunchRequested += LaunchDockItem;
        win.ItemCloseWindowRequested += item =>
        {
            int closed = RunningProcessTracker.CloseRunningWindows(item.TargetPath);
            if (closed > 0)
            {
                _cachedRunningSnapshot = RunningProcessTracker.RefreshSnapshot();
                foreach (var d in _dockWindows.Values) d.UpdateRunningAppsSnapshot(_cachedRunningSnapshot);
            }
        };
        win.RunningWindowClicked += w =>
        {
            RunningProcessTracker.ToggleActivateOrMinimizeWindow(w.Handle);
            _cachedRunningSnapshot = RunningProcessTracker.RefreshSnapshot();
            foreach (var d in _dockWindows.Values) d.UpdateRunningAppsSnapshot(_cachedRunningSnapshot);
        };
        win.RunningWindowMinimizeRequested += w =>
        {
            RunningProcessTracker.MinimizeWindowHandle(w.Handle);
            _cachedRunningSnapshot = RunningProcessTracker.RefreshSnapshot();
            foreach (var d in _dockWindows.Values) d.UpdateRunningAppsSnapshot(_cachedRunningSnapshot);
        };
        win.RunningWindowCloseRequested += w =>
        {
            RunningProcessTracker.CloseWindowHandle(w.Handle);
        };
        win.RunningWindowPinRequested += w =>
        {
            if (!string.IsNullOrWhiteSpace(w.ExecutablePath) &&
                !CurrentSettings.PinnedItems.Any(p => p.TargetPath.Equals(w.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
            {
                CurrentSettings.PinnedItems.Add(new DockItem
                {
                    Name = w.DisplayName,
                    TargetPath = w.ExecutablePath,
                    Kind = DockItemKind.Application,
                    Order = CurrentSettings.PinnedItems.Count
                });
                ApplyUpdatedSettings(CurrentSettings, persist: true);
                _settingsWindow?.SyncExternalSettings(CurrentSettings);
            }
        };

        win.ItemRemoveRequested += RemoveItemFromDock;
        win.ItemReorderedRequested += ReorderItemOnDock;
        win.OpenFolderRequested += path => LauncherService.OpenContainingFolder(path);

        win.FrequentItemLaunchRequested += freq =>
        {
            var (_, proc, _) = LauncherService.Launch(freq.Name, freq.TargetPath, kind: freq.Kind);
            proc?.Dispose();
            _ = RefreshFrequentItemsAsync();
        };

        win.FrequentItemPinRequested += freq =>
        {
            if (!CurrentSettings.PinnedItems.Any(p => p.TargetPath.Equals(freq.TargetPath, StringComparison.OrdinalIgnoreCase)))
            {
                CurrentSettings.PinnedItems.Add(new DockItem
                {
                    Name = freq.Name,
                    TargetPath = freq.TargetPath,
                    Kind = freq.Kind
                });
                ApplyUpdatedSettings(CurrentSettings, persist: true);
                _settingsWindow?.SyncExternalSettings(CurrentSettings);
            }
        };

        win.ProfileRunRequested += async profileId =>
        {
            var res = await RunProfileByIdAsync(profileId);
            if (!res.Success && res.Errors.Count > 0)
            {
                _trayService.ShowBalloon("方案启动存在错误", string.Join("；", res.Errors));
            }
        };

        win.FilesDroppedOnDock += HandleFilesDropped;
        win.OpenSettingsRequested += () => OpenSettingsWindow();
        win.EnterGameModeRequested += () => SwitchMode(AppMode.Game, isAutomatic: false);
        win.ToggleAlwaysShowRequested += SetAlwaysShowDock;
        win.SwitchGlobalPresetRequested += SwitchGlobalItemPreset;
        win.CycleGlobalPresetRequested += step => CycleGlobalItemPreset(step, invokedFromTrigger: false);
        win.SwitchThemeRequested += themeId =>
        {
            CurrentSettings.ActiveThemeId = themeId;
            CurrentSettings.CustomTheme = null;
            ApplyUpdatedSettings(CurrentSettings, persist: true);
            _settingsWindow?.SyncExternalSettings(CurrentSettings);
        };
        win.QuickSearchRequested += OpenQuickSearch;
        win.TrayNativeOverflowRequested += OpenNativeTrayOverflowOrFallback;
        win.TrayAppsDrawerRequested += OpenTrayAppsDrawer;
        win.TrayImeSwitcherRequested += () => _ = Task.Run(() => SystemTrayStatus.InvokeNativeTrayButton(NativeTrayButtonKind.ImeSwitcher));
        win.TrayFlyoutRequested += OpenSystemFlyout;
        win.TrayAppClicked += ActivateTrayApp;
        win.TrayAppExitRequested += async (app, entireTree) => await ExitTrayAppAndRefreshAsync(app, entireTree);
        win.TrayVolumeMuteToggleRequested += () =>
        {
            SystemTrayStatus.ToggleMute();
            RefreshTrayTelemetryOnce();
        };
        win.TrayVolumeDeltaRequested += delta =>
        {
            SystemTrayStatus.AdjustMasterVolume(delta);
            RefreshTrayTelemetryOnce();
        };
        win.RestoreNativeTrayRequested += RestoreNativeTrayImmediately;
        win.RestoreNativeTaskbarAppsRequested += RestoreNativeTaskbarAppsImmediately;

        return win;
    }

    private void LaunchDockItem(DockItem item, bool forceNewInstance)
    {
        if (!forceNewInstance &&
            CurrentSettings.ActivateExistingWindowOnClick &&
            RunningProcessTracker.TryActivateOrMinimizeExistingWindow(item.TargetPath))
        {
            _cachedRunningSnapshot = RunningProcessTracker.RefreshSnapshot();
            foreach (var d in _dockWindows.Values) d.UpdateRunningAppsSnapshot(_cachedRunningSnapshot);
            return;
        }

        var (ok, proc, err) = LauncherService.Launch(item.Name, item.TargetPath, item.Arguments, item.WorkingDirectory, item.Kind);
        proc?.Dispose();
        if (!ok)
            _trayService.ShowBalloon("启动失败", $"{item.Name}: {err}");
        else
            _ = RefreshFrequentItemsAsync();
    }

    private void ReorderItemOnDock(string dockId, string sourceItemId, string targetItemId)
    {
        var dockCfg = CurrentSettings.Docks.FirstOrDefault(d => d.Id == dockId);
        var list = (CurrentSettings.EnableMultiDock && dockCfg is not null && dockCfg.ContentMode == DockContentMode.Custom)
            ? dockCfg.CustomItems
            : CurrentSettings.PinnedItems;

        int srcIdx = list.FindIndex(x => x.Id.Equals(sourceItemId, StringComparison.OrdinalIgnoreCase));
        int dstIdx = list.FindIndex(x => x.Id.Equals(targetItemId, StringComparison.OrdinalIgnoreCase));
        if (srcIdx < 0 || dstIdx < 0 || srcIdx == dstIdx) return;

        var moved = list[srcIdx];
        list.RemoveAt(srcIdx);
        list.Insert(dstIdx, moved);
        for (int i = 0; i < list.Count; i++) list[i].Order = i;

        ApplyUpdatedSettings(CurrentSettings, persist: true);
        _settingsWindow?.SyncExternalSettings(CurrentSettings);
    }

    private void RemoveItemFromDock(string dockId, DockItem item)
    {
        var dockCfg = CurrentSettings.Docks.FirstOrDefault(d => d.Id == dockId);
        if (CurrentSettings.EnableMultiDock && dockCfg is not null && dockCfg.ContentMode == DockContentMode.Custom)
        {
            dockCfg.CustomItems.RemoveAll(x => x.Id == item.Id);
        }
        else
        {
            CurrentSettings.PinnedItems.RemoveAll(x => x.Id == item.Id);
        }
        ApplyUpdatedSettings(CurrentSettings, persist: true);
        _settingsWindow?.SyncExternalSettings(CurrentSettings);
    }

    private void HandleFilesDropped(string dockId, string[] paths)
    {
        var dockCfg = CurrentSettings.Docks.FirstOrDefault(d => d.Id == dockId);
        var targetList = (CurrentSettings.EnableMultiDock && dockCfg is not null && dockCfg.ContentMode == DockContentMode.Custom)
            ? dockCfg.CustomItems
            : CurrentSettings.PinnedItems;

        bool changed = false;
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string target = raw;
            string args = string.Empty;
            string workDir = string.Empty;
            string displayName = Directory.Exists(raw)
                ? Path.GetFileName(raw.TrimEnd('\\', '/'))
                : Path.GetFileNameWithoutExtension(raw);

            if (raw.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                var resolved = ShellLinkResolver.Resolve(raw);
                if (resolved is not null && !string.IsNullOrWhiteSpace(resolved.TargetPath))
                {
                    target = resolved.TargetPath;
                    args = resolved.Arguments;
                    workDir = resolved.WorkingDirectory;
                }
            }

            if (targetList.Any(x => x.TargetPath.Equals(target, StringComparison.OrdinalIgnoreCase)))
                continue;

            targetList.Add(new DockItem
            {
                Name = string.IsNullOrWhiteSpace(displayName) ? target : displayName,
                TargetPath = target,
                Arguments = args,
                WorkingDirectory = workDir,
                Kind = DockItem.InferKind(target),
                Order = targetList.Count
            });
            changed = true;
        }

        if (changed)
        {
            ApplyUpdatedSettings(CurrentSettings, persist: true);
            _settingsWindow?.SyncExternalSettings(CurrentSettings);
        }
    }

    private void OnActiveTriggerActivated()
    {
        if (CurrentSettings.Mode == AppMode.Game)
            return;

        var fgState = GetCurrentForegroundState();
        if (!FullscreenDetector.CanShowDock(CurrentSettings, fgState))
            return;

        bool autoPersist = CurrentSettings.PersistOnActiveSummon;

        if (CurrentSettings.EnableAdaptiveEdgeSummon && !CurrentSettings.EnableMultiDock &&
            _dockWindows.Values.FirstOrDefault() is { } primaryDock &&
            Win32Interop.GetCursorPos(out var pt))
        {
            if (primaryDock.IsCurrentlyShown && (!IsAlwaysVisible || _activeSummonPersisting || autoPersist))
            {
                _activeSummonPersisting = false;
                if (autoPersist && CurrentSettings.AlwaysShowDock)
                {
                    SetAlwaysShowDock(false);
                }
                primaryDock.IsAutoHideEnabled = !IsAlwaysVisible;
                primaryDock.HideDockAnimated();
                return;
            }

            var monitors = EdgeHoverService.GetMonitors();
            var nearest = DockGeometryHelper.DetectNearestEdge(pt.X, pt.Y, monitors, CurrentSettings.Position);
            primaryDock.RelocateAdaptively(nearest, CurrentSettings.AdaptiveFollowCursorPosition);
            bool topMost = FullscreenDetector.ShouldUseTopMost(CurrentSettings, fgState, wasExplicitlySummoned: true);
            if (autoPersist)
            {
                _activeSummonPersisting = true;
                primaryDock.IsAutoHideEnabled = false;
                primaryDock.ShowDock(topMost, startAutoHideCountdown: false);
            }
            else
            {
                primaryDock.ShowDock(topMost, startAutoHideCountdown: !IsAlwaysVisible, initialGraceMs: 3500);
            }
            return;
        }

        if (autoPersist)
        {
            bool anyShown = _dockWindows.Values.Any(w => w.IsCurrentlyShown);
            if (anyShown)
            {
                _activeSummonPersisting = false;
                if (CurrentSettings.AlwaysShowDock)
                {
                    SetAlwaysShowDock(false);
                }
                foreach (var w in _dockWindows.Values)
                {
                    w.IsAutoHideEnabled = !IsAlwaysVisible;
                    w.HideDockAnimated();
                }
            }
            else
            {
                _activeSummonPersisting = true;
                bool topMost = FullscreenDetector.ShouldUseTopMost(CurrentSettings, fgState, wasExplicitlySummoned: true);
                foreach (var w in _dockWindows.Values)
                {
                    w.IsAutoHideEnabled = false;
                    w.ShowDock(topMost, startAutoHideCountdown: false);
                }
            }
            return;
        }

        ToggleAllDocksVisibility(forceShow: false, initialGraceMs: 3500);
    }

    private void OnConfiguredDockEdgeHovered(string dockId)
    {
        if (CurrentSettings.Mode == AppMode.Game)
            return;

        var fgState = GetCurrentForegroundState();
        if (!FullscreenDetector.CanShowDock(CurrentSettings, fgState))
            return;

        if (_dockWindows.TryGetValue(dockId, out var win))
        {
            if (win.IsTemporarilyRelocated)
            {
                win.ResetToConfiguredPlacement();
            }
            bool topMost = FullscreenDetector.ShouldUseTopMost(CurrentSettings, fgState, wasExplicitlySummoned: true);
            win.ShowDock(topMost, startAutoHideCountdown: true, initialGraceMs: 1400);
        }
    }

    private void OnAdaptiveEdgeHovered(AdaptiveEdgeHit hit)
    {
        if (CurrentSettings.Mode == AppMode.Game || !CurrentSettings.EnableAdaptiveEdgeSummon)
            return;

        var fgState = GetCurrentForegroundState();
        if (!FullscreenDetector.CanShowDock(CurrentSettings, fgState))
            return;

        var dock = _dockWindows.Values.FirstOrDefault();
        if (dock is null) return;

        dock.RelocateAdaptively(hit, CurrentSettings.AdaptiveFollowCursorPosition);
        bool topMost = FullscreenDetector.ShouldUseTopMost(CurrentSettings, fgState, wasExplicitlySummoned: true);
        dock.ShowDock(topMost, startAutoHideCountdown: true, initialGraceMs: 1400);
    }

    private void ForegroundPolicyTimer_Tick(object? sender, EventArgs e)
    {
        if (CurrentSettings.Mode == AppMode.Game)
        {
            HideAllDocksImmediate();
            return;
        }

        var fgState = GetCurrentForegroundState();
        bool allowed = FullscreenDetector.CanShowDock(CurrentSettings, fgState);

        if (!allowed)
        {
            foreach (var win in _dockWindows.Values)
            {
                if (win.IsCurrentlyShown)
                    win.HideDockImmediate();
            }
            return;
        }

        bool topMost = FullscreenDetector.ShouldUseTopMost(
            CurrentSettings,
            fgState,
            wasExplicitlySummoned: !IsEffectivelyPersistent);

        foreach (var win in _dockWindows.Values)
        {
            if (win.IsCurrentlyShown)
            {
                win.ApplyTopMostState(topMost);
            }
            else if (IsEffectivelyPersistent)
            {
                win.IsAutoHideEnabled = false;
                win.ShowDock(topMost, startAutoHideCountdown: false);
            }
        }
    }

    private void ShowAllDocksIfAllowed(bool wasExplicitlySummoned, int? initialGraceMs = null)
    {
        if (CurrentSettings.Mode == AppMode.Game) return;

        var fgState = GetCurrentForegroundState();
        if (!FullscreenDetector.CanShowDock(CurrentSettings, fgState))
            return;

        bool topMost = FullscreenDetector.ShouldUseTopMost(CurrentSettings, fgState, wasExplicitlySummoned);
        bool autoHide = !IsEffectivelyPersistent;

        foreach (var win in _dockWindows.Values)
        {
            win.IsAutoHideEnabled = autoHide;
            win.ShowDock(topMost, startAutoHideCountdown: autoHide, initialGraceMs: initialGraceMs);
        }
    }

    private void HideAllDocksImmediate()
    {
        foreach (var win in _dockWindows.Values)
        {
            win.HideDockImmediate();
        }
    }

    private ForegroundWindowState GetCurrentForegroundState()
    {
        var ownHandles = new List<IntPtr>(_dockWindows.Count + 3);
        foreach (var w in _dockWindows.Values)
        {
            ownHandles.Add(w.GetHandle());
        }
        if (_settingsWindow is not null)
            ownHandles.Add(new System.Windows.Interop.WindowInteropHelper(_settingsWindow).Handle);
        if (_quickSearchWindow is not null)
            ownHandles.Add(new System.Windows.Interop.WindowInteropHelper(_quickSearchWindow).Handle);
        if (_trayAppsPopup is not null)
            ownHandles.Add(new System.Windows.Interop.WindowInteropHelper(_trayAppsPopup).Handle);
        if (_systemFlyoutWindow is not null)
            ownHandles.Add(new System.Windows.Interop.WindowInteropHelper(_systemFlyoutWindow).Handle);

        return _fullscreenDetector.DetectCurrentState(ownHandles);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _foregroundPolicyTimer.Stop();
        _frequentRefreshTimer.Stop();
        _trayTelemetryTimer.Stop();
        _automationTimer.Stop();
        NativeTrayControl.Dispose();
        NativeTaskbarApps.Dispose();
        TriggerService.Dispose();
        _edgeHoverService.Dispose();
        _trayService.Dispose();

        foreach (var win in _dockWindows.Values)
        {
            try
            {
                win.AllowClose = true;
                win.HideDockImmediate();
                win.Close();
            }
            catch { }
        }
        _dockWindows.Clear();

        try { _quickSearchWindow?.Close(); } catch { }
        try { _trayAppsPopup?.Close(); } catch { }
        try { _systemFlyoutWindow?.Close(); } catch { }
        try { _settingsWindow?.Close(); } catch { }
    }
}
