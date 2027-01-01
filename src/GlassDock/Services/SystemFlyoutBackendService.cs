using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using GlassDock.Native;

namespace GlassDock.Services;

public sealed record AudioAppSessionInfo(
    int ProcessId,
    string DisplayName,
    string ExecutablePath,
    int VolumePercent,
    bool IsMuted);

public sealed record WifiNetworkInfo(
    string Ssid,
    string ProfileName,
    int SignalQuality,
    bool IsConnected,
    bool IsSecured,
    bool HasSavedProfile,
    Guid InterfaceGuid);

public sealed record NetworkFlyoutSnapshot(
    bool IsConnected,
    bool IsWifi,
    string AdapterName,
    string ConnectedSsid,
    string Ipv4Address,
    string LinkSpeedText,
    string DownloadSpeedText,
    string UploadSpeedText,
    IReadOnlyList<WifiNetworkInfo> WifiNetworks);

public sealed record PowerFlyoutSnapshot(
    bool HasBattery,
    int BatteryPercent,
    bool IsCharging,
    bool IsBatterySaver,
    string StatusSummary,
    string RemainingTimeText,
    string ActivePowerPlanKey); // "saver", "balanced", "high", or "other"

/// <summary>
/// Provides Windows-native backend controls for the compact visual tray flyouts:
/// 1) Core Audio master volume + per-application volume mixer (IAudioSessionManager2 / ISimpleAudioVolume)
/// 2) Native Wi-Fi scanning / connect / disconnect (wlanapi.dll) + live network throughput &amp; IPv4
/// 3) Battery telemetry + Windows Power Plan switching (powrprof.dll)
/// </summary>
public sealed class SystemFlyoutBackendService
{
    public static readonly Guid PowerSaverGuid = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    public static readonly Guid BalancedGuid = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid HighPerformanceGuid = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    private readonly SystemTrayStatusService _trayStatus;
    private long _prevRxBytes = -1;
    private long _prevTxBytes = -1;
    private DateTime _prevNetSampleUtc = DateTime.MinValue;

    public SystemFlyoutBackendService(SystemTrayStatusService trayStatus)
    {
        _trayStatus = trayStatus;
    }

    // ==================== 1. AUDIO: MASTER + PER-APP MIXER ====================

    public (int VolumePercent, bool IsMuted) GetMasterVolume() => _trayStatus.ReadMasterVolume();

    public bool ToggleMasterMute() => _trayStatus.ToggleMute();

    public void SetMasterVolumePercent(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        WithDefaultAudioDevice(device =>
        {
            Guid iid = typeof(IAudioEndpointVolume).GUID;
            if (device.Activate(ref iid, 23, IntPtr.Zero, out object obj) == 0 && obj is IAudioEndpointVolume vol)
            {
                try
                {
                    vol.SetMasterVolumeLevelScalar(clamped / 100f, Guid.Empty);
                    if (clamped > 0)
                    {
                        vol.GetMute(out bool muted);
                        if (muted) vol.SetMute(false, Guid.Empty);
                    }
                }
                finally
                {
                    if (Marshal.IsComObject(vol)) Marshal.ReleaseComObject(vol);
                }
            }
            return true;
        }, false);
    }

    public List<AudioAppSessionInfo> GetActiveAudioSessions()
    {
        var results = new List<AudioAppSessionInfo>();
        var seenPids = new HashSet<int>();

        WithSessionEnumerator(enumerator =>
        {
            enumerator.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (enumerator.GetSession(i, out ctrl) != 0 || ctrl is null)
                        continue;

                    ctrl.GetState(out int state);
                    // 0 = Inactive, 1 = Active, 2 = Expired
                    if (state == 2) continue;

                    if (ctrl is not IAudioSessionControl2 ctrl2) continue;
                    ctrl2.GetProcessId(out uint pid);
                    if (pid == 0 || !seenPids.Add((int)pid)) continue;

                    if (ctrl is not ISimpleAudioVolume simpleVol) continue;
                    simpleVol.GetMasterVolume(out float scalar);
                    simpleVol.GetMute(out bool muted);

                    string name = string.Empty;
                    string exePath = string.Empty;
                    try
                    {
                        using var proc = Process.GetProcessById((int)pid);
                        name = !string.IsNullOrWhiteSpace(proc.MainWindowTitle)
                            ? proc.MainWindowTitle
                            : proc.ProcessName;
                        try { exePath = proc.MainModule?.FileName ?? string.Empty; } catch { }
                        if (!string.IsNullOrWhiteSpace(exePath))
                        {
                            name = Path.GetFileNameWithoutExtension(exePath);
                        }
                    }
                    catch
                    {
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(name))
                        name = $"应用 ({pid})";

                    results.Add(new AudioAppSessionInfo(
                        (int)pid,
                        name,
                        exePath,
                        (int)Math.Round(Math.Clamp(scalar, 0f, 1f) * 100),
                        muted));
                }
                catch { }
                finally
                {
                    if (ctrl is not null && Marshal.IsComObject(ctrl))
                        Marshal.ReleaseComObject(ctrl);
                }
            }
            return true;
        });

        return results.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void SetAppSessionVolume(int processId, int percent)
    {
        float scalar = Math.Clamp(percent, 0, 100) / 100f;
        WithSessionEnumerator(enumerator =>
        {
            enumerator.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (enumerator.GetSession(i, out ctrl) != 0 || ctrl is null) continue;
                    if (ctrl is IAudioSessionControl2 ctrl2 && ctrl is ISimpleAudioVolume simpleVol)
                    {
                        ctrl2.GetProcessId(out uint pid);
                        if ((int)pid == processId)
                        {
                            simpleVol.SetMasterVolume(scalar, Guid.Empty);
                            if (percent > 0) simpleVol.SetMute(false, Guid.Empty);
                        }
                    }
                }
                catch { }
                finally
                {
                    if (ctrl is not null && Marshal.IsComObject(ctrl)) Marshal.ReleaseComObject(ctrl);
                }
            }
            return true;
        });
    }

    public bool ToggleAppSessionMute(int processId)
    {
        bool finalMuted = false;
        WithSessionEnumerator(enumerator =>
        {
            enumerator.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (enumerator.GetSession(i, out ctrl) != 0 || ctrl is null) continue;
                    if (ctrl is IAudioSessionControl2 ctrl2 && ctrl is ISimpleAudioVolume simpleVol)
                    {
                        ctrl2.GetProcessId(out uint pid);
                        if ((int)pid == processId)
                        {
                            simpleVol.GetMute(out bool muted);
                            finalMuted = !muted;
                            simpleVol.SetMute(finalMuted, Guid.Empty);
                        }
                    }
                }
                catch { }
                finally
                {
                    if (ctrl is not null && Marshal.IsComObject(ctrl)) Marshal.ReleaseComObject(ctrl);
                }
            }
            return true;
        });
        return finalMuted;
    }

    // ==================== 2. NETWORK: LIVE SPEED + NATIVE WI-FI ====================

    public NetworkFlyoutSnapshot CaptureNetworkSnapshot()
    {
        bool connected = false;
        bool isWifi = false;
        string adapterName = "未连接";
        string ipv4 = "-";
        string speedText = "-";
        long totalRx = 0;
        long totalTx = 0;

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                string desc = ni.Description;
                if (desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("Loopback", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("vEthernet", StringComparison.OrdinalIgnoreCase))
                    continue;

                var stats = ni.GetIPv4Statistics();
                totalRx += stats.BytesReceived;
                totalTx += stats.BytesSent;

                if (!connected || ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                {
                    connected = true;
                    isWifi = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                    adapterName = ni.Name;
                    speedText = ni.Speed >= 1_000_000_000
                        ? $"{ni.Speed / 1_000_000_000.0:0.#} Gbps"
                        : (ni.Speed >= 1_000_000 ? $"{ni.Speed / 1_000_000.0:0} Mbps" : "-");

                    var ipProps = ni.GetIPProperties();
                    var addr = ipProps.UnicastAddresses
                        .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork);
                    if (addr is not null) ipv4 = addr.Address.ToString();
                }
            }
        }
        catch { }

        string dlText = "0 KB/s";
        string ulText = "0 KB/s";
        var now = DateTime.UtcNow;
        if (_prevRxBytes >= 0 && _prevNetSampleUtc > DateTime.MinValue)
        {
            double sec = Math.Max(0.25, (now - _prevNetSampleUtc).TotalSeconds);
            double dlBps = Math.Max(0, (totalRx - _prevRxBytes) / sec);
            double ulBps = Math.Max(0, (totalTx - _prevTxBytes) / sec);
            dlText = FormatBytesPerSecond(dlBps);
            ulText = FormatBytesPerSecond(ulBps);
        }
        _prevRxBytes = totalRx;
        _prevTxBytes = totalTx;
        _prevNetSampleUtc = now;

        var wifiList = ScanWifiNetworks();
        string connectedSsid = wifiList.FirstOrDefault(w => w.IsConnected)?.Ssid ?? string.Empty;

        return new NetworkFlyoutSnapshot(
            connected,
            isWifi,
            adapterName,
            connectedSsid,
            ipv4,
            speedText,
            dlText,
            ulText,
            wifiList);
    }

    public static string FormatBytesPerSecond(double bytesPerSec)
    {
        if (bytesPerSec >= 1024 * 1024)
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.0} MB/s", bytesPerSec / (1024 * 1024));
        return string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0} KB/s", bytesPerSec / 1024);
    }

    public List<WifiNetworkInfo> ScanWifiNetworks()
    {
        var results = new List<WifiNetworkInfo>();
        IntPtr clientHandle = IntPtr.Zero;
        IntPtr ifaceListPtr = IntPtr.Zero;

        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out clientHandle) != 0 || clientHandle == IntPtr.Zero)
                return results;

            if (WlanEnumInterfaces(clientHandle, IntPtr.Zero, out ifaceListPtr) != 0 || ifaceListPtr == IntPtr.Zero)
                return results;

            int ifaceCount = Marshal.ReadInt32(ifaceListPtr, 0);
            IntPtr itemPtr = IntPtr.Add(ifaceListPtr, 8);
            int ifaceSize = Marshal.SizeOf<WLAN_INTERFACE_INFO>();

            for (int i = 0; i < ifaceCount; i++)
            {
                var iface = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(IntPtr.Add(itemPtr, i * ifaceSize));
                Guid ifaceGuid = iface.InterfaceGuid;

                IntPtr netListPtr = IntPtr.Zero;
                try
                {
                    if (WlanGetAvailableNetworkList(clientHandle, ref ifaceGuid, 0, IntPtr.Zero, out netListPtr) != 0 ||
                        netListPtr == IntPtr.Zero)
                        continue;

                    int netCount = Marshal.ReadInt32(netListPtr, 0);
                    IntPtr netItemBase = IntPtr.Add(netListPtr, 8);
                    int netSize = Marshal.SizeOf<WLAN_AVAILABLE_NETWORK>();

                    var bySsid = new Dictionary<string, WifiNetworkInfo>(StringComparer.OrdinalIgnoreCase);

                    for (int n = 0; n < netCount; n++)
                    {
                        var net = Marshal.PtrToStructure<WLAN_AVAILABLE_NETWORK>(IntPtr.Add(netItemBase, n * netSize));
                        int ssidLen = (int)Math.Min(net.dot11Ssid.uSSIDLength, 32);
                        if (ssidLen <= 0 || net.dot11Ssid.ucSSID is null) continue;

                        string ssid = Encoding.UTF8.GetString(net.dot11Ssid.ucSSID, 0, ssidLen).Trim('\0').Trim();
                        if (string.IsNullOrWhiteSpace(ssid)) continue;

                        bool isConnected = (net.dwFlags & 1) != 0; // WLAN_AVAILABLE_NETWORK_CONNECTED
                        bool hasProfile = (net.dwFlags & 2) != 0; // WLAN_AVAILABLE_NETWORK_HAS_PROFILE
                        int quality = (int)Math.Clamp(net.wlanSignalQuality, 0, 100);
                        string profileName = (net.strProfileName ?? string.Empty).Trim();

                        var entry = new WifiNetworkInfo(
                            ssid,
                            profileName,
                            quality,
                            isConnected,
                            net.bSecurityEnabled,
                            hasProfile && !string.IsNullOrWhiteSpace(profileName),
                            ifaceGuid);

                        if (!bySsid.TryGetValue(ssid, out var existing) ||
                            (entry.IsConnected && !existing.IsConnected) ||
                            (entry.IsConnected == existing.IsConnected && entry.SignalQuality > existing.SignalQuality))
                        {
                            bySsid[ssid] = entry;
                        }
                    }

                    results.AddRange(bySsid.Values
                        .OrderByDescending(w => w.IsConnected)
                        .ThenByDescending(w => w.HasSavedProfile)
                        .ThenByDescending(w => w.SignalQuality));
                }
                finally
                {
                    if (netListPtr != IntPtr.Zero) WlanFreeMemory(netListPtr);
                }
            }
        }
        catch
        {
            // Desktop without Wi-Fi adapter or WLAN service disabled.
        }
        finally
        {
            if (ifaceListPtr != IntPtr.Zero) WlanFreeMemory(ifaceListPtr);
            if (clientHandle != IntPtr.Zero) WlanCloseHandle(clientHandle, IntPtr.Zero);
        }

        return results;
    }

    public bool ConnectSavedWifi(WifiNetworkInfo network)
    {
        if (!network.HasSavedProfile || string.IsNullOrWhiteSpace(network.ProfileName))
            return false;

        IntPtr clientHandle = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out clientHandle) != 0 || clientHandle == IntPtr.Zero)
                return false;

            var connParams = new WLAN_CONNECTION_PARAMETERS
            {
                wlanConnectionMode = 0, // wlan_connection_mode_profile
                strProfile = network.ProfileName,
                pDot11Ssid = IntPtr.Zero,
                pDesiredBssidList = IntPtr.Zero,
                dot11BssType = 1, // dot11_BSS_type_infrastructure
                dwFlags = 0
            };

            Guid g = network.InterfaceGuid;
            return WlanConnect(clientHandle, ref g, ref connParams, IntPtr.Zero) == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (clientHandle != IntPtr.Zero) WlanCloseHandle(clientHandle, IntPtr.Zero);
        }
    }

    public bool DisconnectWifi(Guid interfaceGuid)
    {
        IntPtr clientHandle = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out clientHandle) != 0 || clientHandle == IntPtr.Zero)
                return false;

            Guid g = interfaceGuid;
            return WlanDisconnect(clientHandle, ref g, IntPtr.Zero) == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (clientHandle != IntPtr.Zero) WlanCloseHandle(clientHandle, IntPtr.Zero);
        }
    }

    // ==================== 3. POWER & BATTERY + POWER PLANS ====================

    public PowerFlyoutSnapshot CapturePowerSnapshot()
    {
        bool hasBattery = false;
        int percent = 100;
        bool charging = false;
        bool saver = false;
        string summary = "已接通交流电源";
        string remaining = "无需电池供电";

        try
        {
            if (Win32Interop.GetSystemPowerStatus(out var s))
            {
                hasBattery = (s.BatteryFlag & 128) == 0 && s.BatteryLifePercent <= 100;
                percent = hasBattery ? s.BatteryLifePercent : 100;
                charging = s.ACLineStatus == 1 || (s.BatteryFlag & 8) != 0;
                saver = (s.SystemStatusFlag & 1) != 0;

                if (hasBattery)
                {
                    summary = charging
                        ? (percent >= 100 ? "已充满 · 已接通电源" : "正在充电")
                        : (saver ? "正在使用电池 · 节电模式" : "正在使用电池");

                    if (charging)
                    {
                        remaining = percent >= 100 ? "电量已充满" : "正在充电中...";
                    }
                    else if (s.BatteryLifeTime > 0)
                    {
                        var ts = TimeSpan.FromSeconds(s.BatteryLifeTime);
                        remaining = ts.TotalHours >= 1
                            ? $"预计剩余 {(int)ts.TotalHours} 小时 {ts.Minutes} 分钟"
                            : $"预计剩余 {Math.Max(1, ts.Minutes)} 分钟";
                    }
                    else
                    {
                        remaining = "正在估算剩余续航...";
                    }
                }
            }
        }
        catch { }

        string planKey = GetActivePowerPlanKey();
        return new PowerFlyoutSnapshot(hasBattery, percent, charging, saver, summary, remaining, planKey);
    }

    public string GetActivePowerPlanKey()
    {
        IntPtr guidPtr = IntPtr.Zero;
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out guidPtr) == 0 && guidPtr != IntPtr.Zero)
            {
                var g = Marshal.PtrToStructure<Guid>(guidPtr);
                if (g == PowerSaverGuid) return "saver";
                if (g == BalancedGuid) return "balanced";
                if (g == HighPerformanceGuid) return "high";
            }
        }
        catch { }
        finally
        {
            if (guidPtr != IntPtr.Zero) LocalFree(guidPtr);
        }
        return "other";
    }

    public bool SetActivePowerPlan(string planKey)
    {
        Guid target = planKey switch
        {
            "saver" => PowerSaverGuid,
            "balanced" => BalancedGuid,
            "high" => HighPerformanceGuid,
            _ => Guid.Empty
        };
        if (target == Guid.Empty) return false;

        try
        {
            return PowerSetActiveScheme(IntPtr.Zero, ref target) == 0;
        }
        catch
        {
            return false;
        }
    }

    #region Native COM & Win32 Interop (Core Audio Sessions, WLAN API, Power Schemes)

    private static T WithDefaultAudioDevice<T>(Func<IMMDevice, T> action, T fallback)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
            if (type is null) return fallback;
            enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(type);
            if (enumerator is null) return fallback;
            if (enumerator.GetDefaultAudioEndpoint(0, 1, out device) != 0 || device is null)
                return fallback;

            return action(device);
        }
        catch
        {
            return fallback;
        }
        finally
        {
            if (device is not null && Marshal.IsComObject(device)) Marshal.ReleaseComObject(device);
            if (enumerator is not null && Marshal.IsComObject(enumerator)) Marshal.ReleaseComObject(enumerator);
        }
    }

    private static void WithSessionEnumerator(Func<IAudioSessionEnumerator, bool> action)
    {
        WithDefaultAudioDevice(device =>
        {
            IAudioSessionManager2? mgr = null;
            IAudioSessionEnumerator? sessionEnum = null;
            try
            {
                Guid iid = typeof(IAudioSessionManager2).GUID;
                if (device.Activate(ref iid, 23, IntPtr.Zero, out object obj) != 0 || obj is not IAudioSessionManager2 m)
                    return false;
                mgr = m;
                if (mgr.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum is null)
                    return false;

                return action(sessionEnum);
            }
            catch
            {
                return false;
            }
            finally
            {
                if (sessionEnum is not null && Marshal.IsComObject(sessionEnum)) Marshal.ReleaseComObject(sessionEnum);
                if (mgr is not null && Marshal.IsComObject(mgr)) Marshal.ReleaseComObject(mgr);
            }
        }, false);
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

    [ComImport]
    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        int NotImpl1();
        int NotImpl2();
        [PreserveSig]
        int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
    }

    [ComImport]
    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig]
        int GetCount(out int SessionCount);
        [PreserveSig]
        int GetSession(int SessionCount, out IAudioSessionControl Session);
    }

    [ComImport]
    [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig]
        int GetState(out int pRetVal);
    }

    [ComImport]
    [Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl methods (9 slots)
        [PreserveSig] int GetState(out int pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetGroupingParam(out Guid pRetVal);
        [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);
        // IAudioSessionControl2 methods
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetProcessId(out uint pRetVal);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(bool optOut);
    }

    [ComImport]
    [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float fLevel, Guid EventContext);
        [PreserveSig] int GetMasterVolume(out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, Guid EventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WLAN_INTERFACE_INFO
    {
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string strInterfaceDescription;
        public int isState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DOT11_SSID
    {
        public uint uSSIDLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] ucSSID;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WLAN_AVAILABLE_NETWORK
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string strProfileName;
        public DOT11_SSID dot11Ssid;
        public int dot11BssType;
        public uint uNumberOfBssids;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bNetworkConnectable;
        public uint wlanNotConnectableReason;
        public uint uNumberOfPhyTypes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public int[] dot11PhyTypes;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bMorePhyTypes;
        public uint wlanSignalQuality;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bSecurityEnabled;
        public int dot11DefaultAuthAlgorithm;
        public int dot11DefaultCipherAlgorithm;
        public uint dwFlags;
        public uint dwReserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WLAN_CONNECTION_PARAMETERS
    {
        public int wlanConnectionMode;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? strProfile;
        public IntPtr pDot11Ssid;
        public IntPtr pDesiredBssidList;
        public int dot11BssType;
        public uint dwFlags;
    }

    [DllImport("wlanapi.dll")]
    private static extern uint WlanOpenHandle(uint dwClientVersion, IntPtr pReserved, out uint pdwNegotiatedVersion, out IntPtr phClientHandle);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanEnumInterfaces(IntPtr hClientHandle, IntPtr pReserved, out IntPtr ppInterfaceList);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanGetAvailableNetworkList(IntPtr hClientHandle, ref Guid pInterfaceGuid, uint dwFlags, IntPtr pReserved, out IntPtr ppAvailableNetworkList);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanConnect(IntPtr hClientHandle, ref Guid pInterfaceGuid, ref WLAN_CONNECTION_PARAMETERS pConnectionParameters, IntPtr pReserved);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanDisconnect(IntPtr hClientHandle, ref Guid pInterfaceGuid, IntPtr pReserved);

    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr pMemory);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr UserRootPowerKey, out IntPtr ActivePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr UserRootPowerKey, ref Guid SchemeGuid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    #endregion
}
