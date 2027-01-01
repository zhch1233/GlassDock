using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GlassDock.Models;
using GlassDock.Services;

namespace GlassDock.UI.Dialogs;

public partial class TrayAppsPopupWindow : Window
{
    private readonly IconService _iconService;
    private readonly Action<ActiveTrayAppInfo> _onAppClicked;
    private readonly Action _onRestoreNativeTray;
    private readonly Action<SystemFlyoutKind, Point>? _onOpenFlyout;
    private readonly Func<ActiveTrayAppInfo, bool, Task<IReadOnlyList<ActiveTrayAppInfo>>>? _onExitTrayApp;
    private readonly Action<ActiveTrayAppInfo>? _onPinTrayApp;
    private readonly Action<string>? _onOpenFolder;
    private Point _lastAnchorDip;
    private bool _lastNativeTrayHidden;
    private bool _isContextMenuOpen;
    private bool _isHidden;

    public TrayAppsPopupWindow(
        IconService iconService,
        Action<ActiveTrayAppInfo> onAppClicked,
        Action onRestoreNativeTray,
        Action<SystemFlyoutKind, Point>? onOpenFlyout = null,
        Func<ActiveTrayAppInfo, bool, Task<IReadOnlyList<ActiveTrayAppInfo>>>? onExitTrayApp = null,
        Action<ActiveTrayAppInfo>? onPinTrayApp = null,
        Action<string>? onOpenFolder = null)
    {
        InitializeComponent();
        _iconService = iconService;
        _onAppClicked = onAppClicked;
        _onRestoreNativeTray = onRestoreNativeTray;
        _onOpenFlyout = onOpenFlyout;
        _onExitTrayApp = onExitTrayApp;
        _onPinTrayApp = onPinTrayApp;
        _onOpenFolder = onOpenFolder;
        SourceInitialized += (_, _) => GlassDock.Native.WindowBackdropHelper.DisableLayeredWindowDwmFrame(this);
    }

    public void ShowNearAnchor(
        IReadOnlyList<ActiveTrayAppInfo> apps,
        Point screenAnchorDip,
        bool isNativeTrayHidden)
    {
        _isHidden = false;
        _lastAnchorDip = screenAnchorDip;
        _lastNativeTrayHidden = isNativeTrayHidden;
        PopulateApps(apps, isNativeTrayHidden);

        UpdateLayout();
        Measure(new Size(Width, double.PositiveInfinity));
        double h = DesiredSize.Height > 40 ? DesiredSize.Height : 220;

        var wa = SystemParameters.WorkArea;
        double left;
        double top;

        if (screenAnchorDip.X > wa.Right - 140)
        {
            left = Math.Max(wa.Left + 8, screenAnchorDip.X - Width - 26);
            top = Math.Clamp(screenAnchorDip.Y - h / 2.0, wa.Top + 8, wa.Bottom - h - 8);
        }
        else if (screenAnchorDip.X < wa.Left + 140)
        {
            left = Math.Min(wa.Right - Width - 8, screenAnchorDip.X + 26);
            top = Math.Clamp(screenAnchorDip.Y - h / 2.0, wa.Top + 8, wa.Bottom - h - 8);
        }
        else
        {
            left = Math.Clamp(screenAnchorDip.X - Width / 2.0, wa.Left + 8, wa.Right - Width - 8);
            top = screenAnchorDip.Y - h - 18;
            if (top < wa.Top + 8)
                top = Math.Min(wa.Bottom - h - 8, screenAnchorDip.Y + 26);
        }

        Left = left;
        Top = top;
        Show();
        Activate();
    }

    private void PopulateApps(IReadOnlyList<ActiveTrayAppInfo> apps, bool isNativeTrayHidden)
    {
        AppsWrapPanel.Children.Clear();
        CountBadgeText.Text = $"{apps.Count} 个运行中";
        RestoreNativeTrayBtn.Visibility = isNativeTrayHidden ? Visibility.Visible : Visibility.Collapsed;

        if (apps.Count == 0)
        {
            EmptyAppsText.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyAppsText.Visibility = Visibility.Collapsed;
            foreach (var app in apps)
            {
                AppsWrapPanel.Children.Add(CreateAppTile(app));
            }
        }
    }

    private UIElement CreateAppTile(ActiveTrayAppInfo app)
    {
        var icon = _iconService.GetIcon(app.ExecutablePath, DockItemKind.Application);
        var img = new Image
        {
            Source = icon,
            Width = 26,
            Height = 26,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

        var label = new TextBlock
        {
            Text = app.Name,
            Foreground = new SolidColorBrush(Color.FromRgb(234, 240, 252)),
            FontSize = 10.5,
            Margin = new Thickness(0, 4, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 74
        };

        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        stack.Children.Add(img);
        stack.Children.Add(label);

        var tile = new Border
        {
            Width = 84,
            Padding = new Thickness(6, 7, 6, 7),
            Margin = new Thickness(3),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255)),
            Cursor = Cursors.Hand,
            ToolTip = $"{app.Tooltip}\n左键唤出 · 右键可关闭或退出应用",
            Child = stack
        };

        tile.MouseEnter += (_, _) => tile.Background = new SolidColorBrush(Color.FromArgb(52, 77, 163, 255));
        tile.MouseLeave += (_, _) => tile.Background = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
        tile.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Dismiss();
            _onAppClicked(app);
        };

        var menu = new ContextMenu();
        menu.Opened += (_, _) => _isContextMenuOpen = true;
        menu.Closed += (_, _) => _isContextMenuOpen = false;

        var openMi = new MenuItem { Header = $"▶ 唤出 {app.Name}" };
        openMi.Click += (_, _) =>
        {
            Dismiss();
            _onAppClicked(app);
        };
        menu.Items.Add(openMi);

        if (_onPinTrayApp is not null && !string.IsNullOrWhiteSpace(app.ExecutablePath))
        {
            var pinMi = new MenuItem { Header = "📌 固定到工具栏" };
            pinMi.Click += (_, _) => _onPinTrayApp(app);
            menu.Items.Add(pinMi);
        }

        if (_onOpenFolder is not null && !string.IsNullOrWhiteSpace(app.ExecutablePath))
        {
            var folderMi = new MenuItem { Header = "📂 打开所在文件夹" };
            folderMi.Click += (_, _) =>
            {
                Dismiss();
                _onOpenFolder(app.ExecutablePath);
            };
            menu.Items.Add(folderMi);
        }

        if (_onExitTrayApp is not null)
        {
            menu.Items.Add(new Separator());

            var exitMi = new MenuItem { Header = $"✕ 退出 / 关闭 {app.Name}" };
            exitMi.Click += async (_, _) =>
            {
                var updated = await _onExitTrayApp(app, false);
                if (!_isHidden) PopulateApps(updated, _lastNativeTrayHidden);
            };
            menu.Items.Add(exitMi);

            var forceMi = new MenuItem { Header = "⚠ 强制结束整个进程树" };
            forceMi.Click += async (_, _) =>
            {
                var updated = await _onExitTrayApp(app, true);
                if (!_isHidden) PopulateApps(updated, _lastNativeTrayHidden);
            };
            menu.Items.Add(forceMi);
        }

        tile.ContextMenu = menu;
        return tile;
    }

    private void OpenNetworkSettings_Click(object sender, RoutedEventArgs e)
    {
        Dismiss();
        if (_onOpenFlyout is not null)
        {
            _onOpenFlyout(SystemFlyoutKind.Network, _lastAnchorDip);
            return;
        }
        try { Process.Start(new ProcessStartInfo("ms-settings:network-wifi") { UseShellExecute = true }); } catch { }
    }

    private void OpenVolumeSettings_Click(object sender, RoutedEventArgs e)
    {
        Dismiss();
        if (_onOpenFlyout is not null)
        {
            _onOpenFlyout(SystemFlyoutKind.Sound, _lastAnchorDip);
            return;
        }
        try { Process.Start(new ProcessStartInfo("ms-settings:apps-volume") { UseShellExecute = true }); } catch { }
    }

    private void OpenSystemSettings_Click(object sender, RoutedEventArgs e)
    {
        Dismiss();
        try { Process.Start(new ProcessStartInfo("ms-settings:") { UseShellExecute = true }); } catch { }
    }

    private void RestoreNativeTrayBtn_Click(object sender, RoutedEventArgs e)
    {
        Dismiss();
        _onRestoreNativeTray();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Dismiss();
        }
    }

    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (_isContextMenuOpen) return;
        Dismiss();
    }

    public void Dismiss()
    {
        if (_isHidden) return;
        _isHidden = true;
        Hide();
    }
}
