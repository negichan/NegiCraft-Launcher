using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.Core.Net;

public sealed record LauncherUpdateInfo(
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string ReleaseNotes,
    string? DownloadUrl,
    bool HasUpdate);

/// <summary>
/// Checks the latest release on GitHub Releases (<c>negichan/NegiCraft-Launcher</c>).
/// </summary>
public sealed class UpdateChecker
{
    public const string DefaultLatestReleaseUrl =
        "https://api.github.com/repos/negichan/NegiCraft-Launcher/releases/latest";

    private readonly HttpClient _http;
    private readonly string _apiUrl;

    public UpdateChecker(HttpClient? http = null, string? apiUrl = null)
    {
        _http = http ?? NclHttp.Shared;
        _apiUrl = string.IsNullOrWhiteSpace(apiUrl) ? DefaultLatestReleaseUrl : apiUrl.Trim();
    }

    public async Task<LauncherUpdateInfo> CheckAsync(string currentVersion, CancellationToken ct = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

        using var request = new HttpRequestMessage(HttpMethod.Get, _apiUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        using var response = await _http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"检查更新失败（HTTP {(int)response.StatusCode}）。");
        }

        var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var tag = GetString(root, "tag_name") ?? "";
        var releaseUrl = GetString(root, "html_url") ?? "";
        var notes = GetString(root, "body") ?? "";
        string? downloadUrl = null;

        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            var preferred = assets.EnumerateArray().FirstOrDefault(a =>
            {
                var name = GetString(a, "name") ?? "";
                return name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                       name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            });
            if (preferred.ValueKind == JsonValueKind.Object)
            {
                downloadUrl = GetString(preferred, "browser_download_url");
            }
        }

        var latestClean = NormaliseVersion(tag);
        var currentClean = NormaliseVersion(currentVersion);
        var hasUpdate = IsNewerVersion(currentClean, latestClean);

        return new LauncherUpdateInfo(currentVersion, latestClean, releaseUrl, notes, downloadUrl, hasUpdate);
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

    private static string? GetString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;
}
