using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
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
    string ImeLabel,
    int CpuPercent,
    int RamPercent,
    IReadOnlyList<ActiveTrayAppInfo> ActiveTrayApps);

/// <summary>
/// Collects live Windows system tray status (clock, date, battery, network, master audio volume,
/// IME input mode, CPU/RAM usage, and running background tray applications) for rendering inside GlassDock.
/// </summary>
public sealed class SystemTrayStatusService
{
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private int _lastCpuPercent;
    private DateTime _lastTrayAppsScanUtc = DateTime.MinValue;
    private IReadOnlyList<ActiveTrayAppInfo> _cachedTrayApps = Array.Empty<ActiveTrayAppInfo>();

    public SystemTraySnapshot CaptureSnapshot(bool includeTrayApps = true, bool includeSystemStats = false)
    {
        var now = DateTime.Now;
        string timeText = now.ToString("HH:mm");
        string dateText = now.ToString("yyyy/M/d");

        var (hasBattery, batteryPercent, isCharging) = ReadPowerStatus();
        var (netConnected, isWifi, netLabel) = ReadNetworkStatus();
        var (volumePercent, isMuted) = ReadMasterVolume();
        string imeLabel = ReadForegroundImeLabel();
        int cpuPercent = includeSystemStats ? ReadCpuPercent() : _lastCpuPercent;
        int ramPercent = includeSystemStats ? ReadRamPercent() : 0;

        IReadOnlyList<ActiveTrayAppInfo> trayApps = _cachedTrayApps;
        if (includeTrayApps && (DateTime.UtcNow - _lastTrayAppsScanUtc).TotalSeconds >= 3.5)
        {
            trayApps = ScanActiveTrayApps();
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
            imeLabel,
            cpuPercent,
            ramPercent,
            trayApps);
    }

    public IReadOnlyList<ActiveTrayAppInfo> RefreshActiveTrayAppsNow()
    {
        _cachedTrayApps = ScanActiveTrayApps();
        _lastTrayAppsScanUtc = DateTime.UtcNow;
        return _cachedTrayApps;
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
        catch
        {
            // Ignore power telemetry failures.
        }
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
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;

                string desc = ni.Description;
                if (desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("Loopback", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("vEthernet", StringComparison.OrdinalIgnoreCase))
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

    private static string ReadForegroundImeLabel()
    {
        try
        {
            IntPtr fg = Win32Interop.GetForegroundWindow();
            if (fg == IntPtr.Zero) return "英";

            uint threadId = Win32Interop.GetWindowThreadProcessId(fg, out _);
            IntPtr hkl = Win32Interop.GetKeyboardLayout(threadId);
            int langId = (int)(hkl.ToInt64() & 0xFFFF);
            int primaryLang = langId & 0x3FF;

            // Chinese (0x04), Japanese (0x11), Korean (0x12)
            if (primaryLang == 0x04)
            {
                IntPtr imeWnd = Win32Interop.ImmGetDefaultIMEWnd(fg);
                if (imeWnd != IntPtr.Zero)
                {
                    IntPtr openStatus = Win32Interop.SendMessage(imeWnd, Win32Interop.WM_IME_CONTROL, (IntPtr)Win32Interop.IMC_GETOPENSTATUS, IntPtr.Zero);
                    IntPtr convMode = Win32Interop.SendMessage(imeWnd, Win32Interop.WM_IME_CONTROL, (IntPtr)Win32Interop.IMC_GETCONVERSIONMODE, IntPtr.Zero);
                    bool nativeChinese = openStatus != IntPtr.Zero && ((convMode.ToInt64() & 0x01) != 0);
                    return nativeChinese ? "中" : "英";
                }
                return "中";
            }
            if (primaryLang == 0x11) return "あ";
            if (primaryLang == 0x12) return "한";
            return "EN";
        }
        catch
        {
            return "EN";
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
        catch
        {
            // Ignore CPU counter errors.
        }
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
            {
                return (int)Math.Clamp(mem.dwMemoryLoad, 0, 100);
            }
        }
        catch
        {
            // Ignore memory query failures.
        }
        return 0;
    }

    private static IReadOnlyList<ActiveTrayAppInfo> ScanActiveTrayApps()
    {
        var results = new List<ActiveTrayAppInfo>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            // Build map of running process name (and full path when accessible) -> PID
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
            if (root is null) return results;

            foreach (string subName in root.GetSubKeyNames())
            {
                using var sub = root.OpenSubKey(subName);
                if (sub is null) continue;

                string? rawExe = sub.GetValue("ExecutablePath") as string;
                if (string.IsNullOrWhiteSpace(rawExe)) continue;

                string exePath = ResolveKnownFolderPath(rawExe);
                string fileName = Path.GetFileName(exePath);
                if (string.IsNullOrWhiteSpace(fileName)) continue;

                // Skip GlassDock itself and system noise binaries
                if (fileName.Equals("GlassDock.exe", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Equals("ShellExperienceHost.exe", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Equals("SecurityHealthSystray.exe", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!runningByExeName.TryGetValue(fileName, out var runningInfo))
                    continue;

                string effectivePath = File.Exists(exePath)
                    ? exePath
                    : (!string.IsNullOrWhiteSpace(runningInfo.FullPath) ? runningInfo.FullPath! : exePath);

                if (!seenPaths.Add(fileName))
                    continue;

                string tooltip = (sub.GetValue("InitialTooltip") as string)?.Trim() ?? string.Empty;
                string displayName = !string.IsNullOrWhiteSpace(tooltip)
                    ? tooltip.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[0]
                    : Path.GetFileNameWithoutExtension(fileName);

                if (displayName.Length > 28)
                    displayName = displayName[..28] + "…";

                bool isPromoted = Convert.ToInt32(sub.GetValue("IsPromoted") ?? 0) != 0;

                results.Add(new ActiveTrayAppInfo(
                    displayName,
                    string.IsNullOrWhiteSpace(tooltip) ? displayName : tooltip,
                    effectivePath,
                    isPromoted,
                    runningInfo.Pid));
            }
        }
        catch
        {
            // Ignore registry scan failures.
        }

        return results
            .OrderByDescending(a => a.IsPromoted)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string ResolveKnownFolderPath(string raw)
    {
        string p = raw.Trim();
        // Expand Windows Known Folder GUIDs commonly stored in NotifyIconSettings
        p = p.Replace("{6D809377-6AF0-444B-8957-A3773F02200E}", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase);
        p = p.Replace("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), StringComparison.OrdinalIgnoreCase);
        p = p.Replace("{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), StringComparison.OrdinalIgnoreCase);
        p = p.Replace("{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), StringComparison.OrdinalIgnoreCase);
        p = p.Replace("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}", Environment.GetFolderPath(Environment.SpecialFolder.System), StringComparison.OrdinalIgnoreCase);
        p = p.Replace("{F38BF404-1D43-42F2-9305-67DE0B28FC23}", Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase);
        return Environment.ExpandEnvironmentVariables(p);
    }

    #region Windows Core Audio COM Interop (Standard Master Volume Control)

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

            int hr = enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out device);
            if (hr != 0 || device is null) return fallback;

            Guid iid = typeof(IAudioEndpointVolume).GUID;
            hr = device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out object obj);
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
