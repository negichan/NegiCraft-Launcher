using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.Core.Modpacks;

/// <summary>One selectable build returned by <see cref="LoaderCatalog"/>.</summary>
public sealed record LoaderBuildEntry(
    string Version,
    string? DownloadUrl = null,
    string? FileName = null,
    string? Sha1 = null,
    long Size = 0,
    string? RawType = null,
    string? RawPatch = null);

/// <summary>
/// Lists loader &amp; companion API builds supported by a given Minecraft version.
/// Each source (Forge/NeoForge Maven XML, OptiFine list, Fabric/Quilt Meta, Modrinth Fabric API &amp; QSL)
/// is fetched once per process session and kept in memory until the launcher closes.
/// </summary>
public static class LoaderCatalog
{
    private const int MaxVersions = 60;
    private static readonly TimeSpan PerCandidateTimeout = TimeSpan.FromSeconds(12);

    private const string ForgeMetadataUrl = "https://maven.minecraftforge.net/net/minecraftforge/forge/maven-metadata.xml";
    private const string NeoForgeMetadataUrl = "https://maven.neoforged.net/releases/net/neoforged/neoforge/maven-metadata.xml";
    private const string OptiFineListUrl = "https://bmclapi2.bangbang93.com/optifine/versionList";
    private const string FabricGamesUrl = "https://meta.fabricmc.net/v2/versions/game";
    private const string FabricLoadersUrl = "https://meta.fabricmc.net/v2/versions/loader";
    private const string QuiltGamesUrl = "https://meta.quiltmc.org/v3/versions/game";
    private const string QuiltLoadersUrl = "https://meta.quiltmc.org/v3/versions/loader";
    private const string FabricApiVersionsUrl = "https://api.modrinth.com/v2/project/P7dR8mSH/version";
    private const string QslVersionsUrl = "https://api.modrinth.com/v2/project/qvIfYCYJ/version";

    public static IReadOnlyList<string> OrderedKinds { get; } = new[]
    {
        "forge", "neoforge", "optifine", "fabric", "fabricapi", "quilt", "qsl",
    };

    private static readonly object CacheGate = new();

    private static readonly Dictionary<(string Scope, string Kind), Task<IReadOnlyDictionary<string, IReadOnlyList<LoaderBuildEntry>>>> VersionedCache = new();
    private static readonly Dictionary<(string Scope, string Kind), Task<MetaCatalog>> MetaCache = new();

    private sealed record MetaCatalog(HashSet<string> SupportedGames, IReadOnlyList<LoaderBuildEntry> Builds);

    private static string ScopeFor(string kind, IDownloadSource source) =>
        kind is "optifine" or "fabricapi" or "qsl" ? "global" : source.DisplayName;

    public static bool CouldSupportMinecraftVersion(string kind, string minecraftVersion, DateTimeOffset? releasedAt = null)
    {
        if (string.IsNullOrWhiteSpace(minecraftVersion)) return false;

        var hasReleaseDate = releasedAt.HasValue && releasedAt.Value > DateTimeOffset.MinValue;
        var hasNumeric = TryParseVersionTuple(minecraftVersion, out var major, out var minor, out var patch);

        return kind switch
        {
            "neoforge" => (!hasReleaseDate || releasedAt!.Value >= new DateTimeOffset(2023, 9, 1, 0, 0, 0, TimeSpan.Zero)) &&
                          (!hasNumeric || major != 1 || minor > 20 || (minor == 20 && patch >= 2)),
            "fabric" or "fabricapi" or "quilt" or "qsl" =>
                (!hasReleaseDate || releasedAt!.Value >= new DateTimeOffset(2018, 10, 24, 0, 0, 0, TimeSpan.Zero)) &&
                (!hasNumeric || major != 1 || minor >= 14),
            "forge" or "optifine" => !hasReleaseDate || releasedAt!.Value >= new DateTimeOffset(2011, 11, 18, 0, 0, 0, TimeSpan.Zero),
            _ => true,
        };
    }

    public static bool IsSessionCatalogReady(IDownloadSource source) =>
        OrderedKinds.All(kind => IsKindSessionReady(kind, source));

    public static bool IsKindSessionReady(string kind, IDownloadSource source)
    {
        lock (CacheGate)
        {
            return kind is "fabric" or "quilt"
                ? MetaCache.TryGetValue((ScopeFor(kind, source), kind), out var m) && m.IsCompletedSuccessfully
                : VersionedCache.TryGetValue((ScopeFor(kind, source), kind), out var v) && v.IsCompletedSuccessfully;
        }
    }

    public static bool TryGetCachedEntries(
        string kind, string minecraftVersion, IDownloadSource source,
        out IReadOnlyList<LoaderBuildEntry> entries)
    {
        entries = Array.Empty<LoaderBuildEntry>();
        if (string.IsNullOrWhiteSpace(minecraftVersion)) return true;

        Task<MetaCatalog>? metaTask = null;
        Task<IReadOnlyDictionary<string, IReadOnlyList<LoaderBuildEntry>>>? versionedTask = null;

        lock (CacheGate)
        {
            if (kind is "fabric" or "quilt")
            {
                if (!MetaCache.TryGetValue((ScopeFor(kind, source), kind), out metaTask) || !metaTask.IsCompletedSuccessfully)
                {
                    return false;
                }
            }
            else
            {
                if (!VersionedCache.TryGetValue((ScopeFor(kind, source), kind), out versionedTask) || !versionedTask.IsCompletedSuccessfully)
                {
                    return false;
                }
            }
        }

        if (metaTask is not null)
        {
            var meta = metaTask.Result;
            entries = meta.SupportedGames.Contains(minecraftVersion) ? meta.Builds : Array.Empty<LoaderBuildEntry>();
            return true;
        }

        var index = versionedTask!.Result;
        var lookupKey = kind == "neoforge" ? MapNeoForgePrefixKey(minecraftVersion) : minecraftVersion;
        if (!string.IsNullOrWhiteSpace(lookupKey) && index.TryGetValue(lookupKey, out var list))
        {
            entries = list;
        }

        return true;
    }

    /// <summary>Kicks off non-blocking background fetches for every session catalog.</summary>
    public static void StartPrewarm(IDownloadSource source, HttpClient http)
    {
        _ = TryWarmSafeAsync(() => GetForgeIndexAsync(source, http));
        _ = TryWarmSafeAsync(() => GetNeoForgeIndexAsync(source, http));
        _ = TryWarmSafeAsync(() => GetOptiFineIndexAsync(source, http));
        _ = TryWarmSafeAsync(() => GetMetaCatalogAsync("fabric", FabricGamesUrl, FabricLoadersUrl, source, http));
        _ = TryWarmSafeAsync(() => GetMetaCatalogAsync("quilt", QuiltGamesUrl, QuiltLoadersUrl, source, http));
        _ = TryWarmSafeAsync(() => GetModrinthProjectIndexAsync("fabricapi", FabricApiVersionsUrl, "fabric", http));
        _ = TryWarmSafeAsync(() => GetModrinthProjectIndexAsync("qsl", QslVersionsUrl, "quilt", http));

        static async Task TryWarmSafeAsync(Func<Task> loader)
        {
            try
            {
                await loader().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Independent per-source warmup; failures are evicted so future retries work.
            }
        }
    }

    public static async Task EnsureSessionCatalogAsync(IDownloadSource source, HttpClient http, CancellationToken ct = default)
    {
        await Task.WhenAll(
            TryWarmAsync(() => GetForgeIndexAsync(source, http)),
            TryWarmAsync(() => GetNeoForgeIndexAsync(source, http)),
            TryWarmAsync(() => GetOptiFineIndexAsync(source, http)),
            TryWarmAsync(() => GetMetaCatalogAsync("fabric", FabricGamesUrl, FabricLoadersUrl, source, http)),
            TryWarmAsync(() => GetMetaCatalogAsync("quilt", QuiltGamesUrl, QuiltLoadersUrl, source, http)),
            TryWarmAsync(() => GetModrinthProjectIndexAsync("fabricapi", FabricApiVersionsUrl, "fabric", http)),
            TryWarmAsync(() => GetModrinthProjectIndexAsync("qsl", QslVersionsUrl, "quilt", http)))
            .ConfigureAwait(false);

        ct.ThrowIfCancellationRequested();

        static async Task TryWarmAsync(Func<Task> loader)
        {
            try
            {
                await loader().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Keep remaining catalogs usable if one upstream endpoint is temporarily unreachable.
            }
        }
    }

    private static bool TryParseVersionTuple(string mc, out int major, out int minor, out int patch)
    {
        major = 0;
        minor = 0;
        patch = 0;
        var parts = mc.Split('.', '-', ' ');
        if (parts.Length < 2 || !int.TryParse(parts[0], out major) || !int.TryParse(parts[1], out minor))
        {
            return false;
        }

        if (parts.Length >= 3) int.TryParse(parts[2], out patch);
        return true;
    }

    public static async Task<IReadOnlyDictionary<string, IReadOnlyList<LoaderBuildEntry>>> ListAllForVersionAsync(
        string minecraftVersion, IDownloadSource source, HttpClient http, CancellationToken ct = default)
    {
        await EnsureSessionCatalogAsync(source, http, ct).ConfigureAwait(false);

        var result = new Dictionary<string, IReadOnlyList<LoaderBuildEntry>>(StringComparer.Ordinal);
        foreach (var kind in OrderedKinds)
        {
            var entries = await ListEntriesAsync(kind, minecraftVersion, source, http, ct).ConfigureAwait(false);
            if (entries.Count > 0) result[kind] = entries;
        }
        return result;
    }

    public static async Task<IReadOnlyList<string>> ListAsync(
        string kind, string minecraftVersion, IDownloadSource source, HttpClient http,
        CancellationToken ct = default)
    {
        var entries = await ListEntriesAsync(kind, minecraftVersion, source, http, ct).ConfigureAwait(false);
        return entries.Select(e => e.Version).ToArray();
    }

    public static async Task<IReadOnlyList<LoaderBuildEntry>> ListEntriesAsync(
        string kind, string minecraftVersion, IDownloadSource source, HttpClient http,
        CancellationToken ct = default)
    {
        if (!CouldSupportMinecraftVersion(kind, minecraftVersion)) return Array.Empty<LoaderBuildEntry>();

        try
        {
            switch (kind)
            {
                case "forge":
                {
                    var index = await GetForgeIndexAsync(source, http).WaitAsync(ct).ConfigureAwait(false);
                    return index.TryGetValue(minecraftVersion, out var list) ? list : Array.Empty<LoaderBuildEntry>();
                }
                case "neoforge":
                {
                    var key = MapNeoForgePrefixKey(minecraftVersion);
                    if (key is null) return Array.Empty<LoaderBuildEntry>();
                    var index = await GetNeoForgeIndexAsync(source, http).WaitAsync(ct).ConfigureAwait(false);
                    return index.TryGetValue(key, out var list) ? list : Array.Empty<LoaderBuildEntry>();
                }
                case "optifine":
                {
                    var index = await GetOptiFineIndexAsync(source, http).WaitAsync(ct).ConfigureAwait(false);
                    return index.TryGetValue(minecraftVersion, out var list) ? list : Array.Empty<LoaderBuildEntry>();
                }
                case "fabric":
                {
                    var meta = await GetMetaCatalogAsync("fabric", FabricGamesUrl, FabricLoadersUrl, source, http)
                        .WaitAsync(ct).ConfigureAwait(false);
                    return meta.SupportedGames.Contains(minecraftVersion)
                        ? meta.Builds
                        : Array.Empty<LoaderBuildEntry>();
                }
                case "quilt":
                {
                    var meta = await GetMetaCatalogAsync("quilt", QuiltGamesUrl, QuiltLoadersUrl, source, http)
                        .WaitAsync(ct).ConfigureAwait(false);
                    return meta.SupportedGames.Contains(minecraftVersion)
                        ? meta.Builds
                        : Array.Empty<LoaderBuildEntry>();
                }
                case "fabricapi":
                {
                    var index = await GetModrinthProjectIndexAsync("fabricapi", FabricApiVersionsUrl, "fabric", http)
                        .WaitAsync(ct).ConfigureAwait(false);
                    return index.TryGetValue(minecraftVersion, out var list) ? list : Array.Empty<LoaderBuildEntry>();
                }
                case "qsl":
                {
                    var index = await GetModrinthProjectIndexAsync("qsl", QslVersionsUrl, "quilt", http)
                        .WaitAsync(ct).ConfigureAwait(false);
                    return index.TryGetValue(minecraftVersion, out var list) ? list : Array.Empty<LoaderBuildEntry>();
                }
                default:
                    return Array.Empty<LoaderBuildEntry>();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return Array.Empty<LoaderBuildEntry>();
        }
    }

    public static string? MapNeoForgePrefixKey(string minecraftVersion)
    {
        if (string.IsNullOrWhiteSpace(minecraftVersion)) return null;

        var parts = minecraftVersion.Split('.');
        if (parts.Length >= 3 && parts[0] == "1")
        {
            return $"{parts[1]}.{parts[2]}";
        }

        if (parts.Length == 2 && parts[0] == "1" && int.TryParse(parts[1], out var minor) && minor >= 21)
        {
            return $"{parts[1]}.0";
        }

        if (parts.Length >= 2 && int.TryParse(parts[0], out var year) && year >= 26)
        {
            return $"{parts[0]}.{parts[1]}";
        }

        return "0." + minecraftVersion;
    }

    private static Task<IReadOnlyDictionary<string, IReadOnlyList<LoaderBuildEntry>>> GetOrFetchVersionedAsync(
        string scope, string kind, Func<Task<IReadOnlyDictionary<string, IReadOnlyList<LoaderBuildEntry>>>> factory)
    {
        var key = (scope, kind);
        lock (CacheGate)
        {
            if (VersionedCache.TryGetValue(key, out var existing) && !existing.IsCanceled && !existing.IsFaulted)
            {
                return existing;
            }

            var created = FetchAndEvictOnFailureAsync(VersionedCache, key, factory);
            VersionedCache[key] = created;
            return created;
        }
    }

    private static Task<MetaCatalog> GetOrFetchMetaAsync(string scope, string kind, Func<Task<MetaCatalog>> factory)
    {
        var key = (scope, kind);
        lock (CacheGate)
        {
            if (MetaCache.TryGetValue(key, out var existing) && !existing.IsCanceled && !existing.IsFaulted)
            {
                return existing;
            }

            var created = FetchAndEvictOnFailureAsync(MetaCache, key, factory);
            MetaCache[key] = created;
            return created;
        }
    }

    private static async Task<T> FetchAndEvictOnFailureAsync<T>(
        Dictionary<(string, string), Task<T>> cache, (string, string) key, Func<Task<T>> factory)
    {
        try
        {
            return await factory().ConfigureAwait(false);
        }
        catch
        {
            lock (CacheGate)
            {
                cache.Remove(key);
            }
            throw;
        }
    }

    private static Task<IReadOnlyDictionary<string, IReadOnlyList<LoaderBuildEntry>>> GetForgeIndexAsync(
        IDownloadSource source, HttpClient http) =>
        GetOrFetchVersionedAsync(ScopeFor("forge", source), "forge", async () =>
        {
            var xml = await FetchTextWithTimeoutAsync(http, source.Candidates(ForgeMetadataUrl)).ConfigureAwait(false);
            var document = XDocument.Parse(xml);
            var grouped = new Dictionary<string, List<LoaderBuildEntry>>(StringComparer.OrdinalIgnoreCase);

            foreach (var raw in document.Descendants("version").Select(n => n.Value.Trim()).Reverse())
            {
                var dash = raw.IndexOf('-');
                if (dash <= 0 || dash >= raw.Length - 1) continue;

                var mcVersion = raw[..dash];
                var loaderVersion = raw[(dash + 1)..];
                if (!grouped.TryGetValue(mcVersion, out var bucket))
                {
                    bucket = new List<LoaderBuildEntry>();
                    grouped[mcVersion] = bucket;
                }

                if (bucket.Count < MaxVersions) bucket.Add(new LoaderBuildEntry(loaderVersion));
            }

            return Freeze(grouped);
        });

    private static Task<IReadOnlyDictionary<string, IReadOnlyList<LoaderBuildEntry>>> GetNeoForgeIndexAsync(
        IDownloadSource source, HttpClient http) =>
        GetOrFetchVersionedAsync(ScopeFor("neoforge", source), "neoforge", async () =>
        {
            var xml = await FetchTextWithTimeoutAsync(http, source.Candidates(NeoForgeMetadataUrl)).ConfigureAwait(false);
            var document = XDocument.Parse(xml);
            var grouped = new Dictionary<string, List<LoaderBuildEntry>>(StringComparer.OrdinalIgnoreCase);

            foreach (var raw in document.Descendants("version").Select(n => n.Value.Trim()).Reverse())
            {
                var firstDot = raw.IndexOf('.');
                if (firstDot <= 0) continue;

                string key;
                if (raw.StartsWith("0.", StringComparison.Ordinal))
                {
                    var dash = raw.IndexOf('-', firstDot + 1);
                    key = dash > firstDot ? raw[..dash] : raw;
                }
                else
                {
                    var secondDot = raw.IndexOf('.', firstDot + 1);
                    if (secondDot <= firstDot) continue;
                    key = raw[..secondDot];
                }

                if (!grouped.TryGetValue(key, out var bucket))
                {
                    bucket = new List<LoaderBuildEntry>();
                    grouped[key] = bucket;
                }

                // 保留完整 NeoForge 版本号（如 21.1.268 / 21.0.167 / 26.1.2.130）。
                if (bucket.Count < MaxVersions) bucket.Add(new LoaderBuildEntry(raw));
            }

            return Freeze(grouped);
        });

    private static Task<IReadOnlyDictionary<string, IReadOnlyList<LoaderBuildEntry>>> GetOptiFineIndexAsync(
        IDownloadSource source, HttpClient http) =>
        GetOrFetchVersionedAsync(ScopeFor("optifine", source), "optifine", async () =>
        {
            var json = await FetchTextWithTimeoutAsync(http, new[] { OptiFineListUrl }).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var grouped = new Dictionary<string, List<LoaderBuildEntry>>(StringComparer.Ordinal);

            var items = doc.RootElement.EnumerateArray().ToArray();
            for (var i = items.Length - 1; i >= 0; i--)
            {
                var item = items[i];
                var mc = item.TryGetProperty("mcversion", out var mcProp) ? mcProp.GetString() : null;
                var type = item.TryGetProperty("type", out var tProp) ? tProp.GetString() : null;
                var patch = item.TryGetProperty("patch", out var pProp) ? pProp.GetString() : null;
                var file = item.TryGetProperty("filename", out var fProp) ? fProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(mc) || string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(patch))
                {
                    continue;
                }

                if (!grouped.TryGetValue(mc, out var bucket))
                {
                    bucket = new List<LoaderBuildEntry>();
                    grouped[mc] = bucket;
                }

                if (bucket.Count >= MaxVersions) continue;

                var display = $"{type}_{patch}".Replace('_', ' ').Trim();
                var url = $"https://bmclapi2.bangbang93.com/optifine/{Uri.EscapeDataString(mc)}/{Uri.EscapeDataString(type)}/{Uri.EscapeDataString(patch)}";
                var fileName = string.IsNullOrWhiteSpace(file) ? $"OptiFine_{mc}_{type}_{patch}.jar" : file;
                bucket.Add(new LoaderBuildEntry(display, DownloadUrl: url, FileName: fileName, RawType: type, RawPatch: patch));
            }

            return Freeze(grouped);
        });

    private static Task<MetaCatalog> GetMetaCatalogAsync(
        string kind, string gamesUrl, string loadersUrl, IDownloadSource source, HttpClient http) =>
        GetOrFetchMetaAsync(ScopeFor(kind, source), kind, async () =>
        {
            var gamesTask = FetchTextWithTimeoutAsync(http, source.Candidates(gamesUrl));
            var loadersTask = FetchTextWithTimeoutAsync(http, source.Candidates(loadersUrl));
            await Task.WhenAll(gamesTask, loadersTask).ConfigureAwait(false);

            var games = new HashSet<string>(StringComparer.Ordinal);
            using (var gDoc = JsonDocument.Parse(gamesTask.Result))
            {
                foreach (var entry in gDoc.RootElement.EnumerateArray())
                {
                    if (entry.TryGetProperty("version", out var vProp) && vProp.GetString() is { Length: > 0 } mc)
                    {
                        games.Add(mc);
                    }
                }
            }

            var builds = new List<LoaderBuildEntry>();
            using (var lDoc = JsonDocument.Parse(loadersTask.Result))
            {
                foreach (var entry in lDoc.RootElement.EnumerateArray().Take(MaxVersions))
                {
                    if (entry.TryGetProperty("version", out var vProp) && vProp.GetString() is { Length: > 0 } ver)
                    {
                        builds.Add(new LoaderBuildEntry(ver));
                    }
                }
            }

            return new MetaCatalog(games, builds);
        });

    private static Task<IReadOnlyDictionary<string, IReadOnlyList<LoaderBuildEntry>>> GetModrinthProjectIndexAsync(
        string kind, string versionsUrl, string requiredLoader, HttpClient http) =>
        GetOrFetchVersionedAsync(ScopeFor(kind, OfficialDownloadSource.Instance), kind, async () =>
        {
            var json = await FetchTextWithTimeoutAsync(http, new[] { versionsUrl }).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var grouped = new Dictionary<string, List<LoaderBuildEntry>>(StringComparer.Ordinal);

            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                if (!entry.TryGetProperty("loaders", out var loadersProp) ||
                    !loadersProp.EnumerateArray().Any(l => string.Equals(l.GetString(), requiredLoader, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var versionNumber = entry.TryGetProperty("version_number", out var vnProp) ? vnProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(versionNumber)) continue;

                if (!entry.TryGetProperty("files", out var filesProp) || filesProp.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                JsonElement? primary = null;
                foreach (var f in filesProp.EnumerateArray())
                {
                    primary ??= f;
                    if (f.TryGetProperty("primary", out var p) && p.ValueKind == JsonValueKind.True)
                    {
                        primary = f;
                        break;
                    }
                }

                if (primary is null) continue;
                var fileEl = primary.Value;
                var url = fileEl.TryGetProperty("url", out var uProp) ? uProp.GetString() : null;
                var filename = fileEl.TryGetProperty("filename", out var fnProp) ? fnProp.GetString() : null;
                var size = fileEl.TryGetProperty("size", out var szProp) && szProp.TryGetInt64(out var sz) ? sz : 0;
                string? sha1 = null;
                if (fileEl.TryGetProperty("hashes", out var hProp) && hProp.TryGetProperty("sha1", out var s1Prop))
                {
                    sha1 = s1Prop.GetString();
                }

                if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(filename)) continue;

                var build = new LoaderBuildEntry(versionNumber, DownloadUrl: url, FileName: filename, Sha1: sha1, Size: size);

                if (!entry.TryGetProperty("game_versions", out var gvProp)) continue;
                foreach (var gv in gvProp.EnumerateArray())
                {
                    var mc = gv.GetString();
                    if (string.IsNullOrWhiteSpace(mc)) continue;
                    if (!grouped.TryGetValue(mc, out var bucket))
                    {
                        bucket = new List<LoaderBuildEntry>();
                        grouped[mc] = bucket;
                    }

                    if (bucket.Count < MaxVersions && bucket.All(b => b.Version != build.Version))
                    {
                        bucket.Add(build);
                    }
                }
            }

            return Freeze(grouped);
        });

    private static IReadOnlyDictionary<string, IReadOnlyList<LoaderBuildEntry>> Freeze(
        Dictionary<string, List<LoaderBuildEntry>> grouped) =>
        grouped.ToDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<LoaderBuildEntry>)kv.Value,
            grouped.Comparer);

    private static async Task<string> FetchTextWithTimeoutAsync(HttpClient http, IReadOnlyList<string> urls)
    {
        Exception? last = null;
        foreach (var url in urls)
        {
            using var attemptCts = new CancellationTokenSource(PerCandidateTimeout);
            try
            {
                return await HttpText.FetchAsync(http, new[] { url }, attemptCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                last = ex;
            }
        }

        throw new IOException($"无法获取 {urls[0]}" + (last is null ? "" : $"：{last.Message}"), last);
    }
}
