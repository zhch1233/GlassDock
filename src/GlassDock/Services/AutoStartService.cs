using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace GlassDock.Services;

/// <summary>
/// Manages GlassDock's own Windows startup registry registration under HKCU Run.
/// </summary>
public sealed class AutoStartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string AppValueName = "GlassDock";

    public bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var val = key?.GetValue(AppValueName) as string;
            if (string.IsNullOrWhiteSpace(val))
                return false;

            using var approvedKey = Registry.CurrentUser.OpenSubKey(ApprovedRunKeyPath, writable: false);
            if (approvedKey?.GetValue(AppValueName) is byte[] approvedBytes && approvedBytes.Length > 0)
            {
                return StartupScannerService.IsStartupApprovedEnabled(approvedBytes);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);

            if (key is null)
                return false;

            if (enabled)
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    exePath = Process.GetCurrentProcess().MainModule?.FileName;
                }

                if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                    return false;

                // Avoid registering dotnet.exe host if launched via `dotnet run`
                if (Path.GetFileName(exePath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
                    return false;

                key.SetValue(AppValueName, $"\"{exePath}\" --autostart", RegistryValueKind.String);

                // Ensure Windows Task Manager StartupApproved state is also enabled
                try
                {
                    using var approvedKey = Registry.CurrentUser.CreateSubKey(ApprovedRunKeyPath, writable: true);
                    approvedKey?.SetValue(AppValueName, StartupScannerService.BuildStartupApprovedBytes(true), RegistryValueKind.Binary);
                }
                catch { }
            }
            else
            {
                key.DeleteValue(AppValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }
}
