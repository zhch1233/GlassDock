using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using Microsoft.Win32;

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
/// validates trusted HTTPS GitHub hosts, protects against Zip Slip, downloads user-confirmed
/// updates with progress reporting, and performs injection-safe atomic executable replacement.
/// </summary>
public sealed class UpdateService
{
    public const string RepoOwner = "zhch1233";
    public const string RepoName = "GlassDock";
    public const string RepoWebUrl = $"https://github.com/{RepoOwner}/{RepoName}";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string LatestReleaseWebUrl = $"{RepoWebUrl}/releases/latest";

    private const long MaxDownloadBytes = 100L * 1024 * 1024; // 100 MB safety cap

    private static readonly string[] TrustedGitHubHosts =
    [
        "github.com",
        "api.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com",
        "uploads.github.com"
    ];

    /// <summary>
    /// Reads the live Windows WinINet proxy setting from HKCU Internet Settings so proxy toggles
    /// (e.g. Clash Verge system proxy on/off or port switch after app launch) take effect immediately.
    /// </summary>
    public static Uri? TryReadLiveWindowsProxyUri()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings", writable: false);
            if (key is null) return null;

            object? enabledObj = key.GetValue("ProxyEnable");
            int enabled = enabledObj is int i ? i : 0;
            if (enabled != 1) return null;

            string? proxyServer = key.GetValue("ProxyServer") as string;
            return ParseWindowsProxyUri(proxyServer);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Parses Windows Internet Settings ProxyServer formats such as "127.0.0.1:7897",
    /// "http://127.0.0.1:7897", or "http=127.0.0.1:7897;https=127.0.0.1:7897".
    /// </summary>
    public static Uri? ParseWindowsProxyUri(string? proxyServer)
    {
        if (string.IsNullOrWhiteSpace(proxyServer))
            return null;

        string raw = proxyServer.Trim();
        if (raw.Contains('='))
        {
            string? httpsCandidate = null;
            string? httpCandidate = null;
            foreach (string part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0 || eq >= part.Length - 1) continue;
                string key = part[..eq].Trim();
                string val = part[(eq + 1)..].Trim();
                if (key.Equals("https", StringComparison.OrdinalIgnoreCase))
                    httpsCandidate = val;
                else if (key.Equals("http", StringComparison.OrdinalIgnoreCase))
                    httpCandidate = val;
            }
            raw = httpsCandidate ?? httpCandidate ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(raw))
            return null;

        if (!raw.Contains("://", StringComparison.Ordinal))
            raw = "http://" + raw;

        return Uri.TryCreate(raw, UriKind.Absolute, out var uri) ? uri : null;
    }

    private static HttpClient CreateHttpClient(bool useSystemProxy, bool allowAutoRedirect = true, TimeSpan? timeout = null)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = allowAutoRedirect,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };

        if (useSystemProxy)
        {
            Uri? liveProxy = TryReadLiveWindowsProxyUri();
            if (liveProxy is not null)
            {
                handler.UseProxy = true;
                handler.Proxy = new WebProxy(liveProxy);
            }
            else
            {
                handler.UseProxy = true;
            }
        }
        else
        {
            handler.UseProxy = false;
        }

        var client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(20)
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GlassDock", GetCurrentVersionString()));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static bool IsTrustedGitHubUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;

        foreach (var host in TrustedGitHubHosts)
        {
            if (uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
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
        string? apiFailureReason = null;

        // Layer 1: Official GitHub Releases REST API (rich release notes + exact asset metadata)
        var apiAttempt = await TryFetchLatestViaApiAsync(current, useSystemProxy: true, ct);
        if (apiAttempt.Result is { Success: true })
            return apiAttempt.Result;
        apiFailureReason = apiAttempt.Error;

        // If system proxy is enabled and API failed due to transport error, retry direct once
        if (apiAttempt.IsTransportError && TryReadLiveWindowsProxyUri() is not null)
        {
            var directApiAttempt = await TryFetchLatestViaApiAsync(current, useSystemProxy: false, ct);
            if (directApiAttempt.Result is { Success: true })
                return directApiAttempt.Result;
        }

        // Layer 2: Zero-rate-limit fallback via github.com/.../releases/latest 302 redirect
        // Prevents failures when shared proxy exit IPs hit GitHub's 60 req/hr unauthenticated API limit (HTTP 403/429).
        var webFallback = await TryFetchLatestViaWebRedirectAsync(current, useSystemProxy: true, apiFailureReason, ct);
        if (webFallback is { Success: true })
            return webFallback;

        if (TryReadLiveWindowsProxyUri() is not null)
        {
            var directWebFallback = await TryFetchLatestViaWebRedirectAsync(current, useSystemProxy: false, apiFailureReason, ct);
            if (directWebFallback is { Success: true })
                return directWebFallback;
        }

        return new UpdateCheckResult(
            Success: false,
            HasUpdate: false,
            CurrentVersion: NormalizeVersionLabel(current),
            LatestVersion: NormalizeVersionLabel(current),
            ReleaseTitle: string.Empty,
            ReleaseNotes: string.Empty,
            ReleasePageUrl: $"{RepoWebUrl}/releases",
            PublishedAt: null,
            DownloadAsset: null,
            ErrorMessage: string.IsNullOrWhiteSpace(apiFailureReason)
                ? "无法连接到 GitHub，请检查网络或代理设置。"
                : apiFailureReason);
    }

    private static async Task<(UpdateCheckResult? Result, string? Error, bool IsTransportError)> TryFetchLatestViaApiAsync(
        string current,
        bool useSystemProxy,
        CancellationToken ct)
    {
        try
        {
            using var client = CreateHttpClient(useSystemProxy, allowAutoRedirect: true, timeout: TimeSpan.FromSeconds(15));
            using var resp = await client.GetAsync(LatestReleaseApiUrl, ct);
            if (!resp.IsSuccessStatusCode)
            {
                string detail = (int)resp.StatusCode is 403 or 429
                    ? $"GitHub API 触发频率限制 (HTTP {(int)resp.StatusCode})"
                    : $"GitHub API 返回 HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase})";
                return (null, detail, false);
            }

            string json = await resp.Content.ReadAsStringAsync(ct);
            return (ParseGitHubReleaseJson(json, current), null, false);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, "连接 GitHub 超时，请检查网络或代理连接。", true);
        }
        catch (Exception ex)
        {
            string rootMsg = ex.InnerException?.Message ?? ex.Message;
            return (null, $"连接 GitHub 失败：{rootMsg}", true);
        }
    }

    private static async Task<UpdateCheckResult?> TryFetchLatestViaWebRedirectAsync(
        string current,
        bool useSystemProxy,
        string? apiFailureReason,
        CancellationToken ct)
    {
        try
        {
            using var noRedirectClient = CreateHttpClient(useSystemProxy, allowAutoRedirect: false, timeout: TimeSpan.FromSeconds(15));
            using var resp = await noRedirectClient.GetAsync(LatestReleaseWebUrl, ct);

            string? location = resp.Headers.Location?.ToString();
            if (string.IsNullOrWhiteSpace(location))
                return null;

            if (!location.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                location = new Uri(new Uri(RepoWebUrl), location).ToString();

            if (!TryExtractTagFromReleaseRedirectUrl(location, out string tag))
                return null;

            string releasePageUrl = IsTrustedGitHubUrl(location) ? location : $"{RepoWebUrl}/releases/tag/{tag}";
            string normalizedTag = NormalizeVersionLabel(tag);
            string assetName = $"GlassDock-{normalizedTag}-win-x64.zip";
            string assetUrl = $"{RepoWebUrl}/releases/download/{tag}/{assetName}";

            ReleaseAssetInfo? asset = null;
            long? contentLen = await TryProbeReleaseAssetSizeAsync(assetUrl, useSystemProxy, ct);
            if (contentLen.HasValue && contentLen.Value > 0 && contentLen.Value <= MaxDownloadBytes)
            {
                asset = new ReleaseAssetInfo(assetName, assetUrl, contentLen.Value);
            }

            string fallbackNote = string.IsNullOrWhiteSpace(apiFailureReason)
                ? "已通过 GitHub Release 直连通道检测到最新版本，完整更新日志请点击下方「浏览器查看发布页」。"
                : $"已通过 GitHub Release 无限流备用通道检测到最新版本（主 API 状态：{apiFailureReason}）。完整更新日志请点击下方「浏览器查看发布页」。";

            return new UpdateCheckResult(
                Success: true,
                HasUpdate: IsNewerVersion(current, tag),
                CurrentVersion: NormalizeVersionLabel(current),
                LatestVersion: normalizedTag,
                ReleaseTitle: $"GlassDock {normalizedTag}",
                ReleaseNotes: fallbackNote,
                ReleasePageUrl: releasePageUrl,
                PublishedAt: null,
                DownloadAsset: asset);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<long?> TryProbeReleaseAssetSizeAsync(string assetUrl, bool useSystemProxy, CancellationToken ct)
    {
        if (!IsTrustedGitHubUrl(assetUrl)) return null;
        try
        {
            using var client = CreateHttpClient(useSystemProxy, allowAutoRedirect: true, timeout: TimeSpan.FromSeconds(12));
            using var req = new HttpRequestMessage(HttpMethod.Head, assetUrl);
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return null;
            if (resp.RequestMessage?.RequestUri is { } finalUri && !IsTrustedGitHubUrl(finalUri.ToString()))
                return null;
            return resp.Content.Headers.ContentLength ?? 1;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Extracts the release tag from a GitHub /releases/latest redirect URL
    /// (e.g. "https://github.com/zhch1233/GlassDock/releases/tag/v2.5.0" -> "v2.5.0").
    /// </summary>
    public static bool TryExtractTagFromReleaseRedirectUrl(string? locationUrl, out string tag)
    {
        tag = string.Empty;
        if (string.IsNullOrWhiteSpace(locationUrl) || !IsTrustedGitHubUrl(locationUrl))
            return false;

        if (!Uri.TryCreate(locationUrl.Trim(), UriKind.Absolute, out var uri))
            return false;

        const string marker = "/releases/tag/";
        int idx = uri.AbsolutePath.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return false;

        string candidate = Uri.UnescapeDataString(uri.AbsolutePath[(idx + marker.Length)..]).Trim('/');
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Contains('/'))
            return false;

        tag = candidate;
        return true;
    }

    /// <summary>
    /// Parses GitHub's /releases/latest JSON response and validates all URLs against trusted GitHub HTTPS hosts.
    /// </summary>
    public static UpdateCheckResult ParseGitHubReleaseJson(string json, string currentVersion)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? string.Empty : string.Empty;
        string name = root.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? tag : tag;
        string body = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() ?? string.Empty : string.Empty;
        string rawHtmlUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() ?? string.Empty : string.Empty;
        string htmlUrl = IsTrustedGitHubUrl(rawHtmlUrl) ? rawHtmlUrl : $"{RepoWebUrl}/releases";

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
                string aName = Path.GetFileName(asset.TryGetProperty("name", out var an) ? an.GetString() ?? string.Empty : string.Empty);
                string dlUrl = asset.TryGetProperty("browser_download_url", out var du) ? du.GetString() ?? string.Empty : string.Empty;
                long size = asset.TryGetProperty("size", out var sz) && sz.TryGetInt64(out long s) ? s : 0;

                if (string.IsNullOrWhiteSpace(aName) || !IsTrustedGitHubUrl(dlUrl))
                    continue;
                if (size > MaxDownloadBytes)
                    continue;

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
    /// Extracts a zip archive entry-by-entry while strictly preventing Zip Slip path traversal.
    /// </summary>
    public static void ExtractZipSafely(string zipPath, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);
        string canonicalRoot = Path.GetFullPath(destinationDirectory);
        if (!canonicalRoot.EndsWith(Path.DirectorySeparatorChar))
            canonicalRoot += Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.FullName)) continue;

            string destPath = Path.GetFullPath(Path.Combine(canonicalRoot, entry.FullName));
            if (!destPath.StartsWith(canonicalRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"检测到不安全的压缩包路径：{entry.FullName}");
            }

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(destPath);
                continue;
            }

            string? parentDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
                Directory.CreateDirectory(parentDir);

            entry.ExtractToFile(destPath, overwrite: true);
        }
    }

    /// <summary>
    /// Downloads the release asset from a verified GitHub HTTPS URL, safely extracts GlassDock.exe,
    /// and cleans up temp staging files automatically on any error.
    /// </summary>
    public async Task<(bool Success, string? StagedExePath, string? Error)> DownloadAndStageUpdateAsync(
        ReleaseAssetInfo asset,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (!IsTrustedGitHubUrl(asset.DownloadUrl))
            return (false, null, "更新下载地址不属于受信任的 GitHub 官方 HTTPS 域名，已拒绝下载。");

        string safeFileName = Path.GetFileName(asset.Name);
        if (string.IsNullOrWhiteSpace(safeFileName))
            return (false, null, "无效的更新包文件名。");

        string stageDir = Path.Combine(Path.GetTempPath(), "GlassDock_Update_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(stageDir);

        try
        {
            string downloadPath = Path.Combine(stageDir, safeFileName);
            HttpResponseMessage? resp = null;
            HttpClient? client = CreateHttpClient(useSystemProxy: true, allowAutoRedirect: true, timeout: TimeSpan.FromMinutes(3));
            try
            {
                try
                {
                    resp = await client.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                }
                catch (Exception) when (!ct.IsCancellationRequested && TryReadLiveWindowsProxyUri() is not null)
                {
                    client.Dispose();
                    client = CreateHttpClient(useSystemProxy: false, allowAutoRedirect: true, timeout: TimeSpan.FromMinutes(3));
                    resp = await client.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                }

                using (resp)
                {
                    resp.EnsureSuccessStatusCode();
                    if (resp.RequestMessage?.RequestUri is { } finalUri && !IsTrustedGitHubUrl(finalUri.ToString()))
                    {
                        return (false, null, "更新重定向至非受信任域名，已中止下载。");
                    }

                    long totalBytes = resp.Content.Headers.ContentLength ?? asset.SizeBytes;
                    if (totalBytes > MaxDownloadBytes)
                        return (false, null, "更新包体积超过安全上限，已中止下载。");

                    await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                    await using var fs = new FileStream(downloadPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

                    var buffer = new byte[81920];
                    long downloaded = 0;
                    int read;
                    while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
                    {
                        downloaded += read;
                        if (downloaded > MaxDownloadBytes)
                            throw new InvalidOperationException("更新包超出最大允许大小。");

                        await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                        if (totalBytes > 0)
                            progress?.Report(Math.Clamp((double)downloaded / totalBytes, 0.0, 1.0));
                    }
                }
            }
            finally
            {
                client.Dispose();
            }

            progress?.Report(1.0);

            if (downloadPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                string extractDir = Path.Combine(stageDir, "extracted");
                ExtractZipSafely(downloadPath, extractDir);
                string? exe = Directory.EnumerateFiles(extractDir, "GlassDock.exe", SearchOption.AllDirectories).FirstOrDefault()
                              ?? Directory.EnumerateFiles(extractDir, "*.exe", SearchOption.AllDirectories).FirstOrDefault();

                if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                {
                    TryDeleteDirectory(stageDir);
                    return (false, null, "下载的更新压缩包中未找到 GlassDock.exe。");
                }

                return (true, exe, null);
            }

            if (downloadPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return (true, downloadPath, null);
            }

            TryDeleteDirectory(stageDir);
            return (false, null, "不支持的更新包格式，请前往 GitHub Release 手动下载。");
        }
        catch (Exception ex)
        {
            TryDeleteDirectory(stageDir);
            return (false, null, $"下载更新包失败：{ex.Message}");
        }
    }

    /// <summary>
    /// Launches an injection-safe PowerShell helper (passing all paths via ProcessStartInfo.ArgumentList,
    /// avoiding batch metacharacters and UTF-8 BOM issues) to wait for exit, swap GlassDock.exe,
    /// clean up staging files, and relaunch the updated executable.
    /// </summary>
    public static bool LaunchSelfReplaceAndRestart(string currentExePath, string stagedExePath, out string? error)
    {
        error = null;
        try
        {
            if (string.IsNullOrWhiteSpace(currentExePath) || !File.Exists(stagedExePath))
            {
                error = "未找到已下载的新版本程序。";
                return false;
            }

            int pid = Environment.ProcessId;
            string stageRoot = Path.GetDirectoryName(stagedExePath) ?? string.Empty;
            string scriptPath = Path.Combine(Path.GetTempPath(), $"glassdock_updater_{pid}_{Guid.NewGuid():N}.ps1");

            const string psScript = """
                param(
                    [int]$TargetPid,
                    [string]$SourceExe,
                    [string]$TargetExe,
                    [string]$StageDir
                )
                for ($i = 0; $i -lt 60; $i++) {
                    if (-not (Get-Process -Id $TargetPid -ErrorAction SilentlyContinue)) { break }
                    Start-Sleep -Milliseconds 350
                }
                Start-Sleep -Milliseconds 400
                $copied = $false
                for ($retry = 0; $retry -lt 5; $retry++) {
                    try {
                        Copy-Item -LiteralPath $SourceExe -Destination $TargetExe -Force -ErrorAction Stop
                        $copied = $true
                        break
                    } catch {
                        Start-Sleep -Milliseconds 700
                    }
                }
                if ($copied) {
                    Start-Process -FilePath $TargetExe -ArgumentList '--settings','--skip-firstrun'
                }
                if ($StageDir -and $StageDir.StartsWith([System.IO.Path]::GetTempPath(), [System.StringComparison]::OrdinalIgnoreCase)) {
                    Remove-Item -LiteralPath $StageDir -Recurse -Force -ErrorAction SilentlyContinue
                }
                Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue
                """;

            File.WriteAllText(scriptPath, psScript, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = false
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(scriptPath);
            psi.ArgumentList.Add("-TargetPid");
            psi.ArgumentList.Add(pid.ToString());
            psi.ArgumentList.Add("-SourceExe");
            psi.ArgumentList.Add(stagedExePath);
            psi.ArgumentList.Add("-TargetExe");
            psi.ArgumentList.Add(currentExePath);
            psi.ArgumentList.Add("-StageDir");
            psi.ArgumentList.Add(stageRoot);

            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }
}
