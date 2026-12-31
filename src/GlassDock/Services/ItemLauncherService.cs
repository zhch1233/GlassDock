using System.Diagnostics;
using System.IO;
using GlassDock.Models;

namespace GlassDock.Services;

/// <summary>
/// Launches apps, tools, files, and folders through Windows ShellExecute and logs usage frequency.
/// </summary>
public sealed class ItemLauncherService
{
    private readonly FrequentItemsService _frequentItems;

    public ItemLauncherService(FrequentItemsService frequentItems)
    {
        _frequentItems = frequentItems;
    }

    public (bool Success, Process? Process, string? Error) Launch(
        string name,
        string targetPath,
        string? arguments = null,
        string? workingDirectory = null,
        DockItemKind? kind = null)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            return (false, null, "目标路径为空。");

        try
        {
            string expandedTarget = Environment.ExpandEnvironmentVariables(targetPath.Trim().Trim('"'));
            var effectiveKind = kind ?? DockItem.InferKind(expandedTarget);

            var psi = new ProcessStartInfo
            {
                FileName = expandedTarget,
                Arguments = arguments ?? string.Empty,
                UseShellExecute = true
            };

            if (!string.IsNullOrWhiteSpace(workingDirectory))
            {
                string expandedWorkDir = Environment.ExpandEnvironmentVariables(workingDirectory.Trim().Trim('"'));
                if (Directory.Exists(expandedWorkDir))
                    psi.WorkingDirectory = expandedWorkDir;
            }
            else if (File.Exists(expandedTarget))
            {
                string? parent = Path.GetDirectoryName(expandedTarget);
                if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
                    psi.WorkingDirectory = parent;
            }

            var proc = Process.Start(psi);
            _frequentItems.RecordUsage(name, expandedTarget, effectiveKind);
            return (true, proc, null);
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
    }

    public (bool Success, string? Error) OpenContainingFolder(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            return (false, "目标路径为空。");

        try
        {
            string expanded = Environment.ExpandEnvironmentVariables(targetPath.Trim().Trim('"'));
            if (Directory.Exists(expanded))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{expanded}\"") { UseShellExecute = true });
                return (true, null);
            }

            if (File.Exists(expanded))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{expanded}\"") { UseShellExecute = true });
                return (true, null);
            }

            return (false, "目标文件或文件夹不存在。");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
