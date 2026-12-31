using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.Core.CurseForge;

/// <summary>
/// Client for the official CurseForge API v1 (<c>https://api.curseforge.com/v1</c>).
/// Requires an API key supplied via the <c>CURSEFORGE_API_KEY</c> environment variable
/// (runtime or compile-time).
/// </summary>
public sealed class CurseForgeClient
{
    public const int MinecraftGameId = 432;
    public const int ClassIdMods = 6;
    public const int ClassIdModpacks = 4471;
    public const int ClassIdResourcePacks = 12;
    public const int ClassIdShaders = 6552;
    public const int ClassIdDataPacks = 6945;

    private const string ApiRoot = "https://api.curseforge.com/v1";

    private readonly HttpClient _http;
    private readonly string _apiKey;

    public CurseForgeClient(HttpClient? http = null, string? apiKey = null)
    {
        _http = http ?? NclHttp.Shared;
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? CurseForgeConfig.ResolveApiKey() : apiKey.Trim();
    }

    public bool HasApiKey => !string.IsNullOrEmpty(_apiKey);

    public async Task<CurseForgeSearchPage> SearchAsync(
        int classId,
        string? query = null,
        int limit = 20,
        int offset = 0,
        string? gameVersion = null,
        string? loader = null,
        string sort = "downloads",
        CancellationToken ct = default)
    {
        RequireApiKey();

        var safeLimit = Math.Clamp(limit, 1, 50);
        var safeOffset = Math.Max(0, offset);
        var sortField = sort switch
        {
            "follows" => 2, // Popularity
            "modified" or "updated" => 3, // LastUpdated
            "relevance" => 1, // Featured
            _ => 6, // TotalDownloads
        };

        var url = ApiRoot + "/mods/search"
                  + "?gameId=" + MinecraftGameId.ToString(CultureInfo.InvariantCulture)
                  + "&classId=" + classId.ToString(CultureInfo.InvariantCulture)
                  + "&pageSize=" + safeLimit.ToString(CultureInfo.InvariantCulture)
                  + "&index=" + safeOffset.ToString(CultureInfo.InvariantCulture)
                  + "&sortField=" + sortField.ToString(CultureInfo.InvariantCulture)
                  + "&sortOrder=desc";

        if (!string.IsNullOrWhiteSpace(query))
            url += "&searchFilter=" + Uri.EscapeDataString(query.Trim());
        if (!string.IsNullOrWhiteSpace(gameVersion))
            url += "&gameVersion=" + Uri.EscapeDataString(gameVersion.Trim());
        if (MapModLoaderType(loader) is { } modLoaderType)
            url += "&modLoaderType=" + modLoaderType.ToString(CultureInfo.InvariantCulture);

        using var doc = await GetJsonAsync(url, ct).ConfigureAwait(false);
        var root = doc.RootElement;
        var projects = new List<CurseForgeProject>();

        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in data.EnumerateArray())
            {
                projects.Add(ParseProject(item));
            }
        }

        var total = 0;
        if (root.TryGetProperty("pagination", out var pagination) &&
            pagination.TryGetProperty("totalCount", out var totalProp) &&
            totalProp.TryGetInt32(out var totalCount))
        {
            total = totalCount;
        }

        return new CurseForgeSearchPage(projects, total);
    }

    public async Task<CurseForgeProject?> GetProjectAsync(int modId, CancellationToken ct = default)
    {
        RequireApiKey();
        using var doc = await GetJsonAsync($"{ApiRoot}/mods/{modId}", ct).ConfigureAwait(false);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return null;
        return ParseProject(data);
    }

    public async Task<IReadOnlyList<CurseForgeFileInfo>> GetFilesAsync(
        int modId,
        string? gameVersion = null,
        string? loader = null,
        CancellationToken ct = default)
    {
        RequireApiKey();
        var url = $"{ApiRoot}/mods/{modId}/files?pageSize=50";
        if (!string.IsNullOrWhiteSpace(gameVersion))
            url += "&gameVersion=" + Uri.EscapeDataString(gameVersion.Trim());
        if (MapModLoaderType(loader) is { } modLoaderType)
            url += "&modLoaderType=" + modLoaderType.ToString(CultureInfo.InvariantCulture);

        using var doc = await GetJsonAsync(url, ct).ConfigureAwait(false);
        var list = new List<CurseForgeFileInfo>();
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var item in data.EnumerateArray())
        {
            var id = GetInt(item, "id");
            var fileName = GetString(item, "fileName") ?? "";
            if (id <= 0 || fileName.Length == 0) continue;

            var versions = new List<string>();
            if (item.TryGetProperty("gameVersions", out var gv) && gv.ValueKind == JsonValueKind.Array)
            {
                foreach (var v in gv.EnumerateArray())
                {
                    if (v.ValueKind == JsonValueKind.String && v.GetString() is { } s) versions.Add(s);
                }
            }

            list.Add(new CurseForgeFileInfo(
                id,
                GetInt(item, "modId"),
                GetString(item, "displayName") ?? fileName,
                fileName,
                GetLong(item, "fileLength"),
                GetString(item, "downloadUrl"),
                GetDate(item, "fileDate"),
                GetInt(item, "releaseType"),
                versions,
                GetLong(item, "downloadCount")));
        }

        return list
            .OrderByDescending(f => f.FileDate ?? DateTimeOffset.MinValue)
            .ToList();
    }

    public static int ClassIdForCategory(string category) => category switch
    {
        "pack" => ClassIdModpacks,
        "rp" => ClassIdResourcePacks,
        "shader" => ClassIdShaders,
        "datapack" => ClassIdDataPacks,
        _ => ClassIdMods,
    };

    public static int? MapModLoaderType(string? loader) => loader?.Trim().ToLowerInvariant() switch
    {
        "forge" => 1,
        "fabric" => 4,
        "quilt" => 5,
        "neoforge" => 6,
        _ => null,
    };

    private void RequireApiKey()
    {
        if (!HasApiKey)
        {
            throw new InvalidOperationException($"未配置 CurseForge API Key，请设置环境变量 {CurseForgeConfig.EnvVarName}。");
        }
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

        Exception? lastError = null;
        foreach (var candidateUrl in NegiCraftLauncher.Core.Net.McimMirror.CurseForgeApiCandidates(url))
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, candidateUrl);
                request.Headers.Add("x-api-key", _apiKey);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                using var response = await _http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    lastError = new HttpRequestException($"CurseForge API 请求失败（HTTP {(int)response.StatusCode}）。");
                    continue;
                }

                var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                return JsonDocument.Parse(body);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                lastError = ex;
            }
        }

        throw lastError ?? new HttpRequestException("CurseForge API 请求失败。");
    }

    private static CurseForgeProject ParseProject(JsonElement item)
    {
        var authors = new List<string>();
        if (item.TryGetProperty("authors", out var authorArr) && authorArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in authorArr.EnumerateArray())
            {
                if (GetString(a, "name") is { } n && !string.IsNullOrWhiteSpace(n)) authors.Add(n);
            }
        }

        var categories = new List<string>();
        if (item.TryGetProperty("categories", out var catArr) && catArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in catArr.EnumerateArray())
            {
                if (GetString(c, "name") is { } n && !string.IsNullOrWhiteSpace(n)) categories.Add(n);
            }
        }

        var versions = new List<string>();
        if (item.TryGetProperty("latestFilesIndexes", out var idxArr) && idxArr.ValueKind == JsonValueKind.Array)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenLoaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var idx in idxArr.EnumerateArray())
            {
                if (GetString(idx, "gameVersion") is { } gv && seen.Add(gv)) versions.Add(gv);
                var loaderSlug = GetInt(idx, "modLoader") switch
                {
                    1 => "forge",
                    4 => "fabric",
                    5 => "quilt",
                    6 => "neoforge",
                    _ => null,
                };
                if (loaderSlug is not null && seenLoaders.Add(loaderSlug))
                    categories.Add(loaderSlug);
            }
        }

        string? iconUrl = null;
        if (item.TryGetProperty("logo", out var logo) && logo.ValueKind == JsonValueKind.Object)
        {
            iconUrl = GetString(logo, "thumbnailUrl") ?? GetString(logo, "url");
        }

        string? websiteUrl = null;
        if (item.TryGetProperty("links", out var links) && links.ValueKind == JsonValueKind.Object)
        {
            websiteUrl = GetString(links, "websiteUrl");
        }

        return new CurseForgeProject(
            GetInt(item, "id"),
            GetString(item, "slug") ?? "",
            GetString(item, "name") ?? "",
            GetString(item, "summary") ?? "",
            GetLong(item, "downloadCount"),
            GetInt(item, "classId"),
            string.Join(", ", authors),
            iconUrl,
            websiteUrl,
            categories,
            versions,
            GetDate(item, "dateModified"));
    }

    private static string? GetString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;

    private static int GetInt(JsonElement el, string name) =>
        el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var v) ? v : 0;

    private static long GetLong(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Number) return 0;
        if (prop.TryGetInt64(out var v)) return v;
        return prop.TryGetDouble(out var d) ? (long)Math.Round(d) : 0;
    }

    private static DateTimeOffset? GetDate(JsonElement el, string name) =>
        GetString(el, name) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
            ? dt
            : null;
}
