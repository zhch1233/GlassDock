using System.Diagnostics;
using System.IO;
using GlassDock.Models;
using GlassDock.Native;
using Microsoft.Win32;

namespace GlassDock.Services;

/// <summary>
/// Scans Windows startup locations (HKCU/HKLM Run, WOW6432Node, Startup folders, Scheduled Logon Tasks)
/// and accurately classifies non-system third-party applications vs built-in Windows system components.
/// </summary>
public sealed class StartupScannerService
{
    private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunWow64SubKey = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ApprovedRun32SubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";
    private const string ApprovedFolderSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    private static readonly HashSet<string> KnownSystemNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "SecurityHealth",
        "WindowsDefender",
        "RtkAudUService",
        "OneDrive",
        "MicrosoftEdgeAutoLaunch",
        "com.squirrel.Teams.Teams",
        "ctfmon",
        "Explorer"
    };

    private static readonly string[] SystemPathPrefixes =
    [
        @"C:\Windows\System32\",
        @"C:\Windows\SysWOW64\",
        @"C:\Windows\WinSxS\",
        @"C:\Windows\SystemApps\",
        @"C:\Windows\ImmersiveControlPanel\"
    ];

    public Task<List<StartupAppInfo>> ScanAsync(bool includeSystemApps = false, CancellationToken ct = default)
    {
        return Task.Run(() => Scan(includeSystemApps, ct), ct);
    }

    public List<StartupAppInfo> Scan(bool includeSystemApps = false, CancellationToken ct = default)
    {
        var results = new List<StartupAppInfo>();
        var dedupe = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var hkcuRunApproved = ReadStartupApprovedMap(Registry.CurrentUser, ApprovedRunSubKey);
        var hklmRunApproved = ReadStartupApprovedMap(Registry.LocalMachine, ApprovedRunSubKey);
        var hklmRun32Approved = ReadStartupApprovedMap(Registry.LocalMachine, ApprovedRun32SubKey);
        var hkcuFolderApproved = ReadStartupApprovedMap(Registry.CurrentUser, ApprovedFolderSubKey);
        var hklmFolderApproved = ReadStartupApprovedMap(Registry.LocalMachine, ApprovedFolderSubKey);

        // 1. HKCU Run
        ScanRegistryRunKey(Registry.CurrentUser, RunSubKey, StartupSourceKind.HkcuRun, "当前用户注册表 (HKCU Run)", hkcuRunApproved, results, dedupe);
        // 2. HKLM Run
        ScanRegistryRunKey(Registry.LocalMachine, RunSubKey, StartupSourceKind.HklmRun, "系统注册表 (HKLM Run)", hklmRunApproved, results, dedupe);
        // 3. HKLM WOW6432Node Run
        ScanRegistryRunKey(Registry.LocalMachine, RunWow64SubKey, StartupSourceKind.HklmRun32, "系统 32位注册表 (HKLM Run32)", hklmRun32Approved, results, dedupe);

        if (ct.IsCancellationRequested) return FilterAndSort(results, includeSystemApps);

        // 4. User Startup Folder
        ScanStartupFolder(
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            StartupSourceKind.UserStartupFolder,
            "当前用户启动文件夹",
            hkcuFolderApproved,
            results,
            dedupe);

        // 5. Common Startup Folder
        ScanStartupFolder(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            StartupSourceKind.CommonStartupFolder,
            "公共启动文件夹",
            hklmFolderApproved,
            results,
            dedupe);

        if (ct.IsCancellationRequested) return FilterAndSort(results, includeSystemApps);

        // 6. Scheduled Logon Tasks (non-Microsoft tasks folder)
        ScanLogonScheduledTasks(results, dedupe, ct);

        return FilterAndSort(results, includeSystemApps);
    }

    private static List<StartupAppInfo> FilterAndSort(List<StartupAppInfo> items, bool includeSystemApps)
    {
        return items
            .Where(i => includeSystemApps || !i.IsSystemApp)
            .OrderBy(i => i.IsSystemApp)
            .ThenByDescending(i => i.IsEnabled)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void ScanRegistryRunKey(
        RegistryKey root,
        string subKeyPath,
        StartupSourceKind sourceKind,
        string sourceLabel,
        Dictionary<string, bool> approvedMap,
        List<StartupAppInfo> results,
        HashSet<string> dedupe)
    {
        try
        {
            using var key = root.OpenSubKey(subKeyPath, writable: false);
            if (key is null) return;

            foreach (var valueName in key.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(valueName)) continue;
                var rawCommand = key.GetValue(valueName)?.ToString()?.Trim();
                if (string.IsNullOrWhiteSpace(rawCommand)) continue;

                string exePath = ExtractExecutablePath(rawCommand);
                string dedupeKey = $"{sourceLabel}|{valueName}|{exePath}";
                if (!dedupe.Add(dedupeKey)) continue;

                bool isEnabled = !approvedMap.TryGetValue(valueName, out bool approved) || approved;
                string publisher = ReadFilePublisher(exePath);
                var (isSystem, reason) = ClassifyIsSystemApp(valueName, rawCommand, exePath, publisher);

                results.Add(new StartupAppInfo
                {
                    Name = valueName,
                    EntryKey = valueName,
                    SourceKind = sourceKind,
                    Command = rawCommand,
                    ExecutablePath = exePath,
                    Source = sourceLabel,
                    RegistryLocation = $@"{root.Name}\{subKeyPath}",
                    IsEnabled = isEnabled,
                    IsSystemApp = isSystem,
                    Publisher = string.IsNullOrWhiteSpace(publisher) ? "未知发布者" : publisher,
                    ClassificationReason = reason
                });
            }
        }
        catch
        {
            // Registry access may be restricted on some keys; continue safely.
        }
    }

    private static void ScanStartupFolder(
        string folderPath,
        StartupSourceKind sourceKind,
        string sourceLabel,
        Dictionary<string, bool> approvedMap,
        List<StartupAppInfo> results,
        HashSet<string> dedupe)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return;

        try
        {
            foreach (var file in Directory.EnumerateFiles(folderPath))
            {
                string fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                    continue;

                string displayName = Path.GetFileNameWithoutExtension(file);
                string command = file;
                string exePath = file;

                if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    var resolved = ShellLinkResolver.Resolve(file);
                    if (resolved is not null && !string.IsNullOrWhiteSpace(resolved.TargetPath))
                    {
                        exePath = resolved.TargetPath;
                        command = string.IsNullOrWhiteSpace(resolved.Arguments)
                            ? resolved.TargetPath
                            : $"\"{resolved.TargetPath}\" {resolved.Arguments}";
                    }
                }

                string dedupeKey = $"{sourceLabel}|{fileName}|{exePath}";
                if (!dedupe.Add(dedupeKey)) continue;

                bool isEnabled = !approvedMap.TryGetValue(fileName, out bool approved) || approved;
                string publisher = ReadFilePublisher(exePath);
                var (isSystem, reason) = ClassifyIsSystemApp(displayName, command, exePath, publisher);

                results.Add(new StartupAppInfo
                {
                    Name = displayName,
                    EntryKey = fileName,
                    SourceKind = sourceKind,
                    Command = command,
                    ExecutablePath = exePath,
                    Source = sourceLabel,
                    RegistryLocation = folderPath,
                    IsEnabled = isEnabled,
                    IsSystemApp = isSystem,
                    Publisher = string.IsNullOrWhiteSpace(publisher) ? "未知发布者" : publisher,
                    ClassificationReason = reason
                });
            }
        }
        catch
        {
            // Ignore unreadable folder errors.
        }
    }

    private static void ScanLogonScheduledTasks(
        List<StartupAppInfo> results,
        HashSet<string> dedupe,
        CancellationToken ct)
    {
        try
        {
            // Read Windows Scheduled Task XML files directly from System32\Tasks (fast, no COM/shell popup)
            string tasksRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "Tasks");
            if (!Directory.Exists(tasksRoot)) return;

            foreach (var file in Directory.EnumerateFiles(tasksRoot, "*", SearchOption.TopDirectoryOnly))
            {
                if (ct.IsCancellationRequested) break;
                TryParseLogonTaskFile(file, results, dedupe);
            }
        }
        catch
        {
            // Graceful fallback when Tasks directory is access-restricted.
        }
    }

    private static void TryParseLogonTaskFile(string xmlFile, List<StartupAppInfo> results, HashSet<string> dedupe)
    {
        try
        {
            string xml = File.ReadAllText(xmlFile);
            if (!xml.Contains("<LogonTrigger", StringComparison.OrdinalIgnoreCase) &&
                !xml.Contains("<BootTrigger", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string command = ExtractXmlTagValue(xml, "Command");
            if (string.IsNullOrWhiteSpace(command)) return;

            string args = ExtractXmlTagValue(xml, "Arguments");
            string enabledStr = ExtractXmlTagValue(xml, "Enabled");
            bool isEnabled = !enabledStr.Equals("false", StringComparison.OrdinalIgnoreCase);

            string taskName = Path.GetFileName(xmlFile);
            string exePath = ExtractExecutablePath(command);
            string fullCmd = string.IsNullOrWhiteSpace(args) ? command : $"{command} {args}";

            if (!dedupe.Add($"Task|{taskName}|{exePath}")) return;

            string publisher = ReadFilePublisher(exePath);
            var (isSystem, reason) = ClassifyIsSystemApp(taskName, fullCmd, exePath, publisher);

            results.Add(new StartupAppInfo
            {
                Name = taskName,
                EntryKey = taskName,
                SourceKind = StartupSourceKind.ScheduledTask,
                Command = fullCmd,
                ExecutablePath = exePath,
                Source = "任务计划程序 (登录触发)",
                RegistryLocation = xmlFile,
                IsEnabled = isEnabled,
                IsSystemApp = isSystem,
                Publisher = string.IsNullOrWhiteSpace(publisher) ? "未知发布者" : publisher,
                ClassificationReason = reason
            });
        }
        catch
        {
            // Ignore malformed or restricted task files.
        }
    }

    private static string ExtractXmlTagValue(string xml, string tagName)
    {
        string open = $"<{tagName}>";
        string close = $"</{tagName}>";
        int start = xml.IndexOf(open, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return string.Empty;
        start += open.Length;
        int end = xml.IndexOf(close, start, StringComparison.OrdinalIgnoreCase);
        if (end < 0) return string.Empty;
        return System.Net.WebUtility.HtmlDecode(xml[start..end].Trim());
    }

    private static Dictionary<string, bool> ReadStartupApprovedMap(RegistryKey root, string subKeyPath)
    {
        var map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = root.OpenSubKey(subKeyPath, writable: false);
            if (key is null) return map;

            foreach (var name in key.GetValueNames())
            {
                if (key.GetValue(name) is byte[] bytes && bytes.Length > 0)
                {
                    map[name] = IsStartupApprovedEnabled(bytes);
                }
            }
        }
        catch
        {
            // Ignore unreadable approved keys.
        }
        return map;
    }

    /// <summary>
    /// Builds the official 12-byte Windows Task Manager StartupApproved REG_BINARY payload.
    /// Enabled:  02 00 00 00 00 00 00 00 00 00 00 00
    /// Disabled: 03 00 00 00 + 8-byte UTC FILETIME
    /// </summary>
    public static byte[] BuildStartupApprovedBytes(bool enable, DateTime? utcNow = null)
    {
        var data = new byte[12];
        if (enable)
        {
            data[0] = 0x02;
            return data;
        }

        data[0] = 0x03;
        long ft = (utcNow ?? DateTime.UtcNow).ToFileTimeUtc();
        byte[] ftBytes = BitConverter.GetBytes(ft);
        Array.Copy(ftBytes, 0, data, 4, Math.Min(8, ftBytes.Length));
        return data;
    }

    /// <summary>
    /// Resolves the target Windows StartupApproved registry root and subkey for a startup item.
    /// </summary>
    public static (RegistryKey? Root, string RootShortName, string SubKeyPath) ResolveApprovedRegistryTarget(StartupSourceKind kind) => kind switch
    {
        StartupSourceKind.HkcuRun => (Registry.CurrentUser, "HKCU", ApprovedRunSubKey),
        StartupSourceKind.HklmRun => (Registry.LocalMachine, "HKLM", ApprovedRunSubKey),
        StartupSourceKind.HklmRun32 => (Registry.LocalMachine, "HKLM", ApprovedRun32SubKey),
        StartupSourceKind.UserStartupFolder => (Registry.CurrentUser, "HKCU", ApprovedFolderSubKey),
        StartupSourceKind.CommonStartupFolder => (Registry.LocalMachine, "HKLM", ApprovedFolderSubKey),
        _ => (null, string.Empty, string.Empty)
    };

    /// <summary>
    /// Non-destructively enables or disables a Windows startup entry using the exact same
    /// StartupApproved registry mechanism as Windows Task Manager (or schtasks /Change for scheduled tasks).
    /// Automatically requests UAC elevation only when modifying HKLM / Common Startup / Scheduled Tasks.
    /// </summary>
    public (bool Success, string? Error) SetStartupEnabled(StartupAppInfo item, bool enable)
    {
        if (item is null)
            return (false, "未选择开机自启项。");

        string entryKey = string.IsNullOrWhiteSpace(item.EntryKey) ? item.Name : item.EntryKey;
        if (string.IsNullOrWhiteSpace(entryKey))
            return (false, "无效的自启项标识。");

        if (entryKey.IndexOfAny(['\r', '\n', '\0']) >= 0)
            return (false, "自启项名称包含非法控制字符，已拒绝操作。");

        if (item.SourceKind == StartupSourceKind.ScheduledTask)
        {
            var taskRes = SetScheduledTaskEnabled(entryKey, enable);
            if (taskRes.Success)
            {
                item.IsEnabled = enable;
            }
            return taskRes;
        }

        var (root, rootShort, subKeyPath) = ResolveApprovedRegistryTarget(item.SourceKind);
        if (root is null || string.IsNullOrWhiteSpace(subKeyPath))
            return (false, $"不支持修改此类型的自启项：{item.Source}");

        byte[] payload = BuildStartupApprovedBytes(enable);

        try
        {
            using var key = root.CreateSubKey(subKeyPath, writable: true);
            if (key is null)
                return (false, "无法打开 Windows StartupApproved 注册表项。");

            key.SetValue(entryKey, payload, RegistryValueKind.Binary);
            item.IsEnabled = enable;
            return (true, null);
        }
        catch (UnauthorizedAccessException)
        {
            // System-wide HKLM / CommonStartup requires administrator privilege -> invoke clean UAC reg.exe add
            return SetApprovedViaElevatedRegExe(rootShort, subKeyPath, entryKey, payload, item, enable);
        }
        catch (System.Security.SecurityException)
        {
            return SetApprovedViaElevatedRegExe(rootShort, subKeyPath, entryKey, payload, item, enable);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static (bool Success, string? Error) SetApprovedViaElevatedRegExe(
        string rootShort,
        string subKeyPath,
        string valueName,
        byte[] payload,
        StartupAppInfo item,
        bool enable)
    {
        // Reject control characters or quotes that could alter reg.exe argument parsing
        if (valueName.IndexOfAny(['\r', '\n', '\0']) >= 0)
            return (false, "自启项名称包含非法控制字符，已拒绝操作。");

        string hexData = Convert.ToHexString(payload);
        string fullKey = $@"{rootShort}\{subKeyPath}";

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "reg.exe"),
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = $"add \"{fullKey}\" /v \"{valueName.Replace("\"", "\\\"")}\" /t REG_BINARY /d {hexData} /f"
            };

            using var proc = Process.Start(psi);
            if (proc is null)
                return (false, "未能启动管理员权限注册表工具。");

            if (!proc.WaitForExit(15000))
                return (false, "等待系统权限确认超时。");

            if (proc.ExitCode != 0)
                return (false, $"修改系统级自启项失败（退出码 {proc.ExitCode}）。");

            item.IsEnabled = enable;
            return (true, null);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "已取消管理员权限授权，未做任何修改。");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static (bool Success, string? Error) SetScheduledTaskEnabled(string taskName, bool enable)
    {
        if (taskName.IndexOfAny(['\r', '\n', '\0', '"']) >= 0)
            return (false, "计划任务名称包含非法字符，已拒绝操作。");

        string flag = enable ? "/ENABLE" : "/DISABLE";
        string schtasksExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe");
        string args = $"/Change /TN \"\\{taskName}\" {flag}";

        // Try direct execution first; if access denied, prompt cleanly via UAC
        try
        {
            var directPsi = new ProcessStartInfo
            {
                FileName = schtasksExe,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            using var directProc = Process.Start(directPsi);
            if (directProc is not null && directProc.WaitForExit(8000) && directProc.ExitCode == 0)
            {
                return (true, null);
            }
        }
        catch { }

        try
        {
            var elevatedPsi = new ProcessStartInfo
            {
                FileName = schtasksExe,
                Arguments = args,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var proc = Process.Start(elevatedPsi);
            if (proc is null)
                return (false, "未能启动任务计划管理工具。");

            if (!proc.WaitForExit(15000))
                return (false, "等待系统权限确认超时。");

            return proc.ExitCode == 0
                ? (true, null)
                : (false, $"修改计划任务失败（退出码 {proc.ExitCode}）。");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "已取消管理员权限授权，未做任何修改。");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>
    /// Interprets Windows StartupApproved binary value.
    /// First byte 0x02 or 0x06 indicates enabled; 0x03 or odd values >= 3 indicate disabled.
    /// </summary>
    public static bool IsStartupApprovedEnabled(byte[]? data)
    {
        if (data is null || data.Length == 0)
            return true;

        byte flag = data[0];
        // Windows uses 02 00 ... (enabled) and 03 00 ... / 01 ... (disabled in Task Manager)
        return (flag & 0x01) == 0 && flag != 0x00;
    }

    /// <summary>
    /// Extracts the executable path cleanly from a Windows Run registry command string
    /// (handling quoted paths, unquoted paths with spaces, and environment variables).
    /// </summary>
    public static string ExtractExecutablePath(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return string.Empty;

        string expanded = Environment.ExpandEnvironmentVariables(command.Trim());
        if (expanded.StartsWith('"'))
        {
            int endQuote = expanded.IndexOf('"', 1);
            if (endQuote > 1)
                return expanded[1..endQuote].Trim();
        }

        // Handle unquoted command with known executable extensions (including paths with spaces)
        string[] extensions = [".exe", ".bat", ".cmd", ".com", ".msc", ".vbs", ".ps1", ".lnk"];
        foreach (var ext in extensions)
        {
            int idx = expanded.IndexOf(ext, StringComparison.OrdinalIgnoreCase);
            if (idx > 0)
            {
                int end = idx + ext.Length;
                if (end == expanded.Length || char.IsWhiteSpace(expanded[end]) || expanded[end] == '"')
                {
                    return expanded[..end].Trim().Trim('"');
                }
            }
        }

        // Fallback: first whitespace token
        int spaceIdx = expanded.IndexOf(' ');
        return (spaceIdx > 0 ? expanded[..spaceIdx] : expanded).Trim().Trim('"');
    }

    /// <summary>
    /// Classifies whether a startup entry belongs to Windows built-in OS components vs third-party/user applications.
    /// </summary>
    public static (bool IsSystem, string Reason) ClassifyIsSystemApp(
        string name,
        string command,
        string executablePath,
        string? publisher)
    {
        string normalizedPath = (executablePath ?? string.Empty).Replace('/', '\\').Trim();
        string normalizedName = (name ?? string.Empty).Trim();
        string normalizedPublisher = (publisher ?? string.Empty).Trim();

        // GlassDock itself is a user app, never filtered as OS system component
        if (normalizedName.Equals("GlassDock", StringComparison.OrdinalIgnoreCase))
            return (false, "用户工具");

        if (KnownSystemNames.Contains(normalizedName) ||
            normalizedName.StartsWith("MicrosoftEdgeAutoLaunch", StringComparison.OrdinalIgnoreCase))
        {
            return (true, "Windows/Microsoft 系统自启项");
        }

        foreach (var prefix in SystemPathPrefixes)
        {
            if (normalizedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return (true, "位于 Windows 系统核心目录");
            }
        }

        if (normalizedPath.Contains(@"\WindowsApps\Microsoft.", StringComparison.OrdinalIgnoreCase) ||
            normalizedPath.Contains(@"\Windows Defender\", StringComparison.OrdinalIgnoreCase))
        {
            return (true, "Microsoft 系统内置组件");
        }

        if (normalizedPublisher.Contains("Microsoft Corporation", StringComparison.OrdinalIgnoreCase) &&
            (normalizedPath.StartsWith(@"C:\Windows\", StringComparison.OrdinalIgnoreCase) ||
             normalizedPath.Contains(@"\Microsoft\Edge\", StringComparison.OrdinalIgnoreCase) ||
             normalizedPath.Contains(@"\Microsoft OneDrive\", StringComparison.OrdinalIgnoreCase)))
        {
            return (true, "Microsoft 系统组件");
        }

        if (!string.IsNullOrWhiteSpace(command) &&
            (command.Contains("rundll32.exe", StringComparison.OrdinalIgnoreCase) ||
             command.Contains("regsvr32.exe", StringComparison.OrdinalIgnoreCase)))
        {
            return (true, "系统宿主命令");
        }

        return (false, "非系统应用程序");
    }

    private static string ReadFilePublisher(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return string.Empty;

        try
        {
            if (!File.Exists(exePath))
                return string.Empty;

            var info = FileVersionInfo.GetVersionInfo(exePath);
            return info.CompanyName?.Trim() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }
}
