using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.Core.Modrinth;

/// <summary>
/// Read-only access to the Modrinth v2 API, which needs no key. Covers project search, full
/// project details, version lists/lookup, and single-version lookup across mods, modpacks,
/// resource packs, and shaders.
/// </summary>
public sealed class ModrinthClient
{
    private const string ApiRoot = "https://api.modrinth.com/v2";

    private readonly HttpClient _http;

    public ModrinthClient(HttpClient? http = null) => _http = http ?? NclHttp.Shared;

    /// <summary>Modrinth's project_type values that map onto the resources page tabs.</summary>
    public const string ProjectTypeMod = "mod";
    public const string ProjectTypeModpack = "modpack";
    public const string ProjectTypeResourcePack = "resourcepack";
    public const string ProjectTypeShader = "shader";
    public const string ProjectTypeDatapack = "datapack";

    public async Task<ModrinthSearchPage> SearchAsync(
        string projectType,
        string? query = null,
        int limit = 20,
        int offset = 0,
        string? gameVersion = null,
        string? loader = null,
        string? category = null,
        string sort = "downloads",
        CancellationToken ct = default)
    {
        var facets = new List<string> { SerializeSingleFacet("project_type:" + projectType.Trim()) };
        if (!string.IsNullOrWhiteSpace(gameVersion))
            facets.Add(SerializeSingleFacet("versions:" + gameVersion.Trim()));
        if (!string.IsNullOrWhiteSpace(loader))
            facets.Add(SerializeSingleFacet("categories:" + loader.Trim().ToLowerInvariant()));
        if (!string.IsNullOrWhiteSpace(category))
            facets.Add(SerializeSingleFacet("categories:" + category.Trim().ToLowerInvariant()));

        var index = sort switch
        {
            "follows" => "follows",
            "modified" or "updated" => "updated",
            "relevance" => "relevance",
            _ => "downloads",
        };

        var safeLimit = Math.Clamp(limit, 1, 100);
        var safeOffset = Math.Max(0, offset);

        var url = ApiRoot + "/search?"
                  + "limit=" + safeLimit.ToString(CultureInfo.InvariantCulture)
                  + "&offset=" + safeOffset.ToString(CultureInfo.InvariantCulture)
                  + "&index=" + index
                  + "&facets=" + Uri.EscapeDataString("[" + string.Join(",", facets) + "]");

        if (!string.IsNullOrWhiteSpace(query))
        {
            url += "&query=" + Uri.EscapeDataString(query.Trim());
        }

        var json = await HttpText.FetchAsync(_http, McimMirror.ModrinthApiCandidates(url), ct).ConfigureAwait(false);
        var page = JsonSerializer.Deserialize<SearchPage>(json, NclJson.Options);
        if (page is null) return new ModrinthSearchPage(Array.Empty<ModrinthProject>(), 0);

        var hits = page.Hits.Select(h => new ModrinthProject(
                h.ProjectId,
                h.Title,
                h.Description ?? "",
                h.Downloads,
                h.ProjectType,
                h.Author ?? "",
                h.IconUrl,
                string.IsNullOrWhiteSpace(h.FeaturedGallery)
                    ? h.Gallery?.FirstOrDefault(u => !string.IsNullOrWhiteSpace(u))
                    : h.FeaturedGallery,
                h.Categories ?? new List<string>(),
                h.DisplayCategories ?? new List<string>(),
                h.Versions ?? new List<string>(),
                h.Follows,
                h.DateModified))
            .ToList();

        return new ModrinthSearchPage(hits, page.TotalHits);
    }

    /// <summary>
    /// Full metadata for a project (markdown body, gallery, links, license, client/server support),
    /// or null when Modrinth returns 404.
    /// </summary>
    public async Task<ModrinthProjectDetail?> GetProjectAsync(
        string projectIdOrSlug,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(projectIdOrSlug))
            throw new ArgumentException("项目 ID 或 slug 不能为空。", nameof(projectIdOrSlug));

        var url = ApiRoot + "/project/" + Uri.EscapeDataString(projectIdOrSlug.Trim());
        var json = await FetchOptionalAsync(url, ct).ConfigureAwait(false);
        if (json is null) return null;

        var entry = JsonSerializer.Deserialize<ProjectEntry>(json, NclJson.Options);
        if (entry is null) return null;

        var license = entry.License is { } lic &&
                      (!string.IsNullOrWhiteSpace(lic.Id) ||
                       !string.IsNullOrWhiteSpace(lic.Name) ||
                       !string.IsNullOrWhiteSpace(lic.Url))
            ? new ModrinthLicense(lic.Id, lic.Name, lic.Url)
            : null;

        var gallery = (entry.Gallery ?? new List<GalleryEntry>())
            .Where(g => !string.IsNullOrWhiteSpace(g.Url))
            .OrderByDescending(g => g.Featured)
            .ThenBy(g => g.Ordering)
            .Select(g => new ModrinthGalleryImage(
                g.Url,
                g.Featured,
                g.Title,
                g.Description,
                g.Created,
                g.Ordering,
                g.RawUrl))
            .ToList();

        return new ModrinthProjectDetail(
            entry.Id,
            entry.Slug ?? "",
            entry.ProjectType ?? "",
            entry.Title ?? "",
            entry.Description ?? "",
            entry.Body ?? "",
            entry.Categories ?? (IReadOnlyList<string>)Array.Empty<string>(),
            entry.Loaders ?? (IReadOnlyList<string>)Array.Empty<string>(),
            entry.GameVersions ?? (IReadOnlyList<string>)Array.Empty<string>(),
            entry.ClientSide ?? "",
            entry.ServerSide ?? "",
            entry.Downloads,
            entry.Followers,
            entry.Updated,
            entry.Published,
            entry.IconUrl,
            license,
            entry.SourceUrl,
            entry.IssuesUrl,
            entry.WikiUrl,
            entry.DiscordUrl,
            gallery,
            entry.AdditionalCategories ?? (IReadOnlyList<string>)Array.Empty<string>(),
            entry.Status);
    }

    /// <summary>
    /// All published versions matching the optional game version and loader filters, newest first.
    /// Returns an empty list when Modrinth returns 404 or no versions ship files.
    /// </summary>
    public async Task<IReadOnlyList<ModrinthVersion>> ListVersionsAsync(
        string projectIdOrSlug,
        string? gameVersion = null,
        string? loader = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(projectIdOrSlug))
            throw new ArgumentException("项目 ID 或 slug 不能为空。", nameof(projectIdOrSlug));

        var url = ApiRoot + "/project/" + Uri.EscapeDataString(projectIdOrSlug.Trim()) + "/version";

        var filters = new List<string>();
        if (!string.IsNullOrWhiteSpace(gameVersion))
        {
            filters.Add("game_versions=" + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { gameVersion.Trim() })));
        }

        if (!string.IsNullOrWhiteSpace(loader))
        {
            filters.Add("loaders=" + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { loader.Trim().ToLowerInvariant() })));
        }

        if (filters.Count > 0) url += "?" + string.Join("&", filters);

        var json = await FetchOptionalAsync(url, ct).ConfigureAwait(false);
        if (json is null) return Array.Empty<ModrinthVersion>();

        var entries = JsonSerializer.Deserialize<List<VersionEntry>>(json, NclJson.Options);
        if (entries is null || entries.Count == 0) return Array.Empty<ModrinthVersion>();

        var result = new List<ModrinthVersion>(entries.Count);
        foreach (var entry in entries)
        {
            var mapped = MapVersion(entry);
            if (mapped is not null) result.Add(mapped);
        }

        return result
            .OrderByDescending(v => v.DatePublished ?? DateTimeOffset.MinValue)
            .ToList();
    }

    /// <summary>
    /// Look up one specific published version by ID, or null when Modrinth returns 404 or the
    /// version has no files.
    /// </summary>
    public async Task<ModrinthVersion?> GetVersionAsync(
        string versionId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(versionId))
            throw new ArgumentException("版本 ID 不能为空。", nameof(versionId));

        var url = ApiRoot + "/version/" + Uri.EscapeDataString(versionId.Trim());
        var json = await FetchOptionalAsync(url, ct).ConfigureAwait(false);
        if (json is null) return null;

        var entry = JsonSerializer.Deserialize<VersionEntry>(json, NclJson.Options);
        return entry is null ? null : MapVersion(entry);
    }

    /// <summary>
    /// The newest published file that runs on the given game version and loader, or null when the
    /// project has nothing compatible.
    /// </summary>
    public async Task<ModrinthVersion?> FindVersionAsync(
        string projectId,
        string? gameVersion = null,
        string? loader = null,
        CancellationToken ct = default)
    {
        var versions = await ListVersionsAsync(projectId, gameVersion, loader, ct).ConfigureAwait(false);
        return versions.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v.Url));
    }

    /// <summary>
    /// Batch-resolves local file hashes (SHA-1) against Modrinth's <c>POST /v2/version_files</c>
    /// endpoint. Keys in the returned dictionary are lowercase hex hashes matching the input.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, ModrinthVersion>> GetVersionsByHashesAsync(
        IReadOnlyCollection<string> sha1Hashes,
        CancellationToken ct = default)
    {
        var unique = sha1Hashes
            .Where(h => !string.IsNullOrWhiteSpace(h))
            .Select(h => h.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var result = new Dictionary<string, ModrinthVersion>(StringComparer.OrdinalIgnoreCase);
        if (unique.Count == 0) return result;

        const int batchSize = 100;
        for (var i = 0; i < unique.Count; i += batchSize)
        {
            ct.ThrowIfCancellationRequested();
            var chunk = unique.Skip(i).Take(batchSize).ToArray();
            var bodyJson = JsonSerializer.Serialize(new
            {
                hashes = chunk,
                algorithm = "sha1",
            });

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

            HttpResponseMessage? response = null;
            foreach (var candidateUrl in McimMirror.ModrinthApiCandidates(ApiRoot + "/version_files"))
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, candidateUrl)
                    {
                        Content = new StringContent(bodyJson, System.Text.Encoding.UTF8, "application/json"),
                    };
                    var candidateResp = await _http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
                    if (candidateResp.IsSuccessStatusCode)
                    {
                        response = candidateResp;
                        break;
                    }
                    candidateResp.Dispose();
                }
                catch when (!timeoutCts.IsCancellationRequested) { }
            }
            if (response is null) continue;
            using (response)
            {
                var json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                var map = JsonSerializer.Deserialize<Dictionary<string, VersionEntry>>(json, NclJson.Options);
                if (map is null) continue;

                foreach (var (hash, entry) in map)
                {
                    var mapped = MapVersion(entry);
                    if (mapped is not null)
                    {
                        result[hash.ToLowerInvariant()] = mapped;
                    }
                }
            }
        }

        return result;
    }

    private async Task<string?> FetchOptionalAsync(string url, CancellationToken ct)
    {
        try
        {
            return await HttpText.FetchAsync(_http, McimMirror.ModrinthApiCandidates(url), ct).ConfigureAwait(false);
        }
        catch (IOException ex) when (ex.InnerException is HttpRequestException { StatusCode: HttpStatusCode.NotFound })
        {
            return null;
        }
    }

    private static string SerializeSingleFacet(string facet) =>
        JsonSerializer.Serialize(new[] { facet });

    private static ModrinthVersion? MapVersion(VersionEntry entry)
    {
        if (entry.Files is null || entry.Files.Count == 0) return null;

        var primary = entry.Files.FirstOrDefault(f => f.Primary)
                      ?? entry.Files.FirstOrDefault(f => f.Filename.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase))
                      ?? entry.Files[0];

        var files = entry.Files.Select(f => new ModrinthVersionFile(
                f.Url,
                f.Filename,
                f.Primary,
                f.Size,
                f.Hashes?.Sha1 ?? f.Sha1,
                f.Hashes?.Sha512 ?? f.Sha512))
            .ToList();

        var deps = (entry.Dependencies ?? new List<DependencyEntry>())
            .Select(d => new ModrinthDependency(
                string.IsNullOrWhiteSpace(d.VersionId) ? null : d.VersionId,
                string.IsNullOrWhiteSpace(d.ProjectId) ? null : d.ProjectId,
                d.DependencyType ?? "",
                string.IsNullOrWhiteSpace(d.FileName) ? null : d.FileName))
            .ToList();

        var primarySha1 = primary.Hashes?.Sha1 ?? primary.Sha1;
        var primarySha512 = primary.Hashes?.Sha512 ?? primary.Sha512;

        return new ModrinthVersion(
            entry.Id,
            string.IsNullOrWhiteSpace(entry.Name) ? entry.VersionNumber ?? entry.Id : entry.Name,
            primary.Url,
            primary.Filename,
            primarySha1,
            primary.Size,
            string.IsNullOrWhiteSpace(entry.ProjectId) ? null : entry.ProjectId,
            entry.VersionNumber ?? "",
            string.IsNullOrWhiteSpace(entry.VersionType) ? "release" : entry.VersionType,
            entry.Changelog,
            entry.DatePublished,
            entry.Downloads,
            entry.GameVersions ?? (IReadOnlyList<string>)Array.Empty<string>(),
            entry.Loaders ?? (IReadOnlyList<string>)Array.Empty<string>(),
            files,
            deps,
            primarySha512);
    }

    private sealed class SearchPage
    {
        [JsonPropertyName("hits")]
        public List<SearchHit> Hits { get; set; } = new();

        [JsonPropertyName("total_hits")]
        public int TotalHits { get; set; }
    }

    private sealed class SearchHit
    {
        [JsonPropertyName("project_id")]
        public string ProjectId { get; set; } = "";

        [JsonPropertyName("title")]
        public string Title { get; set; } = "";

        [JsonPropertyName("author")]
        public string? Author { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonPropertyName("downloads")]
        public int Downloads { get; set; }

        [JsonPropertyName("follows")]
        public int Follows { get; set; }

        [JsonPropertyName("project_type")]
        public string ProjectType { get; set; } = "";

        [JsonPropertyName("icon_url")]
        public string? IconUrl { get; set; }

        [JsonPropertyName("featured_gallery")]
        public string? FeaturedGallery { get; set; }

        [JsonPropertyName("gallery")]
        public List<string>? Gallery { get; set; }

        [JsonPropertyName("categories")]
        public List<string>? Categories { get; set; }

        [JsonPropertyName("display_categories")]
        public List<string>? DisplayCategories { get; set; }

        [JsonPropertyName("versions")]
        public List<string>? Versions { get; set; }

        [JsonPropertyName("date_modified")]
        public DateTimeOffset? DateModified { get; set; }
    }

    private sealed class ProjectEntry
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = "";

        [JsonPropertyName("slug")]
        public string? Slug { get; set; }

        [JsonPropertyName("project_type")]
        public string? ProjectType { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonPropertyName("body")]
        public string? Body { get; set; }

        [JsonPropertyName("categories")]
        public List<string>? Categories { get; set; }

        [JsonPropertyName("additional_categories")]
        public List<string>? AdditionalCategories { get; set; }

        [JsonPropertyName("loaders")]
        public List<string>? Loaders { get; set; }

        [JsonPropertyName("game_versions")]
        public List<string>? GameVersions { get; set; }

        [JsonPropertyName("client_side")]
        public string? ClientSide { get; set; }

        [JsonPropertyName("server_side")]
        public string? ServerSide { get; set; }

        [JsonPropertyName("downloads")]
        public long Downloads { get; set; }

        [JsonPropertyName("followers")]
        public long Followers { get; set; }

        [JsonPropertyName("updated")]
        public DateTimeOffset? Updated { get; set; }

        [JsonPropertyName("published")]
        public DateTimeOffset? Published { get; set; }

        [JsonPropertyName("icon_url")]
        public string? IconUrl { get; set; }

        [JsonPropertyName("license")]
        public LicenseEntry? License { get; set; }

        [JsonPropertyName("source_url")]
        public string? SourceUrl { get; set; }

        [JsonPropertyName("issues_url")]
        public string? IssuesUrl { get; set; }

        [JsonPropertyName("wiki_url")]
        public string? WikiUrl { get; set; }

        [JsonPropertyName("discord_url")]
        public string? DiscordUrl { get; set; }

        [JsonPropertyName("gallery")]
        public List<GalleryEntry>? Gallery { get; set; }

        [JsonPropertyName("status")]
        public string? Status { get; set; }
    }

    private sealed class LicenseEntry
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("url")]
        public string? Url { get; set; }
    }

    private sealed class GalleryEntry
    {
        [JsonPropertyName("url")]
        public string Url { get; set; } = "";

        [JsonPropertyName("raw_url")]
        public string? RawUrl { get; set; }

        [JsonPropertyName("featured")]
        public bool Featured { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonPropertyName("created")]
        public DateTimeOffset? Created { get; set; }

        [JsonPropertyName("ordering")]
        public int Ordering { get; set; }
    }

    private sealed class VersionEntry
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = "";

        [JsonPropertyName("project_id")]
        public string? ProjectId { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("version_number")]
        public string? VersionNumber { get; set; }

        [JsonPropertyName("version_type")]
        public string? VersionType { get; set; }

        [JsonPropertyName("changelog")]
        public string? Changelog { get; set; }

        [JsonPropertyName("date_published")]
        public DateTimeOffset? DatePublished { get; set; }

        [JsonPropertyName("downloads")]
        public long Downloads { get; set; }

        [JsonPropertyName("game_versions")]
        public List<string>? GameVersions { get; set; }

        [JsonPropertyName("loaders")]
        public List<string>? Loaders { get; set; }

        [JsonPropertyName("files")]
        public List<FileEntry> Files { get; set; } = new();

        [JsonPropertyName("dependencies")]
        public List<DependencyEntry>? Dependencies { get; set; }
    }

    private sealed class FileEntry
    {
        [JsonPropertyName("url")]
        public string Url { get; set; } = "";

        [JsonPropertyName("filename")]
        public string Filename { get; set; } = "";

        [JsonPropertyName("hashes")]
        public FileHashes? Hashes { get; set; }

        [JsonPropertyName("sha1")]
        public string? Sha1 { get; set; }

        [JsonPropertyName("sha512")]
        public string? Sha512 { get; set; }

        [JsonPropertyName("size")]
        public long Size { get; set; }

        [JsonPropertyName("primary")]
        public bool Primary { get; set; }
    }

    private sealed class FileHashes
    {
        [JsonPropertyName("sha1")]
        public string? Sha1 { get; set; }

        [JsonPropertyName("sha512")]
        public string? Sha512 { get; set; }
    }

    private sealed class DependencyEntry
    {
        [JsonPropertyName("version_id")]
        public string? VersionId { get; set; }

        [JsonPropertyName("project_id")]
        public string? ProjectId { get; set; }

        [JsonPropertyName("file_name")]
        public string? FileName { get; set; }

        [JsonPropertyName("dependency_type")]
        public string? DependencyType { get; set; }
    }
}
