using System.IO;
using GlassDock.Models;
using GlassDock.Services;
using Xunit;

namespace GlassDock.Tests;

public sealed class ThemeAndStartupTests
{
    [Fact]
    public void ThemeDefinition_JsonRoundTripAndNormalization()
    {
        var theme = new DockThemeDefinition
        {
            Id = "neon-sunset",
            Name = "霓虹落日",
            Author = "Tester",
            Background = new ThemeBackgroundStyle
            {
                GradientStart = "ff5500", // missing #
                GradientEnd = "not-a-color",
                FillOpacity = 5.0 // out of range
            },
            Border = new ThemeBorderStyle
            {
                Color = "#00ffcc",
                Thickness = 12.0, // clamped to 4.0
                CornerRadius = -5 // clamped to 0
            }
        };

        theme.Normalize();
        Assert.Equal("#FF5500", theme.Background.GradientStart);
        Assert.Equal("#161921", theme.Background.GradientEnd);
        Assert.Equal(0.98, theme.Background.FillOpacity);
        Assert.Equal(4.0, theme.Border.Thickness);
        Assert.Equal(0, theme.Border.CornerRadius);

        string json = theme.ToFormattedJson();
        var parsed = DockThemeDefinition.FromJson(json);
        Assert.NotNull(parsed);
        Assert.Equal("neon-sunset", parsed!.Id);
        Assert.Equal("霓虹落日", parsed.Name);
        Assert.Equal("#00FFCC", parsed.Border.Color);
    }

    [Fact]
    public void ThemeService_SavesImportsExportsAndResolvesCustomThemes()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "GlassDockThemes_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new ThemeService(tempDir);
            var presets = svc.LoadAllThemes();
            Assert.True(presets.Count >= 5);

            var custom = presets[0].Clone();
            custom.Id = "user-ocean-glass";
            custom.Name = "海洋深蓝玻璃";
            custom.Background.GradientStart = "#0D2B45";
            svc.SaveUserTheme(custom);

            var reloaded = svc.LoadAllThemes();
            Assert.Contains(reloaded, t => t.Id == "user-ocean-glass" && t.Name == "海洋深蓝玻璃");

            var settings = AppSettings.CreateDefault();
            settings.ActiveThemeId = "user-ocean-glass";
            var active = svc.ResolveActiveTheme(settings);
            Assert.Equal("#0D2B45", active.Background.GradientStart);

            string exportFile = Path.Combine(tempDir, "exported.gtheme.json");
            svc.ExportThemeFile(custom, exportFile);
            Assert.True(File.Exists(exportFile));

            var imported = svc.ImportThemeFile(exportFile);
            Assert.NotNull(imported);
            Assert.Equal("海洋深蓝玻璃", imported!.Name);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SettingsPersistence_PreservesTaskbarAvoidanceAlwaysShowAndStartupProfiles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "GlassDockV3_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new SettingsService(tempDir);
            var settings = AppSettings.CreateDefault();
            settings.AvoidNativeTaskbar = true;
            settings.TaskbarExtraGapPx = 12;
            settings.AlwaysShowDock = true;
            settings.HasPromptedAutoStart = true;
            settings.RunStartupProfilesOnNormalLaunch = true;
            settings.LaunchProfiles[0].AutoLaunchOnStartup = true;
            settings.LaunchProfiles[0].StartupDelaySeconds = 5;

            svc.Save(settings);
            var loaded = svc.Load();

            Assert.True(loaded.AvoidNativeTaskbar);
            Assert.Equal(12, loaded.TaskbarExtraGapPx);
            Assert.True(loaded.AlwaysShowDock);
            Assert.True(loaded.HasPromptedAutoStart);
            Assert.True(loaded.RunStartupProfilesOnNormalLaunch);
            Assert.True(loaded.LaunchProfiles[0].AutoLaunchOnStartup);
            Assert.Equal(5, loaded.LaunchProfiles[0].StartupDelaySeconds);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SettingsPersistence_PreservesAlwaysShowTriggerAndPersistOnActiveSummon()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "GlassDockV4_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new SettingsService(tempDir);
            var settings = AppSettings.CreateDefault();
            settings.PersistOnActiveSummon = true;
            settings.EnableAlwaysShowTrigger = true;
            settings.AlwaysShowTrigger = new TriggerConfig
            {
                TriggerType = ActiveTriggerType.KeyCombo,
                VirtualKeyCode = 0x50, // P
                RequireCtrl = true,
                RequireAlt = true
            };

            svc.Save(settings);
            var loaded = svc.Load();

            Assert.True(loaded.PersistOnActiveSummon);
            Assert.True(loaded.EnableAlwaysShowTrigger);
            Assert.Equal(ActiveTriggerType.KeyCombo, loaded.AlwaysShowTrigger.TriggerType);
            Assert.Equal(0x50, loaded.AlwaysShowTrigger.VirtualKeyCode);
            Assert.True(loaded.AlwaysShowTrigger.RequireCtrl);
            Assert.True(loaded.AlwaysShowTrigger.RequireAlt);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void InstalledAppsScanner_ParsesDisplayIconAndFiltersNoiseShortcuts()
    {
        Assert.Equal(@"C:\Program Files\App\demo.exe", InstalledAppsScannerService.ExtractExeFromDisplayIcon("\"C:\\Program Files\\App\\demo.exe\",0"));
        Assert.Equal(@"D:\Tools\tool.exe", InstalledAppsScannerService.ExtractExeFromDisplayIcon(@"D:\Tools\tool.exe,-101"));
        Assert.Equal(string.Empty, InstalledAppsScannerService.ExtractExeFromDisplayIcon(@"C:\App\icon.ico"));

        Assert.True(InstalledAppsScannerService.IsNoiseShortcutName("Uninstall MyApp"));
        Assert.True(InstalledAppsScannerService.IsNoiseShortcutName("卸载 微信"));
        Assert.True(InstalledAppsScannerService.IsNoiseShortcutName("ReadMe"));
        Assert.False(InstalledAppsScannerService.IsNoiseShortcutName("Visual Studio Code"));
        Assert.False(InstalledAppsScannerService.IsNoiseShortcutName("微信"));

        // Live Windows scan runs cleanly without throwing
        var scanner = new InstalledAppsScannerService();
        var apps = scanner.Scan();
        Assert.NotNull(apps);
    }
}
