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

    [Theory]
    [InlineData("1.2.0", "v1.3.0", true)]
    [InlineData("1.2.0", "v1.2.1", true)]
    [InlineData("1.2.0", "v2.0.0", true)]
    [InlineData("1.3.0", "v1.3.0", false)]
    [InlineData("1.3.0", "v1.2.9", false)]
    [InlineData("v1.2.0", "1.2.0", false)]
    public void UpdateService_ComparesSemanticVersionsAccurately(string current, string latest, bool expectedNewer)
    {
        Assert.Equal(expectedNewer, UpdateService.IsNewerVersion(current, latest));
    }

    [Fact]
    public void UpdateService_ParsesGitHubReleaseJsonAndPicksWindowsAsset()
    {
        const string sampleJson = """
            {
              "tag_name": "v1.4.0",
              "name": "GlassDock v1.4.0",
              "body": "### 新增功能\n- 支持检查更新",
              "html_url": "https://github.com/zhch1233/GlassDock/releases/tag/v1.4.0",
              "published_at": "2027-01-01T00:00:00Z",
              "assets": [
                {
                  "name": "checksums.txt",
                  "browser_download_url": "https://github.com/zhch1233/GlassDock/releases/download/v1.4.0/checksums.txt",
                  "size": 128
                },
                {
                  "name": "GlassDock-v1.4.0-win-x64.zip",
                  "browser_download_url": "https://github.com/zhch1233/GlassDock/releases/download/v1.4.0/GlassDock-v1.4.0-win-x64.zip",
                  "size": 195000
                }
              ]
            }
            """;

        var result = UpdateService.ParseGitHubReleaseJson(sampleJson, "1.3.0");
        Assert.True(result.Success);
        Assert.True(result.HasUpdate);
        Assert.Equal("v1.3.0", result.CurrentVersion);
        Assert.Equal("v1.4.0", result.LatestVersion);
        Assert.NotNull(result.DownloadAsset);
        Assert.Equal("GlassDock-v1.4.0-win-x64.zip", result.DownloadAsset!.Name);
        Assert.Equal(195000, result.DownloadAsset.SizeBytes);

        var same = UpdateService.ParseGitHubReleaseJson(sampleJson, "1.4.0");
        Assert.True(same.Success);
        Assert.False(same.HasUpdate);
    }

    [Fact]
    public void StartupScanner_BuildStartupApprovedBytes_MatchesWindowsTaskManagerFormat()
    {
        byte[] enabledBytes = StartupScannerService.BuildStartupApprovedBytes(enable: true);
        Assert.Equal(12, enabledBytes.Length);
        Assert.Equal(0x02, enabledBytes[0]);
        Assert.All(enabledBytes.Skip(1), b => Assert.Equal(0x00, b));
        Assert.True(StartupScannerService.IsStartupApprovedEnabled(enabledBytes));

        var fixedUtc = new DateTime(2027, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        byte[] disabledBytes = StartupScannerService.BuildStartupApprovedBytes(enable: false, utcNow: fixedUtc);
        Assert.Equal(12, disabledBytes.Length);
        Assert.Equal(0x03, disabledBytes[0]);
        Assert.Equal(0x00, disabledBytes[1]);
        Assert.Equal(0x00, disabledBytes[2]);
        Assert.Equal(0x00, disabledBytes[3]);
        Assert.Equal(fixedUtc.ToFileTimeUtc(), BitConverter.ToInt64(disabledBytes, 4));
        Assert.False(StartupScannerService.IsStartupApprovedEnabled(disabledBytes));
    }

    [Fact]
    public void StartupScanner_ResolveApprovedRegistryTarget_MapsAllSourceKinds()
    {
        var hkcuRun = StartupScannerService.ResolveApprovedRegistryTarget(StartupSourceKind.HkcuRun);
        Assert.Equal("HKCU", hkcuRun.RootShortName);
        Assert.EndsWith(@"\StartupApproved\Run", hkcuRun.SubKeyPath);

        var hklmRun = StartupScannerService.ResolveApprovedRegistryTarget(StartupSourceKind.HklmRun);
        Assert.Equal("HKLM", hklmRun.RootShortName);
        Assert.EndsWith(@"\StartupApproved\Run", hklmRun.SubKeyPath);

        var hklmRun32 = StartupScannerService.ResolveApprovedRegistryTarget(StartupSourceKind.HklmRun32);
        Assert.Equal("HKLM", hklmRun32.RootShortName);
        Assert.EndsWith(@"\StartupApproved\Run32", hklmRun32.SubKeyPath);

        var userFolder = StartupScannerService.ResolveApprovedRegistryTarget(StartupSourceKind.UserStartupFolder);
        Assert.Equal("HKCU", userFolder.RootShortName);
        Assert.EndsWith(@"\StartupApproved\StartupFolder", userFolder.SubKeyPath);

        var commonFolder = StartupScannerService.ResolveApprovedRegistryTarget(StartupSourceKind.CommonStartupFolder);
        Assert.Equal("HKLM", commonFolder.RootShortName);
        Assert.EndsWith(@"\StartupApproved\StartupFolder", commonFolder.SubKeyPath);

        var task = StartupScannerService.ResolveApprovedRegistryTarget(StartupSourceKind.ScheduledTask);
        Assert.Null(task.Root);
        Assert.Equal(string.Empty, task.SubKeyPath);
    }

    [Fact]
    public void StartupAppInfo_ComputedPropertiesReflectStateAndElevation()
    {
        var userItem = new StartupAppInfo
        {
            Name = "SampleApp",
            EntryKey = "SampleApp",
            SourceKind = StartupSourceKind.HkcuRun,
            IsEnabled = true,
            IsSystemApp = false
        };
        Assert.False(userItem.RequiresElevation);
        Assert.Equal("● 已启用", userItem.StatusDisplay);
        Assert.Equal("禁用自启", userItem.ToggleActionLabel);
        Assert.Equal("第三方/用户程序", userItem.CategoryDisplay);

        var sysTask = new StartupAppInfo
        {
            Name = "SystemTask",
            EntryKey = "SystemTask",
            SourceKind = StartupSourceKind.ScheduledTask,
            IsEnabled = false,
            IsSystemApp = true
        };
        Assert.True(sysTask.RequiresElevation);
        Assert.Equal("○ 已禁用", sysTask.StatusDisplay);
        Assert.Equal("恢复启用", sysTask.ToggleActionLabel);
        Assert.Equal("系统组件", sysTask.CategoryDisplay);
    }

    [Fact]
    public void StartupScanner_SetStartupEnabled_ValidatesInputsAndRoundTripsHkcuApproved()
    {
        var svc = new StartupScannerService();

        Assert.False(svc.SetStartupEnabled(null!, false).Success);
        Assert.False(svc.SetStartupEnabled(new StartupAppInfo { Name = "", EntryKey = "" }, false).Success);
        Assert.False(svc.SetStartupEnabled(new StartupAppInfo { Name = "Bad\r\nName", EntryKey = "Bad\r\nName" }, false).Success);

        // Safe non-destructive HKCU StartupApproved round-trip using a temporary unique value name
        string testKeyName = "GlassDock_UnitTest_" + Guid.NewGuid().ToString("N");
        var tempItem = new StartupAppInfo
        {
            Name = testKeyName,
            EntryKey = testKeyName,
            SourceKind = StartupSourceKind.HkcuRun,
            IsEnabled = true
        };

        try
        {
            var disableRes = svc.SetStartupEnabled(tempItem, enable: false);
            Assert.True(disableRes.Success, disableRes.Error);
            Assert.False(tempItem.IsEnabled);

            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                       @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", writable: false))
            {
                var raw = key?.GetValue(testKeyName) as byte[];
                Assert.NotNull(raw);
                Assert.False(StartupScannerService.IsStartupApprovedEnabled(raw));
            }

            var enableRes = svc.SetStartupEnabled(tempItem, enable: true);
            Assert.True(enableRes.Success, enableRes.Error);
            Assert.True(tempItem.IsEnabled);

            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                       @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", writable: false))
            {
                var raw = key?.GetValue(testKeyName) as byte[];
                Assert.NotNull(raw);
                Assert.True(StartupScannerService.IsStartupApprovedEnabled(raw));
            }
        }
        finally
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", writable: true);
            key?.DeleteValue(testKeyName, throwOnMissingValue: false);
        }
    }

    [Theory]
    [InlineData("127.0.0.1:10809", "http://127.0.0.1:10809/")]
    [InlineData("http://127.0.0.1:7890", "http://127.0.0.1:7890/")]
    [InlineData("http=127.0.0.1:8080;https=127.0.0.1:8443", "http://127.0.0.1:8443/")]
    [InlineData("http=127.0.0.1:8080", "http://127.0.0.1:8080/")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void UpdateService_ParseWindowsProxyUri_HandlesRegistryFormats(string? raw, string? expected)
    {
        var uri = UpdateService.ParseWindowsProxyUri(raw);
        Assert.Equal(expected, uri?.ToString());
    }

    [Theory]
    [InlineData("https://github.com/zhch1233/GlassDock/releases/tag/v2.5.0", true, "v2.5.0")]
    [InlineData("https://github.com/zhch1233/GlassDock/releases/tag/v2.5.1/", true, "v2.5.1")]
    [InlineData("https://evil.example.com/zhch1233/GlassDock/releases/tag/v9.9.9", false, "")]
    [InlineData("https://github.com/zhch1233/GlassDock/releases", false, "")]
    [InlineData(null, false, "")]
    public void UpdateService_TryExtractTagFromReleaseRedirectUrl_ValidatesHostAndTag(string? url, bool expectedOk, string expectedTag)
    {
        bool ok = UpdateService.TryExtractTagFromReleaseRedirectUrl(url, out string tag);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedTag, tag);
    }
}
