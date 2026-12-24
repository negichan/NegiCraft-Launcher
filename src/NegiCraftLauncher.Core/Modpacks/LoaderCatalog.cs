using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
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
///
/// <para><b>缓存</b>：数据按加载器种类存，不分下载源 —— 镜像和官方给的是同一份东西。磁盘上每个种类
/// 一个文件（<c>cache/loader-catalog/&lt;kind&gt;.json</c>），开软件时 <see cref="LoadPersistentCache"/>
/// 同步读进内存，所以安装弹窗一打开就有数据，不用等网络。</para>
///
/// <para><b>刷新</b>：在后台用条件请求做 —— 带上次的 ETag / Last-Modified，没变就是 304，
/// 不重新下载和解析。刷新失败就继续用旧数据；只有从来没拿到过数据的种类才算「没就绪」，
/// 调用方要用 <see cref="IsKindReady"/> 把「这个版本没有这个加载器」和「没拿到」分开。</para>
/// </summary>
public static class LoaderCatalog
{
    private const int MaxVersions = 60;
    private static readonly TimeSpan PerEndpointTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan PerAttemptTimeout = TimeSpan.FromSeconds(4);

    /// <summary>多久之内不再向服务器确认有没有更新。进下载页、开弹窗都不会触发比这更频繁的刷新。</summary>
    public static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(10);

    /// <summary>一次刷新失败之后，隔多久才允许再试。</summary>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(20);

    private const int CacheFormatVersion = 1;
    private const string CacheFolderName = "loader-catalog";
    private const string PerVersionCacheFileName = "per-version.json";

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

    /// <summary>一个端点解析出来的那一块数据。<see cref="Fingerprint"/> 用来判断这次刷新有没有真的变。</summary>
    private abstract record Piece(string Fingerprint);
    private sealed record VersionedPiece(
        IReadOnlyDictionary<string, IReadOnlyList<LoaderBuildEntry>> Index,
        string Fingerprint) : Piece(Fingerprint);
    private sealed record GamesPiece(HashSet<string> Games, string Fingerprint) : Piece(Fingerprint);
    private sealed record BuildsPiece(IReadOnlyList<LoaderBuildEntry> Builds, string Fingerprint) : Piece(Fingerprint);

    private sealed record MetaCatalog(HashSet<string> SupportedGames, IReadOnlyList<LoaderBuildEntry> Builds);

    /// <summary>一个上游端点：地址、走不走下载源的镜像映射、拿到后怎么解析。</summary>
    private sealed record EndpointDef(string Url, bool ViaSource, Func<string, Piece> Parse);

    private static readonly Dictionary<string, EndpointDef[]> Endpoints = new(StringComparer.Ordinal)
    {
        ["forge"] = [new EndpointDef(ForgeMetadataUrl, ViaSource: true, Parse: ParseForge)],
        ["neoforge"] = [new EndpointDef(NeoForgeMetadataUrl, ViaSource: true, Parse: ParseNeoForge)],
        ["optifine"] = [new EndpointDef(OptiFineListUrl, ViaSource: false, Parse: ParseOptiFine)],
        ["fabric"] =
        [
            new EndpointDef(FabricGamesUrl, ViaSource: true, Parse: ParseGames),
            new EndpointDef(FabricLoadersUrl, ViaSource: true, Parse: ParseLoaderBuilds),
        ],
        ["quilt"] =
        [
            new EndpointDef(QuiltGamesUrl, ViaSource: true, Parse: ParseGames),
            new EndpointDef(QuiltLoadersUrl, ViaSource: true, Parse: ParseLoaderBuilds),
        ],
        ["fabricapi"] = [new EndpointDef(FabricApiVersionsUrl, ViaSource: false, Parse: text => ParseModrinth(text, "fabric"))],
        ["qsl"] = [new EndpointDef(QslVersionsUrl, ViaSource: false, Parse: text => ParseModrinth(text, "quilt"))],
    };

    private static readonly object Gate = new();

    private static readonly Dictionary<string, KindState> Kinds = new(StringComparer.Ordinal);
    private static readonly Dictionary<(string Kind, string McVersion), IReadOnlyList<LoaderBuildEntry>> PerVersionCache = new();
    private static readonly Dictionary<(string Kind, string McVersion), Task<IReadOnlyList<LoaderBuildEntry>?>> PerVersionInflight = new();
    private static Task<bool>? _refreshing;
    private static Task? _neoForgePrewarming;
    private static string _cacheDirectory = Path.Combine(NclPaths.CacheDirectory, CacheFolderName);
    private static readonly TimeSpan PerVersionTimeout = TimeSpan.FromSeconds(8);

    private sealed class EndpointState
    {
        public HttpValidators? Validators;
        public DateTimeOffset FetchedAt;
        public Piece? Data;
    }

    private sealed class KindState
    {
        public EndpointState[] Endpoints = [];

        /// <summary>上次向服务器确认的时刻，成败都算 —— 用来限频。</summary>
        public DateTimeOffset LastAttempt;

        /// <summary>上次失败之后，到这个时刻之前不再重试。</summary>
        public DateTimeOffset RetryNotBefore;

        public string? LastError;
        public Task<bool>? Refreshing;

        public bool HasData => Endpoints.Length > 0 && Endpoints.All(e => e.Data is not null);
    }

    // ------------------------------------------------------------------
    // 版本规则
    // ------------------------------------------------------------------

    public static bool CouldSupportMinecraftVersion(string kind, string minecraftVersion, DateTimeOffset? releasedAt = null)
    {
        if (string.IsNullOrWhiteSpace(minecraftVersion)) return false;

        var hasReleaseDate = releasedAt.HasValue && releasedAt.Value > DateTimeOffset.MinValue;
        var hasNumeric = TryParseVersionTuple(minecraftVersion, out var major, out var minor, out var patch);

        return kind switch
        {
            "neoforge" => (!hasReleaseDate || releasedAt!.Value >= new DateTimeOffset(2023, 6, 1, 0, 0, 0, TimeSpan.Zero)) &&
                          (!hasNumeric || major != 1 || minor > 20 || (minor == 20 && patch >= 1)),
            "fabric" or "fabricapi" or "quilt" or "qsl" =>
                (!hasReleaseDate || releasedAt!.Value >= new DateTimeOffset(2018, 10, 24, 0, 0, 0, TimeSpan.Zero)) &&
                (!hasNumeric || major != 1 || minor >= 14),
            "forge" or "optifine" => !hasReleaseDate || releasedAt!.Value >= new DateTimeOffset(2011, 11, 18, 0, 0, 0, TimeSpan.Zero),
            _ => true,
        };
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

    // ------------------------------------------------------------------
    // 读
    // ------------------------------------------------------------------

    /// <summary>
    /// 这个种类的目录有没有拿到过（不管是刚从网上拉的、还是开软件时从磁盘读的）。
    /// 没拿到 ≠ 这个版本没有这个加载器：后者是 <see cref="TryGetCachedEntries"/> 回 true 且列表为空。
    /// </summary>
    public static bool IsKindReady(string kind)
    {
        lock (Gate)
        {
            return Kinds.TryGetValue(kind, out var state) && state.HasData;
        }
    }

    public static bool IsKindReadyForVersion(string kind, string minecraftVersion)
    {
        lock (Gate)
        {
            if (Kinds.TryGetValue(kind, out var state) && state.HasData) return true;
            return PerVersionCache.ContainsKey((kind, minecraftVersion));
        }
    }

    public static bool IsSessionCatalogReady() => OrderedKinds.All(IsKindReady);

    /// <summary>
    /// 目录就绪时立刻给出某个游戏版本的构建列表（可能为空）；没就绪回 false，不碰网络。
    /// </summary>
    public static bool TryGetCachedEntries(string kind, string minecraftVersion, out IReadOnlyList<LoaderBuildEntry> entries)
    {
        entries = Array.Empty<LoaderBuildEntry>();
        if (string.IsNullOrWhiteSpace(minecraftVersion)) return true;

        var pieces = SnapshotData(kind);
        if (pieces is not null)
        {
            var found = Lookup(kind, pieces, minecraftVersion);
            // 1.20.1 的早期 NeoForge 发布在 net.neoforged:forge 下，不在 neoforge 的 maven-metadata.xml 里。
            if (found.Count > 0 || !(kind == "neoforge" && string.Equals(minecraftVersion, "1.20.1", StringComparison.Ordinal)))
            {
                entries = found;
                return true;
            }
        }

        lock (Gate)
        {
            if (PerVersionCache.TryGetValue((kind, minecraftVersion), out var cached))
            {
                entries = cached;
                return true;
            }
        }

        return false;
    }

    public static async Task<IReadOnlyList<LoaderBuildEntry>> ListEntriesAsync(
        string kind, string minecraftVersion, IDownloadSource source, HttpClient http,
        CancellationToken ct = default, bool ignoreRetryCooldown = false)
    {
        if (!CouldSupportMinecraftVersion(kind, minecraftVersion)) return Array.Empty<LoaderBuildEntry>();

        var pieces = SnapshotData(kind);
        if (pieces is not null)
        {
            var found = Lookup(kind, pieces, minecraftVersion);
            if (found.Count > 0 || !(kind == "neoforge" && string.Equals(minecraftVersion, "1.20.1", StringComparison.Ordinal)))
            {
                return found;
            }
        }

        if (!ignoreRetryCooldown)
        {
            lock (Gate)
            {
                if (PerVersionCache.TryGetValue((kind, minecraftVersion), out var cached))
                {
                    return cached;
                }
            }
        }

        // Forge / NeoForge 在 BMCLAPI 下全量 maven-metadata.xml 经常断连或超时，
        // 优先走按 MC 版本查询的轻量 JSON 端点（通常 <100ms）。
        var preferBmclapiList = (kind is "neoforge" or "forge") &&
                                !string.Equals(source.Map(NeoForgeMetadataUrl), NeoForgeMetadataUrl, StringComparison.OrdinalIgnoreCase);

        if (preferBmclapiList)
        {
            var fast = await TryFetchPerVersionFromBmclapiAsync(kind, minecraftVersion, http, ct).ConfigureAwait(false);
            if (fast is not null)
            {
                // 单版本先给界面兜底，同时在后台单飞拉取一次全量目录（成功落盘后所有版本都走本地 0ms）。
                _ = RefreshKindAsync(kind, source, http);
                return fast;
            }
        }

        // 手上一点数据都没有（头一回运行、磁盘上也没缓存）：现拉一次全量目录。
        try
        {
            await RefreshKindAsync(kind, source, http, ignoreRetryCooldown).WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // 没拿到：下面继续尝试按版本兜底（如果有）。
        }

        pieces = SnapshotData(kind);
        if (pieces is not null) return Lookup(kind, pieces, minecraftVersion);

        if (!preferBmclapiList && kind is "neoforge" or "forge")
        {
            var fallback = await TryFetchPerVersionFromBmclapiAsync(kind, minecraftVersion, http, ct).ConfigureAwait(false);
            if (fallback is not null) return fallback;
        }

        return Array.Empty<LoaderBuildEntry>();
    }

    private static Task<IReadOnlyList<LoaderBuildEntry>?> TryFetchPerVersionFromBmclapiAsync(
        string kind, string minecraftVersion, HttpClient http, CancellationToken ct)
    {
        var key = (kind, minecraftVersion);
        Task<IReadOnlyList<LoaderBuildEntry>?> task;
        lock (Gate)
        {
            if (PerVersionInflight.TryGetValue(key, out var existing))
            {
                task = existing;
            }
            else
            {
                task = FetchPerVersionCoreAsync(kind, minecraftVersion, http);
                PerVersionInflight[key] = task.IsCompleted ? null! : task;
                if (task.IsCompleted) PerVersionInflight.Remove(key);
            }
        }

        return task.WaitAsync(ct);
    }

    private static async Task<IReadOnlyList<LoaderBuildEntry>?> FetchPerVersionCoreAsync(
        string kind, string minecraftVersion, HttpClient http, bool saveImmediately = true)
    {
        var key = (kind, minecraftVersion);
        try
        {
            var url = kind == "neoforge"
                ? $"https://{BmclapiDownloadSource.Host}/neoforge/list/{Uri.EscapeDataString(minecraftVersion)}"
                : $"https://{BmclapiDownloadSource.Host}/forge/minecraft/{Uri.EscapeDataString(minecraftVersion)}";

            using var timeout = new CancellationTokenSource(PerVersionTimeout);
            var json = await HttpText.FetchAsync(http, new[] { url }, timeout.Token).ConfigureAwait(false);
            var entries = kind == "neoforge"
                ? ParseBmclapiNeoForgeList(json)
                : ParseBmclapiForgeList(json);

            lock (Gate)
            {
                PerVersionCache[key] = entries;
            }

            if (saveImmediately) SavePerVersionCache();
            return entries;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            lock (Gate)
            {
                PerVersionInflight.Remove(key);
            }
        }
    }

    /// <summary>
    /// 当 NeoForge 全量 maven-metadata.xml 不可达时（如国内直连超时、BMCLAPI 重定向节点断开），
    /// 在进入下载页后按正式版列表低并发一次性预热 BMCLAPI 轻量 JSON 并统一落盘，
    /// 避免每次点开一个新版本都重新发请求。
    /// </summary>
    public static Task PrewarmNeoForgeFromBmclapiAsync(IReadOnlyList<string> mcVersions, HttpClient http)
    {
        if (mcVersions.Count == 0 || IsKindReady("neoforge")) return Task.CompletedTask;

        lock (Gate)
        {
            if (_neoForgePrewarming is { IsCompleted: false } running) return running;
            var task = PrewarmNeoForgeCoreAsync(mcVersions, http);
            _neoForgePrewarming = task.IsCompleted ? null : task;
            return task;
        }
    }

    private static async Task PrewarmNeoForgeCoreAsync(IReadOnlyList<string> mcVersions, HttpClient http)
    {
        try
        {
            List<string> missing;
            lock (Gate)
            {
                missing = mcVersions
                    .Where(v => !string.IsNullOrWhiteSpace(v) && !PerVersionCache.ContainsKey(("neoforge", v)))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
            }

            if (missing.Count == 0) return;

            var fetchedAny = false;
            using var gate = new SemaphoreSlim(4);
            var tasks = missing.Select(async version =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (IsKindReady("neoforge")) return;
                    var result = await FetchPerVersionCoreAsync("neoforge", version, http, saveImmediately: false)
                        .ConfigureAwait(false);
                    if (result is not null) fetchedAny = true;
                }
                finally
                {
                    gate.Release();
                }
            });

            await Task.WhenAll(tasks).ConfigureAwait(false);
            if (fetchedAny) SavePerVersionCache();
        }
        finally
        {
            lock (Gate)
            {
                _neoForgePrewarming = null;
            }
        }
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

    private static Piece[]? SnapshotData(string kind)
    {
        lock (Gate)
        {
            if (!Kinds.TryGetValue(kind, out var state) || !state.HasData) return null;
            return state.Endpoints.Select(e => e.Data!).ToArray();
        }
    }

    private static IReadOnlyList<LoaderBuildEntry> Lookup(string kind, Piece[] pieces, string minecraftVersion)
    {
        if (kind is "fabric" or "quilt")
        {
            var games = ((GamesPiece)pieces[0]).Games;
            return games.Contains(minecraftVersion)
                ? ((BuildsPiece)pieces[1]).Builds
                : Array.Empty<LoaderBuildEntry>();
        }

        var index = ((VersionedPiece)pieces[0]).Index;
        var lookupKey = kind == "neoforge" ? MapNeoForgePrefixKey(minecraftVersion) : minecraftVersion;
        return !string.IsNullOrWhiteSpace(lookupKey) && index.TryGetValue(lookupKey, out var list)
            ? list
            : Array.Empty<LoaderBuildEntry>();
    }

    // ------------------------------------------------------------------
    // 磁盘缓存
    // ------------------------------------------------------------------

    private sealed record EndpointDto(
        string? Url,
        string? ETag,
        string? LastModified,
        DateTimeOffset FetchedAt,
        Dictionary<string, List<LoaderBuildEntry>>? Versioned,
        List<string>? Games,
        List<LoaderBuildEntry>? Builds);

    private sealed record KindDto(int Format, string Kind, EndpointDto[] Endpoints);

    private sealed record PerVersionEntryDto(string Kind, string McVersion, List<LoaderBuildEntry> Entries, DateTimeOffset FetchedAt);
    private sealed record PerVersionCacheDto(int Format, PerVersionEntryDto[] Items);

    private static void LoadPerVersionCache()
    {
        try
        {
            var path = Path.Combine(_cacheDirectory, PerVersionCacheFileName);
            if (!File.Exists(path)) return;

            var dto = NclJson.Deserialize<PerVersionCacheDto>(File.ReadAllText(path));
            if (dto is null || dto.Format != CacheFormatVersion || dto.Items is null) return;

            var cutoff = DateTimeOffset.Now - TimeSpan.FromHours(12);
            lock (Gate)
            {
                foreach (var item in dto.Items)
                {
                    if (string.IsNullOrWhiteSpace(item.Kind) || string.IsNullOrWhiteSpace(item.McVersion) || item.Entries is null)
                    {
                        continue;
                    }
                    if (item.FetchedAt < cutoff) continue;
                    PerVersionCache[(item.Kind, item.McVersion)] = item.Entries;
                }
            }
        }
        catch (Exception)
        {
        }
    }

    private static void SavePerVersionCache()
    {
        try
        {
            PerVersionEntryDto[] items;
            var now = DateTimeOffset.Now;
            lock (Gate)
            {
                items = PerVersionCache
                    .Select(kv => new PerVersionEntryDto(kv.Key.Kind, kv.Key.McVersion, kv.Value.ToList(), now))
                    .ToArray();
            }

            Directory.CreateDirectory(_cacheDirectory);
            var path = Path.Combine(_cacheDirectory, PerVersionCacheFileName);
            var temp = path + ".tmp";
            File.WriteAllText(temp, NclJson.Serialize(new PerVersionCacheDto(CacheFormatVersion, items)));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// 把上次缓存的目录读进内存。开软件时调一次：七个很小的 JSON，几毫秒，不值得再等一个异步调度。
    /// 内存里已经有数据的种类不动（那是更新的）。
    /// </summary>
    public static void LoadPersistentCache()
    {
        foreach (var kind in OrderedKinds)
        {
            lock (Gate)
            {
                if (Kinds.TryGetValue(kind, out var existing) && existing.HasData) continue;
            }

            var loaded = ReadKind(kind);
            if (loaded is null) continue;

            lock (Gate)
            {
                var state = StateFor(kind);
                state.Endpoints = loaded;
                state.LastAttempt = loaded.Max(e => e.FetchedAt);
            }
        }

        LoadPerVersionCache();
    }

    private static EndpointState[]? ReadKind(string kind)
    {
        try
        {
            var path = Path.Combine(_cacheDirectory, kind + ".json");
            if (!File.Exists(path)) return null;

            var dto = NclJson.Deserialize<KindDto>(File.ReadAllText(path));
            if (dto is null || dto.Format != CacheFormatVersion || dto.Kind != kind) return null;

            var defs = Endpoints[kind];
            if (dto.Endpoints.Length != defs.Length) return null;

            var states = new EndpointState[defs.Length];
            for (var i = 0; i < defs.Length; i++)
            {
                var saved = dto.Endpoints[i];
                if (saved.Url != defs[i].Url) return null;

                var data = saved.Versioned is not null
                    ? ToVersioned(saved.Versioned)
                    : saved.Games is not null
                        ? (Piece)new GamesPiece(new HashSet<string>(saved.Games, StringComparer.Ordinal), Fingerprint(saved.Games))
                        : saved.Builds is not null
                            ? new BuildsPiece(saved.Builds, Fingerprint(saved.Builds.Select(b => b.Version)))
                            : null;
                if (data is null) return null;

                states[i] = new EndpointState
                {
                    Validators = new HttpValidators(saved.ETag, saved.LastModified),
                    FetchedAt = saved.FetchedAt,
                    Data = data,
                };
            }

            return states;
        }
        catch (Exception)
        {
            // 读不了（文件坏了、格式不认）就当没有缓存，照常去网上拉。
            return null;
        }
    }

    private static void SaveKind(string kind)
    {
        try
        {
            EndpointState[] snapshot;
            lock (Gate)
            {
                snapshot = Kinds[kind].Endpoints;
            }

            var dto = new KindDto(CacheFormatVersion, kind, snapshot.Select((e, i) => new EndpointDto(
                Endpoints[kind][i].Url,
                e.Validators?.ETag,
                e.Validators?.LastModified,
                e.FetchedAt,
                (e.Data as VersionedPiece)?.Index.ToDictionary(kv => kv.Key, kv => kv.Value.ToList()),
                (e.Data as GamesPiece)?.Games.ToList(),
                (e.Data as BuildsPiece)?.Builds.ToList())).ToArray());

            Directory.CreateDirectory(_cacheDirectory);
            var path = Path.Combine(_cacheDirectory, kind + ".json");
            var temp = path + ".tmp";
            File.WriteAllText(temp, NclJson.Serialize(dto));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception)
        {
            // 只读的配置目录、满盘：这一会话照样能用，只是下次启动还得重新拉。
        }
    }

    // ------------------------------------------------------------------
    // 刷新
    // ------------------------------------------------------------------

    /// <summary>正在进行的那次后台刷新；没有就是 <c>null</c>。调用方可以等它，等到了再重读目录。</summary>
    public static Task<bool>? CurrentRefresh
    {
        get
        {
            lock (Gate)
            {
                return _refreshing;
            }
        }
    }

    /// <summary>现在就向所有端点确认一遍有没有更新。返回有没有哪个种类的数据真的变了。不抛异常。</summary>
    public static Task<bool> RefreshAsync(IDownloadSource source, HttpClient http)
    {
        lock (Gate)
        {
            if (_refreshing is { } running) return running;
            var task = RefreshCoreAsync(source, http);
            _refreshing = task.IsCompleted ? null : task;
            return task;
        }
    }

    /// <summary>
    /// 目录太旧（超过 <see cref="FreshFor"/> 没向服务器确认过）就在后台刷新；已经够新就什么都不做。
    /// 和 <see cref="RefreshAsync"/> 一样不抛异常，可以直接丢着不等。
    /// </summary>
    public static Task<bool> EnsureFreshAsync(IDownloadSource source, HttpClient http)
    {
        lock (Gate)
        {
            if (_refreshing is { } running) return running;
            if (OrderedKinds.All(IsKindFreshLocked)) return Task.FromResult(false);

            var task = RefreshCoreAsync(source, http);
            _refreshing = task.IsCompleted ? null : task;
            return task;
        }
    }

    /// <summary>等到所有种类都拿到过数据（或试过并失败）为止。</summary>
    public static async Task EnsureSessionCatalogAsync(IDownloadSource source, HttpClient http, CancellationToken ct = default)
    {
        await EnsureFreshAsync(source, http).WaitAsync(ct).ConfigureAwait(false);
    }

    private static bool IsKindFreshLocked(string kind)
    {
        return Kinds.TryGetValue(kind, out var state) && state.HasData &&
               DateTimeOffset.Now - state.LastAttempt < FreshFor;
    }

    private static KindState StateFor(string kind)
    {
        if (!Kinds.TryGetValue(kind, out var state))
        {
            Kinds[kind] = state = new KindState();
        }
        return state;
    }

    private static async Task<bool> RefreshCoreAsync(IDownloadSource source, HttpClient http)
    {
        try
        {
            var results = await Task.WhenAll(OrderedKinds.Select(kind => RefreshKindAsync(kind, source, http)))
                .ConfigureAwait(false);
            return results.Any(changed => changed);
        }
        finally
        {
            lock (Gate)
            {
                _refreshing = null;
            }
        }
    }

    /// <summary>单个种类的刷新，单飞：同时在刷的只刷一次。失败不抛，回 false。</summary>
    private static Task<bool> RefreshKindAsync(
        string kind, IDownloadSource source, HttpClient http, bool ignoreRetryCooldown = false)
    {
        lock (Gate)
        {
            var state = StateFor(kind);
            if (state.Refreshing is { } running) return running;
            if (!ignoreRetryCooldown && DateTimeOffset.Now < state.RetryNotBefore) return Task.FromResult(false);

            // 刷新有可能同步就跑完了（上游秒回、或者同步失败）。那时它自己的 finally 已经把登记清过一次，
            // 这里就不能再拿一个已完成的任务占着位子 —— 否则以后每次刷新都把这一次的旧结果原样吐回来。
            // RefreshAsync / EnsureFreshAsync 里对 _refreshing 的处理是同一个道理。
            var task = RefreshKindCoreAsync(kind, state, source, http);
            state.Refreshing = task.IsCompleted ? null : task;
            return task;
        }
    }

    private static async Task<bool> RefreshKindCoreAsync(
        string kind, KindState state, IDownloadSource source, HttpClient http)
    {
        try
        {
            var defs = Endpoints[kind];
            EndpointState[] prior;
            lock (Gate)
            {
                prior = state.Endpoints;
            }

            var fetched = await Task.WhenAll(defs.Select(async (def, i) =>
            {
                var urls = def.ViaSource ? source.Candidates(def.Url) : new[] { def.Url };
                var previous = i < prior.Length ? prior[i] : null;
                using var timeout = new CancellationTokenSource(PerEndpointTimeout);
                var result = await HttpText.FetchConditionalAsync(
                        http, urls, previous?.Validators, timeout.Token, PerAttemptTimeout)
                    .ConfigureAwait(false);

                return result.NotModified && previous?.Data is not null
                    ? new EndpointState { Validators = result.Validators, FetchedAt = DateTimeOffset.Now, Data = previous.Data }
                    : new EndpointState { Validators = result.Validators, FetchedAt = DateTimeOffset.Now, Data = def.Parse(result.Text!) };
            })).ConfigureAwait(false);

            bool changed;
            lock (Gate)
            {
                changed = fetched.Length != prior.Length || fetched.Where((e, i) =>
                        e.Data?.Fingerprint != (i < prior.Length ? prior[i].Data?.Fingerprint : null))
                    .Any();
                state.Endpoints = fetched;
                state.LastAttempt = DateTimeOffset.Now;
                state.RetryNotBefore = default;
                state.LastError = null;
            }

            if (changed) SaveKind(kind);
            return changed;
        }
        catch (Exception ex)
        {
            // 拿不到就留着旧数据，过一会儿再试。刷新是后台的事，不把调用方带崩。
            lock (Gate)
            {
                state.LastAttempt = DateTimeOffset.Now;
                state.RetryNotBefore = DateTimeOffset.Now + RetryAfter;
                state.LastError = ex.Message;
            }
            return false;
        }
        finally
        {
            lock (Gate)
            {
                state.Refreshing = null;
            }
        }
    }

    /// <summary>测试用：清空内存状态，并把磁盘缓存指到别的目录。</summary>
    public static void ResetForTests(string? cacheDirectory = null)
    {
        lock (Gate)
        {
            Kinds.Clear();
            PerVersionCache.Clear();
            PerVersionInflight.Clear();
            _neoForgePrewarming = null;
            _refreshing = null;
            _cacheDirectory = cacheDirectory ?? Path.Combine(NclPaths.CacheDirectory, CacheFolderName);
        }
    }

    // ------------------------------------------------------------------
    // 解析
    // ------------------------------------------------------------------

    private static string Fingerprint(IEnumerable<string> values)
    {
        var builder = new StringBuilder();
        foreach (var value in values)
        {
            builder.Append(value).Append(',');
        }
        return builder.ToString();
    }

    private static VersionedPiece ToVersioned(Dictionary<string, List<LoaderBuildEntry>> grouped)
    {
        var ordered = grouped.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToArray();
        var index = ordered.ToDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<LoaderBuildEntry>)kv.Value.ToArray(),
            grouped.Comparer);
        return new VersionedPiece(index, Fingerprint(ordered.SelectMany(kv => kv.Value.Select(e => kv.Key + ":" + e.Version))));
    }

    private static VersionedPiece ParseForge(string xml)
    {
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

        return ToVersioned(grouped);
    }

    private static IReadOnlyList<LoaderBuildEntry> ParseBmclapiNeoForgeList(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return Array.Empty<LoaderBuildEntry>();

        var result = new List<LoaderBuildEntry>();
        var items = doc.RootElement.EnumerateArray().ToArray();
        for (var i = items.Length - 1; i >= 0 && result.Count < MaxVersions; i--)
        {
            var item = items[i];
            var version = item.TryGetProperty("version", out var vProp) ? vProp.GetString() : null;
            if (string.IsNullOrWhiteSpace(version)) continue;
            // 1.20.1 的早期条目（如 47.1.5）在 rawVersion 中带 MC 前缀，保留完整坐标方便安装器直接匹配。
            if (item.TryGetProperty("mcversion", out var mcProp) &&
                string.Equals(mcProp.GetString(), "1.20.1", StringComparison.Ordinal) &&
                !version.StartsWith("1.20.1-", StringComparison.Ordinal))
            {
                version = $"1.20.1-{version}";
            }
            if (result.Any(e => string.Equals(e.Version, version, StringComparison.Ordinal))) continue;
            result.Add(new LoaderBuildEntry(version));
        }

        return result;
    }

    private static IReadOnlyList<LoaderBuildEntry> ParseBmclapiForgeList(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return Array.Empty<LoaderBuildEntry>();

        var rows = new List<(long Build, string Version)>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var version = item.TryGetProperty("version", out var vProp) ? vProp.GetString() : null;
            if (string.IsNullOrWhiteSpace(version)) continue;
            var build = item.TryGetProperty("build", out var bProp) && bProp.TryGetInt64(out var b) ? b : 0;
            rows.Add((build, version));
        }

        return rows
            .OrderByDescending(r => r.Build)
            .Select(r => r.Version)
            .Distinct(StringComparer.Ordinal)
            .Take(MaxVersions)
            .Select(v => new LoaderBuildEntry(v))
            .ToArray();
    }

    private static VersionedPiece ParseNeoForge(string xml)
    {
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

        return ToVersioned(grouped);
    }

    private static VersionedPiece ParseOptiFine(string json)
    {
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

        return ToVersioned(grouped);
    }

    private static GamesPiece ParseGames(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var games = new List<string>();
        foreach (var entry in doc.RootElement.EnumerateArray())
        {
            if (entry.TryGetProperty("version", out var vProp) && vProp.GetString() is { Length: > 0 } mc)
            {
                games.Add(mc);
            }
        }

        return new GamesPiece(new HashSet<string>(games, StringComparer.Ordinal), Fingerprint(games));
    }

    private static BuildsPiece ParseLoaderBuilds(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var builds = new List<LoaderBuildEntry>();
        foreach (var entry in doc.RootElement.EnumerateArray().Take(MaxVersions))
        {
            if (entry.TryGetProperty("version", out var vProp) && vProp.GetString() is { Length: > 0 } ver)
            {
                builds.Add(new LoaderBuildEntry(ver));
            }
        }

        return new BuildsPiece(builds, Fingerprint(builds.Select(b => b.Version)));
    }

    private static VersionedPiece ParseModrinth(string json, string requiredLoader)
    {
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

        return ToVersioned(grouped);
    }
}
