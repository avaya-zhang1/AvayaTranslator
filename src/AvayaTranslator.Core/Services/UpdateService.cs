using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using AvayaTranslator.Core.Models;

namespace AvayaTranslator.Core.Services;

public sealed record UpdateReleaseAsset(string Name, string DownloadUrl, long Size);

public sealed record UpdateCheckResult(
    bool Success,
    bool HasUpdate,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string ReleaseNotes,
    List<UpdateReleaseAsset> Assets,
    string Message);

public sealed record UpdateDownloadResult(
    bool Success,
    string? LocalFilePath,
    bool ChecksumVerified,
    string Message);

public sealed class UpdateService
{
    public const string DefaultOwner = "avaya-zhang1";
    public const string DefaultRepo = "AvayaTranslator";
    public const string DefaultApiLatestUrl = $"https://api.github.com/repos/{DefaultOwner}/{DefaultRepo}/releases/latest";
    public const string DefaultWebLatestUrl = $"https://github.com/{DefaultOwner}/{DefaultRepo}/releases/latest";

    public static bool IsNewerVersion(string? latestTag, string? currentVersion)
    {
        if (!TryParseSemVer(latestTag, out var latest) || !TryParseSemVer(currentVersion, out var current))
        {
            return false;
        }

        return latest > current;
    }

    public static bool TryParseSemVer(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var cleaned = raw.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
        {
            cleaned = cleaned[1..];
        }

        var cutIdx = cleaned.IndexOfAny(['-', '+']);
        if (cutIdx >= 0)
        {
            cleaned = cleaned[..cutIdx];
        }

        if (!Version.TryParse(cleaned, out var parsed))
        {
            return false;
        }

        version = new Version(
            Math.Max(0, parsed.Major),
            Math.Max(0, parsed.Minor),
            Math.Max(0, parsed.Build),
            Math.Max(0, parsed.Revision));
        return true;
    }

    public static string NormalizeVersionDisplay(string? version)
    {
        var s = (version ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(s)) return "0.0.0";
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        var plusIdx = s.IndexOf('+');
        if (plusIdx >= 0) s = s[..plusIdx];
        return s;
    }

    public static bool DetectIsStandaloneBuild(string? processPath = null)
    {
        try
        {
            var path = processPath ?? Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                // 轻量版单文件约 360 KB，独立免环境版单文件 > 50 MB
                return new FileInfo(path).Length > 10 * 1024 * 1024;
            }
        }
        catch
        {
        }

        return false;
    }

    public static UpdateReleaseAsset? SelectPreferredAsset(List<UpdateReleaseAsset> assets, bool preferStandalone)
    {
        var downloadable = assets
            .Where(a => !a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (downloadable.Count == 0)
        {
            return null;
        }

        if (preferStandalone)
        {
            return downloadable.FirstOrDefault(a => a.Name.Contains("standalone", StringComparison.OrdinalIgnoreCase))
                   ?? downloadable.FirstOrDefault(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                   ?? downloadable[0];
        }

        return downloadable.FirstOrDefault(a => a.Name.Contains("lite", StringComparison.OrdinalIgnoreCase))
               ?? downloadable.FirstOrDefault(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
               ?? downloadable[0];
    }

    public static string? ParseExpectedSha256(string? checksumsText, string fileName)
    {
        if (string.IsNullOrWhiteSpace(checksumsText) || string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var lines = checksumsText.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length < 65) continue;

            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;

            var hash = parts[0].Trim();
            var name = parts[^1].Trim().TrimStart('*');
            if (hash.Length == 64 &&
                name.Equals(fileName, StringComparison.OrdinalIgnoreCase))
            {
                return hash.ToUpperInvariant();
            }
        }

        return null;
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(
        AppSettings settings,
        string currentVersion,
        CancellationToken cancellationToken,
        string? apiLatestUrlOverride = null,
        string? webLatestUrlOverride = null)
    {
        var en = settings.IsEnglishUi;
        var currentClean = NormalizeVersionDisplay(currentVersion);
        var apiUrl = apiLatestUrlOverride ?? DefaultApiLatestUrl;
        var webUrl = webLatestUrlOverride ?? DefaultWebLatestUrl;

        HttpClient client;
        try
        {
            client = ProxyHttpClientFactory.Create(settings);
            client.Timeout = TimeSpan.FromSeconds(Math.Min(Math.Clamp(settings.TimeoutSeconds, 10, 600), 25));
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, false, currentClean, string.Empty, webUrl, string.Empty, [], ex.Message);
        }

        using (client)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                req.Headers.UserAgent.ParseAdd($"AvayaTranslator/{currentClean}");

                using var resp = await client.SendAsync(req, cancellationToken);
                if (resp.IsSuccessStatusCode)
                {
                    var json = await resp.Content.ReadAsStringAsync(cancellationToken);
                    return ParseGitHubApiRelease(json, currentClean, webUrl, en);
                }

                // 若遇到 GitHub API 匿名限流 (403/429)，降级走 releases/latest 重定向解析版本号
                if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                {
                    return await CheckViaWebRedirectFallbackAsync(client, currentClean, webUrl, en, cancellationToken);
                }

                var msg = en
                    ? $"Update check failed (HTTP {(int)resp.StatusCode})."
                    : $"检查更新失败（HTTP {(int)resp.StatusCode}）。";
                return new UpdateCheckResult(false, false, currentClean, string.Empty, webUrl, string.Empty, [], msg);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new UpdateCheckResult(false, false, currentClean, string.Empty, webUrl, string.Empty, [],
                    en ? "Update check cancelled." : "已取消检查更新。");
            }
            catch (Exception ex)
            {
                // API 超时/异常时尝试一次网页重定向降级
                try
                {
                    var fallback = await CheckViaWebRedirectFallbackAsync(client, currentClean, webUrl, en, cancellationToken);
                    if (fallback.Success)
                    {
                        return fallback;
                    }
                }
                catch
                {
                }

                var msg = en
                    ? $"Unable to check for updates: {ex.Message}"
                    : $"无法检查更新：{ex.Message}";
                return new UpdateCheckResult(false, false, currentClean, string.Empty, webUrl, string.Empty, [], msg);
            }
        }
    }

    public async Task<UpdateDownloadResult> DownloadAndVerifyAsync(
        AppSettings settings,
        UpdateCheckResult release,
        UpdateReleaseAsset targetAsset,
        string destinationDirectory,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var en = settings.IsEnglishUi;

        if (string.IsNullOrWhiteSpace(targetAsset.DownloadUrl))
        {
            return new UpdateDownloadResult(false, null, false,
                en ? "Download URL is empty." : "下载地址为空。");
        }

        HttpClient client;
        try
        {
            client = ProxyHttpClientFactory.Create(settings);
            client.Timeout = TimeSpan.FromMinutes(10);
        }
        catch (Exception ex)
        {
            return new UpdateDownloadResult(false, null, false, ex.Message);
        }

        Directory.CreateDirectory(destinationDirectory);
        var finalPath = Path.Combine(destinationDirectory, targetAsset.Name);
        var tempPath = Path.Combine(destinationDirectory, $"{targetAsset.Name}.{Guid.NewGuid():N}.downloading");

        using (client)
        {
            try
            {
                // 1. 先下载校验文件 SHA256SUMS.txt（若存在）
                string? expectedHash = null;
                var checksumAsset = release.Assets.FirstOrDefault(a =>
                    a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));

                if (checksumAsset is not null)
                {
                    try
                    {
                        using var sumReq = new HttpRequestMessage(HttpMethod.Get, checksumAsset.DownloadUrl);
                        sumReq.Headers.UserAgent.ParseAdd("AvayaTranslator/1.0");
                        using var sumResp = await client.SendAsync(sumReq, cancellationToken);
                        if (sumResp.IsSuccessStatusCode)
                        {
                            var sumText = await sumResp.Content.ReadAsStringAsync(cancellationToken);
                            expectedHash = ParseExpectedSha256(sumText, targetAsset.Name);
                        }
                    }
                    catch
                    {
                        // 校验文件拉取失败不阻塞后续流程，但会在结果中明确标记 ChecksumVerified = false
                    }
                }

                // 2. 流式下载安装包并边写边算 SHA256
                using var req = new HttpRequestMessage(HttpMethod.Get, targetAsset.DownloadUrl);
                req.Headers.UserAgent.ParseAdd("AvayaTranslator/1.0");
                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (!resp.IsSuccessStatusCode)
                {
                    return new UpdateDownloadResult(false, null, false,
                        en
                            ? $"Download failed (HTTP {(int)resp.StatusCode})."
                            : $"下载失败（HTTP {(int)resp.StatusCode}）。");
                }

                var totalBytes = resp.Content.Headers.ContentLength ?? (targetAsset.Size > 0 ? targetAsset.Size : -1);
                await using var netStream = await resp.Content.ReadAsStreamAsync(cancellationToken);
                using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

                await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    var buffer = new byte[81920];
                    long received = 0;

                    while (true)
                    {
                        var read = await netStream.ReadAsync(buffer, cancellationToken);
                        if (read == 0) break;

                        await fs.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        sha256.AppendData(buffer, 0, read);
                        received += read;

                        if (totalBytes > 0)
                        {
                            progress?.Report(Math.Clamp((double)received / totalBytes * 100.0, 0, 100));
                        }
                    }
                }

                var actualHash = Convert.ToHexString(sha256.GetHashAndReset());
                var verified = false;

                if (!string.IsNullOrEmpty(expectedHash))
                {
                    if (!actualHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                    {
                        TryDeleteFile(tempPath);
                        return new UpdateDownloadResult(false, null, false,
                            en
                                ? "SHA256 checksum verification failed! The downloaded file was removed for safety."
                                : "SHA256 完整性校验失败！为保证安全，已自动删除异常下载文件。");
                    }

                    verified = true;
                }

                // 若目标文件恰好同名占用，自动生成带序号文件名避免覆盖失败
                finalPath = ResolveWritablePath(finalPath);
                File.Move(tempPath, finalPath, overwrite: true);
                progress?.Report(100);

                var successMsg = verified
                    ? (en ? $"Downloaded and SHA256 verified: {Path.GetFileName(finalPath)}" : $"下载完成并通过 SHA256 校验：{Path.GetFileName(finalPath)}")
                    : (en ? $"Downloaded (no checksum file available): {Path.GetFileName(finalPath)}" : $"下载完成（该版本未提供校验文件）：{Path.GetFileName(finalPath)}");

                return new UpdateDownloadResult(true, finalPath, verified, successMsg);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                TryDeleteFile(tempPath);
                return new UpdateDownloadResult(false, null, false,
                    en ? "Download cancelled." : "下载已取消。");
            }
            catch (Exception ex)
            {
                TryDeleteFile(tempPath);
                return new UpdateDownloadResult(false, null, false,
                    en ? $"Download failed: {ex.Message}" : $"下载失败：{ex.Message}");
            }
        }
    }

    private static UpdateCheckResult ParseGitHubApiRelease(string json, string currentClean, string fallbackUrl, bool isEnglish)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch
        {
            return new UpdateCheckResult(false, false, currentClean, string.Empty, fallbackUrl, string.Empty, [],
                isEnglish ? "Received invalid release metadata." : "无法解析版本信息。");
        }

        var tag = root?["tag_name"]?.GetValue<string>()?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(tag))
        {
            return new UpdateCheckResult(false, false, currentClean, string.Empty, fallbackUrl, string.Empty, [],
                isEnglish ? "No published release found." : "暂未找到已发布版本。");
        }

        var htmlUrl = root?["html_url"]?.GetValue<string>() ?? fallbackUrl;
        var notes = root?["body"]?.GetValue<string>() ?? string.Empty;
        var assets = new List<UpdateReleaseAsset>();

        if (root?["assets"] is JsonArray arr)
        {
            foreach (var item in arr)
            {
                var name = item?["name"]?.GetValue<string>();
                var url = item?["browser_download_url"]?.GetValue<string>();
                var size = item?["size"]?.GetValue<long>() ?? 0;
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(url))
                {
                    assets.Add(new UpdateReleaseAsset(name, url, size));
                }
            }
        }

        var latestClean = NormalizeVersionDisplay(tag);
        var hasUpdate = IsNewerVersion(tag, currentClean);
        var msg = hasUpdate
            ? (isEnglish ? $"New version v{latestClean} is available (current: v{currentClean})." : $"发现新版本 v{latestClean}（当前版本 v{currentClean}）。")
            : (isEnglish ? $"You are up to date (v{currentClean})." : $"当前已是最新版本（v{currentClean}）。");

        return new UpdateCheckResult(true, hasUpdate, currentClean, latestClean, htmlUrl, notes, assets, msg);
    }

    private static async Task<UpdateCheckResult> CheckViaWebRedirectFallbackAsync(
        HttpClient client,
        string currentClean,
        string webLatestUrl,
        bool isEnglish,
        CancellationToken cancellationToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Head, webLatestUrl);
        req.Headers.UserAgent.ParseAdd($"AvayaTranslator/{currentClean}");

        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var finalUri = resp.RequestMessage?.RequestUri?.AbsoluteUri ?? string.Empty;

        const string marker = "/releases/tag/";
        var idx = finalUri.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return new UpdateCheckResult(false, false, currentClean, string.Empty, webLatestUrl, string.Empty, [],
                isEnglish ? "Unable to resolve latest release tag." : "无法解析最新版本号。");
        }

        var tag = finalUri[(idx + marker.Length)..].Trim().TrimEnd('/');
        var repoBase = finalUri[..idx];
        var latestClean = NormalizeVersionDisplay(tag);
        var hasUpdate = IsNewerVersion(tag, currentClean);

        var assets = new List<UpdateReleaseAsset>
        {
            new($"AvayaTranslator-{tag}-win-x64-lite.exe", $"{repoBase}/releases/download/{tag}/AvayaTranslator-{tag}-win-x64-lite.exe", 0),
            new($"AvayaTranslator-{tag}-win-x64-standalone.zip", $"{repoBase}/releases/download/{tag}/AvayaTranslator-{tag}-win-x64-standalone.zip", 0),
            new("SHA256SUMS.txt", $"{repoBase}/releases/download/{tag}/SHA256SUMS.txt", 0)
        };

        var msg = hasUpdate
            ? (isEnglish ? $"New version v{latestClean} is available (current: v{currentClean})." : $"发现新版本 v{latestClean}（当前版本 v{currentClean}）。")
            : (isEnglish ? $"You are up to date (v{currentClean})." : $"当前已是最新版本（v{currentClean}）。");

        return new UpdateCheckResult(true, hasUpdate, currentClean, latestClean, finalUri, string.Empty, assets, msg);
    }

    private static string ResolveWritablePath(string preferredPath)
    {
        if (!File.Exists(preferredPath))
        {
            return preferredPath;
        }

        try
        {
            using var probe = File.Open(preferredPath, FileMode.Open, FileAccess.Write, FileShare.None);
            return preferredPath;
        }
        catch
        {
            var dir = Path.GetDirectoryName(preferredPath) ?? string.Empty;
            var stem = Path.GetFileNameWithoutExtension(preferredPath);
            var ext = Path.GetExtension(preferredPath);
            for (var n = 1; n <= 99; n++)
            {
                var candidate = Path.Combine(dir, $"{stem} ({n}){ext}");
                if (!File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return Path.Combine(dir, $"{stem}-{DateTime.Now:HHmmss}{ext}");
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
        }
    }
}
