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
    private Point _lastAnchorDip;
    private bool _isHidden;

    public TrayAppsPopupWindow(
        IconService iconService,
        Action<ActiveTrayAppInfo> onAppClicked,
        Action onRestoreNativeTray,
        Action<SystemFlyoutKind, Point>? onOpenFlyout = null)
    {
        InitializeComponent();
        _iconService = iconService;
        _onAppClicked = onAppClicked;
        _onRestoreNativeTray = onRestoreNativeTray;
        _onOpenFlyout = onOpenFlyout;
        SourceInitialized += (_, _) => GlassDock.Native.WindowBackdropHelper.DisableLayeredWindowDwmFrame(this);
    }

    public void ShowNearAnchor(
        IReadOnlyList<ActiveTrayAppInfo> apps,
        Point screenAnchorDip,
        bool isNativeTrayHidden)
    {
        _isHidden = false;
        _lastAnchorDip = screenAnchorDip;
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
            ToolTip = app.Tooltip,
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
        Dismiss();
    }

    public void Dismiss()
    {
        if (_isHidden) return;
        _isHidden = true;
        Hide();
    }
}
