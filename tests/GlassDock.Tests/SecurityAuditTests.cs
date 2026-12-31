using System.IO;
using System.IO.Compression;
using GlassDock.Models;
using GlassDock.Services;
using Xunit;

namespace GlassDock.Tests;

public sealed class SecurityAuditTests
{
    [Theory]
    [InlineData("https://github.com/zhch1233/GlassDock/releases/download/v1.3.0/GlassDock.zip", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset/123/file.zip", true)]
    [InlineData("https://release-assets.githubusercontent.com/foo/bar.zip", true)]
    [InlineData("http://github.com/zhch1233/GlassDock", false)]
    [InlineData("https://github.com.evil.example/GlassDock.zip", false)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("", false)]
    public void UpdateService_ValidatesTrustedGitHubHttpsUrlsOnly(string url, bool expectedTrusted)
    {
        Assert.Equal(expectedTrusted, UpdateService.IsTrustedGitHubUrl(url));
    }

    [Fact]
    public void UpdateService_RejectsUntrustedAssetAndPageUrlsInReleaseJson()
    {
        const string tamperedJson = """
            {
              "tag_name": "v9.9.9",
              "name": "Tampered",
              "body": "Notes",
              "html_url": "file:///C:/Windows/System32/cmd.exe",
              "assets": [
                {
                  "name": "GlassDock-win-x64.zip",
                  "browser_download_url": "https://evil.example/GlassDock-win-x64.zip",
                  "size": 5000
                }
              ]
            }
            """;

        var res = UpdateService.ParseGitHubReleaseJson(tamperedJson, "1.3.0");
        Assert.True(res.Success);
        Assert.Null(res.DownloadAsset);
        Assert.Equal($"{UpdateService.RepoWebUrl}/releases", res.ReleasePageUrl);
    }

    [Fact]
    public void UpdateService_ExtractZipSafely_BlocksZipSlipTraversal()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "GlassDockZipAudit_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            string evilZip = Path.Combine(tempRoot, "evil.zip");
            string extractDir = Path.Combine(tempRoot, "out");

            using (var archive = ZipFile.Open(evilZip, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("../../escaped.exe");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("malicious");
            }

            Assert.Throws<InvalidDataException>(() => UpdateService.ExtractZipSafely(evilZip, extractDir));
            Assert.False(File.Exists(Path.Combine(tempRoot, "escaped.exe")));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ThemeService_BlocksPathTraversalAndOversizedImports()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "GlassDockThemeSec_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var svc = new ThemeService(tempDir);
            var theme = DockThemeDefinition.CreateBuiltInPresets()[0].Clone();
            theme.Id = "../../evil/theme";
            string savedPath = svc.SaveUserTheme(theme);

            string canonicalRoot = Path.GetFullPath(tempDir);
            Assert.StartsWith(canonicalRoot, Path.GetFullPath(savedPath), StringComparison.OrdinalIgnoreCase);

            // Oversized > 256KB file rejected
            string hugeFile = Path.Combine(tempDir, "huge.gtheme.json");
            File.WriteAllText(hugeFile, new string(' ', 300 * 1024));
            Assert.Null(svc.ImportThemeFile(hugeFile));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
