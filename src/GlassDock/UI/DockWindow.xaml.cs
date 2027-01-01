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
    private readonly IconService _iconService;
    private readonly DispatcherTimer _autoHideTimer;

    private AppSettings _settings = new();
    private DockInstanceConfig _dockConfig = new();
    private DockThemeDefinition _activeTheme = DockThemeDefinition.CreateBuiltInPresets()[0];
    private List<FrequentItem> _frequentItems = [];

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

    public event Action<DockItem>? ItemLaunchRequested;
    public event Action<string, DockItem>? ItemRemoveRequested;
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

        ApplyVisualTheme();
        RebuildContents();
        UpdateLayout();
        RepositionToActiveEdge();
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
            // Keep existing dock open smoothly without destroying tiles while cursor hovers on the same edge.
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
        UpdateLayout();
        RepositionToActiveEdge();
    }

    public void ApplyTopMostState(bool topMost, bool force = false)
    {
        if (!force && _lastAppliedTopMost == topMost)
            return;

        // While user is hovering or viewing tooltips/context menu, avoid re-issuing HWND_TOPMOST
        // so WPF tooltip popups and menus are never pushed behind the dock.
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
        GlassCapsule.CornerRadius = new CornerRadius(t.Border.CornerRadius);
        GlassCapsule.BorderThickness = new Thickness(t.Border.Thickness);
        GlassCapsule.Padding = new Thickness(t.Elements.CapsulePaddingHorizontal, t.Elements.CapsulePaddingVertical, t.Elements.CapsulePaddingHorizontal, t.Elements.CapsulePaddingVertical);

        InnerHighlightBorder.CornerRadius = new CornerRadius(Math.Max(0, t.Border.CornerRadius - 1));
        InnerHighlightBorder.Margin = new Thickness(-(t.Elements.CapsulePaddingHorizontal - 1), -(t.Elements.CapsulePaddingVertical - 1), -(t.Elements.CapsulePaddingHorizontal - 1), -(t.Elements.CapsulePaddingVertical - 1));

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
        FrequentDivider.Background = dividerBrush;
        ProfilesDivider.Background = dividerBrush;
        ControlsDivider.Background = dividerBrush;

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
        FrequentItemsPanel.Orientation = orientation;
        ProfilesPanel.Orientation = orientation;
        ControlsPanel.Orientation = orientation;

        StyleDivider(FrequentDivider, isVertical);
        StyleDivider(ProfilesDivider, isVertical);
        StyleDivider(ControlsDivider, isVertical);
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
        FrequentItemsPanel.Children.Clear();
        ProfilesPanel.Children.Clear();
        ControlsPanel.Children.Clear();

        var el = _activeTheme.Elements;
        Color textCol = ParseColorOrDefault(el.TextColor, Color.FromRgb(240, 244, 252));
        bool isLight = (0.299 * textCol.R + 0.587 * textCol.G + 0.114 * textCol.B) < 128;
        Brush textBrush = new SolidColorBrush(textCol);

        Color hoverCol = ParseColorOrDefault(el.HoverBackground, Colors.White);
        byte hoverAlpha = (byte)Math.Clamp((int)Math.Round(el.HoverOpacity * 255), 10, 180);
        Brush hoverBg = new SolidColorBrush(Color.FromArgb(hoverAlpha, hoverCol.R, hoverCol.G, hoverCol.B));

        double iconSize = _settings.IconSize;
        var items = _settings.ResolveItemsForDock(_dockConfig);

        // 1. Pinned / Custom Shortcuts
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
                PinnedItemsPanel.Children.Add(CreatePinnedItemTile(item, iconSize, textBrush, hoverBg));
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

        // 3. Saved Launch Profiles (ordered launch + floating priority)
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

        // 4. Quick Controls: Global Preset Cycle (when 2+ presets) + Always-Visible Pin toggle + Game Mode toggle + Settings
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

        double tileSpacing = _activeTheme.Elements.ItemSpacing / 2.0;
        var scale = new ScaleTransform(1.0, 1.0);
        var tile = new Border
        {
            Child = stack,
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(_activeTheme.Elements.IconTileCornerRadius),
            Padding = new Thickness(6),
            Margin = new Thickness(tileSpacing),
            Cursor = Cursors.Hand,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = scale,
            ToolTip = CreateRichToolTip(item.Name, FormatKindDisplay(item.Kind), item.TargetPath)
        };
        ConfigureToolTipTiming(tile);

        AttachHoverAnimation(tile, scale, hoverBg);

        tile.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            ItemLaunchRequested?.Invoke(item);
        };

        tile.ContextMenu = BuildPinnedItemContextMenu(item);
        return tile;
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

        // Small translucent indicator dot showing this is an auto-read frequent item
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

    private ContextMenu BuildPinnedItemContextMenu(DockItem item)
    {
        var menu = new ContextMenu();
        menu.Opened += (_, _) => _isContextMenuOpen = true;
        menu.Closed += (_, _) =>
        {
            _isContextMenuOpen = false;
            ScheduleAutoHideIfNeeded();
        };

        var openMi = new MenuItem { Header = $"打开 {item.Name}" };
        openMi.Click += (_, _) => ItemLaunchRequested?.Invoke(item);
        menu.Items.Add(openMi);

        var folderMi = new MenuItem { Header = "打开所在文件夹" };
        folderMi.Click += (_, _) => OpenFolderRequested?.Invoke(item.TargetPath);
        menu.Items.Add(folderMi);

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

        // Prevent overflow beyond 92% of the target effective area (respecting native Windows taskbar!)
        var (areaL, areaT, areaR, areaB) = mon.GetEffectiveArea(_settings.AvoidNativeTaskbar);
        double maxCapsuleW = Math.Max(260, ((areaR - areaL) / scaleX) * 0.92);
        double maxCapsuleH = Math.Max(160, ((areaB - areaT) / scaleY) * 0.92);
        GlassCapsule.MaxWidth = maxCapsuleW;
        GlassCapsule.MaxHeight = maxCapsuleH;

        Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double widthDip = ActualWidth > 1 ? ActualWidth : DesiredSize.Width;
        double heightDip = ActualHeight > 1 ? ActualHeight : DesiredSize.Height;

        if (widthDip <= 1) widthDip = 260;
        if (heightDip <= 1) heightDip = 76;

        // Account for the 16px transparent outer margin so the visible glass capsule sits cleanly at EdgeOffsetPx
        double visibleEdgeOffsetDip = _dockConfig.EdgeOffsetPx - 16.0;
        bool isVertical = _activePosition is DockPosition.Left or DockPosition.Right;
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

        var tip = new ToolTip
        {
            Content = panel,
            Placement = placement,
            HorizontalOffset = _activePosition == DockPosition.Left ? 10 : (_activePosition == DockPosition.Right ? -10 : 0),
            VerticalOffset = _activePosition == DockPosition.Bottom ? -10 : (_activePosition == DockPosition.Top ? 10 : 0)
        };
        return tip;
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
