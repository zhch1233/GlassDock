using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using GlassDock.Models;
using GlassDock.Native;
using GlassDock.Services;

namespace GlassDock.UI;

public partial class DockWindow : Window
{
    private const string ReorderDragFormat = "GlassDock.ItemReorderId";

    private readonly IconService _iconService;
    private readonly DispatcherTimer _autoHideTimer;

    private AppSettings _settings = new();
    private DockInstanceConfig _dockConfig = new();
    private DockThemeDefinition _activeTheme = DockThemeDefinition.CreateBuiltInPresets()[0];
    private List<FrequentItem> _frequentItems = [];
    private HashSet<string> _runningProcesses = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<RunningAppWindowInfo> _openWindows = Array.Empty<RunningAppWindowInfo>();
    private string _lastRunningAppsSignature = string.Empty;
    private SystemTraySnapshot? _lastTraySnapshot;

    // Live references for flicker-free updates
    private readonly List<(string? ProcessName, Rectangle Indicator)> _runningDotBindings = [];
    private readonly List<(Border Tile, ScaleTransform Scale)> _pinnedTiles = [];
    private StackPanel? _trayAppsMiniPanel;
    private TextBlock? _trayImeText;
    private TextBlock? _trayNetText;
    private Border? _trayNetBtn;
    private TextBlock? _trayVolText;
    private Border? _trayVolBtn;
    private TextBlock? _trayBatText;
    private Border? _trayBatBtn;
    private TextBlock? _trayTimeText;
    private TextBlock? _trayDateText;
    private TextBlock? _trayStatsText;
    private Border? _trayStatsPill;

    // Drag-and-drop reorder state
    private Point _dragStartPoint;
    private string? _draggingItemId;

    private DockPosition _activePosition = DockPosition.Bottom;
    private int _activeMonitorIndex;
    private double _activeAlignmentRatio = 0.5;
    private bool _isTemporarilyRelocated;
    private bool _isMouseInside;
    private bool _isContextMenuOpen;
    private bool _isCurrentlyShown;
    private bool _hasShownOnce;
    private bool? _lastAppliedTopMost;

    public string DockId => _dockConfig.Id;
    public DockPosition ActivePosition => _activePosition;
    public bool IsCurrentlyShown => _isCurrentlyShown;
    public bool IsTemporarilyRelocated => _isTemporarilyRelocated;
    public bool IsAutoHideEnabled { get; set; } = true;
    public bool AllowClose { get; set; }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            HideDockImmediate();
            return;
        }
        base.OnClosing(e);
    }

    public event Action<DockItem, bool>? ItemLaunchRequested; // (item, forceNewInstance)
    public event Action<DockItem>? ItemCloseWindowRequested;
    public event Action<RunningAppWindowInfo>? RunningWindowClicked;
    public event Action<RunningAppWindowInfo>? RunningWindowMinimizeRequested;
    public event Action<RunningAppWindowInfo>? RunningWindowCloseRequested;
    public event Action<RunningAppWindowInfo>? RunningWindowPinRequested;
    public event Action? RestoreNativeTaskbarAppsRequested;
    public event Action<string, DockItem>? ItemRemoveRequested;
    public event Action<string, string, string>? ItemReorderedRequested; // (dockId, sourceItemId, targetItemId)
    public event Action<string>? OpenFolderRequested;
    public event Action<FrequentItem>? FrequentItemLaunchRequested;
    public event Action<FrequentItem>? FrequentItemPinRequested;
    public event Action<string>? ProfileRunRequested;
    public event Action<string, string[]>? FilesDroppedOnDock;
    public event Action? OpenSettingsRequested;
    public event Action? EnterGameModeRequested;
    public event Action<bool>? ToggleAlwaysShowRequested;
    public event Action<string>? SwitchGlobalPresetRequested;
    public event Action<int>? CycleGlobalPresetRequested;
    public event Action<string>? SwitchThemeRequested;
    public event Action? QuickSearchRequested;
    public event Action<Point>? TrayAppsDrawerRequested;
    public event Action<Point>? TrayNativeOverflowRequested;
    public event Action? TrayImeSwitcherRequested;
    public event Action<Dialogs.SystemFlyoutKind, Point>? TrayFlyoutRequested;
    public event Action<ActiveTrayAppInfo>? TrayAppClicked;
    public event Action<ActiveTrayAppInfo, bool>? TrayAppExitRequested;
    public event Action? TrayVolumeMuteToggleRequested;
    public event Action<int>? TrayVolumeDeltaRequested;
    public event Action? RestoreNativeTrayRequested;

    public DockWindow(IconService iconService)
    {
        InitializeComponent();
        _iconService = iconService;

        _autoHideTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(650)
        };
        _autoHideTimer.Tick += AutoHideTimer_Tick;

        SourceInitialized += (_, _) =>
        {
            WindowBackdropHelper.ConfigureDockWindowStyles(this, noActivate: true);
            WindowBackdropHelper.ApplyOptionalAcrylicBackdrop(this, _settings.EnableWin11AcrylicBlur);
        };
    }

    public IntPtr GetHandle() => new WindowInteropHelper(this).Handle;

    public void Configure(
        AppSettings settings,
        DockInstanceConfig dockConfig,
        List<FrequentItem> frequentItems,
        DockThemeDefinition? resolvedTheme = null)
    {
        _settings = settings;
        _dockConfig = dockConfig.Clone();
        _frequentItems = frequentItems;
        _activeTheme = (resolvedTheme ?? DockThemeDefinition.CreateBuiltInPresets()[0]).Clone();
        _activeTheme.Normalize();

        if (!_isTemporarilyRelocated)
        {
            _activePosition = _dockConfig.Position;
            _activeMonitorIndex = _dockConfig.MonitorIndex;
            _activeAlignmentRatio = _dockConfig.EdgeAlignmentRatio;
        }

        _autoHideTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(settings.AutoHideDelayMs, 150, 5000));
        bool alwaysVisible = settings.AlwaysShowDock || settings.SummonMode == SummonMode.AlwaysVisible;
        IsAutoHideEnabled = !alwaysVisible;

        if (IsLoaded)
        {
            WindowBackdropHelper.ApplyOptionalAcrylicBackdrop(this, _settings.EnableWin11AcrylicBlur);
        }

        ApplyVisualTheme();
        RebuildContents();
        if (_lastTraySnapshot is not null)
        {
            UpdateSystemTraySnapshot(_lastTraySnapshot);
        }
        UpdateLayout();
        RepositionToActiveEdge();
    }

    /// <summary>
    /// Smoothly updates running-app blue indicator pills (including multi-process / tray apps like Steam)
    /// and updates the dynamic Running Apps Strip when enabled on this dock.
    /// </summary>
    public void UpdateRunningAppsSnapshot(RunningAppsSnapshot snapshot)
    {
        _runningProcesses = snapshot.AllRunningProcessNames;
        _openWindows = snapshot.OpenWindows;
        bool showDots = _settings.ShowRunningIndicators;

        foreach (var (procName, dot) in _runningDotBindings)
        {
            bool isRunning = showDots &&
                             RunningProcessTrackerService.IsProcessNameRunning(procName, _runningProcesses);
            dot.Visibility = isRunning ? Visibility.Visible : Visibility.Collapsed;
        }

        RefreshRunningAppsStripIfChanged();
    }

    public void UpdateRunningProcesses(HashSet<string> runningProcessNames)
    {
        UpdateRunningAppsSnapshot(new RunningAppsSnapshot(runningProcessNames, _openWindows));
    }

    private void RefreshRunningAppsStripIfChanged()
    {
        bool showStrip = _settings.EnableMultiDock
            ? _dockConfig.ShowRunningApps
            : _settings.ShowRunningAppsOnDock;

        if (!showStrip)
        {
            if (RunningAppsPanel.Visibility != Visibility.Collapsed)
            {
                RunningAppsPanel.Children.Clear();
                RunningAppsPanel.Visibility = Visibility.Collapsed;
                RunningAppsDivider.Visibility = Visibility.Collapsed;
                _lastRunningAppsSignature = string.Empty;
                RepositionToActiveEdge();
            }
            return;
        }

        // Collect process names already represented by pinned tiles on this dock so we avoid duplicate icons
        var pinnedProcNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in _settings.ResolveItemsForDock(_dockConfig))
        {
            string? pn = RunningProcessTrackerService.ExtractNormalizedProcessName(p.TargetPath);
            if (!string.IsNullOrWhiteSpace(pn))
            {
                pinnedProcNames.Add(pn);
                pinnedProcNames.Add(pn + "webhelper");
            }
        }

        // Deduplicate multiple windows of the same app (except File Explorer folders which show distinctly)
        var displayWindows = new List<RunningAppWindowInfo>();
        var seenApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in _openWindows)
        {
            if (pinnedProcNames.Contains(w.ProcessName))
                continue;

            string dedupeKey = w.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)
                ? $"explorer:{w.Handle.ToInt64()}"
                : w.ProcessName;

            if (seenApps.Add(dedupeKey))
                displayWindows.Add(w);
        }

        string sig = string.Join("|", displayWindows.Select(w => $"{w.Handle.ToInt64()}:{(w.IsForeground ? 1 : 0)}:{(w.IsMinimized ? 1 : 0)}"));
        if (sig == _lastRunningAppsSignature)
            return;

        _lastRunningAppsSignature = sig;
        RunningAppsPanel.Children.Clear();

        if (displayWindows.Count == 0)
        {
            RunningAppsPanel.Visibility = Visibility.Collapsed;
            RunningAppsDivider.Visibility = Visibility.Collapsed;
            RepositionToActiveEdge();
            return;
        }

        var el = _activeTheme.Elements;
        Color textCol = ParseColorOrDefault(el.TextColor, Color.FromRgb(240, 244, 252));
        Brush textBrush = new SolidColorBrush(textCol);
        Color hoverCol = ParseColorOrDefault(el.HoverBackground, Colors.White);
        byte hoverAlpha = (byte)Math.Clamp((int)Math.Round(el.HoverOpacity * 255), 10, 180);
        Brush hoverBg = new SolidColorBrush(Color.FromArgb(hoverAlpha, hoverCol.R, hoverCol.G, hoverCol.B));

        foreach (var win in displayWindows)
        {
            RunningAppsPanel.Children.Add(CreateRunningAppTile(win, _settings.IconSize * 0.92, textBrush, hoverBg));
        }

        RunningAppsDivider.Visibility = Visibility.Visible;
        RunningAppsPanel.Visibility = Visibility.Visible;
        UpdateLayout();
        RepositionToActiveEdge();
    }

    private UIElement CreateRunningAppTile(RunningAppWindowInfo win, double iconSize, Brush textBrush, Brush hoverBg)
    {
        var iconKind = win.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)
            ? DockItemKind.Folder
            : DockItemKind.Application;
        var iconSource = _iconService.GetIcon(win.ExecutablePath, iconKind);

        var img = new Image
        {
            Source = iconSource,
            Width = iconSize,
            Height = iconSize,
            Stretch = Stretch.Uniform,
            Opacity = win.IsMinimized ? 0.72 : 1.0
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        stack.Children.Add(img);

        if (_settings.ShowLabels)
        {
            stack.Children.Add(new TextBlock
            {
                Text = Truncate(win.DisplayName, 9),
                Foreground = textBrush,
                FontSize = 10,
                Margin = new Thickness(0, 2, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            });
        }

        var indicator = new Rectangle
        {
            Width = win.IsForeground ? 14 : 7,
            Height = 3.5,
            RadiusX = 1.75,
            RadiusY = 1.75,
            Fill = new SolidColorBrush(win.IsForeground ? Color.FromRgb(94, 188, 255) : Color.FromRgb(140, 198, 255)),
            Margin = new Thickness(0, 3, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        stack.Children.Add(indicator);

        var scale = new ScaleTransform(1.0, 1.0);
        var tile = new Border
        {
            Child = stack,
            Background = win.IsForeground ? new SolidColorBrush(Color.FromArgb(34, 77, 163, 255)) : Brushes.Transparent,
            CornerRadius = new CornerRadius(_activeTheme.Elements.IconTileCornerRadius),
            Padding = new Thickness(6),
            Margin = new Thickness(2),
            Cursor = Cursors.Hand,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = scale,
            ToolTip = CreateRichToolTip(win.DisplayName, win.IsForeground ? "运行中 · 当前活动窗口" : (win.IsMinimized ? "运行中 · 已最小化" : "运行中"), win.WindowTitle)
        };
        ConfigureToolTipTiming(tile);
        AttachHoverAnimation(tile, scale, hoverBg);

        var captured = win;
        tile.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            RunningWindowClicked?.Invoke(captured);
        };

        var menu = new ContextMenu();
        menu.Opened += (_, _) => _isContextMenuOpen = true;
        menu.Closed += (_, _) =>
        {
            _isContextMenuOpen = false;
            ScheduleAutoHideIfNeeded();
        };

        var focusMi = new MenuItem { Header = $"切换到 {win.DisplayName}" };
        focusMi.Click += (_, _) => RunningWindowClicked?.Invoke(captured);
        menu.Items.Add(focusMi);

        var minMi = new MenuItem { Header = "最小化窗口" };
        minMi.Click += (_, _) => RunningWindowMinimizeRequested?.Invoke(captured);
        menu.Items.Add(minMi);

        if (!string.IsNullOrWhiteSpace(win.ExecutablePath) && !win.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
        {
            var pinMi = new MenuItem { Header = "固定到工具栏" };
            pinMi.Click += (_, _) => RunningWindowPinRequested?.Invoke(captured);
            menu.Items.Add(pinMi);
        }

        menu.Items.Add(new Separator());

        var closeMi = new MenuItem { Header = "关闭窗口" };
        closeMi.Click += (_, _) => RunningWindowCloseRequested?.Invoke(captured);
        menu.Items.Add(closeMi);

        tile.ContextMenu = menu;
        return tile;
    }

    /// <summary>
    /// Updates live System Tray Widget telemetry (clock, date, battery, network, volume, IME, CPU/RAM, tray apps)
    /// without flickering or rebuilding the rest of the dock.
    /// </summary>
    public void UpdateSystemTraySnapshot(SystemTraySnapshot snapshot)
    {
        _lastTraySnapshot = snapshot;
        if (TrayWidgetPanel.Visibility != Visibility.Visible)
            return;

        if (_trayTimeText is not null)
            _trayTimeText.Text = snapshot.TimeText;

        if (_trayDateText is not null)
            _trayDateText.Text = snapshot.DateText;

        if (_trayImeText is not null)
            _trayImeText.Text = snapshot.ImeLabel;

        if (_trayNetText is not null && _trayNetBtn is not null)
        {
            _trayNetText.Text = !snapshot.IsNetworkConnected ? "\uF384" : (snapshot.IsWifi ? "\uE701" : "\uE839");
            _trayNetBtn.ToolTip = CreateRichToolTip(snapshot.NetworkLabel, "点击弹出网络状态与 Wi-Fi 控制面板", null);
        }

        if (_trayVolText is not null && _trayVolBtn is not null)
        {
            _trayVolText.Text = snapshot.IsMuted || snapshot.VolumePercent == 0
                ? "\uE74F"
                : (snapshot.VolumePercent < 34 ? "\uE993" : (snapshot.VolumePercent < 67 ? "\uE994" : "\uE995"));
            _trayVolBtn.ToolTip = CreateRichToolTip(snapshot.VolumeTooltip, "左键弹出声音与分应用控制面板 · 滚轮调音量 · 右键静音", null);
        }

        if (_trayBatText is not null && _trayBatBtn is not null)
        {
            if (snapshot.HasBattery)
            {
                _trayBatBtn.Visibility = Visibility.Visible;
                _trayBatText.Text = GetWin11BatteryGlyph(snapshot.BatteryPercent, snapshot.IsCharging);
                _trayBatBtn.ToolTip = CreateRichToolTip(
                    $"电源 · 电量 {snapshot.BatteryPercent}%",
                    snapshot.IsCharging ? (snapshot.BatteryPercent >= 100 ? "已充满 · 已接通电源" : "正在接通电源充电") : "正在使用电池供电",
                    "点击弹出电量与电源模式面板");
            }
            else
            {
                _trayBatBtn.Visibility = Visibility.Collapsed;
            }
        }

        if (_trayStatsText is not null && _trayStatsPill is not null)
        {
            _trayStatsText.Text = $"CPU {snapshot.CpuPercent}% · RAM {snapshot.RamPercent}%";
        }

        if (_trayAppsMiniPanel is not null)
        {
            RebuildMiniTrayAppIcons(snapshot.ActiveTrayApps);
        }
    }

    private static string GetWin11BatteryGlyph(int percent, bool isCharging)
    {
        int level = Math.Clamp((int)Math.Round(percent / 10.0), 0, 10);
        if (isCharging)
        {
            return level switch
            {
                0 => "\uE85A",
                1 => "\uE85B",
                2 => "\uE85C",
                3 => "\uE85D",
                4 => "\uE85E",
                5 => "\uE85F",
                6 => "\uE860",
                7 => "\uE861",
                8 => "\uE862",
                9 => "\uE83E",
                _ => "\uEA93"
            };
        }

        return level switch
        {
            0 => "\uE850",
            1 => "\uE851",
            2 => "\uE852",
            3 => "\uE853",
            4 => "\uE854",
            5 => "\uE855",
            6 => "\uE856",
            7 => "\uE857",
            8 => "\uE858",
            9 => "\uE859",
            _ => "\uE83F"
        };
    }

    private void RebuildMiniTrayAppIcons(IReadOnlyList<ActiveTrayAppInfo> apps)
    {
        if (_trayAppsMiniPanel is null) return;
        _trayAppsMiniPanel.Children.Clear();

        // Only inline-promote apps that are genuinely promoted in Windows native tray (matching Win11 behavior!)
        var promoted = apps.Where(a => a.IsPromoted).Take(4).ToList();
        if (promoted.Count == 0)
            promoted = apps.Take(2).ToList();
        foreach (var app in promoted)
        {
            var icon = _iconService.GetIcon(app.ExecutablePath, DockItemKind.Application);
            var img = new Image
            {
                Source = icon,
                Width = 17,
                Height = 17,
                Stretch = Stretch.Uniform
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

            var miniBtn = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent,
                Margin = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = img,
                ToolTip = CreateRichToolTip(app.Name, "后台托盘应用 · 左键唤出 · 右键关闭", app.Tooltip)
            };
            ConfigureToolTipTiming(miniBtn);
            miniBtn.MouseEnter += (_, _) => miniBtn.Background = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255));
            miniBtn.MouseLeave += (_, _) => miniBtn.Background = Brushes.Transparent;
            var captured = app;
            miniBtn.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                TrayAppClicked?.Invoke(captured);
            };

            var menu = new ContextMenu();
            menu.Opened += (_, _) => _isContextMenuOpen = true;
            menu.Closed += (_, _) =>
            {
                _isContextMenuOpen = false;
                ScheduleAutoHideIfNeeded();
            };

            var openMi = new MenuItem { Header = $"▶ 唤出 {captured.Name}" };
            openMi.Click += (_, _) => TrayAppClicked?.Invoke(captured);
            menu.Items.Add(openMi);

            if (!string.IsNullOrWhiteSpace(captured.ExecutablePath))
            {
                var folderMi = new MenuItem { Header = "📂 打开所在文件夹" };
                folderMi.Click += (_, _) => OpenFolderRequested?.Invoke(captured.ExecutablePath);
                menu.Items.Add(folderMi);
            }

            menu.Items.Add(new Separator());

            var exitMi = new MenuItem { Header = $"✕ 退出 / 关闭 {captured.Name}" };
            exitMi.Click += (_, _) => TrayAppExitRequested?.Invoke(captured, false);
            menu.Items.Add(exitMi);

            var killMi = new MenuItem { Header = "⚠ 强制结束进程树" };
            killMi.Click += (_, _) => TrayAppExitRequested?.Invoke(captured, true);
            menu.Items.Add(killMi);

            miniBtn.ContextMenu = menu;
            _trayAppsMiniPanel.Children.Add(miniBtn);
        }
    }

    /// <summary>
    /// Dynamically relocates and re-orients this dock to a new screen edge &amp; cursor anchor (Adaptive Edge Summon).
    /// </summary>
    public void RelocateAdaptively(AdaptiveEdgeHit hit, bool followCursorPosition)
    {
        double targetAlign = followCursorPosition ? hit.NormalizedAnchorRatio : 0.5;
        bool sameEdgeAlreadyShown =
            _isCurrentlyShown &&
            _activeMonitorIndex == hit.MonitorIndex &&
            _activePosition == hit.Edge;

        if (sameEdgeAlreadyShown)
        {
            _autoHideTimer.Stop();
            return;
        }

        bool edgeChanged = _activePosition != hit.Edge;

        _isTemporarilyRelocated = true;
        _activeMonitorIndex = hit.MonitorIndex;
        _activePosition = hit.Edge;
        _activeAlignmentRatio = targetAlign;

        ApplyOrientation(_activePosition);
        if (edgeChanged)
        {
            RebuildContents();
            if (_lastTraySnapshot is not null)
                UpdateSystemTraySnapshot(_lastTraySnapshot);
        }
        UpdateLayout();
        RepositionToActiveEdge();
    }

    public void ResetToConfiguredPlacement()
    {
        if (!_isTemporarilyRelocated &&
            _activePosition == _dockConfig.Position &&
            _activeMonitorIndex == _dockConfig.MonitorIndex &&
            Math.Abs(_activeAlignmentRatio - _dockConfig.EdgeAlignmentRatio) < 0.001)
        {
            return;
        }

        _isTemporarilyRelocated = false;
        _activePosition = _dockConfig.Position;
        _activeMonitorIndex = _dockConfig.MonitorIndex;
        _activeAlignmentRatio = _dockConfig.EdgeAlignmentRatio;

        ApplyOrientation(_activePosition);
        RebuildContents();
        if (_lastTraySnapshot is not null)
            UpdateSystemTraySnapshot(_lastTraySnapshot);
        UpdateLayout();
        RepositionToActiveEdge();
    }

    public void ApplyTopMostState(bool topMost, bool force = false)
    {
        if (!force && _lastAppliedTopMost == topMost)
            return;

        if (!force && (_isMouseInside || _isContextMenuOpen) && _lastAppliedTopMost == true && topMost)
            return;

        _lastAppliedTopMost = topMost;
        Topmost = topMost;
        if (IsLoaded)
        {
            WindowBackdropHelper.SetTopMostNoActivate(this, topMost);
        }
    }

    public void ShowDock(bool topMost, bool startAutoHideCountdown = true, int? initialGraceMs = null)
    {
        _autoHideTimer.Stop();

        if (!_isCurrentlyShown || Visibility != Visibility.Visible)
        {
            _isCurrentlyShown = true;
            Opacity = 0;

            if (!_hasShownOnce)
            {
                _hasShownOnce = true;
                Show();
            }
            else
            {
                Visibility = Visibility.Visible;
            }

            ApplyTopMostState(topMost, force: true);
            UpdateLayout();
            RepositionToActiveEdge();
            AnimateEntrance();
        }
        else
        {
            ApplyTopMostState(topMost, force: false);
            RepositionToActiveEdge();
            Opacity = _settings.Opacity;
        }

        if (startAutoHideCountdown && IsAutoHideEnabled && !_isMouseInside && !_isContextMenuOpen)
        {
            int delayMs = initialGraceMs.HasValue
                ? Math.Max(initialGraceMs.Value, _settings.AutoHideDelayMs)
                : _settings.AutoHideDelayMs;
            _autoHideTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(delayMs, 150, 10000));
            _autoHideTimer.Start();
        }
    }

    public void HideDockImmediate()
    {
        _autoHideTimer.Stop();
        _isCurrentlyShown = false;
        _isMouseInside = false;
        _lastAppliedTopMost = null;
        BeginAnimation(OpacityProperty, null);
        SlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
        SlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
        SlideTransform.X = 0;
        SlideTransform.Y = 0;
        Visibility = Visibility.Hidden;
    }

    public void HideDockAnimated()
    {
        _autoHideTimer.Stop();
        if (!_isCurrentlyShown && Visibility != Visibility.Visible)
            return;

        _isCurrentlyShown = false;

        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fade.Completed += (_, _) =>
        {
            if (!_isCurrentlyShown)
            {
                Visibility = Visibility.Hidden;
            }
        };
        BeginAnimation(OpacityProperty, fade);
    }

    private void AnimateEntrance()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(190);

        double startX = 0, startY = 0;
        switch (_activePosition)
        {
            case DockPosition.Bottom: startY = 18; break;
            case DockPosition.Top: startY = -18; break;
            case DockPosition.Left: startX = -18; break;
            case DockPosition.Right: startX = 18; break;
        }

        SlideTransform.X = startX;
        SlideTransform.Y = startY;

        BeginAnimation(OpacityProperty, new DoubleAnimation(0, _settings.Opacity, duration) { EasingFunction = ease });
        SlideTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(startX, 0, duration) { EasingFunction = ease });
        SlideTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(startY, 0, duration) { EasingFunction = ease });
    }

    private void ApplyVisualTheme()
    {
        double scale = Math.Clamp(_settings.DockScale, 0.7, 1.6);
        GlassCapsule.LayoutTransform = new ScaleTransform(scale, scale);

        var t = _activeTheme;
        bool isVertical = _activePosition is DockPosition.Left or DockPosition.Right;
        double padH = Math.Max(2, t.Elements.CapsulePaddingHorizontal + (isVertical ? _settings.DockCrossPaddingPx : 0));
        double padV = Math.Max(2, t.Elements.CapsulePaddingVertical + (isVertical ? 0 : _settings.DockCrossPaddingPx));

        GlassCapsule.CornerRadius = new CornerRadius(t.Border.CornerRadius);
        GlassCapsule.BorderThickness = new Thickness(t.Border.Thickness);
        GlassCapsule.Padding = new Thickness(padH, padV, padH, padV);

        InnerHighlightBorder.CornerRadius = new CornerRadius(Math.Max(0, t.Border.CornerRadius - 1));
        InnerHighlightBorder.Margin = new Thickness(-(padH - 1), -(padV - 1), -(padH - 1), -(padV - 1));

        byte fillAlpha = (byte)Math.Clamp((int)Math.Round(t.Background.FillOpacity * 255), 10, 250);
        Color gradStart = ParseColorOrDefault(t.Background.GradientStart, Color.FromRgb(34, 38, 48));
        Color gradEnd = ParseColorOrDefault(t.Background.GradientEnd, Color.FromRgb(22, 25, 33));
        var glassFill = new LinearGradientBrush(
            Color.FromArgb(fillAlpha, gradStart.R, gradStart.G, gradStart.B),
            Color.FromArgb((byte)Math.Max(8, fillAlpha - 14), gradEnd.R, gradEnd.G, gradEnd.B),
            t.Background.GradientAngle);

        byte borderAlpha = (byte)Math.Clamp((int)Math.Round(t.Border.Opacity * 255), 0, 255);
        Color borderCol = ParseColorOrDefault(t.Border.Color, Colors.White);
        var borderBrush = new SolidColorBrush(Color.FromArgb(borderAlpha, borderCol.R, borderCol.G, borderCol.B));

        byte innerAlpha = (byte)Math.Clamp((int)Math.Round(t.Border.InnerHighlightOpacity * 255), 0, 255);
        Color innerCol = ParseColorOrDefault(t.Border.InnerHighlightColor, Colors.White);
        var innerHighlight = new SolidColorBrush(Color.FromArgb(innerAlpha, innerCol.R, innerCol.G, innerCol.B));

        byte divAlpha = (byte)Math.Clamp((int)Math.Round(t.Elements.DividerOpacity * 255), 0, 255);
        Color divCol = ParseColorOrDefault(t.Elements.DividerColor, Colors.White);
        var dividerBrush = new SolidColorBrush(Color.FromArgb(divAlpha, divCol.R, divCol.G, divCol.B));

        GlassCapsule.Background = glassFill;
        GlassCapsule.BorderBrush = borderBrush;
        InnerHighlightBorder.BorderBrush = innerHighlight;
        InnerHighlightBorder.Visibility = innerAlpha > 0 ? Visibility.Visible : Visibility.Collapsed;
        RunningAppsDivider.Background = dividerBrush;
        FrequentDivider.Background = dividerBrush;
        ProfilesDivider.Background = dividerBrush;
        ControlsDivider.Background = dividerBrush;
        TrayWidgetDivider.Background = dividerBrush;

        if (t.Shadow.Enabled && t.Shadow.Opacity > 0.01)
        {
            GlassCapsule.Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = ParseColorOrDefault(t.Shadow.Color, Colors.Black),
                BlurRadius = t.Shadow.BlurRadius,
                ShadowDepth = t.Shadow.Depth,
                Opacity = t.Shadow.Opacity,
                Direction = 270
            };
        }
        else
        {
            GlassCapsule.Effect = null;
        }

        if (_isCurrentlyShown)
        {
            Opacity = _settings.Opacity;
        }

        ApplyOrientation(_activePosition);
    }

    private void ApplyOrientation(DockPosition pos)
    {
        bool isVertical = pos is DockPosition.Left or DockPosition.Right;
        var orientation = isVertical ? Orientation.Vertical : Orientation.Horizontal;

        MainDockPanel.Orientation = orientation;
        PinnedItemsPanel.Orientation = orientation;
        RunningAppsPanel.Orientation = orientation;
        FrequentItemsPanel.Orientation = orientation;
        ProfilesPanel.Orientation = orientation;
        ControlsPanel.Orientation = orientation;
        TrayWidgetPanel.Orientation = orientation;

        StyleDivider(RunningAppsDivider, isVertical);
        StyleDivider(FrequentDivider, isVertical);
        StyleDivider(ProfilesDivider, isVertical);
        StyleDivider(ControlsDivider, isVertical);
        StyleDivider(TrayWidgetDivider, isVertical);
    }

    private static void StyleDivider(Border divider, bool isVertical)
    {
        if (isVertical)
        {
            divider.Width = 28;
            divider.Height = 1;
            divider.Margin = new Thickness(4, 7, 4, 7);
        }
        else
        {
            divider.Width = 1;
            divider.Height = 28;
            divider.Margin = new Thickness(7, 4, 7, 4);
        }
    }

    private void RebuildContents()
    {
        PinnedItemsPanel.Children.Clear();
        RunningAppsPanel.Children.Clear();
        FrequentItemsPanel.Children.Clear();
        ProfilesPanel.Children.Clear();
        ControlsPanel.Children.Clear();
        TrayWidgetPanel.Children.Clear();
        _runningDotBindings.Clear();
        _pinnedTiles.Clear();
        _lastRunningAppsSignature = string.Empty;

        _trayAppsMiniPanel = null;
        _trayImeText = null;
        _trayNetText = null;
        _trayNetBtn = null;
        _trayVolText = null;
        _trayVolBtn = null;
        _trayBatText = null;
        _trayBatBtn = null;
        _trayTimeText = null;
        _trayDateText = null;
        _trayStatsText = null;
        _trayStatsPill = null;

        var el = _activeTheme.Elements;
        Color textCol = ParseColorOrDefault(el.TextColor, Color.FromRgb(240, 244, 252));
        bool isLight = (0.299 * textCol.R + 0.587 * textCol.G + 0.114 * textCol.B) < 128;
        Brush textBrush = new SolidColorBrush(textCol);

        Color hoverCol = ParseColorOrDefault(el.HoverBackground, Colors.White);
        byte hoverAlpha = (byte)Math.Clamp((int)Math.Round(el.HoverOpacity * 255), 10, 180);
        Brush hoverBg = new SolidColorBrush(Color.FromArgb(hoverAlpha, hoverCol.R, hoverCol.G, hoverCol.B));

        double iconSize = _settings.IconSize;
        var items = _settings.ResolveItemsForDock(_dockConfig);
        bool isVertical = _activePosition is DockPosition.Left or DockPosition.Right;

        // 1. Pinned / Custom Shortcuts (including custom visual Separators)
        if (items.Count == 0)
        {
            var emptyHint = new TextBlock
            {
                Text = "拖入文件/应用",
                Foreground = textBrush,
                Opacity = 0.65,
                FontSize = 11.5,
                Margin = new Thickness(6, 4, 6, 4),
                VerticalAlignment = VerticalAlignment.Center
            };
            PinnedItemsPanel.Children.Add(emptyHint);
        }
        else
        {
            foreach (var item in items)
            {
                if (item.IsSeparator)
                {
                    PinnedItemsPanel.Children.Add(CreateCustomSeparatorElement(item, isVertical));
                }
                else
                {
                    PinnedItemsPanel.Children.Add(CreatePinnedItemTile(item, iconSize, textBrush, hoverBg));
                }
            }
        }

        // 2. Frequent Items (auto-read)
        bool showFrequent = _settings.EnableFrequentItems && _dockConfig.ShowFrequentItems && _frequentItems.Count > 0;
        FrequentDivider.Visibility = showFrequent ? Visibility.Visible : Visibility.Collapsed;
        FrequentItemsPanel.Visibility = showFrequent ? Visibility.Visible : Visibility.Collapsed;
        if (showFrequent)
        {
            foreach (var freq in _frequentItems)
            {
                FrequentItemsPanel.Children.Add(CreateFrequentItemTile(freq, iconSize * 0.88, textBrush, hoverBg));
            }
        }

        // 3. Saved Launch Profiles (ordered launch + floating priority + layout restore)
        var visibleProfiles = _dockConfig.ShowLaunchProfiles
            ? _settings.LaunchProfiles.Where(p => p.ShowOnDock && p.Items.Count > 0).ToList()
            : [];
        bool showProfiles = visibleProfiles.Count > 0;
        ProfilesDivider.Visibility = showProfiles ? Visibility.Visible : Visibility.Collapsed;
        ProfilesPanel.Visibility = showProfiles ? Visibility.Visible : Visibility.Collapsed;
        if (showProfiles)
        {
            foreach (var profile in visibleProfiles)
            {
                ProfilesPanel.Children.Add(CreateProfileButton(profile, isLight, textBrush, hoverBg));
            }
        }

        // 4. Quick Controls: Global Preset Cycle (when 2+ presets) + Spotlight + Pin + Game Mode + Settings
        if (_dockConfig.ContentMode == DockContentMode.SharedGlobal && _settings.GlobalItemSets.Count > 1)
        {
            var activePreset = _settings.GetActiveGlobalItemPreset();
            ControlsPanel.Children.Add(CreateUtilityButton(
                glyph: "⇄",
                tooltip: $"当前项目方案：{activePreset.Name}（点击快速切换到下一套显示方案）",
                textBrush: new SolidColorBrush(Color.FromRgb(126, 194, 255)),
                hoverBg: hoverBg,
                onClick: () => CycleGlobalPresetRequested?.Invoke(1)));
        }

        if (_settings.EnableQuickSearchTrigger)
        {
            ControlsPanel.Children.Add(CreateUtilityButton(
                glyph: "🔍",
                tooltip: $"快捷搜索栏 Spotlight ({_settings.QuickSearchTrigger.GetDisplayText()})",
                textBrush: textBrush,
                hoverBg: hoverBg,
                onClick: () => QuickSearchRequested?.Invoke()));
        }

        bool isAlwaysShown = _settings.AlwaysShowDock || _settings.SummonMode == SummonMode.AlwaysVisible;
        ControlsPanel.Children.Add(CreateUtilityButton(
            glyph: isAlwaysShown ? "📌" : "📍",
            tooltip: isAlwaysShown
                ? "当前：常态显示工具栏（点击切换为自动隐藏）"
                : "点击开启常态显示工具栏（不再自动隐藏）",
            textBrush: isAlwaysShown ? new SolidColorBrush(Color.FromRgb(77, 163, 255)) : textBrush,
            hoverBg: hoverBg,
            onClick: () => ToggleAlwaysShowRequested?.Invoke(!isAlwaysShown)));

        ControlsPanel.Children.Add(CreateUtilityButton(
            glyph: "🎮",
            tooltip: "切换到游戏模式（彻底隐藏在托盘，绝不自由唤出）",
            textBrush: textBrush,
            hoverBg: hoverBg,
            onClick: () => EnterGameModeRequested?.Invoke()));

        ControlsPanel.Children.Add(CreateUtilityButton(
            glyph: "⚙",
            tooltip: "打开 GlassDock 图形化设置",
            textBrush: textBrush,
            hoverBg: hoverBg,
            onClick: () => OpenSettingsRequested?.Invoke()));

        // 5. Integrated System Tray Widget (per-dock toggle in Multi-Dock, global toggle in Single-Dock)
        BuildSystemTrayWidget(textBrush, hoverBg, isVertical);

        // 6. Populate dynamic Running Apps Strip if enabled on this dock
        RefreshRunningAppsStripIfChanged();
    }

    private void BuildSystemTrayWidget(Brush textBrush, Brush hoverBg, bool isVertical)
    {
        var cfg = _settings.TrayIntegration;
        bool showTray = _settings.EnableMultiDock
            ? _dockConfig.ShowSystemTrayWidget
            : cfg.ShowTrayWidgetOnDock;
        DockTrayWidgetPosition effectivePos = _dockConfig.CustomTrayWidgetPosition ?? cfg.Position;

        // Re-order TrayWidgetPanel & TrayWidgetDivider inside MainDockPanel according to user preference
        MainDockPanel.Children.Remove(TrayWidgetPanel);
        MainDockPanel.Children.Remove(TrayWidgetDivider);

        if (!showTray)
        {
            TrayWidgetDivider.Visibility = Visibility.Collapsed;
            TrayWidgetPanel.Visibility = Visibility.Collapsed;
            MainDockPanel.Children.Add(TrayWidgetDivider);
            MainDockPanel.Children.Add(TrayWidgetPanel);
            return;
        }

        TrayWidgetDivider.Visibility = Visibility.Visible;
        TrayWidgetPanel.Visibility = Visibility.Visible;

        switch (effectivePos)
        {
            case DockTrayWidgetPosition.Start:
                MainDockPanel.Children.Insert(0, TrayWidgetPanel);
                MainDockPanel.Children.Insert(1, TrayWidgetDivider);
                break;

            case DockTrayWidgetPosition.AfterPinned:
                int pinnedIdx = MainDockPanel.Children.IndexOf(PinnedItemsPanel);
                MainDockPanel.Children.Insert(pinnedIdx + 1, TrayWidgetDivider);
                MainDockPanel.Children.Insert(pinnedIdx + 2, TrayWidgetPanel);
                break;

            default: // End
                MainDockPanel.Children.Add(TrayWidgetDivider);
                MainDockPanel.Children.Add(TrayWidgetPanel);
                break;
        }

        var fluentFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        // 5a. Overflow '^' button (Left-click opens REAL Win11 native tray overflow with authentic Clash Verge/QQ/Steam menus; Right-click opens GlassDock tray manager)
        if (cfg.ShowOverflowAppsButton)
        {
            var chevronBtn = CreateTrayMiniButton("\uE70E", "左键打开 Windows 原生系统托盘（完整支持 Clash Verge / QQ 等原生菜单）· 右键打开快速管理抽屉", textBrush, hoverBg, null, fluentFont, 11.5);
            chevronBtn.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                var anchor = GetElementCenterScreenDip(chevronBtn);
                TrayNativeOverflowRequested?.Invoke(anchor);
            };
            chevronBtn.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                var anchor = GetElementCenterScreenDip(chevronBtn);
                TrayAppsDrawerRequested?.Invoke(anchor);
            };
            TrayWidgetPanel.Children.Add(chevronBtn);

            if (cfg.ShowInlineTrayAppIcons)
            {
                _trayAppsMiniPanel = new StackPanel
                {
                    Orientation = isVertical ? Orientation.Vertical : Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                TrayWidgetPanel.Children.Add(_trayAppsMiniPanel);
            }
        }

        // 5b. IME indicator ('中' / '英', clickable to invoke native Win11 IME switcher)
        if (cfg.ShowImeIndicator)
        {
            _trayImeText = new TextBlock
            {
                Text = "中",
                Foreground = textBrush,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var imePill = new Border
            {
                MinWidth = 24,
                Height = 26,
                Padding = new Thickness(5, 0, 5, 0),
                Margin = new Thickness(2),
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
                Cursor = Cursors.Hand,
                Child = _trayImeText,
                ToolTip = CreateRichToolTip("输入法状态", "实时同步 Windows 原生中/英指示 · 点击弹出原生输入法切换", null)
            };
            ConfigureToolTipTiming(imePill);
            imePill.MouseEnter += (_, _) => imePill.Background = hoverBg;
            imePill.MouseLeave += (_, _) => imePill.Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
            imePill.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                TrayImeSwitcherRequested?.Invoke();
            };
            TrayWidgetPanel.Children.Add(imePill);
        }

        // 5c. Network indicator (Win11 native Segoe Fluent Wi-Fi / Ethernet vector glyph)
        if (cfg.ShowNetworkIcon)
        {
            _trayNetText = new TextBlock
            {
                Text = "\uE701",
                FontFamily = fluentFont,
                Foreground = textBrush,
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _trayNetBtn = new Border
            {
                Width = 28,
                Height = 28,
                Margin = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = _trayNetText,
                ToolTip = CreateRichToolTip("网络状态", "点击弹出网络与 Wi-Fi 面板", null)
            };
            ConfigureToolTipTiming(_trayNetBtn);
            _trayNetBtn.MouseEnter += (_, _) => _trayNetBtn.Background = hoverBg;
            _trayNetBtn.MouseLeave += (_, _) => _trayNetBtn.Background = Brushes.Transparent;
            _trayNetBtn.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                TrayFlyoutRequested?.Invoke(Dialogs.SystemFlyoutKind.Network, GetElementCenterScreenDip(_trayNetBtn));
            };
            TrayWidgetPanel.Children.Add(_trayNetBtn);
        }

        // 5d. Volume button (Win11 native Segoe Fluent speaker vector glyph)
        if (cfg.ShowVolumeControl)
        {
            _trayVolText = new TextBlock
            {
                Text = "\uE995",
                FontFamily = fluentFont,
                Foreground = textBrush,
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _trayVolBtn = new Border
            {
                Width = 28,
                Height = 28,
                Margin = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = _trayVolText,
                ToolTip = CreateRichToolTip("系统音量", "左键弹出声音与分应用控制面板 · 滚轮调音量 · 右键静音", null)
            };
            ConfigureToolTipTiming(_trayVolBtn);
            _trayVolBtn.MouseEnter += (_, _) => _trayVolBtn.Background = hoverBg;
            _trayVolBtn.MouseLeave += (_, _) => _trayVolBtn.Background = Brushes.Transparent;
            _trayVolBtn.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                TrayFlyoutRequested?.Invoke(Dialogs.SystemFlyoutKind.Sound, GetElementCenterScreenDip(_trayVolBtn));
            };
            _trayVolBtn.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                TrayVolumeMuteToggleRequested?.Invoke();
            };
            _trayVolBtn.PreviewMouseWheel += (_, e) =>
            {
                e.Handled = true;
                TrayVolumeDeltaRequested?.Invoke(e.Delta > 0 ? 4 : -4);
            };
            TrayWidgetPanel.Children.Add(_trayVolBtn);
        }

        // 5e. Battery indicator (Win11 native Segoe Fluent 10-level battery vector glyph)
        if (cfg.ShowBatteryStatus)
        {
            _trayBatText = new TextBlock
            {
                Text = "\uE83F",
                FontFamily = fluentFont,
                Foreground = textBrush,
                FontSize = 14.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _trayBatBtn = new Border
            {
                Width = 28,
                Height = 28,
                Margin = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = _trayBatText
            };
            ConfigureToolTipTiming(_trayBatBtn);
            _trayBatBtn.MouseEnter += (_, _) => _trayBatBtn.Background = hoverBg;
            _trayBatBtn.MouseLeave += (_, _) => _trayBatBtn.Background = Brushes.Transparent;
            _trayBatBtn.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                TrayFlyoutRequested?.Invoke(Dialogs.SystemFlyoutKind.Power, GetElementCenterScreenDip(_trayBatBtn));
            };
            TrayWidgetPanel.Children.Add(_trayBatBtn);
        }

        // 5f. Optional compact CPU / RAM pill
        if (cfg.ShowCpuRamPill)
        {
            _trayStatsText = new TextBlock
            {
                Text = "CPU 0% · RAM 0%",
                Foreground = new SolidColorBrush(Color.FromRgb(146, 206, 255)),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            _trayStatsPill = new Border
            {
                Padding = new Thickness(7, 4, 7, 4),
                Margin = new Thickness(3, 1, 3, 1),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromArgb(26, 77, 163, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(75, 77, 163, 255)),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = _trayStatsText,
                ToolTip = CreateRichToolTip("实时性能监控", "点击打开 Windows 任务管理器", null)
            };
            ConfigureToolTipTiming(_trayStatsPill);
            _trayStatsPill.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); } catch { }
            };
            TrayWidgetPanel.Children.Add(_trayStatsPill);
        }

        // 5g. Clock & Date stack (matching Windows 11 native culture ShortTime/ShortDate format)
        if (cfg.ShowClockAndDate)
        {
            var dtFmt = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat;
            _trayTimeText = new TextBlock
            {
                Text = DateTime.Now.ToString(string.IsNullOrWhiteSpace(dtFmt.ShortTimePattern) ? "H:mm" : dtFmt.ShortTimePattern),
                Foreground = textBrush,
                FontSize = isVertical ? 11.5 : 12.5,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = isVertical ? HorizontalAlignment.Center : HorizontalAlignment.Right
            };
            _trayDateText = new TextBlock
            {
                Text = DateTime.Now.ToString(string.IsNullOrWhiteSpace(dtFmt.ShortDatePattern) ? "yyyy/M/d" : dtFmt.ShortDatePattern),
                Foreground = textBrush,
                Opacity = 0.78,
                FontSize = isVertical ? 9.5 : 10,
                HorizontalAlignment = isVertical ? HorizontalAlignment.Center : HorizontalAlignment.Right
            };

            var clockStack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            clockStack.Children.Add(_trayTimeText);
            clockStack.Children.Add(_trayDateText);

            var clockBtn = new Border
            {
                Padding = new Thickness(7, 3, 7, 3),
                Margin = new Thickness(2, 0, 2, 0),
                CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = clockStack,
                ToolTip = CreateRichToolTip("系统时间与日期", "点击弹出实时时钟与交互月历面板", null)
            };
            ConfigureToolTipTiming(clockBtn);
            clockBtn.MouseEnter += (_, _) => clockBtn.Background = hoverBg;
            clockBtn.MouseLeave += (_, _) => clockBtn.Background = Brushes.Transparent;
            clockBtn.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                TrayFlyoutRequested?.Invoke(Dialogs.SystemFlyoutKind.Clock, GetElementCenterScreenDip(clockBtn));
            };
            TrayWidgetPanel.Children.Add(clockBtn);
        }
    }

    private Border CreateTrayMiniButton(string glyph, string tooltip, Brush textBrush, Brush hoverBg, Action? onClick, FontFamily? fontFamily = null, double fontSize = 13)
    {
        var tb = new TextBlock
        {
            Text = glyph,
            Foreground = textBrush,
            FontSize = fontSize,
            FontWeight = FontWeights.Normal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (fontFamily is not null) tb.FontFamily = fontFamily;

        var btn = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(7),
            Background = Brushes.Transparent,
            Margin = new Thickness(1),
            Cursor = Cursors.Hand,
            ToolTip = CreateRichToolTip(tooltip, null, null),
            Child = tb
        };
        ConfigureToolTipTiming(btn);
        btn.MouseEnter += (_, _) => btn.Background = hoverBg;
        btn.MouseLeave += (_, _) => btn.Background = Brushes.Transparent;
        if (onClick is not null)
        {
            btn.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                onClick();
            };
        }
        return btn;
    }

    private Point GetElementCenterScreenDip(FrameworkElement el)
    {
        try
        {
            var ptPx = el.PointToScreen(new Point(el.ActualWidth / 2.0, el.ActualHeight / 2.0));
            var dpi = VisualTreeHelper.GetDpi(this);
            return new Point(ptPx.X / (dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0), ptPx.Y / (dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0));
        }
        catch
        {
            return new Point(Left + Width / 2.0, Top);
        }
    }

    private UIElement CreateCustomSeparatorElement(DockItem item, bool isVertical)
    {
        Color divCol = ParseColorOrDefault(_activeTheme.Elements.DividerColor, Colors.White);
        var line = new Border
        {
            Width = isVertical ? 26 : 1.5,
            Height = isVertical ? 1.5 : Math.Max(22, _settings.IconSize * 0.65),
            CornerRadius = new CornerRadius(1),
            Background = new SolidColorBrush(Color.FromArgb(110, divCol.R, divCol.G, divCol.B)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var holder = new Border
        {
            Padding = isVertical ? new Thickness(4, 5, 4, 5) : new Thickness(6, 4, 6, 4),
            Background = Brushes.Transparent,
            Child = line,
            ToolTip = CreateRichToolTip("自定义分隔线", "右键可移除此分隔线", null)
        };
        ConfigureToolTipTiming(holder);

        var menu = new ContextMenu();
        menu.Opened += (_, _) => _isContextMenuOpen = true;
        menu.Closed += (_, _) =>
        {
            _isContextMenuOpen = false;
            ScheduleAutoHideIfNeeded();
        };
        var delMi = new MenuItem { Header = "移除分隔线" };
        delMi.Click += (_, _) => ItemRemoveRequested?.Invoke(_dockConfig.Id, item);
        menu.Items.Add(delMi);
        holder.ContextMenu = menu;

        return holder;
    }

    private UIElement CreatePinnedItemTile(DockItem item, double iconSize, Brush textBrush, Brush hoverBg)
    {
        var iconSource = _iconService.GetIcon(item.TargetPath, item.Kind, item.CustomIconPath);

        var img = new Image
        {
            Source = iconSource,
            Width = iconSize,
            Height = iconSize,
            Stretch = Stretch.Uniform
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        stack.Children.Add(img);

        if (_settings.ShowLabels)
        {
            stack.Children.Add(new TextBlock
            {
                Text = Truncate(item.Name, 10),
                Foreground = textBrush,
                FontSize = 10.5,
                Margin = new Thickness(0, 3, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                MaxWidth = iconSize + 18,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        // Running App Indicator Pill (glowing cyan-blue pill beneath running apps, including Steam & tray apps)
        string? procName = RunningProcessTrackerService.ExtractNormalizedProcessName(item.TargetPath);
        bool isRunningNow = _settings.ShowRunningIndicators &&
                            RunningProcessTrackerService.IsProcessNameRunning(procName, _runningProcesses);
        var runningDot = new Rectangle
        {
            Width = 9,
            Height = 3.5,
            RadiusX = 1.75,
            RadiusY = 1.75,
            Fill = new SolidColorBrush(Color.FromRgb(88, 184, 255)),
            Margin = new Thickness(0, 3, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = isRunningNow ? Visibility.Visible : Visibility.Collapsed,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Color.FromRgb(77, 163, 255),
                BlurRadius = 6,
                ShadowDepth = 0,
                Opacity = 0.85
            }
        };
        stack.Children.Add(runningDot);
        _runningDotBindings.Add((procName, runningDot));

        double tileSpacing = _activeTheme.Elements.ItemSpacing / 2.0;
        var scale = new ScaleTransform(1.0, 1.0);
        int tileIdx = _pinnedTiles.Count;

        var tile = new Border
        {
            Child = stack,
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(_activeTheme.Elements.IconTileCornerRadius),
            Padding = new Thickness(6),
            Margin = new Thickness(tileSpacing),
            Cursor = Cursors.Hand,
            AllowDrop = true,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = scale,
            ToolTip = CreateRichToolTip(item.Name, FormatKindDisplay(item.Kind), item.TargetPath)
        };
        ConfigureToolTipTiming(tile);
        _pinnedTiles.Add((tile, scale));

        // macOS Fisheye Wave Magnification OR Classic Single-Tile Hover Zoom
        tile.MouseEnter += (_, _) =>
        {
            tile.Background = hoverBg;
            if (_settings.EnableHoverZoom)
            {
                if (_settings.EnableFisheyeWaveZoom)
                    ApplyFisheyeWave(tileIdx);
                else
                    AnimateScale(scale, 1.18);
            }
        };
        tile.MouseLeave += (_, _) =>
        {
            tile.Background = Brushes.Transparent;
            if (_settings.EnableHoverZoom)
            {
                if (_settings.EnableFisheyeWaveZoom)
                    ResetFisheyeWave();
                else
                    AnimateScale(scale, 1.0);
            }
        };

        // Drag-and-drop in-dock reordering
        tile.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _dragStartPoint = e.GetPosition(this);
            _draggingItemId = item.Id;
        };
        tile.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || _draggingItemId != item.Id)
                return;

            var pos = e.GetPosition(this);
            if (Math.Abs(pos.X - _dragStartPoint.X) > SystemParameters.MinimumHorizontalDragDistance * 1.5 ||
                Math.Abs(pos.Y - _dragStartPoint.Y) > SystemParameters.MinimumVerticalDragDistance * 1.5)
            {
                _draggingItemId = null;
                var data = new DataObject(ReorderDragFormat, item.Id);
                DragDrop.DoDragDrop(tile, data, DragDropEffects.Move);
            }
        };
        tile.DragOver += (_, e) =>
        {
            if (e.Data.GetDataPresent(ReorderDragFormat))
            {
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
            }
        };
        tile.Drop += (_, e) =>
        {
            if (e.Data.GetDataPresent(ReorderDragFormat) &&
                e.Data.GetData(ReorderDragFormat) is string sourceId &&
                !sourceId.Equals(item.Id, StringComparison.OrdinalIgnoreCase))
            {
                e.Handled = true;
                ItemReorderedRequested?.Invoke(_dockConfig.Id, sourceId, item.Id);
            }
        };

        tile.MouseLeftButtonUp += (_, e) =>
        {
            _draggingItemId = null;
            e.Handled = true;
            ItemLaunchRequested?.Invoke(item, false);
        };

        tile.ContextMenu = BuildPinnedItemContextMenu(item, procName);
        return tile;
    }

    private void ApplyFisheyeWave(int hoveredIndex)
    {
        for (int i = 0; i < _pinnedTiles.Count; i++)
        {
            int dist = Math.Abs(i - hoveredIndex);
            double factor = dist switch
            {
                0 => 1.25,
                1 => 1.13,
                2 => 1.05,
                _ => 1.0
            };
            AnimateScale(_pinnedTiles[i].Scale, factor);
        }
    }

    private void ResetFisheyeWave()
    {
        for (int i = 0; i < _pinnedTiles.Count; i++)
        {
            AnimateScale(_pinnedTiles[i].Scale, 1.0);
        }
    }

    private UIElement CreateFrequentItemTile(FrequentItem freq, double iconSize, Brush textBrush, Brush hoverBg)
    {
        var iconSource = _iconService.GetIcon(freq.TargetPath, freq.Kind);

        var grid = new Grid
        {
            Width = iconSize + 4,
            Height = iconSize + 4
        };

        var img = new Image
        {
            Source = iconSource,
            Width = iconSize,
            Height = iconSize,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        grid.Children.Add(img);

        var badge = new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = new SolidColorBrush(ParseColorOrDefault(_activeTheme.Elements.FrequentBadgeColor, Color.FromRgb(77, 163, 255))),
            Stroke = Brushes.White,
            StrokeThickness = 1,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 1, 1)
        };
        grid.Children.Add(badge);

        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        stack.Children.Add(grid);

        if (_settings.ShowLabels)
        {
            stack.Children.Add(new TextBlock
            {
                Text = Truncate(freq.Name, 9),
                Foreground = textBrush,
                Opacity = 0.88,
                FontSize = 10,
                Margin = new Thickness(0, 2, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            });
        }

        var scale = new ScaleTransform(1.0, 1.0);
        var tile = new Border
        {
            Child = stack,
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(5),
            Margin = new Thickness(2),
            Cursor = Cursors.Hand,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = scale,
            ToolTip = CreateRichToolTip(freq.Name, $"常用推荐 · {freq.KindDisplay} · {freq.Source}", freq.TargetPath)
        };
        ConfigureToolTipTiming(tile);

        AttachHoverAnimation(tile, scale, hoverBg);

        tile.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            FrequentItemLaunchRequested?.Invoke(freq);
        };

        var menu = new ContextMenu();
        menu.Opened += (_, _) => _isContextMenuOpen = true;
        menu.Closed += (_, _) =>
        {
            _isContextMenuOpen = false;
            ScheduleAutoHideIfNeeded();
        };

        var openMi = new MenuItem { Header = "打开" };
        openMi.Click += (_, _) => FrequentItemLaunchRequested?.Invoke(freq);
        menu.Items.Add(openMi);

        var pinMi = new MenuItem { Header = "固定到工具栏" };
        pinMi.Click += (_, _) => FrequentItemPinRequested?.Invoke(freq);
        menu.Items.Add(pinMi);

        var folderMi = new MenuItem { Header = "打开所在文件夹" };
        folderMi.Click += (_, _) => OpenFolderRequested?.Invoke(freq.TargetPath);
        menu.Items.Add(folderMi);

        tile.ContextMenu = menu;
        return tile;
    }

    private UIElement CreateProfileButton(LaunchProfile profile, bool isLight, Brush textBrush, Brush hoverBg)
    {
        Color accent = ParseColorOrDefault(profile.AccentColor, Color.FromRgb(77, 163, 255));
        bool isVertical = _activePosition is DockPosition.Left or DockPosition.Right;

        var dot = new Ellipse
        {
            Width = 9,
            Height = 9,
            Fill = new SolidColorBrush(accent),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = isVertical ? new Thickness(0, 0, 0, 2) : new Thickness(0, 0, 6, 0)
        };

        var label = new TextBlock
        {
            Text = Truncate(profile.Name, isVertical ? 6 : 10),
            Foreground = textBrush,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var inner = new StackPanel
        {
            Orientation = isVertical ? Orientation.Vertical : Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        inner.Children.Add(dot);
        inner.Children.Add(label);

        var pillBg = new SolidColorBrush(Color.FromArgb(isLight ? (byte)32 : (byte)42, accent.R, accent.G, accent.B));
        var pillBorder = new SolidColorBrush(Color.FromArgb(135, accent.R, accent.G, accent.B));

        var scale = new ScaleTransform(1.0, 1.0);
        var pill = new Border
        {
            Child = inner,
            Background = pillBg,
            BorderBrush = pillBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 6, 9, 6),
            Margin = new Thickness(3),
            Cursor = Cursors.Hand,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = scale,
            ToolTip = CreateRichToolTip(profile.Name, $"一键有序启动方案（共 {profile.Items.Count} 项）", profile.Description)
        };
        ConfigureToolTipTiming(pill);

        pill.MouseEnter += (_, _) =>
        {
            pill.Background = new SolidColorBrush(Color.FromArgb(85, accent.R, accent.G, accent.B));
            if (_settings.EnableHoverZoom) AnimateScale(scale, 1.08);
        };
        pill.MouseLeave += (_, _) =>
        {
            pill.Background = pillBg;
            if (_settings.EnableHoverZoom) AnimateScale(scale, 1.0);
        };
        pill.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            ProfileRunRequested?.Invoke(profile.Id);
        };

        return pill;
    }

    private UIElement CreateUtilityButton(string glyph, string tooltip, Brush textBrush, Brush hoverBg, Action onClick)
    {
        var scale = new ScaleTransform(1.0, 1.0);
        var btn = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(10),
            Background = Brushes.Transparent,
            Margin = new Thickness(2),
            Cursor = Cursors.Hand,
            ToolTip = CreateRichToolTip(tooltip, null, null),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = scale,
            Child = new TextBlock
            {
                Text = glyph,
                Foreground = textBrush,
                FontSize = 15,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        ConfigureToolTipTiming(btn);

        AttachHoverAnimation(btn, scale, hoverBg, zoomFactor: 1.12);
        btn.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onClick();
        };
        return btn;
    }

    private ContextMenu BuildPinnedItemContextMenu(DockItem item, string? procName)
    {
        var menu = new ContextMenu();
        menu.Opened += (_, _) => _isContextMenuOpen = true;
        menu.Closed += (_, _) =>
        {
            _isContextMenuOpen = false;
            ScheduleAutoHideIfNeeded();
        };

        var openMi = new MenuItem { Header = $"打开 {item.Name}" };
        openMi.Click += (_, _) => ItemLaunchRequested?.Invoke(item, false);
        menu.Items.Add(openMi);

        if (!string.IsNullOrWhiteSpace(procName))
        {
            var newInstMi = new MenuItem { Header = "新建窗口 / 强制新开实例" };
            newInstMi.Click += (_, _) => ItemLaunchRequested?.Invoke(item, true);
            menu.Items.Add(newInstMi);

            var closeWinMi = new MenuItem { Header = "关闭运行中的窗口" };
            closeWinMi.Click += (_, _) => ItemCloseWindowRequested?.Invoke(item);
            menu.Items.Add(closeWinMi);
        }

        if (item.Kind is not DockItemKind.WebUrl and not DockItemKind.SystemAction)
        {
            var folderMi = new MenuItem { Header = "打开所在文件夹" };
            folderMi.Click += (_, _) => OpenFolderRequested?.Invoke(item.TargetPath);
            menu.Items.Add(folderMi);
        }

        menu.Items.Add(new Separator());

        var removeMi = new MenuItem { Header = "从工具栏移除" };
        removeMi.Click += (_, _) => ItemRemoveRequested?.Invoke(_dockConfig.Id, item);
        menu.Items.Add(removeMi);

        if (_dockConfig.ContentMode == DockContentMode.SharedGlobal && _settings.GlobalItemSets.Count > 1)
        {
            var switchSub = new MenuItem { Header = "切换全局项目方案" };
            foreach (var preset in _settings.GlobalItemSets)
            {
                string pid = preset.Id;
                var subMi = new MenuItem
                {
                    Header = $"{preset.Name} ({preset.Items.Count} 项)",
                    IsCheckable = true,
                    IsChecked = preset.Id.Equals(_settings.ActiveGlobalItemSetId, StringComparison.OrdinalIgnoreCase)
                };
                subMi.Click += (_, _) => SwitchGlobalPresetRequested?.Invoke(pid);
                switchSub.Items.Add(subMi);
            }
            menu.Items.Add(switchSub);
        }

        var settingsMi = new MenuItem { Header = "打开设置..." };
        settingsMi.Click += (_, _) => OpenSettingsRequested?.Invoke();
        menu.Items.Add(settingsMi);

        return menu;
    }

    private void GlassCapsule_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = DockBlankContextMenu;
        menu.Items.Clear();

        menu.Opened -= BlankContextMenu_Opened;
        menu.Closed -= BlankContextMenu_Closed;
        menu.Opened += BlankContextMenu_Opened;
        menu.Closed += BlankContextMenu_Closed;

        var searchMi = new MenuItem { Header = "🔍 打开快捷搜索 (Spotlight)" };
        searchMi.Click += (_, _) => QuickSearchRequested?.Invoke();
        menu.Items.Add(searchMi);

        bool isAlwaysShown = _settings.AlwaysShowDock || _settings.SummonMode == SummonMode.AlwaysVisible;
        var pinMi = new MenuItem
        {
            Header = isAlwaysShown ? "取消常态显示（恢复自动隐藏）" : "开启常态显示工具栏"
        };
        pinMi.Click += (_, _) => ToggleAlwaysShowRequested?.Invoke(!isAlwaysShown);
        menu.Items.Add(pinMi);

        if (_settings.GlobalItemSets.Count > 1)
        {
            var presetSub = new MenuItem { Header = "切换全局项目方案" };
            foreach (var preset in _settings.GlobalItemSets)
            {
                string pid = preset.Id;
                var sub = new MenuItem
                {
                    Header = $"{preset.Name} ({preset.Items.Count} 项)",
                    IsCheckable = true,
                    IsChecked = preset.Id.Equals(_settings.ActiveGlobalItemSetId, StringComparison.OrdinalIgnoreCase)
                };
                sub.Click += (_, _) => SwitchGlobalPresetRequested?.Invoke(pid);
                presetSub.Items.Add(sub);
            }
            menu.Items.Add(presetSub);
        }

        var themeSub = new MenuItem { Header = "快速切换美术主题" };
        foreach (var builtIn in DockThemeDefinition.CreateBuiltInPresets())
        {
            string tid = builtIn.Id;
            var sub = new MenuItem
            {
                Header = builtIn.Name,
                IsCheckable = true,
                IsChecked = builtIn.Id.Equals(_activeTheme.Id, StringComparison.OrdinalIgnoreCase)
            };
            sub.Click += (_, _) => SwitchThemeRequested?.Invoke(tid);
            themeSub.Items.Add(sub);
        }
        menu.Items.Add(themeSub);

        if (_settings.TrayIntegration.HideNativeWindowsTray || _settings.HideRunningAppsFromNativeTaskbar)
        {
            menu.Items.Add(new Separator());
            if (_settings.TrayIntegration.HideNativeWindowsTray)
            {
                var restoreTrayMi = new MenuItem { Header = "↺ 立即恢复 Windows 原生托盘" };
                restoreTrayMi.Click += (_, _) => RestoreNativeTrayRequested?.Invoke();
                menu.Items.Add(restoreTrayMi);
            }
            if (_settings.HideRunningAppsFromNativeTaskbar)
            {
                var restoreTbMi = new MenuItem { Header = "↺ 立即恢复原生任务栏应用图标" };
                restoreTbMi.Click += (_, _) => RestoreNativeTaskbarAppsRequested?.Invoke();
                menu.Items.Add(restoreTbMi);
            }
        }

        menu.Items.Add(new Separator());

        var gameMi = new MenuItem { Header = "🎮 切换到游戏模式" };
        gameMi.Click += (_, _) => EnterGameModeRequested?.Invoke();
        menu.Items.Add(gameMi);

        var settingsMi = new MenuItem { Header = "⚙ 打开 GlassDock 设置..." };
        settingsMi.Click += (_, _) => OpenSettingsRequested?.Invoke();
        menu.Items.Add(settingsMi);
    }

    private void BlankContextMenu_Opened(object sender, RoutedEventArgs e) => _isContextMenuOpen = true;

    private void BlankContextMenu_Closed(object sender, RoutedEventArgs e)
    {
        _isContextMenuOpen = false;
        ScheduleAutoHideIfNeeded();
    }

    private void AttachHoverAnimation(Border element, ScaleTransform scale, Brush hoverBg, double zoomFactor = 1.18)
    {
        element.MouseEnter += (_, _) =>
        {
            element.Background = hoverBg;
            if (_settings.EnableHoverZoom)
            {
                AnimateScale(scale, zoomFactor);
            }
        };
        element.MouseLeave += (_, _) =>
        {
            element.Background = Brushes.Transparent;
            if (_settings.EnableHoverZoom)
            {
                AnimateScale(scale, 1.0);
            }
        };
    }

    private static void AnimateScale(ScaleTransform scale, double target)
    {
        var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(120))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    public void RepositionToActiveEdge()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        var monitors = EdgeHoverService.GetMonitors(scaleX, scaleY);
        if (monitors.Count == 0) return;

        int monIdx = Math.Clamp(_activeMonitorIndex, 0, monitors.Count - 1);
        var mon = monitors[monIdx];

        var (areaL, areaT, areaR, areaB) = mon.GetEffectiveArea(_settings.AvoidNativeTaskbar);
        bool isVertical = _activePosition is DockPosition.Left or DockPosition.Right;
        double maxRatio = Math.Clamp(_settings.DockMaxWidthPercent / 100.0, 0.25, 1.0);
        double maxCapsuleW = isVertical
            ? Math.Max(180, ((areaR - areaL) / scaleX) * 0.92)
            : Math.Max(180, ((areaR - areaL) / scaleX) * maxRatio);
        double maxCapsuleH = isVertical
            ? Math.Max(180, ((areaB - areaT) / scaleY) * maxRatio)
            : Math.Max(160, ((areaB - areaT) / scaleY) * 0.92);

        GlassCapsule.MaxWidth = maxCapsuleW;
        GlassCapsule.MaxHeight = maxCapsuleH;

        double minLen = Math.Clamp(_settings.DockMinLengthPx, 0, 1400);
        if (isVertical)
        {
            GlassCapsule.MinWidth = 0;
            GlassCapsule.MinHeight = minLen > 0 ? Math.Min(minLen, maxCapsuleH) : 0;
        }
        else
        {
            GlassCapsule.MinWidth = minLen > 0 ? Math.Min(minLen, maxCapsuleW) : 0;
            GlassCapsule.MinHeight = 0;
        }

        Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double widthDip = ActualWidth > 1 ? ActualWidth : DesiredSize.Width;
        double heightDip = ActualHeight > 1 ? ActualHeight : DesiredSize.Height;

        if (widthDip <= 1) widthDip = 260;
        if (heightDip <= 1) heightDip = 76;

        double visibleEdgeOffsetDip = _dockConfig.EdgeOffsetPx - 16.0;
        double edgeAxisScale = isVertical ? scaleX : scaleY;

        IntPtr hwnd = GetHandle();
        if (hwnd != IntPtr.Zero)
        {
            int widthPx = (int)Math.Round(widthDip * scaleX);
            int heightPx = (int)Math.Round(heightDip * scaleY);
            int edgeOffsetPx = (int)Math.Round(visibleEdgeOffsetDip * edgeAxisScale);
            int extraGapPx = (int)Math.Round(_settings.TaskbarExtraGapPx * edgeAxisScale);
            int clampMarginPx = (int)Math.Round(-8.0 * (isVertical ? scaleY : scaleX));

            var (leftPx, topPx) = DockGeometryHelper.CalculateDockPositionPx(
                mon,
                _activePosition,
                widthPx,
                heightPx,
                edgeOffsetPx,
                _activeAlignmentRatio,
                marginClampPx: clampMarginPx,
                avoidNativeTaskbar: _settings.AvoidNativeTaskbar,
                taskbarExtraGapPx: extraGapPx);

            Win32Interop.SetWindowPos(
                hwnd,
                IntPtr.Zero,
                leftPx,
                topPx,
                0,
                0,
                Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOZORDER | Win32Interop.SWP_NOACTIVATE);
        }
        else
        {
            var (leftDip, topDip) = DockGeometryHelper.CalculateDockPositionDip(
                mon,
                _activePosition,
                widthDip,
                heightDip,
                visibleEdgeOffsetDip,
                _activeAlignmentRatio,
                marginClampDip: -8.0,
                avoidNativeTaskbar: _settings.AvoidNativeTaskbar,
                taskbarExtraGapDip: _settings.TaskbarExtraGapPx);

            Left = leftDip;
            Top = topDip;
        }
    }

    private void DockScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        bool isVertical = _activePosition is DockPosition.Left or DockPosition.Right;
        bool hasOverflow = isVertical
            ? DockScrollViewer.ScrollableHeight > 1
            : DockScrollViewer.ScrollableWidth > 1;

        bool canWheelSwitch =
            _settings.IsPresetSwitchWheelEnabled() &&
            _dockConfig.ContentMode == DockContentMode.SharedGlobal &&
            _settings.GlobalItemSets.Count > 1 &&
            (!hasOverflow || (Keyboard.Modifiers & ModifierKeys.Control) != 0);

        if (canWheelSwitch && e.Delta != 0)
        {
            CycleGlobalPresetRequested?.Invoke(e.Delta < 0 ? 1 : -1);
            e.Handled = true;
            return;
        }

        if (isVertical)
        {
            DockScrollViewer.ScrollToVerticalOffset(DockScrollViewer.VerticalOffset - e.Delta * 0.45);
        }
        else
        {
            DockScrollViewer.ScrollToHorizontalOffset(DockScrollViewer.HorizontalOffset - e.Delta * 0.45);
        }
        e.Handled = true;
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        _isMouseInside = true;
        _autoHideTimer.Stop();
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        _isMouseInside = false;
        if (_settings.EnableFisheyeWaveZoom)
            ResetFisheyeWave();
        ScheduleAutoHideIfNeeded();
    }

    private void ScheduleAutoHideIfNeeded()
    {
        if (IsAutoHideEnabled && !_isMouseInside && !_isContextMenuOpen && _isCurrentlyShown)
        {
            _autoHideTimer.Stop();
            _autoHideTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_settings.AutoHideDelayMs, 150, 5000));
            _autoHideTimer.Start();
        }
    }

    private void AutoHideTimer_Tick(object? sender, EventArgs e)
    {
        _autoHideTimer.Stop();
        if (IsAutoHideEnabled && !_isMouseInside && !_isContextMenuOpen)
        {
            HideDockAnimated();
        }
    }

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else if (e.Data.GetDataPresent(ReorderDragFormat))
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Length > 0)
        {
            FilesDroppedOnDock?.Invoke(_dockConfig.Id, files);
        }
    }

    private ToolTip CreateRichToolTip(string title, string? subtitle, string? detail)
    {
        var panel = new StackPanel { MaxWidth = 360 };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromRgb(245, 248, 255)),
            TextWrapping = TextWrapping.Wrap
        });

        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            panel.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(126, 194, 255)),
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
        }

        if (!string.IsNullOrWhiteSpace(detail))
        {
            panel.Children.Add(new TextBlock
            {
                Text = detail,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(166, 178, 200)),
                Margin = new Thickness(0, 3, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
        }

        var placement = _activePosition switch
        {
            DockPosition.Top => System.Windows.Controls.Primitives.PlacementMode.Bottom,
            DockPosition.Left => System.Windows.Controls.Primitives.PlacementMode.Right,
            DockPosition.Right => System.Windows.Controls.Primitives.PlacementMode.Left,
            _ => System.Windows.Controls.Primitives.PlacementMode.Top
        };

        return new ToolTip
        {
            Content = panel,
            Placement = placement,
            HorizontalOffset = _activePosition == DockPosition.Left ? 10 : (_activePosition == DockPosition.Right ? -10 : 0),
            VerticalOffset = _activePosition == DockPosition.Bottom ? -10 : (_activePosition == DockPosition.Top ? 10 : 0)
        };
    }

    private static void ConfigureToolTipTiming(DependencyObject target)
    {
        ToolTipService.SetInitialShowDelay(target, 240);
        ToolTipService.SetShowDuration(target, 12000);
        ToolTipService.SetBetweenShowDelay(target, 120);
    }

    private static string FormatKindDisplay(DockItemKind kind) => kind switch
    {
        DockItemKind.Application => "应用程序",
        DockItemKind.Folder => "文件夹",
        DockItemKind.Tool => "常用工具",
        DockItemKind.WebUrl => "网页快捷方式",
        DockItemKind.SystemAction => "系统快捷动作",
        DockItemKind.Separator => "分隔线",
        _ => "文件"
    };

    private static string Truncate(string text, int maxLen)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxLen) return text;
        return text[..(maxLen - 1)] + "…";
    }

    private static Color ParseColorOrDefault(string hex, Color fallback)
    {
        try
        {
            if (ColorConverter.ConvertFromString(hex) is Color c)
                return c;
        }
        catch { }
        return fallback;
    }
}
