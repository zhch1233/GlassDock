using System.IO;
using System.Windows;
using System.Windows.Threading;
using GlassDock.Models;
using GlassDock.Native;
using GlassDock.UI;
using Microsoft.Win32;

namespace GlassDock.Services;

/// <summary>
/// Central application orchestrator managing single/multi-dock windows, adaptive cursor-edge summoning,
/// Work/Game Mode transitions, fullscreen Z-order enforcement, frequent items, profiles, and system tray.
/// </summary>
public sealed class DockController : IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly IconService _iconService;
    private readonly FullscreenDetector _fullscreenDetector;
    private readonly EdgeHoverService _edgeHoverService;
    private readonly TrayIconService _trayService;
    private readonly ProfileLauncherService _profileLauncher;
    private readonly DispatcherTimer _foregroundPolicyTimer;
    private readonly DispatcherTimer _frequentRefreshTimer;

    private readonly Dictionary<string, DockWindow> _dockWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _runningProfiles = new(StringComparer.OrdinalIgnoreCase);
    private SettingsWindow? _settingsWindow;
    private List<FrequentItem> _cachedFrequentItems = [];
    private bool _activeSummonPersisting;
    private bool _disposed;

    public AppSettings CurrentSettings { get; private set; }
    public bool IsDisposed => _disposed;
    public ThemeService ThemeService { get; }
    public UpdateService UpdateService { get; }
    public GlobalTriggerService TriggerService { get; }
    public AutoStartService AutoStartService { get; }
    public StartupScannerService StartupScannerService { get; }
    public InstalledAppsScannerService InstalledAppsService { get; }
    public FrequentItemsService FrequentItemsService { get; }
    public ItemLauncherService LauncherService { get; }

    public bool IsAlwaysVisible =>
        CurrentSettings.AlwaysShowDock || CurrentSettings.SummonMode == SummonMode.AlwaysVisible;

    private bool IsEffectivelyPersistent => IsAlwaysVisible || _activeSummonPersisting;

    public DockController()
    {
        _settingsService = new SettingsService();
        ThemeService = new ThemeService();
        UpdateService = new UpdateService();
        _iconService = new IconService();
        _fullscreenDetector = new FullscreenDetector();
        _edgeHoverService = new EdgeHoverService();
        _trayService = new TrayIconService();
        TriggerService = new GlobalTriggerService();
        AutoStartService = new AutoStartService();
        StartupScannerService = new StartupScannerService();
        InstalledAppsService = new InstalledAppsScannerService();
        FrequentItemsService = new FrequentItemsService();
        LauncherService = new ItemLauncherService(FrequentItemsService);
        _profileLauncher = new ProfileLauncherService(LauncherService);

        CurrentSettings = _settingsService.Load();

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
            Application.Current?.Dispatcher.BeginInvoke(() => SwitchMode(mode));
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
        RebuildAndConfigureAllDocks();
        ApplyRuntimeServices();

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

        // Automatically run user-selected startup work profiles if launched at Windows logon (or configured for every launch)
        if (startedViaAutostart || CurrentSettings.RunStartupProfilesOnNormalLaunch)
        {
            _ = ExecuteAutoStartupProfilesAsync();
        }

        // Silent background update check against GitHub latest release (notifies only, never forces update)
        if (CurrentSettings.AutoCheckUpdatesOnStartup)
        {
            _ = CheckUpdatesSilentlyAsync();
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
            var dlg = new UI.Dialogs.FirstRunAutoStartDialog();
            bool? res = dlg.ShowDialog();
            bool allow = res == true && dlg.AllowAutoStart;

            CurrentSettings.HasPromptedAutoStart = true;
            CurrentSettings.AutoStartWithWindows = allow;
            _settingsService.Save(CurrentSettings);
            AutoStartService.SetEnabled(allow);
            _settingsWindow?.SyncExternalSettings(CurrentSettings);
        }
        catch
        {
            CurrentSettings.HasPromptedAutoStart = true;
            _settingsService.Save(CurrentSettings);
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
        var switched = CurrentSettings.SwitchToGlobalItemPreset(presetId);
        if (switched is null) return;

        ApplyUpdatedSettings(CurrentSettings, persist: true);
        _settingsWindow?.SyncExternalSettings(CurrentSettings);
    }

    /// <summary>
    /// Pure policy helper deciding whether global display preset switching is permitted in the current state.
    /// </summary>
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
            _settingsService.Save(CurrentSettings);
        }

        RebuildAndConfigureAllDocks();
        ApplyRuntimeServices();

        if (CurrentSettings.Mode == AppMode.Game)
        {
            HideAllDocksImmediate();
        }
        else if (IsAlwaysVisible)
        {
            ShowAllDocksIfAllowed(wasExplicitlySummoned: false);
        }
    }

    public void SwitchMode(AppMode mode)
    {
        if (_disposed || CurrentSettings.Mode == mode) return;
        CurrentSettings.Mode = mode;
        _settingsService.Save(CurrentSettings);

        ApplyRuntimeServices();
        _settingsWindow?.SyncExternalModeChange(mode);

        if (mode == AppMode.Game)
        {
            _activeSummonPersisting = false;
            HideAllDocksImmediate();
            _trayService.ShowBalloon("GlassDock 已切换至游戏模式", "所有工具栏已静默隐藏在托盘，不会以任何方式自由唤出。");
        }
        else
        {
            ShowAllDocksIfAllowed(wasExplicitlySummoned: true);
            _trayService.ShowBalloon("GlassDock 已切换至工作模式", "工具栏悬浮与唤出功能已恢复。");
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

        if (CurrentSettings.Mode == AppMode.Game)
        {
            _foregroundPolicyTimer.Stop();
            _frequentRefreshTimer.Stop();
        }
        else
        {
            if (!_foregroundPolicyTimer.IsEnabled)
                _foregroundPolicyTimer.Start();
            if (CurrentSettings.EnableFrequentItems && !_frequentRefreshTimer.IsEnabled)
                _frequentRefreshTimer.Start();
            else if (!CurrentSettings.EnableFrequentItems && _frequentRefreshTimer.IsEnabled)
                _frequentRefreshTimer.Stop();
        }
    }

    private void RebuildAndConfigureAllDocks()
    {
        var effectiveDocks = CurrentSettings.GetEffectiveDocks();
        var neededIds = effectiveDocks.Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Close docks that are no longer active
        foreach (var staleId in _dockWindows.Keys.Where(id => !neededIds.Contains(id)).ToList())
        {
            if (_dockWindows.Remove(staleId, out var staleWin))
            {
                staleWin.AllowClose = true;
                staleWin.HideDockImmediate();
                staleWin.Close();
            }
        }

        // Create or reconfigure active docks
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
        }
    }

    private DockWindow CreateDockWindow()
    {
        var win = new DockWindow(_iconService);

        win.ItemLaunchRequested += item =>
        {
            var (ok, proc, err) = LauncherService.Launch(item.Name, item.TargetPath, item.Arguments, item.WorkingDirectory, item.Kind);
            proc?.Dispose();
            if (!ok)
                _trayService.ShowBalloon("启动失败", $"{item.Name}: {err}");
            else
                _ = RefreshFrequentItemsAsync();
        };

        win.ItemRemoveRequested += (dockId, item) =>
        {
            RemoveItemFromDock(dockId, item);
        };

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
        win.EnterGameModeRequested += () => SwitchMode(AppMode.Game);
        win.ToggleAlwaysShowRequested += SetAlwaysShowDock;
        win.SwitchGlobalPresetRequested += SwitchGlobalItemPreset;
        win.CycleGlobalPresetRequested += step => CycleGlobalItemPreset(step, invokedFromTrigger: false);

        return win;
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

        // If adaptive mode is ON in single-dock mode, summon near whichever edge is closest to the cursor!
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

        // Use the primary dock window to adaptively appear at the cursor's current edge & monitor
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
        var ownHandles = new List<IntPtr>(_dockWindows.Count + 1);
        foreach (var w in _dockWindows.Values)
        {
            ownHandles.Add(w.GetHandle());
        }
        if (_settingsWindow is not null)
        {
            ownHandles.Add(new System.Windows.Interop.WindowInteropHelper(_settingsWindow).Handle);
        }
        return _fullscreenDetector.DetectCurrentState(ownHandles);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _foregroundPolicyTimer.Stop();
        _frequentRefreshTimer.Stop();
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

        try
        {
            _settingsWindow?.Close();
        }
        catch { }
    }
}
