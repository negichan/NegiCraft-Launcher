using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Localization;

namespace NegiCraftLauncher.Core.Net;

public sealed record LauncherUpdateInfo(
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string ReleaseNotes,
    string? DownloadUrl,
    bool HasUpdate,
    string? ExpectedSha256 = null,
    long? DownloadSize = null,
    string? AssetName = null,
    string? TagName = null);

/// <summary>
/// Checks and downloads the latest release from CNB (domestic mirror) with GitHub Releases + acceleration mirrors fallback.
/// </summary>
public sealed class UpdateChecker
{
    public const string GitHubRepoSlug = "negichan/NegiCraft-Launcher";
    public const string CnbRepoSlug = "negi_chan/NegiCraft-Launcher";

    public const string DefaultLatestReleaseUrl =
        "https://api.github.com/repos/" + GitHubRepoSlug + "/releases/latest";

    public const string DefaultCnbLatestReleaseUrl =
        "https://cnb.cool/" + CnbRepoSlug + "/-/releases/latest";

    /// <summary>
    /// GitHub Releases 加速镜像前缀（按实测可用性与速度排序，末尾 "" 代表直连）。
    /// 增删加速源只需维护这里。
    /// </summary>
    public static readonly string[] DownloadMirrors =
    {
        "https://gh-proxy.org/",
        "https://wget.la/",
        "https://hk.gh-proxy.com/",
        "https://edgeone.gh-proxy.com/",
        "https://gh-proxy.com/",
        "",
    };

    /// <summary>
    /// GitHub 版本检查 API 源（在 CNB 不可用时启用；优先直连 GitHub 权威接口以保证 SHA-256 digest 可信）。
    /// </summary>
    public static readonly string[] ApiMirrors =
    {
        "",
        "https://gh-proxy.org/",
        "https://wget.la/",
        "https://gh-proxy.com/",
        "https://hk.gh-proxy.com/",
        "https://edgeone.gh-proxy.com/",
    };

    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan IdleReadTimeout = TimeSpan.FromSeconds(20);

    private readonly HttpClient _http;
    private readonly string _apiUrl;
    private readonly bool _isCustomApiUrl;

    public UpdateChecker(HttpClient? http = null, string? apiUrl = null)
    {
        _http = http ?? NclHttp.Shared;
        _isCustomApiUrl = !string.IsNullOrWhiteSpace(apiUrl);
        _apiUrl = _isCustomApiUrl ? apiUrl!.Trim() : DefaultLatestReleaseUrl;
    }

    public async Task<LauncherUpdateInfo> CheckAsync(string currentVersion, CancellationToken ct = default)
    {
        if (_isCustomApiUrl)
            return await CheckFromGitHubApiAsync(_apiUrl, currentVersion, ct).ConfigureAwait(false);

        Exception? lastError = null;

        // 1. 优先尝试 CNB（国内直连高速、免登录、自带 SHA-256）
        try
        {
            return await CheckFromCnbAsync(currentVersion, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or TaskCanceledException or OperationCanceledException)
        {
            lastError = ex;
        }

        // 2. CNB 失败或尚未同步 Release 时，回退 GitHub API + 加速源
        foreach (var prefix in ApiMirrors)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await CheckFromGitHubApiAsync(prefix + _apiUrl, currentVersion, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or TaskCanceledException or OperationCanceledException)
            {
                lastError = ex;
            }
        }

        throw lastError ?? new HttpRequestException(string.Format(Loc.Current.Get("update.httpError"), 0));
    }

    private async Task<LauncherUpdateInfo> CheckFromCnbAsync(string currentVersion, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(HeaderTimeout);

        using var request = new HttpRequestMessage(HttpMethod.Get, DefaultCnbLatestReleaseUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.cnb.web+json"));

        using var response = await _http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(string.Format(Loc.Current.Get("update.httpError"), (int)response.StatusCode));

        var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var tagRef = GetString(root, "tag_ref") ?? "";
        var tag = tagRef.StartsWith("refs/tags/", StringComparison.Ordinal)
            ? tagRef["refs/tags/".Length..]
            : tagRef;
        if (string.IsNullOrWhiteSpace(tag))
            tag = GetString(root, "title") ?? "";
        if (string.IsNullOrWhiteSpace(tag))
            throw new JsonException("CNB release missing tag.");

        var releaseUrl = $"https://cnb.cool/{CnbRepoSlug}/-/releases/tag/{Uri.EscapeDataString(tag)}";
        var notes = GetString(root, "body") ?? "";
        string? downloadUrl = null;
        string? expectedSha256 = null;
        long? downloadSize = null;
        string? assetName = null;

        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            var preferred = PickPreferredAsset(assets);
            if (preferred.ValueKind == JsonValueKind.Object)
            {
                assetName = GetString(preferred, "name");
                var path = GetString(preferred, "path");
                if (!string.IsNullOrWhiteSpace(path))
                {
                    downloadUrl = path.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                        ? path
                        : "https://cnb.cool" + (path.StartsWith('/') ? path : "/" + path);
                }
                if (preferred.TryGetProperty("size_in_byte", out var sizeEl) && sizeEl.TryGetInt64(out var sz) && sz > 0)
                    downloadSize = sz;
                var hashAlgo = GetString(preferred, "hash_algo");
                var hashVal = GetString(preferred, "hash_value");
                if (string.Equals(hashAlgo, "sha256", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(hashVal))
                    expectedSha256 = hashVal.Trim().ToLowerInvariant();
            }
        }

        var latestClean = NormaliseVersion(tag);
        var currentClean = NormaliseVersion(currentVersion);
        var hasUpdate = IsNewerVersion(currentClean, latestClean);

        return new LauncherUpdateInfo(
            currentVersion, latestClean, releaseUrl, notes, downloadUrl, hasUpdate,
            expectedSha256, downloadSize, assetName, tag);
    }

    private async Task<LauncherUpdateInfo> CheckFromGitHubApiAsync(string url, string currentVersion, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(HeaderTimeout);

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        using var response = await _http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(string.Format(Loc.Current.Get("update.httpError"), (int)response.StatusCode));
        }

        var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var tag = GetString(root, "tag_name") ?? "";
        var releaseUrl = GetString(root, "html_url") ?? "";
        var notes = GetString(root, "body") ?? "";
        string? downloadUrl = null;
        string? expectedSha256 = null;
        long? downloadSize = null;
        string? assetName = null;

        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            var preferred = PickPreferredAsset(assets);
            if (preferred.ValueKind == JsonValueKind.Object)
            {
                assetName = GetString(preferred, "name");
                downloadUrl = GetString(preferred, "browser_download_url");
                if (preferred.TryGetProperty("size", out var sizeEl) && sizeEl.TryGetInt64(out var sz) && sz > 0)
                    downloadSize = sz;
                var digest = GetString(preferred, "digest");
                if (digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    expectedSha256 = digest["sha256:".Length..].Trim().ToLowerInvariant();
            }
        }

        var latestClean = NormaliseVersion(tag);
        var currentClean = NormaliseVersion(currentVersion);
        var hasUpdate = IsNewerVersion(currentClean, latestClean);

        return new LauncherUpdateInfo(
            currentVersion, latestClean, releaseUrl, notes, downloadUrl, hasUpdate,
            expectedSha256, downloadSize, assetName, string.IsNullOrWhiteSpace(tag) ? null : tag);
    }

    private static JsonElement PickPreferredAsset(JsonElement assets)
    {
        var list = assets.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.Object).ToList();
        var preferred = list.FirstOrDefault(a => (GetString(a, "name") ?? "").EndsWith("-win-x64.exe", StringComparison.OrdinalIgnoreCase));
        if (preferred.ValueKind != JsonValueKind.Object)
            preferred = list.FirstOrDefault(a => (GetString(a, "name") ?? "").EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        if (preferred.ValueKind != JsonValueKind.Object)
            preferred = list.FirstOrDefault(a => (GetString(a, "name") ?? "").EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        return preferred;
    }

    public async Task DownloadAsync(
        LauncherUpdateInfo info,
        string destinationPath,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(info.DownloadUrl))
            throw new InvalidOperationException(Loc.Current.Get("update.noAsset"));

        var candidates = BuildDownloadCandidates(info);
        Exception? lastError = null;

        foreach (var url in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await DownloadFromUrlAsync(url, info, destinationPath, progress, ct).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or TaskCanceledException or OperationCanceledException)
            {
                lastError = ex;
            }
        }

        throw lastError ?? new IOException(Loc.Current.Get("update.noAsset"));
    }

    private static string[] BuildDownloadCandidates(LauncherUpdateInfo info)
    {
        var list = new System.Collections.Generic.List<string>();
        var tag = info.TagName;
        var asset = info.AssetName;
        var originalUrl = info.DownloadUrl!;

        void AddUnique(string url)
        {
            if (!string.IsNullOrWhiteSpace(url) && !list.Contains(url, StringComparer.OrdinalIgnoreCase))
                list.Add(url);
        }

        // 1. CNB 国内直连优先
        if (originalUrl.StartsWith("https://cnb.cool/", StringComparison.OrdinalIgnoreCase))
        {
            AddUnique(originalUrl);
        }
        else if (!string.IsNullOrWhiteSpace(tag) && !string.IsNullOrWhiteSpace(asset))
        {
            AddUnique($"https://cnb.cool/{CnbRepoSlug}/-/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(asset)}");
        }

        // 2. GitHub Releases 加速镜像 + 直连兜底
        string? ghUrl = null;
        if (originalUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) ||
            originalUrl.StartsWith("https://objects.githubusercontent.com/", StringComparison.OrdinalIgnoreCase))
        {
            ghUrl = originalUrl;
        }
        else if (!string.IsNullOrWhiteSpace(tag) && !string.IsNullOrWhiteSpace(asset))
        {
            ghUrl = $"https://github.com/{GitHubRepoSlug}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(asset)}";
        }

        if (ghUrl is not null)
        {
            foreach (var prefix in DownloadMirrors)
                AddUnique(prefix + ghUrl);
        }
        else
        {
            AddUnique(originalUrl);
        }

        return list.ToArray();
    }

    private async Task DownloadFromUrlAsync(
        string url,
        LauncherUpdateInfo info,
        string destinationPath,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tempPath = destinationPath + ".partial";

        try
        {
            using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            headerCts.CancelAfter(HeaderTimeout);

            using var response = await _http
                .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, headerCts.Token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength ?? info.DownloadSize ?? -1L;
            await using (var input = await response.Content.ReadAsStreamAsync(headerCts.Token).ConfigureAwait(false))
            await using (var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                long received = 0;
                var lastPercent = -1.0;
                while (true)
                {
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    readCts.CancelAfter(IdleReadTimeout);
                    var read = await input.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
                    if (read <= 0) break;

                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    received += read;
                    if (totalBytes > 0)
                    {
                        var percent = Math.Clamp(received / (double)totalBytes * 100.0, 0, 100.0);
                        if (percent - lastPercent >= 0.5)
                        {
                            lastPercent = percent;
                            progress?.Report(percent);
                        }
                    }
                }

                if (totalBytes > 0 && received < totalBytes)
                    throw new IOException(string.Format(Loc.Current.Get("update.incomplete"), received, totalBytes));
            }

            if (!string.IsNullOrWhiteSpace(info.ExpectedSha256))
            {
                await using var verifyStream = File.OpenRead(tempPath);
                var actual = Convert.ToHexString(await SHA256.HashDataAsync(verifyStream, ct).ConfigureAwait(false))
                    .ToLowerInvariant();
                if (!string.Equals(actual, info.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(Loc.Current.Get("update.hashMismatch"));
            }

            File.Move(tempPath, destinationPath, overwrite: true);
            progress?.Report(100);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    public static bool IsNewerVersion(string current, string latest)
    {
        if (Version.TryParse(NormaliseVersion(current), out var cur) &&
            Version.TryParse(NormaliseVersion(latest), out var lat))
        {
            return lat > cur;
        }

        return false;
    }

    public static string NormaliseVersion(string raw)
    {
        var s = raw.Trim().TrimStart('v', 'V');
        var dash = s.IndexOf('-');
        if (dash >= 0) s = s[..dash];
        var parts = s.Split('.');
        return parts.Length == 2 ? s + ".0" : s;
    }

    /// <summary>
    /// Extracts only the concise user-facing highlights from GitHub/CNB release notes.
    /// Priority: explicit <c>&lt;!-- ncl-notes:start --&gt;...&lt;!-- ncl-notes:end --&gt;</c> block,
    /// otherwise a recognized heading (<c>更新内容</c>/<c>更新日志</c>/<c>Highlights</c>/<c>What's Changed</c>/<c>Changelog</c>),
    /// always stripping Checksum tables and Full Changelog links.
    /// </summary>
    public static string ExtractReleaseHighlights(string? rawNotes, int maxChars = 800)
    {
        if (string.IsNullOrWhiteSpace(rawNotes)) return "";

        var text = rawNotes.Replace("\r\n", "\n").Trim();

        const string startMarker = "<!-- ncl-notes:start -->";
        const string endMarker = "<!-- ncl-notes:end -->";
        var startIdx = text.IndexOf(startMarker, StringComparison.OrdinalIgnoreCase);
        if (startIdx >= 0)
        {
            var bodyStart = startIdx + startMarker.Length;
            var endIdx = text.IndexOf(endMarker, bodyStart, StringComparison.OrdinalIgnoreCase);
            var block = endIdx >= 0 ? text[bodyStart..endIdx] : text[bodyStart..];
            return TrimHighlights(block, maxChars);
        }

        string[] targetHeadings = { "更新内容", "更新日志", "highlights", "what's changed", "changelog" };
        var lines = text.Split('\n');
        var capturing = false;
        var captureLevel = 0;
        var selected = new System.Collections.Generic.List<string>();

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();
            if (trimmed.StartsWith('#'))
            {
                var level = 0;
                while (level < trimmed.Length && trimmed[level] == '#') level++;
                var headingText = trimmed[level..].Trim().TrimEnd(':', '：').ToLowerInvariant();

                if (capturing && level <= captureLevel) break;
                if (!capturing && targetHeadings.Any(h => headingText == h || headingText.StartsWith(h + " ", StringComparison.Ordinal)))
                {
                    capturing = true;
                    captureLevel = level;
                    continue;
                }
            }

            if (!capturing) continue;
            if (trimmed.StartsWith("### Checksum", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("**Full Changelog**", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            selected.Add(rawLine);
        }

        return capturing ? TrimHighlights(string.Join('\n', selected), maxChars) : "";
    }

    private static string TrimHighlights(string block, int maxChars)
    {
        var cleaned = block.Trim();
        if (cleaned.Length == 0) return "";
        if (maxChars > 0 && cleaned.Length > maxChars)
        {
            cleaned = cleaned[..maxChars].TrimEnd() + "…";
        }
        return cleaned;
    }

    private static string? GetString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;
}
