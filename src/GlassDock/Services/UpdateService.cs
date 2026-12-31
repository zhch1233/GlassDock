using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace GlassDock.Services;

public sealed record ReleaseAssetInfo(string Name, string DownloadUrl, long SizeBytes);

public sealed record UpdateCheckResult(
    bool Success,
    bool HasUpdate,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseTitle,
    string ReleaseNotes,
    string ReleasePageUrl,
    DateTimeOffset? PublishedAt,
    ReleaseAssetInfo? DownloadAsset,
    string? ErrorMessage = null);

/// <summary>
/// Checks GitHub Releases (zhch1233/GlassDock) for the latest published version,
/// downloads user-confirmed updates with progress reporting, and performs safe atomic executable replacement.
/// </summary>
public sealed class UpdateService
{
    public const string RepoOwner = "zhch1233";
    public const string RepoName = "GlassDock";
    public const string RepoWebUrl = $"https://github.com/{RepoOwner}/{RepoName}";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            UseProxy = true
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(25)
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GlassDock", GetCurrentVersionString()));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static string GetCurrentVersionString()
    {
        var asm = Assembly.GetExecutingAssembly();
        var infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            int plusIdx = infoVer.IndexOf('+');
            return plusIdx > 0 ? infoVer[..plusIdx] : infoVer;
        }

        var v = asm.GetName().Version;
        return v is null ? "1.0.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        string current = GetCurrentVersionString();
        try
        {
            using var resp = await SharedHttpClient.GetAsync(LatestReleaseApiUrl, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    Success: false,
                    HasUpdate: false,
                    CurrentVersion: current,
                    LatestVersion: current,
                    ReleaseTitle: string.Empty,
                    ReleaseNotes: string.Empty,
                    ReleasePageUrl: $"{RepoWebUrl}/releases",
                    PublishedAt: null,
                    DownloadAsset: null,
                    ErrorMessage: $"GitHub API 返回 HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase})");
            }

            string json = await resp.Content.ReadAsStringAsync(ct);
            return ParseGitHubReleaseJson(json, current);
        }
        catch (TaskCanceledException)
        {
            return new UpdateCheckResult(false, false, current, current, "", "", $"{RepoWebUrl}/releases", null, null, "检查更新超时，请检查网络或代理连接。");
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, false, current, current, "", "", $"{RepoWebUrl}/releases", null, null, $"检查更新失败：{ex.Message}");
        }
    }

    /// <summary>
    /// Parses GitHub's /releases/latest JSON response (pure &amp; unit-testable).
    /// </summary>
    public static UpdateCheckResult ParseGitHubReleaseJson(string json, string currentVersion)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? string.Empty : string.Empty;
        string name = root.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? tag : tag;
        string body = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() ?? string.Empty : string.Empty;
        string htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() ?? $"{RepoWebUrl}/releases" : $"{RepoWebUrl}/releases";

        DateTimeOffset? publishedAt = null;
        if (root.TryGetProperty("published_at", out var pubEl) &&
            DateTimeOffset.TryParse(pubEl.GetString(), out var parsedDate))
        {
            publishedAt = parsedDate;
        }

        ReleaseAssetInfo? bestAsset = null;
        if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsEl.EnumerateArray())
            {
                string aName = asset.TryGetProperty("name", out var an) ? an.GetString() ?? string.Empty : string.Empty;
                string dlUrl = asset.TryGetProperty("browser_download_url", out var du) ? du.GetString() ?? string.Empty : string.Empty;
                long size = asset.TryGetProperty("size", out var sz) && sz.TryGetInt64(out long s) ? s : 0;

                if (string.IsNullOrWhiteSpace(dlUrl)) continue;

                bool isWinZip = aName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                                aName.Contains("win", StringComparison.OrdinalIgnoreCase);
                bool isExe = aName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

                if (isWinZip)
                {
                    bestAsset = new ReleaseAssetInfo(aName, dlUrl, size);
                    break;
                }
                if (isExe && bestAsset is null)
                {
                    bestAsset = new ReleaseAssetInfo(aName, dlUrl, size);
                }
            }
        }

        bool hasUpdate = IsNewerVersion(currentVersion, tag);
        return new UpdateCheckResult(
            Success: true,
            HasUpdate: hasUpdate,
            CurrentVersion: NormalizeVersionLabel(currentVersion),
            LatestVersion: NormalizeVersionLabel(tag),
            ReleaseTitle: name,
            ReleaseNotes: body,
            ReleasePageUrl: htmlUrl,
            PublishedAt: publishedAt,
            DownloadAsset: bestAsset);
    }

    /// <summary>
    /// Compares semantic version strings (ignoring leading 'v' and build metadata).
    /// Returns true strictly when latestTag represents a higher version than currentVersion.
    /// </summary>
    public static bool IsNewerVersion(string currentVersion, string latestTag)
    {
        if (!TryParseSemanticVersion(currentVersion, out var cur))
            return false;
        if (!TryParseSemanticVersion(latestTag, out var latest))
            return false;
        return latest > cur;
    }

    public static string NormalizeVersionLabel(string raw)
    {
        string trimmed = (raw ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return "v0.0.0";
        return trimmed.StartsWith('v') || trimmed.StartsWith('V') ? "v" + trimmed[1..] : "v" + trimmed;
    }

    public static bool TryParseSemanticVersion(string raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
            s = s[1..];

        int dashIdx = s.IndexOf('-');
        if (dashIdx > 0) s = s[..dashIdx];
        int plusIdx = s.IndexOf('+');
        if (plusIdx > 0) s = s[..plusIdx];

        string[] parts = s.Split('.');
        if (parts.Length < 2 || parts.Length > 4) return false;

        if (!int.TryParse(parts[0], out int major) || !int.TryParse(parts[1], out int minor))
            return false;

        int build = parts.Length >= 3 && int.TryParse(parts[2], out int b) ? b : 0;
        int rev = parts.Length >= 4 && int.TryParse(parts[3], out int r) ? r : 0;
        version = new Version(Math.Max(0, major), Math.Max(0, minor), Math.Max(0, build), Math.Max(0, rev));
        return true;
    }

    public static bool CanSelfUpdateCurrentProcess(out string currentExePath)
    {
        currentExePath = Environment.ProcessPath ?? string.Empty;
        if (string.IsNullOrWhiteSpace(currentExePath) || !File.Exists(currentExePath))
            return false;

        string fileName = Path.GetFileName(currentExePath);
        return !fileName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Downloads the release asset, extracts the new GlassDock.exe into a staging directory,
    /// and returns the staged executable path ready for atomic swap.
    /// </summary>
    public async Task<(bool Success, string? StagedExePath, string? Error)> DownloadAndStageUpdateAsync(
        ReleaseAssetInfo asset,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        string stageDir = Path.Combine(Path.GetTempPath(), "GlassDock_Update_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(stageDir);

        try
        {
            string downloadPath = Path.Combine(stageDir, asset.Name);
            using (var resp = await SharedHttpClient.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                long totalBytes = resp.Content.Headers.ContentLength ?? asset.SizeBytes;
                await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fs = new FileStream(downloadPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

                var buffer = new byte[81920];
                long downloaded = 0;
                int read;
                while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                    downloaded += read;
                    if (totalBytes > 0)
                        progress?.Report(Math.Clamp((double)downloaded / totalBytes, 0.0, 1.0));
                }
            }

            progress?.Report(1.0);

            if (downloadPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                string extractDir = Path.Combine(stageDir, "extracted");
                ZipFile.ExtractToDirectory(downloadPath, extractDir, overwriteFiles: true);
                string? exe = Directory.EnumerateFiles(extractDir, "GlassDock.exe", SearchOption.AllDirectories).FirstOrDefault()
                              ?? Directory.EnumerateFiles(extractDir, "*.exe", SearchOption.AllDirectories).FirstOrDefault();

                if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                    return (false, null, "下载的更新压缩包中未找到 GlassDock.exe。");

                return (true, exe, null);
            }

            if (downloadPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return (true, downloadPath, null);
            }

            return (false, null, "不支持的更新包格式，请前往 GitHub Release 手动下载。");
        }
        catch (Exception ex)
        {
            return (false, null, $"下载更新包失败：{ex.Message}");
        }
    }

    /// <summary>
    /// Launches an external Windows command helper that waits for current GlassDock.exe to exit,
    /// replaces it atomically with stagedExePath, and relaunches the updated application.
    /// </summary>
    public static bool LaunchSelfReplaceAndRestart(string currentExePath, string stagedExePath, out string? error)
    {
        error = null;
        try
        {
            if (!File.Exists(stagedExePath))
            {
                error = "未找到已下载的新版本程序。";
                return false;
            }

            int pid = Environment.ProcessId;
            string scriptPath = Path.Combine(Path.GetTempPath(), $"glassdock_updater_{pid}.cmd");
            string script = $"""
                @echo off
                chcp 65001 >nul
                set "TARGET={currentExePath}"
                set "SOURCE={stagedExePath}"
                :waitloop
                tasklist /FI "PID eq {pid}" 2>nul | find /I "{pid}" >nul
                if not errorlevel 1 (
                  timeout /t 1 /nobreak >nul
                  goto waitloop
                )
                timeout /t 1 /nobreak >nul
                copy /y "%SOURCE%" "%TARGET%" >nul
                if errorlevel 1 (
                  timeout /t 2 /nobreak >nul
                  copy /y "%SOURCE%" "%TARGET%" >nul
                )
                start "" "%TARGET%" --settings
                del /q "%~f0" >nul 2>&1
                """;

            File.WriteAllText(scriptPath, script, System.Text.Encoding.UTF8);

            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{scriptPath}\"",
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = false
            });
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
