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
        ScanRegistryRunKey(Registry.CurrentUser, RunSubKey, "当前用户注册表 (HKCU Run)", hkcuRunApproved, results, dedupe);
        // 2. HKLM Run
        ScanRegistryRunKey(Registry.LocalMachine, RunSubKey, "系统注册表 (HKLM Run)", hklmRunApproved, results, dedupe);
        // 3. HKLM WOW6432Node Run
        ScanRegistryRunKey(Registry.LocalMachine, RunWow64SubKey, "系统 32位注册表 (HKLM Run32)", hklmRun32Approved, results, dedupe);

        if (ct.IsCancellationRequested) return FilterAndSort(results, includeSystemApps);

        // 4. User Startup Folder
        ScanStartupFolder(
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            "当前用户启动文件夹",
            hkcuFolderApproved,
            results,
            dedupe);

        // 5. Common Startup Folder
        ScanStartupFolder(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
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
