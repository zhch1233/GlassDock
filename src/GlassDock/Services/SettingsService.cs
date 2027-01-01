using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using GlassDock.Models;

namespace GlassDock.Services;

/// <summary>
/// Persists AppSettings atomically as indented UTF-8 JSON with graceful recovery on corruption.
/// </summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();

    public string SettingsDirectory { get; }
    public string SettingsFilePath { get; }
    public bool IsPortableMode { get; }

    public SettingsService(string? customDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(customDirectory))
        {
            SettingsDirectory = customDirectory;
            IsPortableMode = false;
        }
        else
        {
            string? exeDir = Path.GetDirectoryName(Environment.ProcessPath);
            if (!string.IsNullOrWhiteSpace(exeDir) &&
                (File.Exists(Path.Combine(exeDir, "portable.flag")) || File.Exists(Path.Combine(exeDir, "portable.txt"))))
            {
                SettingsDirectory = Path.Combine(exeDir, "GlassDockData");
                IsPortableMode = true;
            }
            else
            {
                SettingsDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GlassDock");
                IsPortableMode = false;
            }
        }

        SettingsFilePath = Path.Combine(SettingsDirectory, "settings.json");
    }

    public void ExportBackup(AppSettings settings, string destinationFilePath)
    {
        settings.Normalize();
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(destinationFilePath, json);
    }

    public AppSettings? ImportBackup(string sourceFilePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
                return null;

            var fi = new FileInfo(sourceFilePath);
            if (fi.Length > 2 * 1024 * 1024)
                return null;

            string json = File.ReadAllText(sourceFilePath);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (loaded is null) return null;
            loaded.Normalize();
            return loaded;
        }
        catch
        {
            return null;
        }
    }

    public AppSettings Load()
    {
        lock (_sync)
        {
            try
            {
                if (!File.Exists(SettingsFilePath))
                {
                    var defaults = AppSettings.CreateDefault();
                    Save(defaults);
                    return defaults;
                }

                string json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is null)
                {
                    var defaults = AppSettings.CreateDefault();
                    Save(defaults);
                    return defaults;
                }

                loaded.Normalize();
                return loaded;
            }
            catch
            {
                TryBackupCorruptedFile();
                var defaults = AppSettings.CreateDefault();
                Save(defaults);
                return defaults;
            }
        }
    }

    public void Save(AppSettings settings)
    {
        lock (_sync)
        {
            settings.Normalize();
            Directory.CreateDirectory(SettingsDirectory);
            string json = JsonSerializer.Serialize(settings, JsonOptions);
            string tempFile = SettingsFilePath + ".tmp";
            File.WriteAllText(tempFile, json);
            File.Move(tempFile, SettingsFilePath, overwrite: true);
        }
    }

    private void TryBackupCorruptedFile()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                string backup = Path.Combine(
                    SettingsDirectory,
                    $"settings.corrupted.{DateTime.Now:yyyyMMddHHmmss}.json");
                File.Copy(SettingsFilePath, backup, overwrite: true);
            }
        }
        catch
        {
            // Best-effort backup only.
        }
    }
}
