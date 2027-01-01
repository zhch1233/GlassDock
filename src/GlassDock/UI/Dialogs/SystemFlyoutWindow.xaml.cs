using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GlassDock.Models;
using GlassDock.Native;
using GlassDock.Services;

namespace GlassDock.UI.Dialogs;

public enum SystemFlyoutKind
{
    Sound,
    Network,
    Power,
    Clock
}

public partial class SystemFlyoutWindow : Window
{
    private readonly SystemFlyoutBackendService _backend;
    private readonly IconService _iconService;
    private readonly Action _onAudioChanged;
    private readonly DispatcherTimer _liveTimer;

    private SystemFlyoutKind _activeKind = SystemFlyoutKind.Sound;
    private DateTime _calendarMonth = new(DateTime.Now.Year, DateTime.Now.Month, 1);
    private bool _isUpdatingSliders;
    private bool _isHidden;

    public SystemFlyoutKind ActiveKind => _activeKind;

    public SystemFlyoutWindow(
        SystemFlyoutBackendService backend,
        IconService iconService,
        Action onAudioChanged)
    {
        InitializeComponent();
        _backend = backend;
        _iconService = iconService;
        _onAudioChanged = onAudioChanged;

        SourceInitialized += (_, _) => WindowBackdropHelper.DisableLayeredWindowDwmFrame(this);

        _liveTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _liveTimer.Tick += LiveTimer_Tick;
    }

    public void ShowForKind(SystemFlyoutKind kind, Point screenAnchorDip)
    {
        _isHidden = false;
        _calendarMonth = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
        SwitchToKind(kind);

        UpdateLayout();
        Measure(new Size(Width, double.PositiveInfinity));
        double h = DesiredSize.Height > 80 ? DesiredSize.Height : 360;

        var wa = SystemParameters.WorkArea;
        double left;
        double top;

        // Smart placement: keep flyout cleanly next to the anchor without overlapping vertical or horizontal docks
        if (screenAnchorDip.X > wa.Right - 140)
        {
            // Right-edge dock: pop out to the left of the anchor
            left = Math.Max(wa.Left + 8, screenAnchorDip.X - Width - 26);
            top = Math.Clamp(screenAnchorDip.Y - h / 2.0, wa.Top + 8, wa.Bottom - h - 8);
        }
        else if (screenAnchorDip.X < wa.Left + 140)
        {
            // Left-edge dock: pop out to the right of the anchor
            left = Math.Min(wa.Right - Width - 8, screenAnchorDip.X + 26);
            top = Math.Clamp(screenAnchorDip.Y - h / 2.0, wa.Top + 8, wa.Bottom - h - 8);
        }
        else
        {
            // Bottom or Top dock: center horizontally above or below anchor
            left = Math.Clamp(screenAnchorDip.X - Width / 2.0, wa.Left + 8, wa.Right - Width - 8);
            top = screenAnchorDip.Y - h - 18;
            if (top < wa.Top + 8)
                top = Math.Min(wa.Bottom - h - 8, screenAnchorDip.Y + 26);
        }

        Left = left;
        Top = top;
        _liveTimer.Start();
        Show();
        Activate();
    }

    private void SwitchToKind(SystemFlyoutKind kind)
    {
        _activeKind = kind;
        SoundPanel.Visibility = kind == SystemFlyoutKind.Sound ? Visibility.Visible : Visibility.Collapsed;
        NetworkPanel.Visibility = kind == SystemFlyoutKind.Network ? Visibility.Visible : Visibility.Collapsed;
        PowerPanel.Visibility = kind == SystemFlyoutKind.Power ? Visibility.Visible : Visibility.Collapsed;
        ClockPanel.Visibility = kind == SystemFlyoutKind.Clock ? Visibility.Visible : Visibility.Collapsed;

        HighlightTab(TabSoundBtn, kind == SystemFlyoutKind.Sound);
        HighlightTab(TabNetworkBtn, kind == SystemFlyoutKind.Network);
        HighlightTab(TabPowerBtn, kind == SystemFlyoutKind.Power);
        HighlightTab(TabClockBtn, kind == SystemFlyoutKind.Clock);

        switch (kind)
        {
            case SystemFlyoutKind.Sound:
                RefreshSoundPanel();
                break;
            case SystemFlyoutKind.Network:
                RefreshNetworkPanel();
                break;
            case SystemFlyoutKind.Power:
                RefreshPowerPanel();
                break;
            case SystemFlyoutKind.Clock:
                RefreshClockPanel();
                RebuildCalendarGrid();
                break;
        }
    }

    private void HighlightTab(Button btn, bool active)
    {
        btn.Style = (Style)FindResource(active ? "AccentButtonStyle" : "FlatButtonStyle");
    }

    private void LiveTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsVisible)
        {
            _liveTimer.Stop();
            return;
        }

        switch (_activeKind)
        {
            case SystemFlyoutKind.Clock:
                RefreshClockPanel();
                break;
            case SystemFlyoutKind.Network:
                RefreshNetworkSpeedsOnly();
                break;
            case SystemFlyoutKind.Power:
                RefreshPowerPanel();
                break;
        }
    }

    // ==================== 1. SOUND PANEL ====================

    private void RefreshSoundPanel()
    {
        var (vol, muted) = _backend.GetMasterVolume();
        _isUpdatingSliders = true;
        MasterVolumeSlider.Value = vol;
        _isUpdatingSliders = false;
        UpdateMasterVolumeVisual(vol, muted);

        AppAudioSessionsPanel.Children.Clear();
        var sessions = _backend.GetActiveAudioSessions();
        EmptyAudioSessionsText.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var session in sessions)
        {
            AppAudioSessionsPanel.Children.Add(BuildAppAudioRow(session));
        }
    }

    private void UpdateMasterVolumeVisual(int vol, bool muted)
    {
        MasterVolPercentText.Text = muted ? "静音" : $"{vol}%";
        MasterMuteBtn.Content = (muted || vol == 0) ? "🔇" : (vol < 45 ? "🔉" : "🔊");
    }

    private UIElement BuildAppAudioRow(AudioAppSessionInfo session)
    {
        var rowGrid = new Grid();
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });

        ImageSource icon = !string.IsNullOrWhiteSpace(session.ExecutablePath)
            ? _iconService.GetIcon(session.ExecutablePath, DockItemKind.Application)
            : _iconService.GetIcon("sys:mute", DockItemKind.SystemAction);

        var img = new Image
        {
            Source = icon,
            Width = 20,
            Height = 20,
            VerticalAlignment = VerticalAlignment.Center
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        Grid.SetColumn(img, 0);
        rowGrid.Children.Add(img);

        var center = new StackPanel { Margin = new Thickness(6, 0, 8, 0) };
        var titleRow = new DockPanel();
        var nameText = new TextBlock
        {
            Text = session.DisplayName,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(235, 241, 252)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 145
        };
        var pctText = new TextBlock
        {
            Text = session.IsMuted ? "静音" : $"{session.VolumePercent}%",
            FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.FromRgb(132, 186, 255)),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        DockPanel.SetDock(pctText, Dock.Right);
        titleRow.Children.Add(pctText);
        titleRow.Children.Add(nameText);

        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Value = session.VolumePercent,
            IsMoveToPointEnabled = true,
            Margin = new Thickness(0, 3, 0, 0)
        };
        center.Children.Add(titleRow);
        center.Children.Add(slider);
        Grid.SetColumn(center, 1);
        rowGrid.Children.Add(center);

        var muteBtn = new Button
        {
            Width = 30,
            Height = 26,
            Padding = new Thickness(0),
            Content = session.IsMuted ? "🔇" : "🔊",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(muteBtn, 2);
        rowGrid.Children.Add(muteBtn);

        int pid = session.ProcessId;
        slider.ValueChanged += (_, e) =>
        {
            int v = (int)Math.Round(e.NewValue);
            _backend.SetAppSessionVolume(pid, v);
            pctText.Text = $"{v}%";
            muteBtn.Content = v == 0 ? "🔇" : "🔊";
        };

        muteBtn.Click += (_, _) =>
        {
            bool nowMuted = _backend.ToggleAppSessionMute(pid);
            muteBtn.Content = nowMuted ? "🔇" : "🔊";
            pctText.Text = nowMuted ? "静音" : $"{(int)Math.Round(slider.Value)}%";
        };

        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255)),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 6),
            Child = rowGrid
        };
    }

    private void MasterVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isUpdatingSliders || !IsLoaded) return;
        int val = (int)Math.Round(e.NewValue);
        _backend.SetMasterVolumePercent(val);
        UpdateMasterVolumeVisual(val, val == 0);
        _onAudioChanged();
    }

    private void MasterMuteBtn_Click(object sender, RoutedEventArgs e)
    {
        bool muted = _backend.ToggleMasterMute();
        var (vol, _) = _backend.GetMasterVolume();
        UpdateMasterVolumeVisual(vol, muted);
        _onAudioChanged();
    }

    private void RefreshAudioSessions_Click(object sender, RoutedEventArgs e) => RefreshSoundPanel();

    // ==================== 2. NETWORK PANEL ====================

    private void RefreshNetworkPanel()
    {
        var snap = _backend.CaptureNetworkSnapshot();
        ApplyNetworkHeader(snap);

        WifiNetworksListPanel.Children.Clear();
        EmptyWifiText.Visibility = snap.WifiNetworks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var wifi in snap.WifiNetworks.Take(12))
        {
            WifiNetworksListPanel.Children.Add(BuildWifiRow(wifi));
        }
    }

    private void RefreshNetworkSpeedsOnly()
    {
        var snap = _backend.CaptureNetworkSnapshot();
        ApplyNetworkHeader(snap);
    }

    private void ApplyNetworkHeader(NetworkFlyoutSnapshot snap)
    {
        NetStatusIconText.Text = !snap.IsConnected ? "⚠" : (snap.IsWifi ? "📶" : "🌐");
        NetPrimaryTitleText.Text = !snap.IsConnected
            ? "未连接网络"
            : (!string.IsNullOrWhiteSpace(snap.ConnectedSsid) ? snap.ConnectedSsid : snap.AdapterName);
        NetAdapterMetaText.Text = $"IP: {snap.Ipv4Address} · 速率: {snap.LinkSpeedText}";
        NetDownloadText.Text = snap.DownloadSpeedText;
        NetUploadText.Text = snap.UploadSpeedText;
    }

    private UIElement BuildWifiRow(WifiNetworkInfo wifi)
    {
        var dock = new DockPanel();

        var actionBtn = new Button
        {
            Padding = new Thickness(9, 4, 9, 4),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (wifi.IsConnected)
        {
            actionBtn.Content = "断开";
            actionBtn.Style = (Style)FindResource("DangerButtonStyle");
            actionBtn.Click += (_, _) =>
            {
                _backend.DisconnectWifi(wifi.InterfaceGuid);
                RefreshNetworkPanel();
            };
        }
        else if (wifi.HasSavedProfile)
        {
            actionBtn.Content = "连接";
            actionBtn.Style = (Style)FindResource("AccentButtonStyle");
            actionBtn.Click += (_, _) =>
            {
                _backend.ConnectSavedWifi(wifi);
                RefreshNetworkPanel();
            };
        }
        else
        {
            actionBtn.Content = "去连接 ↗";
            actionBtn.Click += (_, _) => OpenSettingsUri("ms-settings:network-wifi");
        }

        DockPanel.SetDock(actionBtn, Dock.Right);
        dock.Children.Add(actionBtn);

        string signalIcon = wifi.SignalQuality >= 75 ? "▂▄▆█" : (wifi.SignalQuality >= 45 ? "▂▄▆" : "▂▄");
        var leftStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var titleText = new TextBlock
        {
            Text = wifi.Ssid + (wifi.IsConnected ? "  ✓" : ""),
            FontSize = 12,
            FontWeight = wifi.IsConnected ? FontWeights.Bold : FontWeights.SemiBold,
            Foreground = new SolidColorBrush(wifi.IsConnected ? Color.FromRgb(126, 206, 255) : Color.FromRgb(236, 242, 252)),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var subText = new TextBlock
        {
            Text = $"{signalIcon} {wifi.SignalQuality}%  ·  {(wifi.IsSecured ? "🔒 加密" : "开放")}{(wifi.HasSavedProfile ? " · 已保存" : "")}",
            FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.FromRgb(154, 168, 194)),
            Margin = new Thickness(0, 2, 0, 0)
        };
        leftStack.Children.Add(titleText);
        leftStack.Children.Add(subText);
        dock.Children.Add(leftStack);

        return new Border
        {
            Background = new SolidColorBrush(wifi.IsConnected ? Color.FromArgb(36, 77, 163, 255) : Color.FromArgb(20, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(wifi.IsConnected ? Color.FromArgb(110, 77, 163, 255) : Color.FromArgb(26, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 6),
            Child = dock
        };
    }

    private void RefreshNetworkBtn_Click(object sender, RoutedEventArgs e) => RefreshNetworkPanel();

    // ==================== 3. POWER & BATTERY PANEL ====================

    private void RefreshPowerPanel()
    {
        var snap = _backend.CapturePowerSnapshot();
        PowerPercentBigText.Text = snap.HasBattery ? $"{snap.BatteryPercent}%" : "AC 电源";
        PowerStatusSubText.Text = snap.StatusSummary;
        PowerRemainingText.Text = snap.RemainingTimeText;

        double pct = Math.Clamp(snap.BatteryPercent, 4, 100) / 100.0;
        BatteryFillBar.Width = Math.Round(270.0 * pct);
        Color barCol = snap.IsCharging
            ? Color.FromRgb(77, 163, 255)
            : (snap.BatteryPercent <= 20 ? Color.FromRgb(242, 100, 100)
                : (snap.BatteryPercent <= 45 ? Color.FromRgb(245, 183, 66) : Color.FromRgb(60, 208, 112)));
        BatteryFillBar.Background = new SolidColorBrush(barCol);

        HighlightTab(PlanSaverBtn, snap.ActivePowerPlanKey == "saver");
        HighlightTab(PlanBalancedBtn, snap.ActivePowerPlanKey == "balanced");
        HighlightTab(PlanHighBtn, snap.ActivePowerPlanKey == "high");
    }

    private void SetPowerPlanSaver_Click(object sender, RoutedEventArgs e)
    {
        _backend.SetActivePowerPlan("saver");
        RefreshPowerPanel();
    }

    private void SetPowerPlanBalanced_Click(object sender, RoutedEventArgs e)
    {
        _backend.SetActivePowerPlan("balanced");
        RefreshPowerPanel();
    }

    private void SetPowerPlanHigh_Click(object sender, RoutedEventArgs e)
    {
        _backend.SetActivePowerPlan("high");
        RefreshPowerPanel();
    }

    // ==================== 4. CLOCK & CALENDAR PANEL ====================

    private void RefreshClockPanel()
    {
        var now = DateTime.Now;
        ClockLiveTimeText.Text = now.ToString("HH:mm:ss");
        string weekday = now.ToString("dddd", new CultureInfo("zh-CN"));
        ClockLiveDateText.Text = $"{now:yyyy年M月d日}  {weekday}";
    }

    private void RebuildCalendarGrid()
    {
        CalendarMonthLabel.Text = $"{_calendarMonth.Year} 年 {_calendarMonth.Month} 月";
        CalendarDaysGrid.Children.Clear();

        var firstDay = new DateTime(_calendarMonth.Year, _calendarMonth.Month, 1);
        int offset = ((int)firstDay.DayOfWeek + 6) % 7; // Monday = 0
        var startCell = firstDay.AddDays(-offset);
        var today = DateTime.Today;

        for (int i = 0; i < 42; i++)
        {
            var day = startCell.AddDays(i);
            bool inMonth = day.Month == _calendarMonth.Month;
            bool isToday = day.Date == today;

            var cell = new Border
            {
                Height = 28,
                Margin = new Thickness(2),
                CornerRadius = new CornerRadius(7),
                Background = isToday
                    ? new SolidColorBrush(Color.FromRgb(77, 163, 255))
                    : Brushes.Transparent,
                Child = new TextBlock
                {
                    Text = day.Day.ToString(),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 12,
                    FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = isToday
                        ? new SolidColorBrush(Color.FromRgb(10, 16, 26))
                        : new SolidColorBrush(inMonth ? Color.FromRgb(236, 242, 252) : Color.FromRgb(104, 116, 138))
                }
            };
            CalendarDaysGrid.Children.Add(cell);
        }
    }

    private void CalPrevMonth_Click(object sender, RoutedEventArgs e)
    {
        _calendarMonth = _calendarMonth.AddMonths(-1);
        RebuildCalendarGrid();
    }

    private void CalToday_Click(object sender, RoutedEventArgs e)
    {
        _calendarMonth = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
        RebuildCalendarGrid();
    }

    private void CalNextMonth_Click(object sender, RoutedEventArgs e)
    {
        _calendarMonth = _calendarMonth.AddMonths(1);
        RebuildCalendarGrid();
    }

    // ==================== NAVIGATION & SETTINGS LINKS ====================

    private void SwitchTabSound_Click(object sender, RoutedEventArgs e) => SwitchToKind(SystemFlyoutKind.Sound);
    private void SwitchTabNetwork_Click(object sender, RoutedEventArgs e) => SwitchToKind(SystemFlyoutKind.Network);
    private void SwitchTabPower_Click(object sender, RoutedEventArgs e) => SwitchToKind(SystemFlyoutKind.Power);
    private void SwitchTabClock_Click(object sender, RoutedEventArgs e) => SwitchToKind(SystemFlyoutKind.Clock);

    private void OpenWin11QuickSettings_Click(object sender, RoutedEventArgs e)
    {
        Dismiss();
        _ = Task.Run(() => new SystemTrayStatusService().InvokeNativeTrayButton(NativeTrayButtonKind.QuickSettings));
    }

    private void OpenWin11NotificationCenter_Click(object sender, RoutedEventArgs e)
    {
        Dismiss();
        _ = Task.Run(() => new SystemTrayStatusService().InvokeNativeTrayButton(NativeTrayButtonKind.NotificationCalendar));
    }

    private void OpenSoundSettings_Click(object sender, RoutedEventArgs e) => OpenSettingsUri("ms-settings:sound");
    private void OpenNetworkSettings_Click(object sender, RoutedEventArgs e) => OpenSettingsUri("ms-settings:network-wifi");
    private void OpenPowerSettings_Click(object sender, RoutedEventArgs e) => OpenSettingsUri("ms-settings:powersleep");
    private void OpenDateTimeSettings_Click(object sender, RoutedEventArgs e) => OpenSettingsUri("ms-settings:dateandtime");

    private void OpenSettingsUri(string uri)
    {
        Dismiss();
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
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
        _liveTimer.Stop();
        Hide();
    }
}
