using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using GlassDock.Native;
using Microsoft.Win32;

namespace GlassDock.Services;

public sealed record ActiveTrayAppInfo(
    string Name,
    string Tooltip,
    string ExecutablePath,
    bool IsPromoted,
    int ProcessId);

public sealed record SystemTraySnapshot(
    string TimeText,
    string DateText,
    bool HasBattery,
    int BatteryPercent,
    bool IsCharging,
    bool IsNetworkConnected,
    bool IsWifi,
    string NetworkLabel,
    int VolumePercent,
    bool IsMuted,
    string VolumeTooltip,
    string ImeLabel,
    int CpuPercent,
    int RamPercent,
    IReadOnlyList<ActiveTrayAppInfo> ActiveTrayApps);

internal sealed record NativeShellTrayUiaInfo(
    string? ImeLabel,
    string? NetworkTooltip,
    string? VolumeTooltip,
    HashSet<string> PromotedIconNames);

public enum NativeTrayButtonKind
{
    OverflowChevron,
    ImeSwitcher,
    QuickSettings,
    NotificationCalendar
}

/// <summary>
/// Collects live Windows system tray status with 1:1 Windows 11 native parity:
/// - Reads native Shell_TrayWnd UI Automation for exact IME ('中'/'英'), promoted tray icons, and rich tooltips
/// - Filters out virtual/VPN/TUN adapters (e.g. IF_TYPE_PROP_VIRTUAL=53 / Mihomo / Wintun / Clash / WireGuard)
/// - Uses Windows culture ShortTimePattern / ShortDatePattern (e.g. 1:36, 2027/1/2)
/// - Controls Windows Core Audio master volume/mute cleanly
/// </summary>
public sealed class SystemTrayStatusService
{
    private static readonly string[] VirtualAdapterKeywords =
    [
        "Virtual", "Loopback", "vEthernet", "Tunnel", "Wintun", "TAP-Windows",
        "WireGuard", "Tailscale", "Mihomo", "Clash", "Meta Tunnel", "ZeroTier",
        "Hyper-V", "VMware", "VirtualBox", "Radmin", "Sangfor", "EasyConnect"
    ];

    private static readonly HashSet<string> NonTrayProcessNoise = new(StringComparer.OrdinalIgnoreCase)
    {
        "GlassDock.exe",
        "explorer.exe",
        "ShellExperienceHost.exe",
        "StartMenuExperienceHost.exe",
        "SearchHost.exe",
        "SecurityHealthSystray.exe",
        "PhoneExperienceHost.exe",
        "msedge.exe",
        "chrome.exe",
        "firefox.exe",
        "Code.exe",
        "Antigravity.exe",
        "nvcontainer.exe",
        "RuntimeBroker.exe",
        "svchost.exe",
        "dllhost.exe",
        "Taskmgr.exe"
    };

    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private int _lastCpuPercent;
    private DateTime _lastTrayAppsScanUtc = DateTime.MinValue;
    private DateTime _lastUiaScanUtc = DateTime.MinValue;
    private IReadOnlyList<ActiveTrayAppInfo> _cachedTrayApps = Array.Empty<ActiveTrayAppInfo>();
    private volatile NativeShellTrayUiaInfo _cachedUia = new(null, null, null, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
    private int _uiaRefreshInFlight;

    public SystemTraySnapshot CaptureSnapshot(bool includeTrayApps = true, bool includeSystemStats = false)
    {
        var now = DateTime.Now;
        var dtFmt = CultureInfo.CurrentCulture.DateTimeFormat;
        string timeText = now.ToString(string.IsNullOrWhiteSpace(dtFmt.ShortTimePattern) ? "H:mm" : dtFmt.ShortTimePattern);
        string dateText = now.ToString(string.IsNullOrWhiteSpace(dtFmt.ShortDatePattern) ? "yyyy/M/d" : dtFmt.ShortDatePattern);

        // Kick off non-blocking background UIA refresh at most once per second so the WPF UI thread never stutters
        if ((DateTime.UtcNow - _lastUiaScanUtc).TotalMilliseconds >= 950 &&
            Interlocked.CompareExchange(ref _uiaRefreshInFlight, 1, 0) == 0)
        {
            _lastUiaScanUtc = DateTime.UtcNow;
            _ = Task.Run(() =>
            {
                try { _cachedUia = ReadNativeShellTrayUia(); }
                finally { Interlocked.Exchange(ref _uiaRefreshInFlight, 0); }
            });
        }

        var uia = _cachedUia;
        var (hasBattery, batteryPercent, isCharging) = ReadPowerStatus();
        var (netConnected, isWifi, netLabel) = ReadNetworkStatus();
        if (!string.IsNullOrWhiteSpace(uia.NetworkTooltip))
        {
            netLabel = uia.NetworkTooltip!;
        }

        var (volumePercent, isMuted) = ReadMasterVolume();
        string volumeTooltip = !string.IsNullOrWhiteSpace(uia.VolumeTooltip)
            ? uia.VolumeTooltip!
            : (isMuted ? $"已静音 ({volumePercent}%)" : $"主音量 {volumePercent}%");

        string imeLabel = !string.IsNullOrWhiteSpace(uia.ImeLabel)
            ? uia.ImeLabel!
            : ReadForegroundImeLabelFallback();

        int cpuPercent = includeSystemStats ? ReadCpuPercent() : _lastCpuPercent;
        int ramPercent = includeSystemStats ? ReadRamPercent() : 0;

        IReadOnlyList<ActiveTrayAppInfo> trayApps = _cachedTrayApps;
        if (includeTrayApps && (DateTime.UtcNow - _lastTrayAppsScanUtc).TotalSeconds >= 3.0)
        {
            trayApps = ScanActiveTrayApps(uia.PromotedIconNames);
            _cachedTrayApps = trayApps;
            _lastTrayAppsScanUtc = DateTime.UtcNow;
        }

        return new SystemTraySnapshot(
            timeText,
            dateText,
            hasBattery,
            batteryPercent,
            isCharging,
            netConnected,
            isWifi,
            netLabel,
            volumePercent,
            isMuted,
            volumeTooltip,
            imeLabel,
            cpuPercent,
            ramPercent,
            trayApps);
    }

    public IReadOnlyList<ActiveTrayAppInfo> RefreshActiveTrayAppsNow()
    {
        _cachedUia = ReadNativeShellTrayUia();
        _lastUiaScanUtc = DateTime.UtcNow;
        _cachedTrayApps = ScanActiveTrayApps(_cachedUia.PromotedIconNames);
        _lastTrayAppsScanUtc = DateTime.UtcNow;
        return _cachedTrayApps;
    }

    /// <summary>
    /// Directly invokes Windows 11's REAL native system tray button via UI Automation InvokePattern
    /// (e.g., '^' Show Hidden Icons overflow flyout with 100% authentic Clash Verge / QQ / Steam icons &amp; native right-click menus,
    /// IME input switcher, Quick Settings, or Notification Center).
    /// </summary>
    public bool InvokeNativeTrayButton(NativeTrayButtonKind kind, System.Windows.Point? anchorDip = null)
    {
        try
        {
            IntPtr taskbar = Win32Interop.FindWindow("Shell_TrayWnd", null);
            if (taskbar == IntPtr.Zero) return false;

            var root = AutomationElement.FromHandle(taskbar);
            if (root is null) return false;

            var buttons = root.FindAll(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            if (buttons is null) return false;

            foreach (AutomationElement btn in buttons)
            {
                try
                {
                    string aid = btn.Current.AutomationId ?? string.Empty;
                    if (!aid.Equals("SystemTrayIcon", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string name = (btn.Current.Name ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
                    bool match = kind switch
                    {
                        NativeTrayButtonKind.OverflowChevron =>
                            name.Contains("显示隐藏的图标", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("Show hidden icons", StringComparison.OrdinalIgnoreCase),
                        NativeTrayButtonKind.ImeSwitcher =>
                            name.Contains("输入指示", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("Input Indicator", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("托盘输入", StringComparison.OrdinalIgnoreCase),
                        NativeTrayButtonKind.QuickSettings =>
                            name.StartsWith("网络", StringComparison.OrdinalIgnoreCase) ||
                            name.StartsWith("音量", StringComparison.OrdinalIgnoreCase) ||
                            name.StartsWith("Network", StringComparison.OrdinalIgnoreCase) ||
                            name.StartsWith("Volume", StringComparison.OrdinalIgnoreCase),
                        NativeTrayButtonKind.NotificationCalendar =>
                            name.StartsWith("时钟", StringComparison.OrdinalIgnoreCase) ||
                            name.StartsWith("Clock", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("通知", StringComparison.OrdinalIgnoreCase),
                        _ => false
                    };

                    if (!match) continue;

                    if (btn.TryGetCurrentPattern(InvokePattern.Pattern, out object patternObj) &&
                        patternObj is InvokePattern inv)
                    {
                        inv.Invoke();
                        if (kind == NativeTrayButtonKind.OverflowChevron && anchorDip.HasValue)
                        {
                            _ = RepositionNativeOverflowPopupAsync(anchorDip.Value);
                        }
                        return true;
                    }
                }
                catch { }
            }
        }
        catch { }
        return false;
    }

    public bool InvokePromotedNativeTrayIcon(string displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return false;
        try
        {
            IntPtr taskbar = Win32Interop.FindWindow("Shell_TrayWnd", null);
            if (taskbar == IntPtr.Zero) return false;
            var root = AutomationElement.FromHandle(taskbar);
            if (root is null) return false;

            var buttons = root.FindAll(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "NotifyItemIcon"));
            if (buttons is null) return false;

            foreach (AutomationElement btn in buttons)
            {
                try
                {
                    string name = (btn.Current.Name ?? string.Empty).Trim();
                    if (name.Contains(displayName, StringComparison.OrdinalIgnoreCase) ||
                        displayName.Contains(name, StringComparison.OrdinalIgnoreCase))
                    {
                        if (btn.TryGetCurrentPattern(InvokePattern.Pattern, out object pat) && pat is InvokePattern inv)
                        {
                            inv.Invoke();
                            return true;
                        }
                    }
                }
                catch { }
            }
        }
        catch { }
        return false;
    }

    private static async Task RepositionNativeOverflowPopupAsync(System.Windows.Point anchorDip)
    {
        try
        {
            IntPtr overflowHwnd = IntPtr.Zero;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                await Task.Delay(35);
                overflowHwnd = Win32Interop.FindWindow("TopLevelWindowForOverflowXamlIsland", null);
                if (overflowHwnd == IntPtr.Zero)
                    overflowHwnd = Win32Interop.FindWindow("NotifyIconOverflowWindow", null);
                if (overflowHwnd != IntPtr.Zero && Win32Interop.IsWindowVisible(overflowHwnd))
                    break;
            }

            if (overflowHwnd == IntPtr.Zero || !Win32Interop.IsWindowVisible(overflowHwnd))
                return;

            if (!Win32Interop.GetWindowRect(overflowHwnd, out var rect) || rect.Width <= 10 || rect.Height <= 10)
                return;

            var wa = System.Windows.SystemParameters.WorkArea;
            double sx = 1.0, sy = 1.0;
            var disp = System.Windows.Application.Current?.Dispatcher;
            if (disp is not null)
            {
                disp.Invoke(() =>
                {
                    System.Windows.Media.Visual? vis = System.Windows.Application.Current?.Windows.Count > 0
                        ? System.Windows.Application.Current.Windows[0]
                        : null;
                    if (vis is not null)
                    {
                        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(vis);
                        if (dpi.DpiScaleX > 0) sx = dpi.DpiScaleX;
                        if (dpi.DpiScaleY > 0) sy = dpi.DpiScaleY;
                    }
                });
            }

            int waL = (int)Math.Round(wa.Left * sx);
            int waT = (int)Math.Round(wa.Top * sy);
            int waR = (int)Math.Round(wa.Right * sx);
            int waB = (int)Math.Round(wa.Bottom * sy);
            int ax = (int)Math.Round(anchorDip.X * sx);
            int ay = (int)Math.Round(anchorDip.Y * sy);

            int targetX;
            int targetY;
            if (ax > waR - (int)(150 * sx))
            {
                targetX = Math.Max(waL + 8, ax - rect.Width - (int)(26 * sx));
                targetY = Math.Clamp(ay - rect.Height / 2, waT + 8, waB - rect.Height - 8);
            }
            else if (ax < waL + (int)(150 * sx))
            {
                targetX = Math.Min(waR - rect.Width - 8, ax + (int)(26 * sx));
                targetY = Math.Clamp(ay - rect.Height / 2, waT + 8, waB - rect.Height - 8);
            }
            else
            {
                targetX = Math.Clamp(ax - rect.Width / 2, waL + 8, waR - rect.Width - 8);
                targetY = ay - rect.Height - (int)(18 * sy);
                if (targetY < waT + 8)
                    targetY = Math.Min(waB - rect.Height - 8, ay + (int)(26 * sy));
            }

            Win32Interop.SetWindowPos(
                overflowHwnd,
                Win32Interop.HWND_TOPMOST,
                targetX,
                targetY,
                0,
                0,
                Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_SHOWWINDOW);
        }
        catch { }
    }

    /// <summary>
    /// Pure helper identifying virtual / VPN / TUN adapters (such as Mihomo/Clash/Wintun IF_TYPE_PROP_VIRTUAL=53)
    /// so GlassDock reports the real physical Wi-Fi or Ethernet interface matching Windows native tray.
    /// </summary>
    public static bool IsVirtualOrTunnelAdapter(NetworkInterfaceType type, string? name, string? description)
    {
        if (type is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            return true;

        // 53 = IF_TYPE_PROP_VIRTUAL (Wintun / Mihomo / Clash Meta Tunnel / WireGuard / Tailscale)
        if ((int)type == 53)
            return true;

        string combined = $"{name} {description}";
        foreach (string kw in VirtualAdapterKeywords)
        {
            if (combined.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Pure helper parsing Windows 11 native taskbar Input Indicator UIA text into concise '中'/'英'/'あ'/'한'.
    /// </summary>
    public static string? ParseNativeImeIndicatorText(string? uiaButtonName)
    {
        if (string.IsNullOrWhiteSpace(uiaButtonName))
            return null;

        if (!uiaButtonName.Contains("输入指示", StringComparison.OrdinalIgnoreCase) &&
            !uiaButtonName.Contains("Input Indicator", StringComparison.OrdinalIgnoreCase) &&
            !uiaButtonName.Contains("托盘输入", StringComparison.OrdinalIgnoreCase))
            return null;

        if (uiaButtonName.Contains("中文", StringComparison.OrdinalIgnoreCase) ||
            uiaButtonName.Contains("Chinese", StringComparison.OrdinalIgnoreCase))
            return "中";

        if (uiaButtonName.Contains("英语", StringComparison.OrdinalIgnoreCase) ||
            uiaButtonName.Contains("英文", StringComparison.OrdinalIgnoreCase) ||
            uiaButtonName.Contains("English", StringComparison.OrdinalIgnoreCase))
            return "英";

        if (uiaButtonName.Contains("日", StringComparison.OrdinalIgnoreCase) ||
            uiaButtonName.Contains("Japanese", StringComparison.OrdinalIgnoreCase))
            return "あ";

        if (uiaButtonName.Contains("韩", StringComparison.OrdinalIgnoreCase) ||
            uiaButtonName.Contains("Korean", StringComparison.OrdinalIgnoreCase))
            return "한";

        return null;
    }

    private static NativeShellTrayUiaInfo ReadNativeShellTrayUia()
    {
        string? ime = null;
        string? netTip = null;
        string? volTip = null;
        var promotedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            IntPtr taskbar = Win32Interop.FindWindow("Shell_TrayWnd", null);
            if (taskbar == IntPtr.Zero)
                return new NativeShellTrayUiaInfo(null, null, null, promotedNames);

            var root = AutomationElement.FromHandle(taskbar);
            if (root is null)
                return new NativeShellTrayUiaInfo(null, null, null, promotedNames);

            var cond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
            var buttons = root.FindAll(TreeScope.Descendants, cond);
            if (buttons is null)
                return new NativeShellTrayUiaInfo(null, null, null, promotedNames);

            foreach (AutomationElement btn in buttons)
            {
                try
                {
                    string aid = btn.Current.AutomationId ?? string.Empty;
                    string name = (btn.Current.Name ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    if (aid.Equals("NotifyItemIcon", StringComparison.OrdinalIgnoreCase))
                    {
                        promotedNames.Add(name);
                        continue;
                    }

                    if (!aid.Equals("SystemTrayIcon", StringComparison.OrdinalIgnoreCase))
                        continue;

                    ime ??= ParseNativeImeIndicatorText(name);

                    if (netTip is null &&
                        (name.StartsWith("网络", StringComparison.OrdinalIgnoreCase) ||
                         name.StartsWith("Network", StringComparison.OrdinalIgnoreCase) ||
                         name.Contains("Internet", StringComparison.OrdinalIgnoreCase)))
                    {
                        netTip = name;
                    }
                    else if (volTip is null &&
                        (name.StartsWith("音量", StringComparison.OrdinalIgnoreCase) ||
                         name.StartsWith("Speakers", StringComparison.OrdinalIgnoreCase) ||
                         name.StartsWith("Volume", StringComparison.OrdinalIgnoreCase)))
                    {
                        volTip = name;
                    }
                }
                catch { }
            }
        }
        catch
        {
            // UIA may transiently fail while Explorer restarts.
        }

        return new NativeShellTrayUiaInfo(ime, netTip, volTip, promotedNames);
    }

    public bool ToggleMute()
    {
        try
        {
            return WithEndpointVolume(vol =>
            {
                vol.GetMute(out bool muted);
                vol.SetMute(!muted, Guid.Empty);
                return !muted;
            }, false);
        }
        catch
        {
            return false;
        }
    }

    public int AdjustMasterVolume(int deltaPercent)
    {
        try
        {
            return WithEndpointVolume(vol =>
            {
                vol.GetMasterVolumeLevelScalar(out float current);
                float next = Math.Clamp(current + deltaPercent / 100f, 0f, 1f);
                vol.SetMasterVolumeLevelScalar(next, Guid.Empty);
                if (deltaPercent > 0)
                {
                    vol.GetMute(out bool muted);
                    if (muted) vol.SetMute(false, Guid.Empty);
                }
                return (int)Math.Round(next * 100);
            }, 50);
        }
        catch
        {
            return 50;
        }
    }

    public (int VolumePercent, bool IsMuted) ReadMasterVolume()
    {
        try
        {
            return WithEndpointVolume(vol =>
            {
                vol.GetMasterVolumeLevelScalar(out float scalar);
                vol.GetMute(out bool muted);
                return ((int)Math.Round(Math.Clamp(scalar, 0f, 1f) * 100), muted);
            }, (50, false));
        }
        catch
        {
            return (50, false);
        }
    }

    private static (bool HasBattery, int Percent, bool IsCharging) ReadPowerStatus()
    {
        try
        {
            if (Win32Interop.GetSystemPowerStatus(out var status))
            {
                bool noBattery = (status.BatteryFlag & 128) != 0 || status.BatteryLifePercent > 100;
                if (noBattery)
                    return (false, 100, status.ACLineStatus == 1);

                bool charging = status.ACLineStatus == 1 || (status.BatteryFlag & 8) != 0;
                return (true, status.BatteryLifePercent, charging);
            }
        }
        catch { }
        return (false, 100, false);
    }

    private static (bool Connected, bool IsWifi, string Label) ReadNetworkStatus()
    {
        try
        {
            bool anyUp = false;
            bool wifi = false;
            string label = "未连接网络";

            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                    continue;
                if (IsVirtualOrTunnelAdapter(ni.NetworkInterfaceType, ni.Name, ni.Description))
                    continue;

                anyUp = true;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                {
                    wifi = true;
                    label = $"Wi-Fi ({ni.Name})";
                    break;
                }
                else
                {
                    label = $"有线网络 ({ni.Name})";
                }
            }

            return (anyUp, wifi, label);
        }
        catch
        {
            return (false, false, "网络状态未知");
        }
    }

    private static string ReadForegroundImeLabelFallback()
    {
        try
        {
            IntPtr fg = Win32Interop.GetForegroundWindow();
            if (fg == IntPtr.Zero) return "英";

            uint threadId = Win32Interop.GetWindowThreadProcessId(fg, out _);
            IntPtr hkl = Win32Interop.GetKeyboardLayout(threadId);
            int langId = (int)(hkl.ToInt64() & 0xFFFF);
            int primaryLang = langId & 0x3FF;

            if (primaryLang == 0x04)
            {
                IntPtr imeWnd = Win32Interop.ImmGetDefaultIMEWnd(fg);
                if (imeWnd != IntPtr.Zero)
                {
                    IntPtr convMode = Win32Interop.SendMessage(imeWnd, Win32Interop.WM_IME_CONTROL, (IntPtr)Win32Interop.IMC_GETCONVERSIONMODE, IntPtr.Zero);
                    // On Win11 modern TSF, IME_CMODE_NATIVE (0x01) reliably indicates Chinese vs English mode
                    bool nativeChinese = (convMode.ToInt64() & 0x01) != 0;
                    return nativeChinese ? "中" : "英";
                }
                return "中";
            }
            if (primaryLang == 0x11) return "あ";
            if (primaryLang == 0x12) return "한";
            return "英";
        }
        catch
        {
            return "英";
        }
    }

    private int ReadCpuPercent()
    {
        try
        {
            if (Win32Interop.GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
            {
                ulong idle = idleFt.ToUInt64();
                ulong kernel = kernelFt.ToUInt64();
                ulong user = userFt.ToUInt64();

                if (_prevKernel > 0 || _prevUser > 0)
                {
                    ulong idleDelta = idle - _prevIdle;
                    ulong totalDelta = (kernel - _prevKernel) + (user - _prevUser);
                    if (totalDelta > 0)
                    {
                        double busy = Math.Clamp(1.0 - (double)idleDelta / totalDelta, 0.0, 1.0);
                        _lastCpuPercent = (int)Math.Round(busy * 100);
                    }
                }

                _prevIdle = idle;
                _prevKernel = kernel;
                _prevUser = user;
            }
        }
        catch { }
        return _lastCpuPercent;
    }

    private static int ReadRamPercent()
    {
        try
        {
            var mem = new Win32Interop.MEMORYSTATUSEX
            {
                dwLength = (uint)Marshal.SizeOf<Win32Interop.MEMORYSTATUSEX>()
            };
            if (Win32Interop.GlobalMemoryStatusEx(ref mem))
                return (int)Math.Clamp(mem.dwMemoryLoad, 0, 100);
        }
        catch { }
        return 0;
    }

    private static IReadOnlyList<ActiveTrayAppInfo> ScanActiveTrayApps(HashSet<string> livePromotedUiaNames)
    {
        var candidates = new Dictionary<string, (ActiveTrayAppInfo Info, int Rank)>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var runningByExeName = new Dictionary<string, (int Pid, string? FullPath)>(StringComparer.OrdinalIgnoreCase);
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    if (proc.Id == Environment.ProcessId) continue;
                    string key = proc.ProcessName + ".exe";
                    if (!runningByExeName.ContainsKey(key))
                    {
                        string? fullPath = null;
                        try { fullPath = proc.MainModule?.FileName; } catch { }
                        runningByExeName[key] = (proc.Id, fullPath);
                    }
                }
                catch { }
                finally
                {
                    proc.Dispose();
                }
            }

            using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
            if (root is null) return Array.Empty<ActiveTrayAppInfo>();

            foreach (string subName in root.GetSubKeyNames())
            {
                using var sub = root.OpenSubKey(subName);
                if (sub is null) continue;

                string? rawExe = sub.GetValue("ExecutablePath") as string;
                if (string.IsNullOrWhiteSpace(rawExe)) continue;

                string exePath = ResolveKnownFolderPath(rawExe);
                string fileName = Path.GetFileName(exePath);
                if (string.IsNullOrWhiteSpace(fileName) || NonTrayProcessNoise.Contains(fileName))
                    continue;

                if (!runningByExeName.TryGetValue(fileName, out var runningInfo))
                    continue;

                string tooltip = (sub.GetValue("InitialTooltip") as string)?.Trim() ?? string.Empty;
                object? promotedRaw = sub.GetValue("IsPromoted");
                bool regPromoted = promotedRaw is not null && Convert.ToInt32(promotedRaw) != 0;

                string displayName = !string.IsNullOrWhiteSpace(tooltip)
                    ? tooltip.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[0]
                    : Path.GetFileNameWithoutExtension(fileName);

                bool uiaPromoted = livePromotedUiaNames.Any(n =>
                    n.Equals(displayName, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrWhiteSpace(tooltip) && n.Contains(displayName, StringComparison.OrdinalIgnoreCase)));

                bool isPromoted = regPromoted || uiaPromoted;

                // Skip stale registry entries for helper daemons that have neither IsPromoted nor a real tooltip
                if (promotedRaw is null && string.IsNullOrWhiteSpace(tooltip) &&
                    !fileName.Equals("translucenttb.exe", StringComparison.OrdinalIgnoreCase) &&
                    !fileName.Equals("clash-verge.exe", StringComparison.OrdinalIgnoreCase) &&
                    !fileName.Equals("qq.exe", StringComparison.OrdinalIgnoreCase) &&
                    !fileName.Equals("wechat.exe", StringComparison.OrdinalIgnoreCase) &&
                    !fileName.Equals("weixin.exe", StringComparison.OrdinalIgnoreCase) &&
                    !fileName.Equals("steam.exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (displayName.Length > 28)
                    displayName = displayName[..28] + "…";

                string effectivePath = File.Exists(exePath)
                    ? exePath
                    : (!string.IsNullOrWhiteSpace(runningInfo.FullPath) ? runningInfo.FullPath! : exePath);

                var info = new ActiveTrayAppInfo(
                    displayName,
                    string.IsNullOrWhiteSpace(tooltip) ? displayName : tooltip,
                    effectivePath,
                    isPromoted,
                    runningInfo.Pid);

                // Prefer promoted entries and entries with richer tooltips when the same exe appears multiple times in registry
                int rank = (isPromoted ? 10 : 0) + (!string.IsNullOrWhiteSpace(tooltip) ? 5 : 0);
                if (!candidates.TryGetValue(fileName, out var existing) || rank > existing.Rank)
                {
                    candidates[fileName] = (info, rank);
                }
            }
        }
        catch { }

        return candidates.Values
            .Select(x => x.Info)
            .OrderByDescending(a => a.IsPromoted)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string ResolveKnownFolderPath(string raw)
    {
        string p = raw.Trim();
        p = p.Replace("{6D809377-6AF0-444B-8957-A3773F02200E}", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase);
        p = p.Replace("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), StringComparison.OrdinalIgnoreCase);
        p = p.Replace("{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), StringComparison.OrdinalIgnoreCase);
        p = p.Replace("{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), StringComparison.OrdinalIgnoreCase);
        p = p.Replace("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}", Environment.GetFolderPath(Environment.SpecialFolder.System), StringComparison.OrdinalIgnoreCase);
        p = p.Replace("{F38BF404-1D43-42F2-9305-67DE0B28FC23}", Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase);
        return Environment.ExpandEnvironmentVariables(p);
    }

    #region Windows Core Audio COM Interop

    private static T WithEndpointVolume<T>(Func<IAudioEndpointVolume, T> action, T fallback)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? endpointVolume = null;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
            if (type is null) return fallback;
            enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(type);
            if (enumerator is null) return fallback;

            int hr = enumerator.GetDefaultAudioEndpoint(0, 1, out device);
            if (hr != 0 || device is null) return fallback;

            Guid iid = typeof(IAudioEndpointVolume).GUID;
            hr = device.Activate(ref iid, 23, IntPtr.Zero, out object obj);
            if (hr != 0 || obj is not IAudioEndpointVolume vol) return fallback;

            endpointVolume = vol;
            return action(endpointVolume);
        }
        catch
        {
            return fallback;
        }
        finally
        {
            if (endpointVolume is not null && Marshal.IsComObject(endpointVolume)) Marshal.ReleaseComObject(endpointVolume);
            if (device is not null && Marshal.IsComObject(device)) Marshal.ReleaseComObject(device);
            if (enumerator is not null && Marshal.IsComObject(enumerator)) Marshal.ReleaseComObject(enumerator);
        }
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int NotImpl1();
        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr pNotify);
        int UnregisterControlChangeNotify(IntPtr pNotify);
        int GetChannelCount(out uint pnChannelCount);
        int SetMasterVolumeLevel(float fLevelDB, Guid pguidEventContext);
        int SetMasterVolumeLevelScalar(float fLevel, Guid pguidEventContext);
        int GetMasterVolumeLevel(out float pfLevelDB);
        int GetMasterVolumeLevelScalar(out float pfLevel);
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, Guid pguidEventContext);
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, Guid pguidEventContext);
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, Guid pguidEventContext);
        int GetMute(out bool pbMute);
    }

    #endregion
}
