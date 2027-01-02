using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using GlassDock.Models;
using GlassDock.Native;
using GlassDock.Services;
using GlassDock.UI.Dialogs;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace GlassDock.UI;

public partial class SettingsWindow : Window
{
    private readonly DockController _controller;
    private readonly bool _openUpdatesInitially;
    private AppSettings _draft;
    private DockThemeDefinition _editingTheme;
    private List<DockThemeDefinition> _availableThemes = [];
    private bool _isLoadingUi = true;
    private List<StartupAppInfo> _allScannedStartupApps = [];
    private List<FrequentItem> _cachedFrequentItems = [];
    private UpdateCheckResult? _latestUpdateResult;

    public SettingsWindow(DockController controller, bool openUpdatesInitially = false)
    {
        _controller = controller;
        _openUpdatesInitially = openUpdatesInitially;
        _draft = controller.CurrentSettings.Clone();
        _editingTheme = controller.ThemeService.ResolveActiveTheme(_draft);
        _isLoadingUi = true;
        InitializeComponent();
        LoadBrandIconsAndVersion();

        SourceInitialized += (_, _) => WindowBackdropHelper.ApplyModernSettingsBackdrop(this);
        Loaded += SettingsWindow_Loaded;
    }

    private void LoadBrandIconsAndVersion()
    {
        string ver = UpdateService.NormalizeVersionLabel(UpdateService.GetCurrentVersionString());
        SidebarVersionText.Text = $"Windows 原生工具栏 · {ver}";
        AboutCurrentVersionText.Text = ver;

        try
        {
            var uri = new Uri("pack://application:,,,/Assets/GlassDock.png", UriKind.Absolute);
            var bmp = new BitmapImage(uri);
            SidebarAppIcon.Source = bmp;
            AboutAppIcon.Source = bmp;
            Icon = bmp;
        }
        catch
        {
            // Fallback gracefully if asset not loaded.
        }
    }

    public void NavigateToUpdatesTab()
    {
        NavUpdates.IsChecked = true;
        _ = RunCheckForUpdatesAsync();
    }

    private async void SettingsWindow_Loaded(object sender, RoutedEventArgs e)
    {
        PopulateMonitors();
        _availableThemes = _controller.ThemeService.LoadAllThemes();
        LoadDraftIntoUi();
        if (_openUpdatesInitially)
        {
            NavigateToUpdatesTab();
        }
        await RefreshFrequentGridAsync();
        await RefreshStartupGridAsync();
    }

    public void SyncExternalModeChange(AppMode newMode)
    {
        _draft.Mode = newMode;
        _isLoadingUi = true;
        WorkModeRadio.IsChecked = newMode == AppMode.Work;
        GameModeRadio.IsChecked = newMode == AppMode.Game;
        UpdateModeBadges();
        _isLoadingUi = false;
    }

    public void SyncExternalSettings(AppSettings updated)
    {
        _draft = updated.Clone();
        _editingTheme = _controller.ThemeService.ResolveActiveTheme(_draft);
        LoadDraftIntoUi();
    }

    private void PopulateMonitors()
    {
        var monitors = EdgeHoverService.GetMonitors();
        PrimaryMonitorCombo.Items.Clear();
        DockMonitorCombo.Items.Clear();

        for (int i = 0; i < monitors.Count; i++)
        {
            var m = monitors[i];
            var tbEdge = m.DetectNativeTaskbarEdge();
            string tbNote = tbEdge.HasValue ? $" · 任务栏在{FormatEdgeName(tbEdge.Value)}" : " · 无固定任务栏";
            string label = $"显示器 {i + 1} ({m.Width}×{m.Height}{tbNote})";
            PrimaryMonitorCombo.Items.Add(new ComboBoxItem { Content = label, Tag = i });
            DockMonitorCombo.Items.Add(new ComboBoxItem { Content = label, Tag = i });
        }

        if (PrimaryMonitorCombo.Items.Count == 0)
        {
            PrimaryMonitorCombo.Items.Add(new ComboBoxItem { Content = "主显示器", Tag = 0 });
            DockMonitorCombo.Items.Add(new ComboBoxItem { Content = "主显示器", Tag = 0 });
        }
    }

    private void LoadDraftIntoUi()
    {
        _isLoadingUi = true;
        try
        {
            // Page 1: Visual Screen Map, Taskbar Avoidance, Always Visible & Theme Studio
            PrimaryMonitorCombo.SelectedIndex = Math.Clamp(_draft.MonitorIndex, 0, Math.Max(0, PrimaryMonitorCombo.Items.Count - 1));
            AvoidTaskbarCheck.IsChecked = _draft.AvoidNativeTaskbar;
            TaskbarGapSlider.Value = _draft.TaskbarExtraGapPx;
            TaskbarGapSlider.IsEnabled = _draft.AvoidNativeTaskbar;

            bool alwaysShown = _draft.AlwaysShowDock || _draft.SummonMode == SummonMode.AlwaysVisible;
            AlwaysShowDockCheck.IsChecked = alwaysShown;
            AlwaysShowDockCheckMirror.IsChecked = alwaysShown;

            AdaptiveEdgeCheck.IsChecked = _draft.EnableAdaptiveEdgeSummon;
            AdaptiveFollowCursorCheck.IsChecked = _draft.AdaptiveFollowCursorPosition;
            AdaptiveFollowCursorCheck.IsEnabled = _draft.EnableAdaptiveEdgeSummon;

            IconSizeSlider.Value = _draft.IconSize;
            DockScaleSlider.Value = _draft.DockScale;
            DockMinLengthSlider.Value = _draft.DockMinLengthPx;
            DockMaxWidthSlider.Value = _draft.DockMaxWidthPercent;
            DockCrossPaddingSlider.Value = _draft.DockCrossPaddingPx;
            OpacitySlider.Value = _draft.Opacity;
            EdgeOffsetSlider.Value = _draft.EdgeOffsetPx;
            ShowLabelsCheck.IsChecked = _draft.ShowLabels;
            HoverZoomCheck.IsChecked = _draft.EnableHoverZoom;
            FisheyeWaveCheck.IsChecked = _draft.EnableFisheyeWaveZoom;
            RunningIndicatorsCheck.IsChecked = _draft.ShowRunningIndicators;
            ActivateExistingCheck.IsChecked = _draft.ActivateExistingWindowOnClick;
            Win11AcrylicCheck.IsChecked = _draft.EnableWin11AcrylicBlur;
            ShowRunningAppsOnDockCheck.IsChecked = _draft.ShowRunningAppsOnDock;
            HideNativeTaskbarAppsCheck.IsChecked = _draft.HideRunningAppsFromNativeTaskbar;

            // Tray Integration & Native Windows Tray Hiding
            var tray = _draft.TrayIntegration;
            ShowTrayWidgetCheck.IsChecked = tray.ShowTrayWidgetOnDock;
            HideNativeTrayCheck.IsChecked = tray.HideNativeWindowsTray;
            SelectComboByTag(TrayWidgetPositionCombo, tray.Position.ToString());
            TrayShowAppsCheck.IsChecked = tray.ShowOverflowAppsButton;
            TrayShowInlineAppsCheck.IsChecked = tray.ShowInlineTrayAppIcons;
            TrayShowInlineAppsCheck.IsEnabled = tray.ShowOverflowAppsButton;
            TrayShowImeCheck.IsChecked = tray.ShowImeIndicator;
            TrayShowNetworkCheck.IsChecked = tray.ShowNetworkIcon;
            TrayShowVolumeCheck.IsChecked = tray.ShowVolumeControl;
            TrayShowBatteryCheck.IsChecked = tray.ShowBatteryStatus;
            TrayShowClockCheck.IsChecked = tray.ShowClockAndDate;
            TrayShowStatsCheck.IsChecked = tray.ShowCpuRamPill;

            LoadThemeIntoEditor(_editingTheme);
            RebuildThemeGallery();
            UpdateVisualScreenMap();
            UpdateLiveDockPreview();

            // Page 2: Multi-Dock
            EnableMultiDockCheck.IsChecked = _draft.EnableMultiDock;
            RefreshDockInstancesList(selectIndex: 0);

            // Page 3: Modes, Triggers & Auto-Start
            WorkModeRadio.IsChecked = _draft.Mode == AppMode.Work;
            GameModeRadio.IsChecked = _draft.Mode == AppMode.Game;
            UpdateModeBadges();

            AllowFloatNonFsCheck.IsChecked = _draft.AllowFloatAboveNonFullscreen;
            AllowFloatBorderlessCheck.IsChecked = _draft.AllowFloatAboveBorderlessFullscreen;
            AllowFloatBorderlessCheck.IsEnabled = _draft.AllowFloatAboveNonFullscreen;

            SummonEdgeRadio.IsChecked = _draft.SummonMode == SummonMode.EdgeHover;
            SummonActiveRadio.IsChecked = _draft.SummonMode == SummonMode.ActiveTrigger;
            SummonBothRadio.IsChecked = _draft.SummonMode == SummonMode.Both;
            SummonAlwaysRadio.IsChecked = _draft.SummonMode == SummonMode.AlwaysVisible;

            SelectComboByTag(TriggerTypeCombo, _draft.Trigger.TriggerType.ToString());
            DoubleTapMsSlider.Value = _draft.Trigger.DoubleTapIntervalMs;
            SelectComboByTag(MouseButtonCombo, _draft.Trigger.MouseButton.ToString());
            SelectComboByTag(MouseClickCountCombo, _draft.Trigger.MouseClickCount.ToString());
            MouseIntervalSlider.Value = _draft.Trigger.MouseClickIntervalMs;

            PersistOnActiveSummonCheck.IsChecked = _draft.PersistOnActiveSummon;
            EnableAlwaysShowTriggerCheck.IsChecked = _draft.EnableAlwaysShowTrigger;
            SelectComboByTag(AlwaysShowTriggerTypeCombo, _draft.AlwaysShowTrigger.TriggerType.ToString());
            AlwaysShowDoubleTapSlider.Value = _draft.AlwaysShowTrigger.DoubleTapIntervalMs;
            SelectComboByTag(AlwaysShowMouseButtonCombo, _draft.AlwaysShowTrigger.MouseButton.ToString());
            SelectComboByTag(AlwaysShowMouseCountCombo, _draft.AlwaysShowTrigger.MouseClickCount.ToString());
            AlwaysShowMouseIntervalSlider.Value = _draft.AlwaysShowTrigger.MouseClickIntervalMs;
            UpdateTriggerPanelsVisibility();

            EdgeThicknessSlider.Value = _draft.EdgeTriggerThicknessPx;
            EdgeDelaySlider.Value = _draft.EdgeHoverDelayMs;
            AutoHideDelaySlider.Value = _draft.AutoHideDelayMs;

            AutoStartCheck.IsChecked = _draft.AutoStartWithWindows || _controller.AutoStartService.IsEnabled();
            StartMinimizedCheck.IsChecked = _draft.StartMinimizedToTray;
            RunStartupProfilesOnNormalCheck.IsChecked = _draft.RunStartupProfilesOnNormalLaunch;
            AutoCheckUpdatesCheck.IsChecked = _draft.AutoCheckUpdatesOnStartup;

            // Spotlight Quick Search & Smart Automation
            EnableQuickSearchCheck.IsChecked = _draft.EnableQuickSearchTrigger;
            SelectComboByTag(QuickSearchTypeCombo, _draft.QuickSearchTrigger.TriggerType.ToString());
            QuickSearchTriggerPanel.IsEnabled = _draft.EnableQuickSearchTrigger;
            QuickSearchSummaryText.Text = _draft.QuickSearchTrigger.GetDisplayText();

            AutoGameModeCheck.IsChecked = _draft.EnableAutoGameMode;
            AutoGameFullscreenCheck.IsChecked = _draft.AutoGameModeOnExclusiveFullscreen;
            AutoGameFullscreenCheck.IsEnabled = _draft.EnableAutoGameMode;
            AutoGameProcessesBox.Text = string.Join(", ", _draft.AutoGameModeProcesses);
            AutoGameProcessesBox.IsEnabled = _draft.EnableAutoGameMode;

            ContextAutoPresetCheck.IsChecked = _draft.EnableContextAutoPreset;
            RefreshContextRulesUi();

            // Storage mode badge (Portable vs Standard)
            StorageModeText.Text = _controller.SettingsService.IsPortableMode
                ? $"当前存储模式：绿色便携模式 ({_controller.SettingsService.SettingsDirectory})"
                : $"当前存储模式：标准用户目录 ({_controller.SettingsService.SettingsDirectory}) · 在程序同目录新建 portable.flag 即可开启便携模式";

            RebuildStartupProfilesChecklist();
            UpdateTriggerConflictBanner();

            UpdateSliderLabels();

            // Page 4: Global Items & Multi-Preset Display Sets
            SelectComboByTag(PresetSwitchModeCombo, _draft.PresetSwitchMode.ToString());
            OnlySwitchWhenVisibleCheck.IsChecked = _draft.OnlySwitchPresetWhenDockVisible;
            SelectComboByTag(PresetSwitchTypeCombo, _draft.PresetSwitchTrigger.TriggerType.ToString());
            PresetSwitchDoubleTapSlider.Value = _draft.PresetSwitchTrigger.DoubleTapIntervalMs;
            SelectComboByTag(PresetSwitchMouseBtnCombo, _draft.PresetSwitchTrigger.MouseButton.ToString());
            SelectComboByTag(PresetSwitchMouseCountCombo, _draft.PresetSwitchTrigger.MouseClickCount.ToString());
            PresetSwitchMouseIntervalSlider.Value = _draft.PresetSwitchTrigger.MouseClickIntervalMs;
            UpdatePresetSwitchTriggerUi();
            RefreshGlobalPresetsCombo();
            RefreshGlobalItemsGrid();

            // Page 5: Frequent Items
            EnableFrequentCheck.IsChecked = _draft.EnableFrequentItems;
            FrequentMaxSlider.Value = _draft.FrequentMaxCount;
            FrequentMaxVal.Text = $"{_draft.FrequentMaxCount} 项";
            FreqAppsCheck.IsChecked = _draft.FrequentIncludeApps;
            FreqFoldersCheck.IsChecked = _draft.FrequentIncludeFolders;
            FreqFilesCheck.IsChecked = _draft.FrequentIncludeFiles;

            // Page 6: Launch Profiles
            RefreshProfilesList(selectIndex: 0);
        }
        finally
        {
            _isLoadingUi = false;
        }
    }

    private void LoadThemeIntoEditor(DockThemeDefinition theme)
    {
        ThemeNameBox.Text = theme.Name;
        GlassFillSlider.Value = theme.Background.FillOpacity;
        BorderOpacitySlider.Value = theme.Border.Opacity;
        BorderThicknessSlider.Value = theme.Border.Thickness;
        CornerRadiusSlider.Value = theme.Border.CornerRadius;
        ThemeAngleSlider.Value = theme.Background.GradientAngle;
        ThemeShadowEnabledCheck.IsChecked = theme.Shadow.Enabled;

        BgStartHexBox.Text = theme.Background.GradientStart;
        BgEndHexBox.Text = theme.Background.GradientEnd;
        BorderColorHexBox.Text = theme.Border.Color;
        TextColorHexBox.Text = theme.Elements.TextColor;

        UpdateColorSwatches();
    }

    private void UpdateColorSwatches()
    {
        BgStartSwatch.Background = new SolidColorBrush(ParseColor(_editingTheme.Background.GradientStart, Color.FromRgb(34, 38, 48)));
        BgEndSwatch.Background = new SolidColorBrush(ParseColor(_editingTheme.Background.GradientEnd, Color.FromRgb(22, 25, 33)));
        BorderColorSwatch.Background = new SolidColorBrush(ParseColor(_editingTheme.Border.Color, Colors.White));
        TextColorSwatch.Background = new SolidColorBrush(ParseColor(_editingTheme.Elements.TextColor, Colors.White));
    }

    private void UpdateVisualScreenMap()
    {
        var monitors = EdgeHoverService.GetMonitors();
        int monIdx = Math.Clamp(_draft.MonitorIndex, 0, Math.Max(0, monitors.Count - 1));
        DockPosition? taskbarEdge = monitors.Count > 0 ? monitors[monIdx].DetectNativeTaskbarEdge() : DockPosition.Bottom;

        VisualTaskbarBottom.Visibility = taskbarEdge == DockPosition.Bottom ? Visibility.Visible : Visibility.Collapsed;
        VisualTaskbarTop.Visibility = taskbarEdge == DockPosition.Top ? Visibility.Visible : Visibility.Collapsed;
        VisualTaskbarLeft.Visibility = taskbarEdge == DockPosition.Left ? Visibility.Visible : Visibility.Collapsed;
        VisualTaskbarRight.Visibility = taskbarEdge == DockPosition.Right ? Visibility.Visible : Visibility.Collapsed;

        bool avoid = _draft.AvoidNativeTaskbar;
        MapEdgeBottom.Margin = new Thickness(0, 0, 0, (avoid && taskbarEdge == DockPosition.Bottom) ? 22 : 6);
        MapEdgeTop.Margin = new Thickness(0, (avoid && taskbarEdge == DockPosition.Top) ? 22 : 6, 0, 0);
        MapEdgeLeft.Margin = new Thickness((avoid && taskbarEdge == DockPosition.Left) ? 28 : 6, 0, 0, 0);
        MapEdgeRight.Margin = new Thickness(0, 0, (avoid && taskbarEdge == DockPosition.Right) ? 28 : 6, 0);

        HighlightMapEdge(MapEdgeTop, _draft.Position == DockPosition.Top);
        HighlightMapEdge(MapEdgeBottom, _draft.Position == DockPosition.Bottom);
        HighlightMapEdge(MapEdgeLeft, _draft.Position == DockPosition.Left);
        HighlightMapEdge(MapEdgeRight, _draft.Position == DockPosition.Right);

        string tbDesc = taskbarEdge.HasValue ? $"原生任务栏：{FormatEdgeName(taskbarEdge.Value)}" : "原生任务栏：自动隐藏/未占用";
        VisualMonitorInfoText.Text = $"{tbDesc} · 停靠：{FormatEdgeName(_draft.Position)}";
    }

    private static void HighlightMapEdge(Border pad, bool isSelected)
    {
        pad.Background = isSelected
            ? new SolidColorBrush(Color.FromArgb(185, 77, 163, 255))
            : new SolidColorBrush(Color.FromArgb(95, 28, 34, 48));
        pad.BorderBrush = isSelected
            ? new SolidColorBrush(Colors.White)
            : new SolidColorBrush(Color.FromArgb(110, 255, 255, 255));
        pad.BorderThickness = new Thickness(isSelected ? 1.5 : 1.0);
    }

    private void UpdateLiveDockPreview()
    {
        var t = _editingTheme;
        byte fillAlpha = (byte)Math.Clamp((int)Math.Round(t.Background.FillOpacity * 255), 10, 250);
        var cStart = ParseColor(t.Background.GradientStart, Color.FromRgb(34, 38, 48));
        var cEnd = ParseColor(t.Background.GradientEnd, Color.FromRgb(22, 25, 33));
        PreviewGlassCapsule.Background = new LinearGradientBrush(
            Color.FromArgb(fillAlpha, cStart.R, cStart.G, cStart.B),
            Color.FromArgb((byte)Math.Max(8, fillAlpha - 14), cEnd.R, cEnd.G, cEnd.B),
            t.Background.GradientAngle);

        byte bAlpha = (byte)Math.Clamp((int)Math.Round(t.Border.Opacity * 255), 0, 255);
        var bCol = ParseColor(t.Border.Color, Colors.White);
        PreviewGlassCapsule.BorderBrush = new SolidColorBrush(Color.FromArgb(bAlpha, bCol.R, bCol.G, bCol.B));
        PreviewGlassCapsule.BorderThickness = new Thickness(t.Border.Thickness);
        PreviewGlassCapsule.CornerRadius = new CornerRadius(t.Border.CornerRadius);
        PreviewGlassCapsule.Opacity = _draft.Opacity;

        if (t.Shadow.Enabled)
        {
            PreviewGlassCapsule.Effect = new DropShadowEffect
            {
                Color = ParseColor(t.Shadow.Color, Colors.Black),
                BlurRadius = t.Shadow.BlurRadius,
                ShadowDepth = t.Shadow.Depth,
                Opacity = t.Shadow.Opacity,
                Direction = 270
            };
        }
        else
        {
            PreviewGlassCapsule.Effect = null;
        }

        var textBrush = new SolidColorBrush(ParseColor(t.Elements.TextColor, Colors.White));
        PreviewProfileText.Foreground = textBrush;
        PreviewUtilityIcons.Foreground = textBrush;

        var hoverCol = ParseColor(t.Elements.HoverBackground, Colors.White);
        byte hAlpha = (byte)Math.Clamp((int)Math.Round(t.Elements.HoverOpacity * 255), 10, 180);
        PreviewTile1.Background = new SolidColorBrush(Color.FromArgb(hAlpha, hoverCol.R, hoverCol.G, hoverCol.B));
        PreviewTile1.CornerRadius = new CornerRadius(t.Elements.IconTileCornerRadius);
        PreviewTile2.CornerRadius = new CornerRadius(t.Elements.IconTileCornerRadius);
        PreviewTile3.CornerRadius = new CornerRadius(t.Elements.IconTileCornerRadius);

        var divCol = ParseColor(t.Elements.DividerColor, Colors.White);
        byte dAlpha = (byte)Math.Clamp((int)Math.Round(t.Elements.DividerOpacity * 255), 10, 255);
        PreviewDivider.Background = new SolidColorBrush(Color.FromArgb(dAlpha, divCol.R, divCol.G, divCol.B));
    }

    private void RebuildThemeGallery()
    {
        ThemePresetsGallery.Children.Clear();
        foreach (var preset in _availableThemes)
        {
            bool isSelected = string.Equals(_draft.ActiveThemeId, preset.Id, StringComparison.OrdinalIgnoreCase);

            var cStart = ParseColor(preset.Background.GradientStart, Color.FromRgb(34, 38, 48));
            var cEnd = ParseColor(preset.Background.GradientEnd, Color.FromRgb(22, 25, 33));
            var bCol = ParseColor(preset.Border.Color, Colors.White);
            var tCol = ParseColor(preset.Elements.TextColor, Colors.White);

            var miniCapsule = new Border
            {
                Height = 26,
                CornerRadius = new CornerRadius(Math.Min(10, preset.Border.CornerRadius / 2.0)),
                BorderThickness = new Thickness(Math.Max(0.8, preset.Border.Thickness)),
                BorderBrush = new SolidColorBrush(Color.FromArgb((byte)Math.Clamp((int)(preset.Border.Opacity * 255), 40, 255), bCol.R, bCol.G, bCol.B)),
                Background = new LinearGradientBrush(
                    Color.FromArgb((byte)Math.Clamp((int)(preset.Background.FillOpacity * 255), 60, 240), cStart.R, cStart.G, cStart.B),
                    Color.FromArgb((byte)Math.Clamp((int)(preset.Background.FillOpacity * 230), 50, 230), cEnd.R, cEnd.G, cEnd.B),
                    preset.Background.GradientAngle),
                Margin = new Thickness(0, 0, 0, 6),
                Child = new TextBlock
                {
                    Text = "●  ●  ●  |",
                    Foreground = new SolidColorBrush(tCol),
                    FontSize = 10,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            var cardBody = new StackPanel();
            cardBody.Children.Add(miniCapsule);
            cardBody.Children.Add(new TextBlock
            {
                Text = preset.Name,
                FontSize = 11.5,
                FontWeight = isSelected ? FontWeights.Bold : FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Colors.White),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            cardBody.Children.Add(new TextBlock
            {
                Text = preset.IsBuiltIn ? "官方预设" : "自定义主题",
                FontSize = 10,
                Foreground = new SolidColorBrush(isSelected ? Color.FromRgb(122, 192, 255) : Color.FromRgb(155, 166, 190))
            });

            var card = new Border
            {
                Width = 148,
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 8, 8),
                CornerRadius = new CornerRadius(10),
                Cursor = Cursors.Hand,
                Background = new SolidColorBrush(isSelected ? Color.FromRgb(30, 46, 72) : Color.FromRgb(22, 27, 38)),
                BorderBrush = new SolidColorBrush(isSelected ? Color.FromRgb(77, 163, 255) : Color.FromRgb(46, 55, 75)),
                BorderThickness = new Thickness(isSelected ? 1.5 : 1),
                ToolTip = preset.Description,
                Child = cardBody
            };

            var capturedPreset = preset;
            card.MouseLeftButtonUp += (_, _) => SelectThemePreset(capturedPreset);
            ThemePresetsGallery.Children.Add(card);
        }
    }

    private void SelectThemePreset(DockThemeDefinition preset)
    {
        _draft.ActiveThemeId = preset.Id;
        _draft.CustomTheme = null;
        _editingTheme = preset.Clone();
        _editingTheme.Normalize();

        bool prev = _isLoadingUi;
        _isLoadingUi = true;
        LoadThemeIntoEditor(_editingTheme);
        UpdateSliderLabels();
        UpdateLiveDockPreview();
        RebuildThemeGallery();
        _isLoadingUi = prev;

        ApplyDraftLive(persist: true);
    }

    private void RebuildStartupProfilesChecklist()
    {
        StartupProfilesChecklistPanel.Children.Clear();
        if (_draft.LaunchProfiles.Count == 0)
        {
            StartupProfilesChecklistPanel.Children.Add(new TextBlock
            {
                Text = "（暂无已保存工作方案，请前往【多方案有序启动】页创建）",
                Foreground = new SolidColorBrush(Color.FromRgb(155, 166, 190)),
                FontSize = 12
            });
            return;
        }

        foreach (var profile in _draft.LaunchProfiles)
        {
            var captured = profile;
            var cb = new CheckBox
            {
                Content = $"{profile.Name}（{profile.Items.Count} 项 · 延迟 {profile.StartupDelaySeconds} 秒）",
                IsChecked = profile.AutoLaunchOnStartup,
                Margin = new Thickness(0, 3, 0, 3)
            };
            cb.Checked += (_, _) =>
            {
                if (_isLoadingUi) return;
                captured.AutoLaunchOnStartup = true;
                ProfilesList.Items.Refresh();
                if (SelectedProfile == captured) ProfileAutoLaunchCheck.IsChecked = true;
                ApplyDraftLive();
            };
            cb.Unchecked += (_, _) =>
            {
                if (_isLoadingUi) return;
                captured.AutoLaunchOnStartup = false;
                ProfilesList.Items.Refresh();
                if (SelectedProfile == captured) ProfileAutoLaunchCheck.IsChecked = false;
                ApplyDraftLive();
            };
            StartupProfilesChecklistPanel.Children.Add(cb);
        }
    }

    private void UpdateModeBadges()
    {
        bool isGame = _draft.Mode == AppMode.Game;
        ModeStatusBadgeText.Text = isGame ? "● 当前：游戏模式 (托盘静默)" : "● 当前：工作模式";
        ModeStatusBadgeText.Foreground = isGame
            ? new SolidColorBrush(Color.FromRgb(245, 198, 102))
            : new SolidColorBrush(Color.FromRgb(142, 197, 255));
        ModeStatusBadge.Background = isGame
            ? new SolidColorBrush(Color.FromRgb(54, 41, 24))
            : new SolidColorBrush(Color.FromRgb(28, 44, 69));
        ModeStatusBadge.BorderBrush = isGame
            ? new SolidColorBrush(Color.FromRgb(166, 124, 52))
            : new SolidColorBrush(Color.FromRgb(55, 102, 163));

        WorkModeCard.BorderBrush = !isGame
            ? new SolidColorBrush(Color.FromRgb(77, 163, 255))
            : new SolidColorBrush(Color.FromRgb(46, 55, 75));
        GameModeCard.BorderBrush = isGame
            ? new SolidColorBrush(Color.FromRgb(245, 183, 66))
            : new SolidColorBrush(Color.FromRgb(46, 55, 75));
    }

    private void UpdateSliderLabels()
    {
        IconSizeVal.Text = $"{(int)Math.Round(IconSizeSlider.Value)} px";
        DockScaleVal.Text = $"{(int)Math.Round(DockScaleSlider.Value * 100)}%";
        int minLen = (int)Math.Round(DockMinLengthSlider.Value);
        DockMinLengthVal.Text = minLen <= 0 ? "自动" : $"{minLen} px";
        DockMaxWidthVal.Text = $"{(int)Math.Round(DockMaxWidthSlider.Value)}%";
        int crossPad = (int)Math.Round(DockCrossPaddingSlider.Value);
        DockCrossPaddingVal.Text = crossPad > 0 ? $"+{crossPad} px" : $"{crossPad} px";
        OpacityVal.Text = $"{(int)Math.Round(OpacitySlider.Value * 100)}%";
        GlassFillVal.Text = $"{(int)Math.Round(GlassFillSlider.Value * 100)}%";
        BorderOpacityVal.Text = $"{(int)Math.Round(BorderOpacitySlider.Value * 100)}%";
        BorderThicknessVal.Text = $"{BorderThicknessSlider.Value:0.0} px";
        CornerRadiusVal.Text = $"{(int)Math.Round(CornerRadiusSlider.Value)} px";
        EdgeOffsetVal.Text = $"{(int)Math.Round(EdgeOffsetSlider.Value)} px";
        TaskbarGapVal.Text = $"{(int)Math.Round(TaskbarGapSlider.Value)} px";

        EdgeThicknessVal.Text = $"{(int)Math.Round(EdgeThicknessSlider.Value)} px";
        EdgeDelayVal.Text = $"{(int)Math.Round(EdgeDelaySlider.Value)} ms";
        AutoHideDelayVal.Text = $"{(int)Math.Round(AutoHideDelaySlider.Value)} ms";
        DoubleTapMsVal.Text = $"{(int)Math.Round(DoubleTapMsSlider.Value)} ms";
        MouseIntervalLabel.Text = $"连点判定窗口: {(int)Math.Round(MouseIntervalSlider.Value)} ms";
        AlwaysShowDoubleTapVal.Text = $"{(int)Math.Round(AlwaysShowDoubleTapSlider.Value)} ms";
        AlwaysShowMouseIntervalLabel.Text = $"连点判定窗口: {(int)Math.Round(AlwaysShowMouseIntervalSlider.Value)} ms";
        PresetSwitchDoubleTapVal.Text = $"{(int)Math.Round(PresetSwitchDoubleTapSlider.Value)} ms";
        PresetSwitchMouseIntervalLabel.Text = $"窗口: {(int)Math.Round(PresetSwitchMouseIntervalSlider.Value)} ms";
    }

    private void UpdateTriggerPanelsVisibility()
    {
        var type = _draft.Trigger.TriggerType;
        DoubleTapOptionsPanel.Visibility = type == ActiveTriggerType.KeyDoubleTap ? Visibility.Visible : Visibility.Collapsed;
        MouseTriggerOptionsPanel.Visibility = type == ActiveTriggerType.MouseMultiClick ? Visibility.Visible : Visibility.Collapsed;
        CaptureHotkeyButton.Visibility = type == ActiveTriggerType.MouseMultiClick ? Visibility.Collapsed : Visibility.Visible;
        TriggerSummaryText.Text = _draft.Trigger.GetDisplayText();

        AlwaysShowTriggerConfigPanel.IsEnabled = _draft.EnableAlwaysShowTrigger;
        var aType = _draft.AlwaysShowTrigger.TriggerType;
        AlwaysShowDoubleTapPanel.Visibility = aType == ActiveTriggerType.KeyDoubleTap ? Visibility.Visible : Visibility.Collapsed;
        AlwaysShowMousePanel.Visibility = aType == ActiveTriggerType.MouseMultiClick ? Visibility.Visible : Visibility.Collapsed;
        CaptureAlwaysShowHotkeyButton.Visibility = aType == ActiveTriggerType.MouseMultiClick ? Visibility.Collapsed : Visibility.Visible;
        AlwaysShowTriggerSummaryText.Text = _draft.AlwaysShowTrigger.GetDisplayText();
    }

    private void ApplyDraftLive(bool persist = true)
    {
        if (_isLoadingUi) return;

        if (PrimaryMonitorCombo.SelectedItem is ComboBoxItem pm && pm.Tag is int mIdx)
            _draft.MonitorIndex = mIdx;

        _draft.AvoidNativeTaskbar = AvoidTaskbarCheck.IsChecked == true;
        _draft.TaskbarExtraGapPx = (int)Math.Round(TaskbarGapSlider.Value);
        TaskbarGapSlider.IsEnabled = _draft.AvoidNativeTaskbar;

        _draft.EnableAdaptiveEdgeSummon = AdaptiveEdgeCheck.IsChecked == true;
        _draft.AdaptiveFollowCursorPosition = AdaptiveFollowCursorCheck.IsChecked == true;
        AdaptiveFollowCursorCheck.IsEnabled = _draft.EnableAdaptiveEdgeSummon;

        _draft.IconSize = Math.Round(IconSizeSlider.Value);
        _draft.DockScale = Math.Round(DockScaleSlider.Value, 2);
        _draft.DockMinLengthPx = (int)Math.Round(DockMinLengthSlider.Value);
        _draft.DockMaxWidthPercent = (int)Math.Round(DockMaxWidthSlider.Value);
        _draft.DockCrossPaddingPx = (int)Math.Round(DockCrossPaddingSlider.Value);
        _draft.Opacity = Math.Round(OpacitySlider.Value, 2);
        _draft.GlassFillOpacity = Math.Round(_editingTheme.Background.FillOpacity, 2);
        _draft.BorderOpacity = Math.Round(_editingTheme.Border.Opacity, 2);
        _draft.CornerRadius = Math.Round(_editingTheme.Border.CornerRadius);
        _draft.EdgeOffsetPx = (int)Math.Round(EdgeOffsetSlider.Value);

        if (!_draft.EnableMultiDock && _draft.Docks.Count > 0)
        {
            _draft.Docks[0].Position = _draft.Position;
            _draft.Docks[0].MonitorIndex = _draft.MonitorIndex;
            _draft.Docks[0].EdgeOffsetPx = _draft.EdgeOffsetPx;
        }

        _draft.ShowLabels = ShowLabelsCheck.IsChecked == true;
        _draft.EnableHoverZoom = HoverZoomCheck.IsChecked == true;
        _draft.EnableFisheyeWaveZoom = FisheyeWaveCheck.IsChecked == true;
        _draft.ShowRunningIndicators = RunningIndicatorsCheck.IsChecked == true;
        _draft.ActivateExistingWindowOnClick = ActivateExistingCheck.IsChecked == true;
        _draft.EnableWin11AcrylicBlur = Win11AcrylicCheck.IsChecked == true;
        _draft.ShowRunningAppsOnDock = ShowRunningAppsOnDockCheck.IsChecked == true;
        _draft.HideRunningAppsFromNativeTaskbar = HideNativeTaskbarAppsCheck.IsChecked == true;

        // Tray Integration & Native Tray Hide
        _draft.TrayIntegration.ShowTrayWidgetOnDock = ShowTrayWidgetCheck.IsChecked == true;
        _draft.TrayIntegration.HideNativeWindowsTray = HideNativeTrayCheck.IsChecked == true;
        if (TrayWidgetPositionCombo.SelectedItem is ComboBoxItem tp &&
            Enum.TryParse<DockTrayWidgetPosition>(tp.Tag?.ToString(), out var trayPos))
        {
            _draft.TrayIntegration.Position = trayPos;
        }
        _draft.TrayIntegration.ShowOverflowAppsButton = TrayShowAppsCheck.IsChecked == true;
        _draft.TrayIntegration.ShowInlineTrayAppIcons = TrayShowInlineAppsCheck.IsChecked == true;
        TrayShowInlineAppsCheck.IsEnabled = _draft.TrayIntegration.ShowOverflowAppsButton;
        _draft.TrayIntegration.ShowImeIndicator = TrayShowImeCheck.IsChecked == true;
        _draft.TrayIntegration.ShowNetworkIcon = TrayShowNetworkCheck.IsChecked == true;
        _draft.TrayIntegration.ShowVolumeControl = TrayShowVolumeCheck.IsChecked == true;
        _draft.TrayIntegration.ShowBatteryStatus = TrayShowBatteryCheck.IsChecked == true;
        _draft.TrayIntegration.ShowClockAndDate = TrayShowClockCheck.IsChecked == true;
        _draft.TrayIntegration.ShowCpuRamPill = TrayShowStatsCheck.IsChecked == true;

        // Smart Automation
        _draft.EnableQuickSearchTrigger = EnableQuickSearchCheck.IsChecked == true;
        _draft.EnableAutoGameMode = AutoGameModeCheck.IsChecked == true;
        _draft.AutoGameModeOnExclusiveFullscreen = AutoGameFullscreenCheck.IsChecked == true;
        AutoGameFullscreenCheck.IsEnabled = _draft.EnableAutoGameMode;
        AutoGameProcessesBox.IsEnabled = _draft.EnableAutoGameMode;
        _draft.EnableContextAutoPreset = ContextAutoPresetCheck.IsChecked == true;

        _draft.EnableMultiDock = EnableMultiDockCheck.IsChecked == true;

        _draft.Mode = GameModeRadio.IsChecked == true ? AppMode.Game : AppMode.Work;
        _draft.AllowFloatAboveNonFullscreen = AllowFloatNonFsCheck.IsChecked == true;
        _draft.AllowFloatAboveBorderlessFullscreen = AllowFloatBorderlessCheck.IsChecked == true;
        AllowFloatBorderlessCheck.IsEnabled = _draft.AllowFloatAboveNonFullscreen;

        if (SummonEdgeRadio.IsChecked == true)
        {
            _draft.SummonMode = SummonMode.EdgeHover;
            SyncAlwaysShowVisualOnly(false);
        }
        else if (SummonActiveRadio.IsChecked == true)
        {
            _draft.SummonMode = SummonMode.ActiveTrigger;
            SyncAlwaysShowVisualOnly(false);
        }
        else if (SummonAlwaysRadio.IsChecked == true)
        {
            _draft.SummonMode = SummonMode.AlwaysVisible;
            SyncAlwaysShowVisualOnly(true);
        }
        else
        {
            _draft.SummonMode = SummonMode.Both;
            SyncAlwaysShowVisualOnly(false);
        }

        _draft.EdgeTriggerThicknessPx = (int)Math.Round(EdgeThicknessSlider.Value);
        _draft.EdgeHoverDelayMs = (int)Math.Round(EdgeDelaySlider.Value);
        _draft.AutoHideDelayMs = (int)Math.Round(AutoHideDelaySlider.Value);
        _draft.PersistOnActiveSummon = PersistOnActiveSummonCheck.IsChecked == true;
        _draft.EnableAlwaysShowTrigger = EnableAlwaysShowTriggerCheck.IsChecked == true;
        _draft.OnlySwitchPresetWhenDockVisible = OnlySwitchWhenVisibleCheck.IsChecked == true;
        _draft.EnablePresetSwitchTrigger = _draft.IsPresetSwitchHotkeyEnabled();
        _draft.StartMinimizedToTray = StartMinimizedCheck.IsChecked == true;
        _draft.RunStartupProfilesOnNormalLaunch = RunStartupProfilesOnNormalCheck.IsChecked == true;
        _draft.AutoCheckUpdatesOnStartup = AutoCheckUpdatesCheck.IsChecked == true;

        _draft.EnableFrequentItems = EnableFrequentCheck.IsChecked == true;
        _draft.FrequentMaxCount = (int)Math.Round(FrequentMaxSlider.Value);
        _draft.FrequentIncludeApps = FreqAppsCheck.IsChecked == true;
        _draft.FrequentIncludeFolders = FreqFoldersCheck.IsChecked == true;
        _draft.FrequentIncludeFiles = FreqFilesCheck.IsChecked == true;

        UpdateModeBadges();
        UpdateSliderLabels();
        UpdateVisualScreenMap();
        UpdateLiveDockPreview();
        UpdateTriggerPanelsVisibility();
        UpdateTriggerConflictBanner();

        _controller.ApplyUpdatedSettings(_draft.Clone(), persist);
        if (persist)
        {
            SaveStatusText.Text = $"✓ 已自动保存 ({DateTime.Now:HH:mm:ss})";
        }
    }

    // ==================== VISUAL SCREEN MAP CLICKS ====================
    private void MapEdgeTop_Click(object sender, MouseButtonEventArgs e) => SetPrimaryPosition(DockPosition.Top);
    private void MapEdgeBottom_Click(object sender, MouseButtonEventArgs e) => SetPrimaryPosition(DockPosition.Bottom);
    private void MapEdgeLeft_Click(object sender, MouseButtonEventArgs e) => SetPrimaryPosition(DockPosition.Left);
    private void MapEdgeRight_Click(object sender, MouseButtonEventArgs e) => SetPrimaryPosition(DockPosition.Right);

    private void SetPrimaryPosition(DockPosition pos)
    {
        _draft.Position = pos;
        UpdateVisualScreenMap();
        ApplyDraftLive(persist: true);
    }

    private void AlwaysShowDockCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi) return;
        bool on = AlwaysShowDockCheck.IsChecked == true;
        SyncAlwaysShowToggles(on);
    }

    private void AlwaysShowDockMirror_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi) return;
        bool on = AlwaysShowDockCheckMirror.IsChecked == true;
        SyncAlwaysShowToggles(on);
    }

    private void SyncAlwaysShowVisualOnly(bool alwaysOn)
    {
        _draft.AlwaysShowDock = alwaysOn;
        bool prev = _isLoadingUi;
        _isLoadingUi = true;
        AlwaysShowDockCheck.IsChecked = alwaysOn;
        AlwaysShowDockCheckMirror.IsChecked = alwaysOn;
        _isLoadingUi = prev;
    }

    private void SyncAlwaysShowToggles(bool alwaysOn)
    {
        _draft.AlwaysShowDock = alwaysOn;
        bool prev = _isLoadingUi;
        _isLoadingUi = true;
        AlwaysShowDockCheck.IsChecked = alwaysOn;
        AlwaysShowDockCheckMirror.IsChecked = alwaysOn;
        if (alwaysOn)
        {
            SummonAlwaysRadio.IsChecked = true;
        }
        else if (SummonAlwaysRadio.IsChecked == true)
        {
            SummonBothRadio.IsChecked = true;
            _draft.SummonMode = SummonMode.Both;
        }
        _isLoadingUi = prev;
        ApplyDraftLive(persist: true);
    }

    // ==================== STANDARDIZED THEME STUDIO ====================
    private void ThemeParam_Changed(object sender, EventArgs e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        _editingTheme.Background.FillOpacity = Math.Round(GlassFillSlider.Value, 2);
        _editingTheme.Background.GradientAngle = Math.Round(ThemeAngleSlider.Value);
        _editingTheme.Border.Opacity = Math.Round(BorderOpacitySlider.Value, 2);
        _editingTheme.Border.Thickness = Math.Round(BorderThicknessSlider.Value, 1);
        _editingTheme.Border.CornerRadius = Math.Round(CornerRadiusSlider.Value);
        _editingTheme.Shadow.Enabled = ThemeShadowEnabledCheck.IsChecked == true;

        _draft.CustomTheme = _editingTheme.Clone();
        UpdateSliderLabels();
        UpdateLiveDockPreview();
        ApplyDraftLive(persist: true);
    }

    private void ThemeMetaText_Changed(object sender, TextChangedEventArgs e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        _editingTheme.Name = string.IsNullOrWhiteSpace(ThemeNameBox.Text) ? "自定义主题" : ThemeNameBox.Text.Trim();
        _draft.CustomTheme = _editingTheme.Clone();
    }

    private void ThemeColorHex_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        _editingTheme.Background.GradientStart = DockThemeDefinition.NormalizeHexColor(BgStartHexBox.Text, _editingTheme.Background.GradientStart);
        _editingTheme.Background.GradientEnd = DockThemeDefinition.NormalizeHexColor(BgEndHexBox.Text, _editingTheme.Background.GradientEnd);
        _editingTheme.Border.Color = DockThemeDefinition.NormalizeHexColor(BorderColorHexBox.Text, _editingTheme.Border.Color);
        _editingTheme.Elements.TextColor = DockThemeDefinition.NormalizeHexColor(TextColorHexBox.Text, _editingTheme.Elements.TextColor);

        BgStartHexBox.Text = _editingTheme.Background.GradientStart;
        BgEndHexBox.Text = _editingTheme.Background.GradientEnd;
        BorderColorHexBox.Text = _editingTheme.Border.Color;
        TextColorHexBox.Text = _editingTheme.Elements.TextColor;

        _draft.CustomTheme = _editingTheme.Clone();
        UpdateColorSwatches();
        UpdateLiveDockPreview();
        ApplyDraftLive(persist: true);
    }

    private void PickBgStartColor_Click(object sender, MouseButtonEventArgs e) => PickColorFor(c => { _editingTheme.Background.GradientStart = c; BgStartHexBox.Text = c; }, _editingTheme.Background.GradientStart);
    private void PickBgEndColor_Click(object sender, MouseButtonEventArgs e) => PickColorFor(c => { _editingTheme.Background.GradientEnd = c; BgEndHexBox.Text = c; }, _editingTheme.Background.GradientEnd);
    private void PickBorderColor_Click(object sender, MouseButtonEventArgs e) => PickColorFor(c => { _editingTheme.Border.Color = c; BorderColorHexBox.Text = c; }, _editingTheme.Border.Color);
    private void PickTextColor_Click(object sender, MouseButtonEventArgs e) => PickColorFor(c => { _editingTheme.Elements.TextColor = c; TextColorHexBox.Text = c; }, _editingTheme.Elements.TextColor);

    private void PickColorFor(Action<string> applyHex, string currentHex)
    {
        var current = ParseColor(currentHex, Colors.White);
        using var dlg = new Forms.ColorDialog
        {
            FullOpen = true,
            Color = System.Drawing.Color.FromArgb(current.R, current.G, current.B)
        };
        if (dlg.ShowDialog() == Forms.DialogResult.OK)
        {
            string hex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
            applyHex(hex);
            _draft.CustomTheme = _editingTheme.Clone();
            UpdateColorSwatches();
            UpdateLiveDockPreview();
            ApplyDraftLive(persist: true);
        }
    }

    private void SaveCustomTheme_Click(object sender, RoutedEventArgs e)
    {
        var toSave = _editingTheme.Clone();
        toSave.Name = string.IsNullOrWhiteSpace(ThemeNameBox.Text) ? "我的自定义主题" : ThemeNameBox.Text.Trim();
        if (toSave.IsBuiltIn || DockThemeDefinition.CreateBuiltInPresets().Any(p => p.Id.Equals(toSave.Id, StringComparison.OrdinalIgnoreCase)))
        {
            toSave.Id = "custom-" + DateTime.Now.ToString("yyyyMMddHHmmss");
        }
        toSave.IsBuiltIn = false;
        string savedPath = _controller.ThemeService.SaveUserTheme(toSave);

        _availableThemes = _controller.ThemeService.LoadAllThemes();
        _draft.ActiveThemeId = toSave.Id;
        _draft.CustomTheme = null;
        _editingTheme = toSave.Clone();
        RebuildThemeGallery();
        ApplyDraftLive(persist: true);
        SaveStatusText.Text = $"✓ 已保存主题: {toSave.Name}";
        MessageBox.Show(this, $"自定义主题已保存至：\n{savedPath}", "主题保存成功", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ImportTheme_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "导入 GlassDock 标准化主题文件 (.gtheme.json)",
            Filter = "GlassDock 主题文件 (*.gtheme.json;*.json)|*.gtheme.json;*.json"
        };
        if (dlg.ShowDialog(this) == true)
        {
            var imported = _controller.ThemeService.ImportThemeFile(dlg.FileName);
            if (imported is null)
            {
                MessageBox.Show(this, "主题文件格式无效，请检查是否符合 GlassDock .gtheme.json 规范。", "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _availableThemes = _controller.ThemeService.LoadAllThemes();
            SelectThemePreset(imported);
            SaveStatusText.Text = $"✓ 已导入主题: {imported.Name}";
        }
    }

    private void ExportTheme_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "导出 GlassDock 标准化主题文件 (.gtheme.json)",
            Filter = "GlassDock 主题文件 (*.gtheme.json)|*.gtheme.json",
            FileName = $"{_editingTheme.Id}.gtheme.json"
        };
        if (dlg.ShowDialog(this) == true)
        {
            _controller.ThemeService.ExportThemeFile(_editingTheme, dlg.FileName);
            SaveStatusText.Text = "✓ 已导出 .gtheme.json";
        }
    }

    // ==================== NAVIGATION ====================
    private void NavTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;

        PageAppearance.Visibility = NavAppearance.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageMultiDock.Visibility = NavMultiDock.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageModes.Visibility = NavModes.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageItems.Visibility = NavItems.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageFrequent.Visibility = NavFrequent.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageProfiles.Visibility = NavProfiles.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageStartup.Visibility = NavStartup.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageUpdates.Visibility = NavUpdates.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LiveSetting_Changed(object sender, RoutedEventArgs e) => ApplyDraftLive();

    private void LiveSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        ApplyDraftLive();
    }

    private void PreviewDock_Click(object sender, RoutedEventArgs e)
    {
        if (_draft.Mode == AppMode.Game)
        {
            MessageBox.Show(this, "当前处于【游戏模式】，工具栏已强制静默隐藏在托盘中。请先切换到工作模式后再预览。",
                "游戏模式提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _controller.ToggleAllDocksVisibility(forceShow: true);
    }

    private void SaveAll_Click(object sender, RoutedEventArgs e)
    {
        ApplyDraftLive(persist: true);
        SaveStatusText.Text = $"✓ 配置已保存 ({DateTime.Now:HH:mm:ss})";
    }

    // ==================== PAGE 2: MULTI-DOCK ====================
    private DockInstanceConfig? SelectedDockInstance => DockInstancesList.SelectedItem as DockInstanceConfig;

    private void EnableMultiDockCheck_Changed(object sender, RoutedEventArgs e) => ApplyDraftLive();

    private void RefreshDockInstancesList(int? selectIndex = null)
    {
        int idx = selectIndex ?? DockInstancesList.SelectedIndex;
        DockInstancesList.ItemsSource = null;
        DockInstancesList.ItemsSource = _draft.Docks;

        if (_draft.Docks.Count > 0)
        {
            DockInstancesList.SelectedIndex = Math.Clamp(idx < 0 ? 0 : idx, 0, _draft.Docks.Count - 1);
        }
        LoadSelectedDockIntoEditor();
    }

    private void DockInstancesList_SelectionChanged(object sender, SelectionChangedEventArgs e) => LoadSelectedDockIntoEditor();

    private void LoadSelectedDockIntoEditor()
    {
        var dock = SelectedDockInstance;
        DockInstanceEditorPanel.IsEnabled = dock is not null;
        if (dock is null) return;

        bool prev = _isLoadingUi;
        _isLoadingUi = true;
        try
        {
            DockNameBox.Text = dock.Name;
            DockEnabledCheck.IsChecked = dock.IsEnabled;
            SelectComboByTag(DockPosCombo, dock.Position.ToString());
            DockMonitorCombo.SelectedIndex = Math.Clamp(dock.MonitorIndex, 0, Math.Max(0, DockMonitorCombo.Items.Count - 1));
            DockAlignmentSlider.Value = dock.EdgeAlignmentRatio;
            DockAlignmentVal.Text = $"{(int)Math.Round(dock.EdgeAlignmentRatio * 100)}%";
            DockShowFreqCheck.IsChecked = dock.ShowFrequentItems;
            DockShowProfilesCheck.IsChecked = dock.ShowLaunchProfiles;
            DockShowRunningAppsCheck.IsChecked = dock.ShowRunningApps;
            DockShowTrayWidgetCheck.IsChecked = dock.ShowSystemTrayWidget;
            SelectComboByTag(DockTrayPosCombo, dock.CustomTrayWidgetPosition?.ToString() ?? "Global");
            DockTrayPosCombo.IsEnabled = dock.ShowSystemTrayWidget;
            CustomDockToggleTrayBtn.Content = dock.ShowSystemTrayWidget ? "🖥 包含系统托盘：开 ✓" : "🖥 包含系统托盘：关";

            DockModeSharedRadio.IsChecked = dock.ContentMode == DockContentMode.SharedGlobal;
            DockModeCustomRadio.IsChecked = dock.ContentMode == DockContentMode.Custom;
            CustomDockItemsPanel.Visibility = dock.ContentMode == DockContentMode.Custom ? Visibility.Visible : Visibility.Collapsed;
            RefreshCustomDockItemsGrid();
        }
        finally
        {
            _isLoadingUi = prev;
        }
    }

    private void DockInstanceField_Changed(object sender, EventArgs e)
    {
        if (_isLoadingUi || SelectedDockInstance is null) return;
        var dock = SelectedDockInstance;

        dock.Name = string.IsNullOrWhiteSpace(DockNameBox.Text) ? "工具栏" : DockNameBox.Text.Trim();
        dock.IsEnabled = DockEnabledCheck.IsChecked == true;
        if (DockPosCombo.SelectedItem is ComboBoxItem pi && Enum.TryParse<DockPosition>(pi.Tag?.ToString(), out var pos))
            dock.Position = pos;
        if (DockMonitorCombo.SelectedItem is ComboBoxItem mi && mi.Tag is int monIdx)
            dock.MonitorIndex = monIdx;

        dock.ShowFrequentItems = DockShowFreqCheck.IsChecked == true;
        dock.ShowLaunchProfiles = DockShowProfilesCheck.IsChecked == true;
        dock.ShowRunningApps = DockShowRunningAppsCheck.IsChecked == true;
        dock.ShowSystemTrayWidget = DockShowTrayWidgetCheck.IsChecked == true;
        DockTrayPosCombo.IsEnabled = dock.ShowSystemTrayWidget;
        CustomDockToggleTrayBtn.Content = dock.ShowSystemTrayWidget ? "🖥 包含系统托盘：开 ✓" : "🖥 包含系统托盘：关";

        if (DockTrayPosCombo.SelectedItem is ComboBoxItem tpi)
        {
            string tag = tpi.Tag?.ToString() ?? "Global";
            dock.CustomTrayWidgetPosition = Enum.TryParse<DockTrayWidgetPosition>(tag, out var parsedPos)
                ? parsedPos
                : null;
        }

        DockInstancesList.Items.Refresh();
        ApplyDraftLive();
    }

    private void DockAlignmentSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoadingUi || !IsLoaded || SelectedDockInstance is null) return;
        SelectedDockInstance.EdgeAlignmentRatio = Math.Round(DockAlignmentSlider.Value, 2);
        DockAlignmentVal.Text = $"{(int)Math.Round(SelectedDockInstance.EdgeAlignmentRatio * 100)}%";
        ApplyDraftLive();
    }

    private void DockContentMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi || SelectedDockInstance is null) return;
        SelectedDockInstance.ContentMode = DockModeCustomRadio.IsChecked == true
            ? DockContentMode.Custom
            : DockContentMode.SharedGlobal;

        CustomDockItemsPanel.Visibility = SelectedDockInstance.ContentMode == DockContentMode.Custom
            ? Visibility.Visible
            : Visibility.Collapsed;
        RefreshCustomDockItemsGrid();
        DockInstancesList.Items.Refresh();
        ApplyDraftLive();
    }

    private void AddDockInstance_Click(object sender, RoutedEventArgs e)
    {
        DockPosition nextPos = (DockPosition)(_draft.Docks.Count % 4);
        var newDock = new DockInstanceConfig
        {
            Name = $"工具栏 {_draft.Docks.Count + 1}",
            IsEnabled = true,
            Position = nextPos,
            MonitorIndex = 0,
            EdgeOffsetPx = _draft.EdgeOffsetPx,
            EdgeAlignmentRatio = 0.5,
            ContentMode = DockContentMode.SharedGlobal,
            ShowFrequentItems = false,
            ShowLaunchProfiles = true
        };
        _draft.Docks.Add(newDock);
        RefreshDockInstancesList(selectIndex: _draft.Docks.Count - 1);
        ApplyDraftLive();
    }

    private void DeleteDockInstance_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDockInstance is null) return;
        if (_draft.Docks.Count <= 1)
        {
            MessageBox.Show(this, "至少保留一个工具栏配置。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        int idx = DockInstancesList.SelectedIndex;
        _draft.Docks.Remove(SelectedDockInstance);
        RefreshDockInstancesList(selectIndex: Math.Max(0, idx - 1));
        ApplyDraftLive();
    }

    private void RefreshCustomDockItemsGrid()
    {
        var dock = SelectedDockInstance;
        if (dock is null)
        {
            CustomDockItemsGrid.ItemsSource = null;
            return;
        }
        for (int i = 0; i < dock.CustomItems.Count; i++)
            dock.CustomItems[i].Order = i;

        CustomDockItemsGrid.ItemsSource = null;
        CustomDockItemsGrid.ItemsSource = dock.CustomItems;
    }

    private void CustomDockAddItem_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDockInstance is null) return;
        var dlg = new ItemEditDialog(null, _controller) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.ResultDockItem is not null)
        {
            SelectedDockInstance.CustomItems.Add(dlg.ResultDockItem);
            RefreshCustomDockItemsGrid();
            DockInstancesList.Items.Refresh();
            ApplyDraftLive();
        }
    }

    private void CustomDockAddSeparator_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDockInstance is null) return;
        var sep = DockItem.CreateSeparator();
        sep.Order = SelectedDockInstance.CustomItems.Count;
        SelectedDockInstance.CustomItems.Add(sep);
        RefreshCustomDockItemsGrid();
        DockInstancesList.Items.Refresh();
        ApplyDraftLive();
    }

    private void CustomDockToggleTray_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDockInstance is null) return;
        DockShowTrayWidgetCheck.IsChecked = !(DockShowTrayWidgetCheck.IsChecked == true);
    }

    private void CustomDockEditItem_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDockInstance is null || CustomDockItemsGrid.SelectedItem is not DockItem selected) return;
        int idx = SelectedDockInstance.CustomItems.IndexOf(selected);
        var dlg = new ItemEditDialog(selected, _controller) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.ResultDockItem is not null && idx >= 0)
        {
            SelectedDockInstance.CustomItems[idx] = dlg.ResultDockItem;
            RefreshCustomDockItemsGrid();
            ApplyDraftLive();
        }
    }

    private void CustomDockMoveUp_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDockInstance is null || CustomDockItemsGrid.SelectedItem is not DockItem selected) return;
        int idx = SelectedDockInstance.CustomItems.IndexOf(selected);
        if (idx > 0)
        {
            (SelectedDockInstance.CustomItems[idx - 1], SelectedDockInstance.CustomItems[idx]) =
                (SelectedDockInstance.CustomItems[idx], SelectedDockInstance.CustomItems[idx - 1]);
            RefreshCustomDockItemsGrid();
            CustomDockItemsGrid.SelectedIndex = idx - 1;
            ApplyDraftLive();
        }
    }

    private void CustomDockMoveDown_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDockInstance is null || CustomDockItemsGrid.SelectedItem is not DockItem selected) return;
        int idx = SelectedDockInstance.CustomItems.IndexOf(selected);
        if (idx >= 0 && idx < SelectedDockInstance.CustomItems.Count - 1)
        {
            (SelectedDockInstance.CustomItems[idx + 1], SelectedDockInstance.CustomItems[idx]) =
                (SelectedDockInstance.CustomItems[idx], SelectedDockInstance.CustomItems[idx + 1]);
            RefreshCustomDockItemsGrid();
            CustomDockItemsGrid.SelectedIndex = idx + 1;
            ApplyDraftLive();
        }
    }

    private void CustomDockCopyGlobal_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDockInstance is null) return;
        SelectedDockInstance.CustomItems = _draft.PinnedItems.Select(i => i.Clone()).ToList();
        RefreshCustomDockItemsGrid();
        DockInstancesList.Items.Refresh();
        ApplyDraftLive();
    }

    private void CustomDockRemoveItem_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDockInstance is null || CustomDockItemsGrid.SelectedItem is not DockItem selected) return;
        SelectedDockInstance.CustomItems.Remove(selected);
        RefreshCustomDockItemsGrid();
        DockInstancesList.Items.Refresh();
        ApplyDraftLive();
    }

    // ==================== PAGE 3: MODES & TRIGGERS ====================
    private void SelectWorkMode_Click(object sender, MouseButtonEventArgs e) => WorkModeRadio.IsChecked = true;
    private void SelectGameMode_Click(object sender, MouseButtonEventArgs e) => GameModeRadio.IsChecked = true;
    private void ModeRadio_Changed(object sender, RoutedEventArgs e) => ApplyDraftLive();

    private void TriggerTypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingUi) return;
        if (TriggerTypeCombo.SelectedItem is ComboBoxItem ci &&
            Enum.TryParse<ActiveTriggerType>(ci.Tag?.ToString(), out var type))
        {
            _draft.Trigger.TriggerType = type;
            UpdateTriggerPanelsVisibility();
            ApplyDraftLive();
        }
    }

    private void TriggerDetail_Changed(object sender, EventArgs e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        _draft.Trigger.DoubleTapIntervalMs = (int)Math.Round(DoubleTapMsSlider.Value);
        _draft.Trigger.MouseClickIntervalMs = (int)Math.Round(MouseIntervalSlider.Value);

        if (MouseButtonCombo.SelectedItem is ComboBoxItem mb &&
            Enum.TryParse<MouseTriggerButton>(mb.Tag?.ToString(), out var btn))
        {
            _draft.Trigger.MouseButton = btn;
        }
        if (MouseClickCountCombo.SelectedItem is ComboBoxItem mc &&
            int.TryParse(mc.Tag?.ToString(), out int cnt))
        {
            _draft.Trigger.MouseClickCount = cnt;
        }

        UpdateSliderLabels();
        UpdateTriggerPanelsVisibility();
        ApplyDraftLive();
    }

    private void CaptureHotkey_Click(object sender, RoutedEventArgs e)
    {
        _controller.TriggerService.SuspendForCapture(true);
        try
        {
            var dlg = new HotkeyCaptureDialog(_draft.Trigger.TriggerType) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                _draft.Trigger.VirtualKeyCode = dlg.CapturedVirtualKey;
                _draft.Trigger.RequireCtrl = dlg.CapturedCtrl;
                _draft.Trigger.RequireAlt = dlg.CapturedAlt;
                _draft.Trigger.RequireShift = dlg.CapturedShift;
                _draft.Trigger.RequireWin = dlg.CapturedWin;
                UpdateTriggerPanelsVisibility();
                ApplyDraftLive();
            }
        }
        finally
        {
            _controller.TriggerService.SuspendForCapture(false);
        }
    }

    private void AlwaysShowTriggerSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        _draft.EnableAlwaysShowTrigger = EnableAlwaysShowTriggerCheck.IsChecked == true;
        UpdateTriggerPanelsVisibility();
        ApplyDraftLive();
    }

    private void AlwaysShowTriggerType_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        if (AlwaysShowTriggerTypeCombo.SelectedItem is ComboBoxItem ci &&
            Enum.TryParse<ActiveTriggerType>(ci.Tag?.ToString(), out var type))
        {
            _draft.AlwaysShowTrigger.TriggerType = type;
            UpdateTriggerPanelsVisibility();
            ApplyDraftLive();
        }
    }

    private void AlwaysShowTriggerDetail_Changed(object sender, EventArgs e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        _draft.AlwaysShowTrigger.DoubleTapIntervalMs = (int)Math.Round(AlwaysShowDoubleTapSlider.Value);
        _draft.AlwaysShowTrigger.MouseClickIntervalMs = (int)Math.Round(AlwaysShowMouseIntervalSlider.Value);

        if (AlwaysShowMouseButtonCombo.SelectedItem is ComboBoxItem mb &&
            Enum.TryParse<MouseTriggerButton>(mb.Tag?.ToString(), out var btn))
        {
            _draft.AlwaysShowTrigger.MouseButton = btn;
        }
        if (AlwaysShowMouseCountCombo.SelectedItem is ComboBoxItem mc &&
            int.TryParse(mc.Tag?.ToString(), out int cnt))
        {
            _draft.AlwaysShowTrigger.MouseClickCount = cnt;
        }

        UpdateSliderLabels();
        UpdateTriggerPanelsVisibility();
        ApplyDraftLive();
    }

    private void CaptureAlwaysShowHotkey_Click(object sender, RoutedEventArgs e)
    {
        _controller.TriggerService.SuspendForCapture(true);
        try
        {
            var dlg = new HotkeyCaptureDialog(_draft.AlwaysShowTrigger.TriggerType) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                _draft.AlwaysShowTrigger.VirtualKeyCode = dlg.CapturedVirtualKey;
                _draft.AlwaysShowTrigger.RequireCtrl = dlg.CapturedCtrl;
                _draft.AlwaysShowTrigger.RequireAlt = dlg.CapturedAlt;
                _draft.AlwaysShowTrigger.RequireShift = dlg.CapturedShift;
                _draft.AlwaysShowTrigger.RequireWin = dlg.CapturedWin;
                UpdateTriggerPanelsVisibility();
                ApplyDraftLive();
            }
        }
        finally
        {
            _controller.TriggerService.SuspendForCapture(false);
        }
    }

    private void AutoStartCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi) return;
        bool want = AutoStartCheck.IsChecked == true;
        _draft.AutoStartWithWindows = want;
        _draft.HasPromptedAutoStart = true;
        bool ok = _controller.AutoStartService.SetEnabled(want);
        if (!ok && want)
        {
            MessageBox.Show(this,
                "当前可能以开发托管模式运行，未能写入开机自启项。请直接运行发布后的 GlassDock.exe 开启开机自启动。",
                "开机自启动提示", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        ApplyDraftLive();
    }

    // ==================== PAGE 4: GLOBAL ITEMS (MULTI-PRESET) ====================
    private void UpdatePresetSwitchTriggerUi()
    {
        bool hotkeyEnabled = _draft.IsPresetSwitchHotkeyEnabled();
        PresetSwitchTriggerPanel.Visibility = hotkeyEnabled ? Visibility.Visible : Visibility.Collapsed;
        OnlySwitchWhenVisibleCheck.IsEnabled = hotkeyEnabled;

        var pType = _draft.PresetSwitchTrigger.TriggerType;
        PresetSwitchDoubleTapPanel.Visibility = pType == ActiveTriggerType.KeyDoubleTap ? Visibility.Visible : Visibility.Collapsed;
        PresetSwitchMousePanel.Visibility = pType == ActiveTriggerType.MouseMultiClick ? Visibility.Visible : Visibility.Collapsed;
        CapturePresetSwitchButton.Visibility = pType == ActiveTriggerType.MouseMultiClick ? Visibility.Collapsed : Visibility.Visible;
        PresetSwitchSummaryText.Text = _draft.PresetSwitchTrigger.GetDisplayText();
    }

    private void RefreshGlobalPresetsCombo()
    {
        bool prev = _isLoadingUi;
        _isLoadingUi = true;
        try
        {
            var active = _draft.GetActiveGlobalItemPreset();
            GlobalPresetCombo.ItemsSource = null;
            GlobalPresetCombo.ItemsSource = _draft.GlobalItemSets;
            GlobalPresetCombo.SelectedItem = active;
            GlobalPresetNameBox.Text = active.Name;
            RefreshContextRulesUi();
        }
        finally
        {
            _isLoadingUi = prev;
        }
    }

    private void GlobalPresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingUi || GlobalPresetCombo.SelectedItem is not GlobalItemPreset selected) return;
        _draft.SwitchToGlobalItemPreset(selected.Id);

        bool prev = _isLoadingUi;
        _isLoadingUi = true;
        GlobalPresetNameBox.Text = selected.Name;
        _isLoadingUi = prev;

        RefreshGlobalItemsGrid();
        ApplyDraftLive();
    }

    private void GlobalPresetNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        var active = _draft.GetActiveGlobalItemPreset();
        active.Name = string.IsNullOrWhiteSpace(GlobalPresetNameBox.Text) ? "未命名方案" : GlobalPresetNameBox.Text.Trim();
        GlobalPresetCombo.Items.Refresh();
        ApplyDraftLive();
    }

    private void GlobalPresetAdd_Click(object sender, RoutedEventArgs e)
    {
        var newSet = new GlobalItemPreset
        {
            Name = $"显示方案 {_draft.GlobalItemSets.Count + 1}",
            Items = []
        };
        _draft.GlobalItemSets.Add(newSet);
        _draft.SwitchToGlobalItemPreset(newSet.Id);
        RefreshGlobalPresetsCombo();
        RefreshGlobalItemsGrid();
        ApplyDraftLive();
    }

    private void GlobalPresetDuplicate_Click(object sender, RoutedEventArgs e)
    {
        var active = _draft.GetActiveGlobalItemPreset();
        var copy = active.Clone();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name += " (副本)";
        _draft.GlobalItemSets.Add(copy);
        _draft.SwitchToGlobalItemPreset(copy.Id);
        RefreshGlobalPresetsCombo();
        RefreshGlobalItemsGrid();
        ApplyDraftLive();
    }

    private void GlobalPresetDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_draft.GlobalItemSets.Count <= 1)
        {
            MessageBox.Show(this, "至少保留一套全局工具栏项目显示方案。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var active = _draft.GetActiveGlobalItemPreset();
        _draft.GlobalItemSets.Remove(active);
        _draft.SwitchToGlobalItemPreset(_draft.GlobalItemSets[0].Id);
        RefreshGlobalPresetsCombo();
        RefreshGlobalItemsGrid();
        ApplyDraftLive();
    }

    private void PresetSwitchMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        if (PresetSwitchModeCombo.SelectedItem is ComboBoxItem ci &&
            Enum.TryParse<PresetSwitchInputMode>(ci.Tag?.ToString(), out var mode))
        {
            _draft.PresetSwitchMode = mode;
            _draft.EnablePresetSwitchTrigger = _draft.IsPresetSwitchHotkeyEnabled();
            UpdatePresetSwitchTriggerUi();
            ApplyDraftLive();
        }
    }

    private void PresetSwitchTriggerSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        _draft.OnlySwitchPresetWhenDockVisible = OnlySwitchWhenVisibleCheck.IsChecked == true;
        UpdatePresetSwitchTriggerUi();
        ApplyDraftLive();
    }

    private void PresetSwitchType_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        if (PresetSwitchTypeCombo.SelectedItem is ComboBoxItem ci &&
            Enum.TryParse<ActiveTriggerType>(ci.Tag?.ToString(), out var type))
        {
            _draft.PresetSwitchTrigger.TriggerType = type;
            UpdatePresetSwitchTriggerUi();
            ApplyDraftLive();
        }
    }

    private void PresetSwitchDetail_Changed(object sender, EventArgs e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        _draft.PresetSwitchTrigger.DoubleTapIntervalMs = (int)Math.Round(PresetSwitchDoubleTapSlider.Value);
        _draft.PresetSwitchTrigger.MouseClickIntervalMs = (int)Math.Round(PresetSwitchMouseIntervalSlider.Value);

        if (PresetSwitchMouseBtnCombo.SelectedItem is ComboBoxItem mb &&
            Enum.TryParse<MouseTriggerButton>(mb.Tag?.ToString(), out var btn))
        {
            _draft.PresetSwitchTrigger.MouseButton = btn;
        }
        if (PresetSwitchMouseCountCombo.SelectedItem is ComboBoxItem mc &&
            int.TryParse(mc.Tag?.ToString(), out int cnt))
        {
            _draft.PresetSwitchTrigger.MouseClickCount = cnt;
        }

        UpdateSliderLabels();
        UpdatePresetSwitchTriggerUi();
        ApplyDraftLive();
    }

    private void CapturePresetSwitchHotkey_Click(object sender, RoutedEventArgs e)
    {
        _controller.TriggerService.SuspendForCapture(true);
        try
        {
            var dlg = new HotkeyCaptureDialog(_draft.PresetSwitchTrigger.TriggerType) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                _draft.PresetSwitchTrigger.VirtualKeyCode = dlg.CapturedVirtualKey;
                _draft.PresetSwitchTrigger.RequireCtrl = dlg.CapturedCtrl;
                _draft.PresetSwitchTrigger.RequireAlt = dlg.CapturedAlt;
                _draft.PresetSwitchTrigger.RequireShift = dlg.CapturedShift;
                _draft.PresetSwitchTrigger.RequireWin = dlg.CapturedWin;
                UpdatePresetSwitchTriggerUi();
                ApplyDraftLive();
            }
        }
        finally
        {
            _controller.TriggerService.SuspendForCapture(false);
        }
    }

    private void RefreshGlobalItemsGrid()
    {
        var active = _draft.GetActiveGlobalItemPreset();
        _draft.PinnedItems = active.Items;
        for (int i = 0; i < _draft.PinnedItems.Count; i++)
            _draft.PinnedItems[i].Order = i;

        GlobalItemsGrid.ItemsSource = null;
        GlobalItemsGrid.ItemsSource = _draft.PinnedItems;
        GlobalPresetCombo.Items.Refresh();
    }

    private void GlobalItemAdd_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new ItemEditDialog(null, _controller) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.ResultDockItem is not null)
        {
            _draft.PinnedItems.Add(dlg.ResultDockItem);
            RefreshGlobalItemsGrid();
            ApplyDraftLive();
        }
    }

    private void GlobalItemAddSeparator_Click(object sender, RoutedEventArgs e)
    {
        var sep = DockItem.CreateSeparator();
        sep.Order = _draft.PinnedItems.Count;
        _draft.PinnedItems.Add(sep);
        RefreshGlobalItemsGrid();
        ApplyDraftLive();
        SaveStatusText.Text = "✓ 已添加分隔线（可上下移动位置）";
    }

    private void GlobalItemPickApps_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new QuickSourcePickerDialog(
            _controller.InstalledAppsService,
            _controller.FrequentItemsService,
            _draft,
            PickerInitialTab.InstalledApps,
            allowMultiSelect: true)
        {
            Owner = this
        };

        if (dlg.ShowDialog() == true && dlg.SelectedItems.Count > 0)
        {
            int added = 0;
            foreach (var picked in dlg.SelectedItems)
            {
                if (_draft.PinnedItems.Any(p => p.TargetPath.Equals(picked.TargetPath, StringComparison.OrdinalIgnoreCase)))
                    continue;

                _draft.PinnedItems.Add(new DockItem
                {
                    Name = picked.Name,
                    TargetPath = picked.TargetPath,
                    Arguments = picked.Arguments,
                    WorkingDirectory = picked.WorkingDirectory,
                    Kind = picked.Kind
                });
                added++;
            }

            if (added > 0)
            {
                RefreshGlobalItemsGrid();
                ApplyDraftLive();
                SaveStatusText.Text = $"✓ 已从本机应用添加 {added} 项";
            }
        }
    }

    private void GlobalItemEdit_Click(object sender, RoutedEventArgs e)
    {
        if (GlobalItemsGrid.SelectedItem is not DockItem selected) return;
        int idx = _draft.PinnedItems.IndexOf(selected);
        var dlg = new ItemEditDialog(selected, _controller) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.ResultDockItem is not null && idx >= 0)
        {
            _draft.PinnedItems[idx] = dlg.ResultDockItem;
            RefreshGlobalItemsGrid();
            ApplyDraftLive();
        }
    }

    private void GlobalItemMoveUp_Click(object sender, RoutedEventArgs e)
    {
        if (GlobalItemsGrid.SelectedItem is not DockItem selected) return;
        int idx = _draft.PinnedItems.IndexOf(selected);
        if (idx > 0)
        {
            (_draft.PinnedItems[idx - 1], _draft.PinnedItems[idx]) = (_draft.PinnedItems[idx], _draft.PinnedItems[idx - 1]);
            RefreshGlobalItemsGrid();
            GlobalItemsGrid.SelectedIndex = idx - 1;
            ApplyDraftLive();
        }
    }

    private void GlobalItemMoveDown_Click(object sender, RoutedEventArgs e)
    {
        if (GlobalItemsGrid.SelectedItem is not DockItem selected) return;
        int idx = _draft.PinnedItems.IndexOf(selected);
        if (idx >= 0 && idx < _draft.PinnedItems.Count - 1)
        {
            (_draft.PinnedItems[idx + 1], _draft.PinnedItems[idx]) = (_draft.PinnedItems[idx], _draft.PinnedItems[idx + 1]);
            RefreshGlobalItemsGrid();
            GlobalItemsGrid.SelectedIndex = idx + 1;
            ApplyDraftLive();
        }
    }

    private void GlobalItemLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (GlobalItemsGrid.SelectedItem is not DockItem selected) return;
        var (ok, proc, err) = _controller.LauncherService.Launch(
            selected.Name, selected.TargetPath, selected.Arguments, selected.WorkingDirectory, selected.Kind);
        proc?.Dispose();
        if (!ok)
            MessageBox.Show(this, $"打开失败：{err}", "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void GlobalItemRemove_Click(object sender, RoutedEventArgs e)
    {
        if (GlobalItemsGrid.SelectedItem is not DockItem selected) return;
        _draft.PinnedItems.Remove(selected);
        RefreshGlobalItemsGrid();
        ApplyDraftLive();
    }

    // ==================== PAGE 5: FREQUENT ITEMS ====================
    private async void FrequentSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi) return;
        ApplyDraftLive();
        await RefreshFrequentGridAsync();
    }

    private async void FrequentMaxSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        FrequentMaxVal.Text = $"{(int)Math.Round(FrequentMaxSlider.Value)} 项";
        ApplyDraftLive();
        await RefreshFrequentGridAsync();
    }

    private async void RefreshFrequent_Click(object sender, RoutedEventArgs e)
    {
        await RefreshFrequentGridAsync();
        await _controller.RefreshFrequentItemsAsync();
    }

    private async Task RefreshFrequentGridAsync()
    {
        try
        {
            _cachedFrequentItems = await _controller.FrequentItemsService.GetFrequentItemsAsync(_draft);
            FrequentGrid.ItemsSource = null;
            FrequentGrid.ItemsSource = _cachedFrequentItems;
        }
        catch { }
    }

    private void PinFrequentItem_Click(object sender, RoutedEventArgs e)
    {
        if (FrequentGrid.SelectedItem is not FrequentItem item) return;
        if (_draft.PinnedItems.Any(p => p.TargetPath.Equals(item.TargetPath, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, $"“{item.Name}”已在全局工具栏中。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _draft.PinnedItems.Add(new DockItem
        {
            Name = item.Name,
            TargetPath = item.TargetPath,
            Kind = item.Kind
        });
        RefreshGlobalItemsGrid();
        ApplyDraftLive();
        SaveStatusText.Text = $"✓ 已固定“{item.Name}”到工具栏";
    }

    private void OpenFrequentItem_Click(object sender, RoutedEventArgs e)
    {
        if (FrequentGrid.SelectedItem is not FrequentItem item) return;
        var (_, proc, _) = _controller.LauncherService.Launch(item.Name, item.TargetPath, kind: item.Kind);
        proc?.Dispose();
    }

    private void OpenFrequentFolder_Click(object sender, RoutedEventArgs e)
    {
        if (FrequentGrid.SelectedItem is not FrequentItem item) return;
        _controller.LauncherService.OpenContainingFolder(item.TargetPath);
    }

    // ==================== PAGE 6: LAUNCH PROFILES ====================
    private LaunchProfile? SelectedProfile => ProfilesList.SelectedItem as LaunchProfile;

    private void RefreshProfilesList(int? selectIndex = null)
    {
        int idx = selectIndex ?? ProfilesList.SelectedIndex;
        ProfilesList.ItemsSource = null;
        ProfilesList.ItemsSource = _draft.LaunchProfiles;
        if (_draft.LaunchProfiles.Count > 0)
        {
            ProfilesList.SelectedIndex = Math.Clamp(idx < 0 ? 0 : idx, 0, _draft.LaunchProfiles.Count - 1);
        }
        LoadSelectedProfileIntoEditor();
        RebuildStartupProfilesChecklist();
    }

    private void ProfilesList_SelectionChanged(object sender, SelectionChangedEventArgs e) => LoadSelectedProfileIntoEditor();

    private void LoadSelectedProfileIntoEditor()
    {
        var profile = SelectedProfile;
        ProfileDetailPanel.IsEnabled = profile is not null;
        if (profile is null)
        {
            ProfileItemsGrid.ItemsSource = null;
            return;
        }

        bool prev = _isLoadingUi;
        _isLoadingUi = true;
        try
        {
            ProfileNameBox.Text = profile.Name;
            ProfileDescBox.Text = profile.Description;
            ProfileShowOnDockCheck.IsChecked = profile.ShowOnDock;
            ProfileAutoLaunchCheck.IsChecked = profile.AutoLaunchOnStartup;
            ProfileStartupDelayBox.Text = profile.StartupDelaySeconds.ToString();
            SelectComboByTag(ProfileColorCombo, profile.AccentColor);
            RefreshProfileItemsGrid();
        }
        finally
        {
            _isLoadingUi = prev;
        }
    }

    private void RefreshProfileItemsGrid()
    {
        var profile = SelectedProfile;
        if (profile is null) return;
        var sorted = profile.GetItemsInLaunchOrder();
        ProfileItemsGrid.ItemsSource = null;
        ProfileItemsGrid.ItemsSource = sorted;
    }

    private void ProfileMeta_Changed(object sender, EventArgs e)
    {
        if (_isLoadingUi || SelectedProfile is null) return;
        SelectedProfile.Name = string.IsNullOrWhiteSpace(ProfileNameBox.Text) ? "未命名方案" : ProfileNameBox.Text.Trim();
        SelectedProfile.Description = ProfileDescBox.Text.Trim();
        SelectedProfile.ShowOnDock = ProfileShowOnDockCheck.IsChecked == true;
        SelectedProfile.AutoLaunchOnStartup = ProfileAutoLaunchCheck.IsChecked == true;
        if (int.TryParse(ProfileStartupDelayBox.Text.Trim(), out int sec))
            SelectedProfile.StartupDelaySeconds = Math.Clamp(sec, 0, 120);

        if (ProfileColorCombo.SelectedItem is ComboBoxItem ci && ci.Tag is string hex)
            SelectedProfile.AccentColor = hex;

        ProfilesList.Items.Refresh();
        RebuildStartupProfilesChecklist();
        ApplyDraftLive();
    }

    private void ProfileAdd_Click(object sender, RoutedEventArgs e)
    {
        var p = new LaunchProfile
        {
            Name = $"自定义方案 {_draft.LaunchProfiles.Count + 1}",
            Description = "点击一键按序启动应用/文件/文件夹，并按悬浮优先级排列层级",
            AccentColor = "#4DA3FF",
            ShowOnDock = true
        };
        _draft.LaunchProfiles.Add(p);
        RefreshProfilesList(selectIndex: _draft.LaunchProfiles.Count - 1);
        ApplyDraftLive();
    }

    private void ProfileDuplicate_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is null) return;
        var copy = SelectedProfile.Clone();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name += " (副本)";
        _draft.LaunchProfiles.Add(copy);
        RefreshProfilesList(selectIndex: _draft.LaunchProfiles.Count - 1);
        ApplyDraftLive();
    }

    private void ProfileDelete_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is null) return;
        int idx = ProfilesList.SelectedIndex;
        _draft.LaunchProfiles.Remove(SelectedProfile);
        RefreshProfilesList(selectIndex: Math.Max(0, idx - 1));
        ApplyDraftLive();
    }

    private async void RunSelectedProfile_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is null) return;
        var result = await _controller.RunProfileByIdAsync(SelectedProfile.Id);
        if (!result.Success && result.Errors.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n", result.Errors), "方案执行反馈", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else
        {
            SaveStatusText.Text = $"✓ 已启动 {result.LaunchedCount} 项，排列 {result.ArrangedWindowCount} 个窗口";
        }
    }

    private void ProfileItemAdd_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is null) return;
        int nextOrder = SelectedProfile.Items.Count + 1;
        var dlg = new ItemEditDialog(null, nextOrder, _controller) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.ResultProfileItem is not null)
        {
            SelectedProfile.Items.Add(dlg.ResultProfileItem);
            RefreshProfileItemsGrid();
            RebuildStartupProfilesChecklist();
            ApplyDraftLive();
        }
    }

    private void ProfilePickInstalledApps_Click(object sender, RoutedEventArgs e) =>
        AddPickedItemsToSelectedProfile(PickerInitialTab.InstalledApps);

    private void ProfilePickFrequentItems_Click(object sender, RoutedEventArgs e) =>
        AddPickedItemsToSelectedProfile(PickerInitialTab.FrequentItems);

    private void ProfileCaptureLayout_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is null) return;
        var captured = _controller.WindowLayoutCapture.CaptureCurrentDesktopLayout();
        if (captured.Count == 0)
        {
            MessageBox.Show(this, "未检测到可捕获的可见桌面应用程序窗口，请先打开需要记录布局的应用窗口。",
                "捕获窗口布局", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var res = MessageBox.Show(
            this,
            $"已检测到 {captured.Count} 个可见应用窗口及其位置、尺寸与悬浮层级。\n\n点击【是】覆盖当前方案列表，点击【否】追加到当前方案末尾。",
            "确认导入桌面窗口布局",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        if (res == MessageBoxResult.Cancel) return;
        if (res == MessageBoxResult.Yes)
        {
            SelectedProfile.Items.Clear();
        }

        int baseOrder = SelectedProfile.Items.Count;
        foreach (var item in captured)
        {
            item.LaunchOrder = ++baseOrder;
            SelectedProfile.Items.Add(item);
        }

        RefreshProfileItemsGrid();
        RebuildStartupProfilesChecklist();
        ApplyDraftLive();
        SaveStatusText.Text = $"✓ 已捕获 {captured.Count} 个窗口布局到方案“{SelectedProfile.Name}”";
    }

    private void AddPickedItemsToSelectedProfile(PickerInitialTab initialTab)
    {
        if (SelectedProfile is null) return;

        var dlg = new QuickSourcePickerDialog(
            _controller.InstalledAppsService,
            _controller.FrequentItemsService,
            _draft,
            initialTab,
            allowMultiSelect: true)
        {
            Owner = this
        };

        if (dlg.ShowDialog() == true && dlg.SelectedItems.Count > 0)
        {
            int nextOrder = SelectedProfile.Items.Count > 0
                ? SelectedProfile.Items.Max(i => i.LaunchOrder) + 1
                : 1;
            int nextPriority = SelectedProfile.Items.Count > 0
                ? SelectedProfile.Items.Max(i => i.FloatingPriority) + 1
                : 1;

            foreach (var picked in dlg.SelectedItems)
            {
                SelectedProfile.Items.Add(new ProfileLaunchItem
                {
                    Name = picked.Name,
                    TargetPath = picked.TargetPath,
                    Arguments = picked.Arguments,
                    WorkingDirectory = picked.WorkingDirectory,
                    Kind = picked.Kind,
                    LaunchOrder = nextOrder++,
                    FloatingPriority = nextPriority++,
                    DelayAfterMs = 350
                });
            }

            RefreshProfileItemsGrid();
            RebuildStartupProfilesChecklist();
            ApplyDraftLive();
            SaveStatusText.Text = $"✓ 已向方案“{SelectedProfile.Name}”添加 {dlg.SelectedItems.Count} 项";
        }
    }

    private void ProfileItemEdit_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is null || ProfileItemsGrid.SelectedItem is not ProfileLaunchItem item) return;
        int idx = SelectedProfile.Items.FindIndex(x => x.Id == item.Id);
        var dlg = new ItemEditDialog(item, item.LaunchOrder, _controller) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.ResultProfileItem is not null && idx >= 0)
        {
            SelectedProfile.Items[idx] = dlg.ResultProfileItem;
            RefreshProfileItemsGrid();
            ApplyDraftLive();
        }
    }

    private void ProfileOrderUp_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is null || ProfileItemsGrid.SelectedItem is not ProfileLaunchItem item) return;
        var ordered = SelectedProfile.GetItemsInLaunchOrder();
        int idx = ordered.FindIndex(x => x.Id == item.Id);
        if (idx > 0)
        {
            (ordered[idx - 1], ordered[idx]) = (ordered[idx], ordered[idx - 1]);
            for (int i = 0; i < ordered.Count; i++) ordered[i].LaunchOrder = i + 1;
            RefreshProfileItemsGrid();
            ProfileItemsGrid.SelectedItem = item;
            ApplyDraftLive();
        }
    }

    private void ProfileOrderDown_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is null || ProfileItemsGrid.SelectedItem is not ProfileLaunchItem item) return;
        var ordered = SelectedProfile.GetItemsInLaunchOrder();
        int idx = ordered.FindIndex(x => x.Id == item.Id);
        if (idx >= 0 && idx < ordered.Count - 1)
        {
            (ordered[idx + 1], ordered[idx]) = (ordered[idx], ordered[idx + 1]);
            for (int i = 0; i < ordered.Count; i++) ordered[i].LaunchOrder = i + 1;
            RefreshProfileItemsGrid();
            ProfileItemsGrid.SelectedItem = item;
            ApplyDraftLive();
        }
    }

    private void ProfilePriorityHigher_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is null || ProfileItemsGrid.SelectedItem is not ProfileLaunchItem item) return;
        item.FloatingPriority = Math.Max(1, item.FloatingPriority - 1);
        RefreshProfileItemsGrid();
        ProfileItemsGrid.SelectedItem = item;
        ApplyDraftLive();
    }

    private void ProfilePriorityLower_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is null || ProfileItemsGrid.SelectedItem is not ProfileLaunchItem item) return;
        item.FloatingPriority = Math.Min(99, item.FloatingPriority + 1);
        RefreshProfileItemsGrid();
        ProfileItemsGrid.SelectedItem = item;
        ApplyDraftLive();
    }

    private void ProfileItemRemove_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is null || ProfileItemsGrid.SelectedItem is not ProfileLaunchItem item) return;
        SelectedProfile.Items.RemoveAll(x => x.Id == item.Id);
        RefreshProfileItemsGrid();
        RebuildStartupProfilesChecklist();
        ApplyDraftLive();
    }

    // ==================== PAGE 7: STARTUP APPS MANAGER ====================
    private async void RescanStartup_Click(object sender, RoutedEventArgs e) => await RefreshStartupGridAsync();

    private async void ShowSystemStartupCheck_Changed(object sender, RoutedEventArgs e) => await RefreshStartupGridAsync();

    private void StartupSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyStartupSearchFilter();

    private void StartupStatusFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        ApplyStartupSearchFilter();
    }

    private async Task RefreshStartupGridAsync()
    {
        try
        {
            RescanStartupButton.IsEnabled = false;
            StartupSummaryText.Text = "正在扫描注册表、启动文件夹与计划任务中的开机自启应用...";
            bool includeSystem = ShowSystemStartupCheck.IsChecked == true;
            _allScannedStartupApps = await _controller.StartupScannerService.ScanAsync(includeSystemApps: includeSystem);
            ApplyStartupSearchFilter();
        }
        finally
        {
            RescanStartupButton.IsEnabled = true;
        }
    }

    private void ApplyStartupSearchFilter(StartupAppInfo? preserveSelection = null)
    {
        string q = StartupSearchBox.Text.Trim();
        string statusTag = (StartupStatusFilterCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "All";

        IEnumerable<StartupAppInfo> query = _allScannedStartupApps;

        if (statusTag == "Enabled")
            query = query.Where(a => a.IsEnabled);
        else if (statusTag == "Disabled")
            query = query.Where(a => !a.IsEnabled);

        if (!string.IsNullOrWhiteSpace(q))
        {
            query = query.Where(a =>
                a.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.ExecutablePath.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.Source.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        var filtered = query.ToList();
        StartupGrid.ItemsSource = null;
        StartupGrid.ItemsSource = filtered;
        if (preserveSelection is not null && filtered.Contains(preserveSelection))
        {
            StartupGrid.SelectedItem = preserveSelection;
        }

        int enabledTotal = _allScannedStartupApps.Count(a => a.IsEnabled);
        int disabledTotal = _allScannedStartupApps.Count - enabledTotal;
        int nonSysCount = _allScannedStartupApps.Count(a => !a.IsSystemApp);
        StartupSummaryText.Text = ShowSystemStartupCheck.IsChecked == true
            ? $"共读取到 {_allScannedStartupApps.Count} 项开机自启程序（已启用 {enabledTotal} · 已禁用 {disabledTotal}，含第三方 {nonSysCount} 项）· 与 Windows 任务管理器同步，可随时恢复。"
            : $"共读取到 {nonSysCount} 项非系统开机自启程序（已启用 {enabledTotal} · 已禁用 {disabledTotal}）· 与 Windows 任务管理器同步，禁用后可随时恢复。";
    }

    private async void ToggleStartupRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not StartupAppInfo app) return;
        await SetStartupAppStateAsync(app, !app.IsEnabled);
    }

    private async void DisableStartupApp_Click(object sender, RoutedEventArgs e)
    {
        if (StartupGrid.SelectedItem is not StartupAppInfo app)
        {
            MessageBox.Show(this, "请先在列表中选中要禁用自启的程序。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!app.IsEnabled)
        {
            SaveStatusText.Text = $"“{app.Name}”已处于禁用状态";
            return;
        }

        await SetStartupAppStateAsync(app, enable: false);
    }

    private async void EnableStartupApp_Click(object sender, RoutedEventArgs e)
    {
        if (StartupGrid.SelectedItem is not StartupAppInfo app)
        {
            MessageBox.Show(this, "请先在列表中选中要恢复启用的程序。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (app.IsEnabled)
        {
            SaveStatusText.Text = $"“{app.Name}”已处于启用状态";
            return;
        }

        await SetStartupAppStateAsync(app, enable: true);
    }

    private async Task SetStartupAppStateAsync(StartupAppInfo app, bool enable)
    {
        if (!enable && app.IsSystemApp)
        {
            var confirm = MessageBox.Show(
                this,
                $"“{app.Name}”被识别为 Windows 系统组件（{app.ClassificationReason}）。\n\n禁用系统组件可能会影响部分系统功能（可随时在本页或任务管理器恢复）。确定要禁用其开机自启吗？",
                "禁用系统组件确认",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes)
                return;
        }

        DisableStartupButton.IsEnabled = false;
        EnableStartupButton.IsEnabled = false;
        RescanStartupButton.IsEnabled = false;

        try
        {
            if (app.RequiresElevation)
            {
                SaveStatusText.Text = $"正在请求管理员权限修改“{app.Name}”...";
            }

            var (ok, err) = await Task.Run(() => _controller.StartupScannerService.SetStartupEnabled(app, enable));
            if (!ok)
            {
                SaveStatusText.Text = string.Empty;
                MessageBox.Show(this, err ?? "修改开机自启状态失败。", "开机自启控制", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // If user toggled GlassDock itself, synchronize the Page 3 auto-start toggle cleanly
            if (app.Name.Equals("GlassDock", StringComparison.OrdinalIgnoreCase))
            {
                bool prev = _isLoadingUi;
                _isLoadingUi = true;
                _draft.AutoStartWithWindows = enable;
                AutoStartCheck.IsChecked = enable;
                _isLoadingUi = prev;
                ApplyDraftLive();
            }

            ApplyStartupSearchFilter(preserveSelection: app);
            SaveStatusText.Text = enable
                ? $"✓ 已恢复启用“{app.Name}”开机自启"
                : $"✓ 已禁用“{app.Name}”开机自启（可随时恢复）";
        }
        finally
        {
            DisableStartupButton.IsEnabled = true;
            EnableStartupButton.IsEnabled = true;
            RescanStartupButton.IsEnabled = true;
        }
    }

    private void PinStartupToDock_Click(object sender, RoutedEventArgs e)
    {
        if (StartupGrid.SelectedItem is not StartupAppInfo app) return;
        string target = string.IsNullOrWhiteSpace(app.ExecutablePath) ? app.Command : app.ExecutablePath;
        if (_draft.PinnedItems.Any(p => p.TargetPath.Equals(target, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, $"“{app.Name}”已在全局工具栏中。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _draft.PinnedItems.Add(new DockItem
        {
            Name = app.Name,
            TargetPath = target,
            Kind = DockItemKind.Application
        });
        RefreshGlobalItemsGrid();
        ApplyDraftLive();
        SaveStatusText.Text = $"✓ 已将“{app.Name}”固定到工具栏";
    }

    private void AddStartupToProfile_Click(object sender, RoutedEventArgs e)
    {
        if (StartupGrid.SelectedItem is not StartupAppInfo app) return;
        var profile = SelectedProfile ?? _draft.LaunchProfiles.FirstOrDefault();
        if (profile is null)
        {
            MessageBox.Show(this, "请先在【多方案有序启动】页面创建一个方案。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string target = string.IsNullOrWhiteSpace(app.ExecutablePath) ? app.Command : app.ExecutablePath;
        int nextOrder = profile.Items.Count + 1;
        profile.Items.Add(new ProfileLaunchItem
        {
            Name = app.Name,
            TargetPath = target,
            Kind = DockItemKind.Application,
            LaunchOrder = nextOrder,
            FloatingPriority = nextOrder,
            DelayAfterMs = 350
        });
        RefreshProfileItemsGrid();
        RebuildStartupProfilesChecklist();
        ApplyDraftLive();
        SaveStatusText.Text = $"✓ 已添加到方案“{profile.Name}”";
    }

    private void LaunchStartupApp_Click(object sender, RoutedEventArgs e)
    {
        if (StartupGrid.SelectedItem is not StartupAppInfo app) return;
        string target = string.IsNullOrWhiteSpace(app.ExecutablePath) ? app.Command : app.ExecutablePath;
        var (ok, proc, err) = _controller.LauncherService.Launch(app.Name, target, kind: DockItemKind.Application);
        proc?.Dispose();
        if (!ok)
            MessageBox.Show(this, $"启动失败：{err}", "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void OpenStartupFolder_Click(object sender, RoutedEventArgs e)
    {
        if (StartupGrid.SelectedItem is not StartupAppInfo app) return;
        string target = string.IsNullOrWhiteSpace(app.ExecutablePath) ? app.RegistryLocation : app.ExecutablePath;
        _controller.LauncherService.OpenContainingFolder(target);
    }

    // ==================== PAGE 8: GITHUB UPDATES & ABOUT ====================
    private async void CheckUpdate_Click(object sender, RoutedEventArgs e) => await RunCheckForUpdatesAsync();

    private async Task RunCheckForUpdatesAsync()
    {
        CheckUpdateButton.IsEnabled = false;
        UpdateChoiceButtonsPanel.Visibility = Visibility.Collapsed;
        UpdateProgressPanel.Visibility = Visibility.Collapsed;
        UpdateStatusTitle.Text = "正在连接 GitHub 检查最新版本...";
        UpdateStatusSubText.Text = UpdateService.LatestReleaseApiUrl;

        try
        {
            var result = await _controller.UpdateService.CheckForUpdatesAsync();
            _latestUpdateResult = result;

            if (!result.Success)
            {
                LatestVersionBadge.Visibility = Visibility.Collapsed;
                ReleaseNotesContainer.Visibility = Visibility.Collapsed;
                UpdateStatusTitle.Text = "检查更新失败";
                UpdateStatusSubText.Text = result.ErrorMessage ?? "无法连接到 GitHub API。";
                return;
            }

            LatestVersionBadge.Visibility = Visibility.Visible;
            LatestVersionBadgeText.Text = $"GitHub 最新：{result.LatestVersion}";

            if (!string.IsNullOrWhiteSpace(result.ReleaseNotes))
            {
                ReleaseNotesBox.Text = result.ReleaseNotes.Trim();
                ReleaseNotesContainer.Visibility = Visibility.Visible;
            }
            else
            {
                ReleaseNotesContainer.Visibility = Visibility.Collapsed;
            }

            string pubTime = result.PublishedAt.HasValue
                ? result.PublishedAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                : "未知";

            if (result.HasUpdate)
            {
                UpdateStatusTitle.Text = $"🎉 发现新版本：{result.LatestVersion}（当前：{result.CurrentVersion}）";
                string assetDesc = result.DownloadAsset is not null
                    ? $"安装包：{result.DownloadAsset.Name} ({result.DownloadAsset.SizeBytes / 1024.0:0.0} KB)"
                    : "可在 GitHub Release 页面手动下载";
                UpdateStatusSubText.Text = $"{result.ReleaseTitle} · 发布于 {pubTime} · {assetDesc}";

                DownloadAndUpdateButton.IsEnabled = result.DownloadAsset is not null;
                UpdateChoiceButtonsPanel.Visibility = Visibility.Visible;
            }
            else
            {
                UpdateStatusTitle.Text = $"✓ 当前已是最新版本 ({result.CurrentVersion})";
                UpdateStatusSubText.Text = $"GitHub 最新 Release：{result.LatestVersion}（发布于 {pubTime}）";
                UpdateChoiceButtonsPanel.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private async void DownloadAndUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_latestUpdateResult is null || !_latestUpdateResult.HasUpdate || _latestUpdateResult.DownloadAsset is null)
            return;

        if (!UpdateService.CanSelfUpdateCurrentProcess(out string currentExePath))
        {
            var openRes = MessageBox.Show(
                this,
                "当前进程以开发托管模式运行，不支持自动覆盖程序文件。是否打开 GitHub Release 页面手动下载最新版本？",
                "更新提示",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (openRes == MessageBoxResult.Yes)
                OpenUrl(_latestUpdateResult.ReleasePageUrl);
            return;
        }

        var confirm = MessageBox.Show(
            this,
            $"确认将 GlassDock 从 {_latestUpdateResult.CurrentVersion} 更新到 {_latestUpdateResult.LatestVersion} 吗？\n\n下载完成后程序将自动重启并替换为最新版本。",
            "确认更新 GlassDock",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
            return;

        CheckUpdateButton.IsEnabled = false;
        DownloadAndUpdateButton.IsEnabled = false;
        UpdateProgressPanel.Visibility = Visibility.Visible;
        UpdateProgressBar.Value = 0;
        UpdateProgressLabel.Text = $"正在下载 {_latestUpdateResult.DownloadAsset.Name}...";

        try
        {
            var progress = new Progress<double>(ratio =>
            {
                UpdateProgressBar.Value = Math.Round(ratio * 100, 1);
                UpdateProgressLabel.Text = $"正在下载 {_latestUpdateResult.DownloadAsset.Name}... {(int)Math.Round(ratio * 100)}%";
            });

            var (ok, stagedExe, err) = await _controller.UpdateService.DownloadAndStageUpdateAsync(_latestUpdateResult.DownloadAsset, progress);
            if (!ok || string.IsNullOrWhiteSpace(stagedExe))
            {
                MessageBox.Show(this, err ?? "下载更新失败。", "更新失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            UpdateProgressLabel.Text = "下载完成，正在准备替换并重启 GlassDock...";
            if (!UpdateService.LaunchSelfReplaceAndRestart(currentExePath, stagedExe, out string? launchErr))
            {
                MessageBox.Show(this, $"无法启动更新替换程序：{launchErr}", "更新失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _controller.Dispose();
            Application.Current?.Shutdown();
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
            DownloadAndUpdateButton.IsEnabled = true;
        }
    }

    private void OpenLatestReleasePage_Click(object sender, RoutedEventArgs e)
    {
        OpenUrl(_latestUpdateResult?.ReleasePageUrl ?? $"{UpdateService.RepoWebUrl}/releases/latest");
    }

    private void DismissUpdateChoice_Click(object sender, RoutedEventArgs e)
    {
        UpdateChoiceButtonsPanel.Visibility = Visibility.Collapsed;
        UpdateStatusSubText.Text = "你已选择暂不更新，随时可再次点击【立即检查更新】。";
    }

    private void OpenGitHubRepo_Click(object sender, RoutedEventArgs e) => OpenUrl(UpdateService.RepoWebUrl);
    private void OpenGitHubReleases_Click(object sender, RoutedEventArgs e) => OpenUrl($"{UpdateService.RepoWebUrl}/releases");

    // ==================== V2.0.0: TRAY, SPOTLIGHT, AUTOMATION & BACKUP HANDLERS ====================
    private void HideNativeTaskbarAppsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        if (HideNativeTaskbarAppsCheck.IsChecked == true && ShowRunningAppsOnDockCheck.IsChecked != true)
        {
            bool prev = _isLoadingUi;
            _isLoadingUi = true;
            ShowRunningAppsOnDockCheck.IsChecked = true;
            _isLoadingUi = prev;
        }
        ApplyDraftLive();
    }

    private void RestoreNativeTaskbarAppsBtn_Click(object sender, RoutedEventArgs e)
    {
        _controller.RestoreNativeTaskbarAppsImmediately();
        bool prev = _isLoadingUi;
        _isLoadingUi = true;
        HideNativeTaskbarAppsCheck.IsChecked = false;
        _draft.HideRunningAppsFromNativeTaskbar = false;
        _isLoadingUi = prev;
        SaveStatusText.Text = "✓ 已恢复 Windows 原生任务栏应用图标";
    }

    private void HideNativeTrayCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        if (HideNativeTrayCheck.IsChecked == true && ShowTrayWidgetCheck.IsChecked != true)
        {
            bool prev = _isLoadingUi;
            _isLoadingUi = true;
            ShowTrayWidgetCheck.IsChecked = true;
            _isLoadingUi = prev;
        }
        ApplyDraftLive();
    }

    private void RestoreNativeTrayBtn_Click(object sender, RoutedEventArgs e)
    {
        _controller.RestoreNativeTrayImmediately();
        bool prev = _isLoadingUi;
        _isLoadingUi = true;
        HideNativeTrayCheck.IsChecked = false;
        _draft.TrayIntegration.HideNativeWindowsTray = false;
        _isLoadingUi = prev;
        SaveStatusText.Text = "✓ 已恢复 Windows 原生托盘显示";
    }

    private void UpdateTriggerConflictBanner()
    {
        var conflicts = TriggerConflictDetector.FindConflicts(_draft);
        if (conflicts.Count == 0)
        {
            TriggerConflictBanner.Visibility = Visibility.Collapsed;
            return;
        }

        TriggerConflictBanner.Visibility = Visibility.Visible;
        TriggerConflictText.Text = "⚠ 检测到触发器按键冲突：\n" +
            string.Join("\n", conflicts.Select(c => $"• 【{c.FirstName}】与【{c.SecondName}】使用了相同的触发键 ({c.TriggerDisplay})"));
    }

    private void QuickSearchTriggerSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        _draft.EnableQuickSearchTrigger = EnableQuickSearchCheck.IsChecked == true;
        QuickSearchTriggerPanel.IsEnabled = _draft.EnableQuickSearchTrigger;
        ApplyDraftLive();
    }

    private void QuickSearchType_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        if (QuickSearchTypeCombo.SelectedItem is ComboBoxItem ci &&
            Enum.TryParse<ActiveTriggerType>(ci.Tag?.ToString(), out var type))
        {
            _draft.QuickSearchTrigger.TriggerType = type;
            QuickSearchSummaryText.Text = _draft.QuickSearchTrigger.GetDisplayText();
            ApplyDraftLive();
        }
    }

    private void CaptureQuickSearchHotkey_Click(object sender, RoutedEventArgs e)
    {
        _controller.TriggerService.SuspendForCapture(true);
        try
        {
            var dlg = new HotkeyCaptureDialog(_draft.QuickSearchTrigger.TriggerType) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                _draft.QuickSearchTrigger.VirtualKeyCode = dlg.CapturedVirtualKey;
                _draft.QuickSearchTrigger.RequireCtrl = dlg.CapturedCtrl;
                _draft.QuickSearchTrigger.RequireAlt = dlg.CapturedAlt;
                _draft.QuickSearchTrigger.RequireShift = dlg.CapturedShift;
                _draft.QuickSearchTrigger.RequireWin = dlg.CapturedWin;
                QuickSearchSummaryText.Text = _draft.QuickSearchTrigger.GetDisplayText();
                ApplyDraftLive();
            }
        }
        finally
        {
            _controller.TriggerService.SuspendForCapture(false);
        }
    }

    private void OpenQuickSearchNow_Click(object sender, RoutedEventArgs e)
    {
        _controller.OpenQuickSearch();
    }

    private void AutoGameProcessesBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi || !IsLoaded) return;
        var parsed = AutoGameProcessesBox.Text
            .Split([',', '，', ';', '；', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(AutoModeAndContextEvaluator.NormalizeProcessToken)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        _draft.AutoGameModeProcesses = parsed;
        AutoGameProcessesBox.Text = string.Join(", ", parsed);
        ApplyDraftLive();
    }

    private void RefreshContextRulesUi()
    {
        NewContextPresetCombo.ItemsSource = null;
        NewContextPresetCombo.ItemsSource = _draft.GlobalItemSets;
        if (_draft.GlobalItemSets.Count > 0 && NewContextPresetCombo.SelectedIndex < 0)
            NewContextPresetCombo.SelectedIndex = 0;

        foreach (var rule in _draft.ContextPresetRules)
        {
            var preset = _draft.GlobalItemSets.FirstOrDefault(p => p.Id.Equals(rule.TargetPresetId, StringComparison.OrdinalIgnoreCase));
            if (preset is not null) rule.PresetNameSnapshot = preset.Name;
        }
        ContextRulesList.ItemsSource = null;
        ContextRulesList.ItemsSource = _draft.ContextPresetRules;
    }

    private void AddContextRule_Click(object sender, RoutedEventArgs e)
    {
        string proc = AutoModeAndContextEvaluator.NormalizeProcessToken(NewContextProcBox.Text);
        if (string.IsNullOrWhiteSpace(proc))
        {
            MessageBox.Show(this, "请先输入前台软件进程名（如 Code、Photoshop、Premiere）。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (NewContextPresetCombo.SelectedItem is not GlobalItemPreset preset)
        {
            MessageBox.Show(this, "请先选择要自动切换到的全局项目方案。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _draft.ContextPresetRules.RemoveAll(r => r.ProcessName.Equals(proc, StringComparison.OrdinalIgnoreCase));
        _draft.ContextPresetRules.Add(new ContextPresetRule
        {
            ProcessName = proc,
            TargetPresetId = preset.Id,
            PresetNameSnapshot = preset.Name,
            IsEnabled = true
        });
        NewContextProcBox.Text = string.Empty;
        RefreshContextRulesUi();
        ApplyDraftLive();
    }

    private void DeleteContextRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string ruleId)
        {
            _draft.ContextPresetRules.RemoveAll(r => r.Id.Equals(ruleId, StringComparison.OrdinalIgnoreCase));
            RefreshContextRulesUi();
            ApplyDraftLive();
        }
    }

    private void ExportBackup_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "导出 GlassDock 全部配置备份",
            Filter = "GlassDock 配置备份 (*.json)|*.json",
            FileName = $"GlassDock-Backup-{DateTime.Now:yyyyMMdd}.json"
        };
        if (dlg.ShowDialog(this) == true)
        {
            try
            {
                _controller.SettingsService.ExportBackup(_draft, dlg.FileName);
                SaveStatusText.Text = "✓ 已导出配置备份";
                MessageBox.Show(this, $"已成功导出全部配置至：\n{dlg.FileName}", "备份成功", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"导出失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private void ImportBackup_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "导入 GlassDock 配置备份",
            Filter = "GlassDock 配置备份 (*.json)|*.json"
        };
        if (dlg.ShowDialog(this) == true)
        {
            var imported = _controller.SettingsService.ImportBackup(dlg.FileName);
            if (imported is null)
            {
                MessageBox.Show(this, "配置文件无效或超过大小限制，导入已取消。", "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _draft = imported;
            _editingTheme = _controller.ThemeService.ResolveActiveTheme(_draft);
            LoadDraftIntoUi();
            _controller.ApplyUpdatedSettings(_draft.Clone(), persist: true);
            SaveStatusText.Text = "✓ 已导入并应用配置备份";
            MessageBox.Show(this, "已成功导入全部配置并即时生效！", "导入成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private static void OpenUrl(string url)
    {
        if (!UpdateService.IsTrustedGitHubUrl(url))
            return;

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    // ==================== HELPERS ====================
    private static string FormatEdgeName(DockPosition pos) => pos switch
    {
        DockPosition.Bottom => "底部",
        DockPosition.Top => "顶部",
        DockPosition.Left => "左侧",
        DockPosition.Right => "右侧",
        _ => pos.ToString()
    };

    private static Color ParseColor(string hex, Color fallback)
    {
        try
        {
            if (ColorConverter.ConvertFromString(hex) is Color c)
                return c;
        }
        catch { }
        return fallback;
    }

    private static void SelectComboByTag(ComboBox combo, string tagValue)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tagValue, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0)
            combo.SelectedIndex = 0;
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_controller.IsDisposed)
        {
            ApplyDraftLive(persist: true);
        }
    }
}
