using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GlassDock.Models;
using GlassDock.Native;
using GlassDock.Services;
using GlassDock.UI.Dialogs;

namespace GlassDock.UI;

public partial class SettingsWindow : Window
{
    private readonly DockController _controller;
    private AppSettings _draft;
    private bool _isLoadingUi = true;
    private List<StartupAppInfo> _allScannedStartupApps = [];
    private List<FrequentItem> _cachedFrequentItems = [];

    public SettingsWindow(DockController controller)
    {
        _controller = controller;
        _draft = controller.CurrentSettings.Clone();
        _isLoadingUi = true;
        InitializeComponent();

        SourceInitialized += (_, _) => WindowBackdropHelper.ApplyModernSettingsBackdrop(this);
        Loaded += SettingsWindow_Loaded;
    }

    private async void SettingsWindow_Loaded(object sender, RoutedEventArgs e)
    {
        PopulateMonitors();
        LoadDraftIntoUi();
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
            string label = $"显示器 {i + 1} ({m.Width}×{m.Height})";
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
            // Page 1: Appearance & Position
            PosTopRadio.IsChecked = _draft.Position == DockPosition.Top;
            PosBottomRadio.IsChecked = _draft.Position == DockPosition.Bottom;
            PosLeftRadio.IsChecked = _draft.Position == DockPosition.Left;
            PosRightRadio.IsChecked = _draft.Position == DockPosition.Right;

            PrimaryMonitorCombo.SelectedIndex = Math.Clamp(_draft.MonitorIndex, 0, Math.Max(0, PrimaryMonitorCombo.Items.Count - 1));
            AdaptiveEdgeCheck.IsChecked = _draft.EnableAdaptiveEdgeSummon;
            AdaptiveFollowCursorCheck.IsChecked = _draft.AdaptiveFollowCursorPosition;
            AdaptiveFollowCursorCheck.IsEnabled = _draft.EnableAdaptiveEdgeSummon;

            SelectComboByTag(ThemeCombo, _draft.Theme.ToString());
            IconSizeSlider.Value = _draft.IconSize;
            DockScaleSlider.Value = _draft.DockScale;
            OpacitySlider.Value = _draft.Opacity;
            GlassFillSlider.Value = _draft.GlassFillOpacity;
            BorderOpacitySlider.Value = _draft.BorderOpacity;
            CornerRadiusSlider.Value = _draft.CornerRadius;
            EdgeOffsetSlider.Value = _draft.EdgeOffsetPx;
            ShowLabelsCheck.IsChecked = _draft.ShowLabels;
            HoverZoomCheck.IsChecked = _draft.EnableHoverZoom;
            UpdateSliderLabels();

            // Page 2: Multi-Dock
            EnableMultiDockCheck.IsChecked = _draft.EnableMultiDock;
            RefreshDockInstancesList(selectIndex: 0);

            // Page 3: Modes & Triggers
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
            UpdateTriggerPanelsVisibility();

            EdgeThicknessSlider.Value = _draft.EdgeTriggerThicknessPx;
            EdgeDelaySlider.Value = _draft.EdgeHoverDelayMs;
            AutoHideDelaySlider.Value = _draft.AutoHideDelayMs;
            UpdateSliderLabels();

            AutoStartCheck.IsChecked = _draft.AutoStartWithWindows || _controller.AutoStartService.IsEnabled();
            StartMinimizedCheck.IsChecked = _draft.StartMinimizedToTray;

            // Page 4: Global Items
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
        OpacityVal.Text = $"{(int)Math.Round(OpacitySlider.Value * 100)}%";
        GlassFillVal.Text = $"{(int)Math.Round(GlassFillSlider.Value * 100)}%";
        BorderOpacityVal.Text = $"{(int)Math.Round(BorderOpacitySlider.Value * 100)}%";
        CornerRadiusVal.Text = $"{(int)Math.Round(CornerRadiusSlider.Value)} px";
        EdgeOffsetVal.Text = $"{(int)Math.Round(EdgeOffsetSlider.Value)} px";

        EdgeThicknessVal.Text = $"{(int)Math.Round(EdgeThicknessSlider.Value)} px";
        EdgeDelayVal.Text = $"{(int)Math.Round(EdgeDelaySlider.Value)} ms";
        AutoHideDelayVal.Text = $"{(int)Math.Round(AutoHideDelaySlider.Value)} ms";
        DoubleTapMsVal.Text = $"{(int)Math.Round(DoubleTapMsSlider.Value)} ms";
        MouseIntervalLabel.Text = $"连点判定窗口: {(int)Math.Round(MouseIntervalSlider.Value)} ms";
    }

    private void UpdateTriggerPanelsVisibility()
    {
        var type = _draft.Trigger.TriggerType;
        DoubleTapOptionsPanel.Visibility = type == ActiveTriggerType.KeyDoubleTap ? Visibility.Visible : Visibility.Collapsed;
        MouseTriggerOptionsPanel.Visibility = type == ActiveTriggerType.MouseMultiClick ? Visibility.Visible : Visibility.Collapsed;
        CaptureHotkeyButton.Visibility = type == ActiveTriggerType.MouseMultiClick ? Visibility.Collapsed : Visibility.Visible;
        TriggerSummaryText.Text = _draft.Trigger.GetDisplayText();
    }

    private void ApplyDraftLive(bool persist = true)
    {
        if (_isLoadingUi) return;

        // Read Page 1
        if (PosTopRadio.IsChecked == true) _draft.Position = DockPosition.Top;
        else if (PosBottomRadio.IsChecked == true) _draft.Position = DockPosition.Bottom;
        else if (PosLeftRadio.IsChecked == true) _draft.Position = DockPosition.Left;
        else if (PosRightRadio.IsChecked == true) _draft.Position = DockPosition.Right;

        if (PrimaryMonitorCombo.SelectedItem is ComboBoxItem pm && pm.Tag is int mIdx)
            _draft.MonitorIndex = mIdx;

        _draft.EnableAdaptiveEdgeSummon = AdaptiveEdgeCheck.IsChecked == true;
        _draft.AdaptiveFollowCursorPosition = AdaptiveFollowCursorCheck.IsChecked == true;
        AdaptiveFollowCursorCheck.IsEnabled = _draft.EnableAdaptiveEdgeSummon;

        if (ThemeCombo.SelectedItem is ComboBoxItem ti && Enum.TryParse<GlassTheme>(ti.Tag?.ToString(), out var theme))
            _draft.Theme = theme;

        _draft.IconSize = Math.Round(IconSizeSlider.Value);
        _draft.DockScale = Math.Round(DockScaleSlider.Value, 2);
        _draft.Opacity = Math.Round(OpacitySlider.Value, 2);
        _draft.GlassFillOpacity = Math.Round(GlassFillSlider.Value, 2);
        _draft.BorderOpacity = Math.Round(BorderOpacitySlider.Value, 2);
        _draft.CornerRadius = Math.Round(CornerRadiusSlider.Value);
        _draft.EdgeOffsetPx = (int)Math.Round(EdgeOffsetSlider.Value);
        if (!_draft.EnableMultiDock && _draft.Docks.Count > 0)
        {
            _draft.Docks[0].Position = _draft.Position;
            _draft.Docks[0].MonitorIndex = _draft.MonitorIndex;
            _draft.Docks[0].EdgeOffsetPx = _draft.EdgeOffsetPx;
        }
        _draft.ShowLabels = ShowLabelsCheck.IsChecked == true;
        _draft.EnableHoverZoom = HoverZoomCheck.IsChecked == true;

        // Read Page 2 master flag
        _draft.EnableMultiDock = EnableMultiDockCheck.IsChecked == true;

        // Read Page 3
        _draft.Mode = GameModeRadio.IsChecked == true ? AppMode.Game : AppMode.Work;
        _draft.AllowFloatAboveNonFullscreen = AllowFloatNonFsCheck.IsChecked == true;
        _draft.AllowFloatAboveBorderlessFullscreen = AllowFloatBorderlessCheck.IsChecked == true;
        AllowFloatBorderlessCheck.IsEnabled = _draft.AllowFloatAboveNonFullscreen;

        if (SummonEdgeRadio.IsChecked == true) _draft.SummonMode = SummonMode.EdgeHover;
        else if (SummonActiveRadio.IsChecked == true) _draft.SummonMode = SummonMode.ActiveTrigger;
        else if (SummonAlwaysRadio.IsChecked == true) _draft.SummonMode = SummonMode.AlwaysVisible;
        else _draft.SummonMode = SummonMode.Both;

        _draft.EdgeTriggerThicknessPx = (int)Math.Round(EdgeThicknessSlider.Value);
        _draft.EdgeHoverDelayMs = (int)Math.Round(EdgeDelaySlider.Value);
        _draft.AutoHideDelayMs = (int)Math.Round(AutoHideDelaySlider.Value);
        _draft.StartMinimizedToTray = StartMinimizedCheck.IsChecked == true;

        // Read Page 5
        _draft.EnableFrequentItems = EnableFrequentCheck.IsChecked == true;
        _draft.FrequentMaxCount = (int)Math.Round(FrequentMaxSlider.Value);
        _draft.FrequentIncludeApps = FreqAppsCheck.IsChecked == true;
        _draft.FrequentIncludeFolders = FreqFoldersCheck.IsChecked == true;
        _draft.FrequentIncludeFiles = FreqFilesCheck.IsChecked == true;

        UpdateModeBadges();
        UpdateSliderLabels();
        UpdateTriggerPanelsVisibility();

        _controller.ApplyUpdatedSettings(_draft.Clone(), persist);
        if (persist)
        {
            SaveStatusText.Text = $"✓ 已自动保存 ({DateTime.Now:HH:mm:ss})";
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
        var dlg = new ItemEditDialog { Owner = this };
        if (dlg.ShowDialog() == true && dlg.ResultDockItem is not null)
        {
            SelectedDockInstance.CustomItems.Add(dlg.ResultDockItem);
            RefreshCustomDockItemsGrid();
            DockInstancesList.Items.Refresh();
            ApplyDraftLive();
        }
    }

    private void CustomDockEditItem_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDockInstance is null || CustomDockItemsGrid.SelectedItem is not DockItem selected) return;
        int idx = SelectedDockInstance.CustomItems.IndexOf(selected);
        var dlg = new ItemEditDialog(selected) { Owner = this };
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

    private void AutoStartCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi) return;
        bool want = AutoStartCheck.IsChecked == true;
        _draft.AutoStartWithWindows = want;
        bool ok = _controller.AutoStartService.SetEnabled(want);
        if (!ok && want)
        {
            MessageBox.Show(this,
                "当前可能以开发托管模式运行，未能写入开机自启项。打包为独立 GlassDock.exe 后即可正常启用开机自启动。",
                "开机自启动提示", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        ApplyDraftLive();
    }

    // ==================== PAGE 4: GLOBAL ITEMS ====================
    private void RefreshGlobalItemsGrid()
    {
        for (int i = 0; i < _draft.PinnedItems.Count; i++)
            _draft.PinnedItems[i].Order = i;

        GlobalItemsGrid.ItemsSource = null;
        GlobalItemsGrid.ItemsSource = _draft.PinnedItems;
    }

    private void GlobalItemAdd_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new ItemEditDialog { Owner = this };
        if (dlg.ShowDialog() == true && dlg.ResultDockItem is not null)
        {
            _draft.PinnedItems.Add(dlg.ResultDockItem);
            RefreshGlobalItemsGrid();
            ApplyDraftLive();
        }
    }

    private void GlobalItemEdit_Click(object sender, RoutedEventArgs e)
    {
        if (GlobalItemsGrid.SelectedItem is not DockItem selected) return;
        int idx = _draft.PinnedItems.IndexOf(selected);
        var dlg = new ItemEditDialog(selected) { Owner = this };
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
        var (ok, _, err) = _controller.LauncherService.Launch(
            selected.Name, selected.TargetPath, selected.Arguments, selected.WorkingDirectory, selected.Kind);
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
        _controller.LauncherService.Launch(item.Name, item.TargetPath, kind: item.Kind);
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
        if (ProfileColorCombo.SelectedItem is ComboBoxItem ci && ci.Tag is string hex)
            SelectedProfile.AccentColor = hex;

        ProfilesList.Items.Refresh();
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
        var dlg = new ItemEditDialog(null, nextOrder) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.ResultProfileItem is not null)
        {
            SelectedProfile.Items.Add(dlg.ResultProfileItem);
            RefreshProfileItemsGrid();
            ApplyDraftLive();
        }
    }

    private void ProfileItemEdit_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is null || ProfileItemsGrid.SelectedItem is not ProfileLaunchItem item) return;
        int idx = SelectedProfile.Items.FindIndex(x => x.Id == item.Id);
        var dlg = new ItemEditDialog(item, item.LaunchOrder) { Owner = this };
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
        ApplyDraftLive();
    }

    // ==================== PAGE 7: STARTUP APPS SCANNER ====================
    private async void RescanStartup_Click(object sender, RoutedEventArgs e) => await RefreshStartupGridAsync();

    private async void ShowSystemStartupCheck_Changed(object sender, RoutedEventArgs e) => await RefreshStartupGridAsync();

    private void StartupSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyStartupSearchFilter();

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

    private void ApplyStartupSearchFilter()
    {
        string q = StartupSearchBox.Text.Trim();
        var filtered = string.IsNullOrWhiteSpace(q)
            ? _allScannedStartupApps
            : _allScannedStartupApps.Where(a =>
                a.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.ExecutablePath.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.Source.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        StartupGrid.ItemsSource = null;
        StartupGrid.ItemsSource = filtered;

        int nonSysCount = filtered.Count(a => !a.IsSystemApp);
        StartupSummaryText.Text = ShowSystemStartupCheck.IsChecked == true
            ? $"共读取到 {filtered.Count} 项开机自启程序（其中非系统第三方应用 {nonSysCount} 项）。"
            : $"共读取到 {nonSysCount} 项开机自启动的非系统程序应用（已自动过滤 Windows 系统内置组件）。";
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
        ApplyDraftLive();
        SaveStatusText.Text = $"✓ 已添加到方案“{profile.Name}”";
    }

    private void LaunchStartupApp_Click(object sender, RoutedEventArgs e)
    {
        if (StartupGrid.SelectedItem is not StartupAppInfo app) return;
        string target = string.IsNullOrWhiteSpace(app.ExecutablePath) ? app.Command : app.ExecutablePath;
        var (ok, _, err) = _controller.LauncherService.Launch(app.Name, target, kind: DockItemKind.Application);
        if (!ok)
            MessageBox.Show(this, $"启动失败：{err}", "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void OpenStartupFolder_Click(object sender, RoutedEventArgs e)
    {
        if (StartupGrid.SelectedItem is not StartupAppInfo app) return;
        string target = string.IsNullOrWhiteSpace(app.ExecutablePath) ? app.RegistryLocation : app.ExecutablePath;
        _controller.LauncherService.OpenContainingFolder(target);
    }

    // ==================== HELPERS ====================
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
        ApplyDraftLive(persist: true);
    }
}
