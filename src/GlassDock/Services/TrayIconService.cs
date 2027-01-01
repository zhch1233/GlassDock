using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using GlassDock.Models;

namespace GlassDock.Services;

/// <summary>
/// Native Windows System Tray icon and context menu.
/// Essential for Game Mode (minimized strictly to tray) and quick profile launching / mode switching.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _workModeIcon;
    private readonly Icon _gameModeIcon;
    private bool _disposed;

    public event Action? OpenSettingsRequested;
    public event Action? OpenUpdatesRequested;
    public event Action? ToggleDockVisibilityRequested;
    public event Action<bool>? ToggleAlwaysShowRequested;
    public event Action<AppMode>? SwitchModeRequested;
    public event Action<string>? SwitchGlobalPresetRequested;
    public event Action<string>? RunProfileRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _workModeIcon = CreateTrayIcon(isGameMode: false);
        _gameModeIcon = CreateTrayIcon(isGameMode: true);

        _notifyIcon = new NotifyIcon
        {
            Icon = _workModeIcon,
            Text = "GlassDock - 工作模式",
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => OpenSettingsRequested?.Invoke();
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ToggleDockVisibilityRequested?.Invoke();
            }
        };
    }

    public void RefreshMenu(AppSettings settings)
    {
        if (_disposed) return;

        bool isGame = settings.Mode == AppMode.Game;
        _notifyIcon.Icon = isGame ? _gameModeIcon : _workModeIcon;
        string tooltip = isGame
            ? "GlassDock - 游戏模式 (已静音并隐藏在托盘)"
            : "GlassDock - 工作模式";
        _notifyIcon.Text = tooltip.Length >= 63 ? tooltip[..63] : tooltip;

        var oldMenu = _notifyIcon.ContextMenuStrip;
        var menu = new ContextMenuStrip();

        var header = new ToolStripMenuItem(isGame ? "● 当前：游戏模式 (托盘静默)" : "● 当前：工作模式")
        {
            Enabled = false
        };
        menu.Items.Add(header);
        menu.Items.Add(new ToolStripSeparator());

        if (!isGame)
        {
            var showItem = new ToolStripMenuItem("显示 / 隐藏工具栏");
            showItem.Click += (_, _) => ToggleDockVisibilityRequested?.Invoke();
            menu.Items.Add(showItem);

            bool isAlways = settings.AlwaysShowDock || settings.SummonMode == SummonMode.AlwaysVisible;
            var alwaysItem = new ToolStripMenuItem("常态显示工具栏 (不自动隐藏)")
            {
                Checked = isAlways
            };
            alwaysItem.Click += (_, _) => ToggleAlwaysShowRequested?.Invoke(!isAlways);
            menu.Items.Add(alwaysItem);
        }

        var workModeItem = new ToolStripMenuItem("切换到 工作模式")
        {
            Checked = !isGame
        };
        workModeItem.Click += (_, _) => SwitchModeRequested?.Invoke(AppMode.Work);
        menu.Items.Add(workModeItem);

        var gameModeItem = new ToolStripMenuItem("切换到 游戏模式 (彻底隐藏至托盘)")
        {
            Checked = isGame
        };
        gameModeItem.Click += (_, _) => SwitchModeRequested?.Invoke(AppMode.Game);
        menu.Items.Add(gameModeItem);

        menu.Items.Add(new ToolStripSeparator());

        // Global item display presets switcher
        if (settings.GlobalItemSets.Count > 1)
        {
            var presetMenu = new ToolStripMenuItem("切换全局工具栏项目方案");
            foreach (var set in settings.GlobalItemSets)
            {
                string setId = set.Id;
                var sItem = new ToolStripMenuItem($"{set.Name} ({set.Items.Count} 项)")
                {
                    Checked = set.Id.Equals(settings.ActiveGlobalItemSetId, StringComparison.OrdinalIgnoreCase)
                };
                sItem.Click += (_, _) => SwitchGlobalPresetRequested?.Invoke(setId);
                presetMenu.DropDownItems.Add(sItem);
            }
            menu.Items.Add(presetMenu);
        }

        // Quick launch profiles submenu
        var profilesMenu = new ToolStripMenuItem("一键启动方案");
        if (settings.LaunchProfiles.Count == 0)
        {
            profilesMenu.DropDownItems.Add(new ToolStripMenuItem("(暂无已保存方案)") { Enabled = false });
        }
        else
        {
            foreach (var profile in settings.LaunchProfiles)
            {
                string profileId = profile.Id;
                var pItem = new ToolStripMenuItem($"{profile.Name} ({profile.Items.Count} 项)");
                pItem.Click += (_, _) => RunProfileRequested?.Invoke(profileId);
                profilesMenu.DropDownItems.Add(pItem);
            }
        }
        menu.Items.Add(profilesMenu);

        var settingsItem = new ToolStripMenuItem("打开图形化设置...");
        settingsItem.Click += (_, _) => OpenSettingsRequested?.Invoke();
        menu.Items.Add(settingsItem);

        var updateItem = new ToolStripMenuItem("检查更新 (GitHub)...");
        updateItem.Click += (_, _) => OpenUpdatesRequested?.Invoke();
        menu.Items.Add(updateItem);

        menu.Items.Add(new ToolStripSeparator());

        var exitItem = new ToolStripMenuItem("退出 GlassDock");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();
        menu.Items.Add(exitItem);

        _notifyIcon.ContextMenuStrip = menu;
        oldMenu?.Dispose();
    }

    public void ShowBalloon(string title, string message)
    {
        if (_disposed) return;
        try
        {
            _notifyIcon.ShowBalloonTip(2500, title, message, ToolTipIcon.Info);
        }
        catch
        {
            // Ignore balloon notification errors on restricted shells.
        }
    }

    private static Icon CreateTrayIcon(bool isGameMode)
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.Clear(Color.Transparent);

        bool drewEmbedded = false;
        try
        {
            var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/GlassDock.png", UriKind.Absolute));
            if (res?.Stream is not null)
            {
                using var stream = res.Stream;
                using var srcImg = Image.FromStream(stream);
                g.DrawImage(srcImg, new Rectangle(0, 0, 32, 32));
                drewEmbedded = true;
            }
        }
        catch
        {
            drewEmbedded = false;
        }

        if (!drewEmbedded)
        {
            var bgColor = isGameMode
                ? Color.FromArgb(235, 118, 75, 162)
                : Color.FromArgb(240, 38, 132, 255);

            using var bgBrush = new SolidBrush(bgColor);
            using var borderPen = new Pen(Color.FromArgb(220, 255, 255, 255), 1.8f);
            using var path = CreateRoundedRect(new RectangleF(2, 2, 28, 28), 8f);
            g.FillPath(bgBrush, path);
            g.DrawPath(borderPen, path);

            using var pillBrush = new SolidBrush(Color.FromArgb(235, 255, 255, 255));
            using var pillPath = CreateRoundedRect(new RectangleF(6, 20, 20, 5), 2.5f);
            g.FillPath(pillBrush, pillPath);
        }

        if (isGameMode)
        {
            // Amber pause/silent badge in bottom-right corner indicating Game Mode
            using var halo = new SolidBrush(Color.FromArgb(235, 18, 22, 32));
            using var dotBrush = new SolidBrush(Color.FromArgb(255, 245, 183, 66));
            g.FillEllipse(halo, 18, 18, 13, 13);
            g.FillEllipse(dotBrush, 20, 20, 9, 9);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(hIcon).Clone();
        }
        finally
        {
            Native.Win32Interop.DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath CreateRoundedRect(RectangleF bounds, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.Dispose();
        _workModeIcon.Dispose();
        _gameModeIcon.Dispose();
    }
}
