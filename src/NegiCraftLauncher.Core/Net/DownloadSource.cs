using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Settings;

namespace NegiCraftLauncher.Core.Net;

/// <summary>
/// Maps the absolute URLs found inside Mojang's metadata onto a mirror.
/// </summary>
public interface IDownloadSource
{
    string DisplayName { get; }
    string VersionManifestUrl { get; }

    /// <summary>Rewrite one metadata-provided URL for this source.</summary>
    string Map(string url);

    /// <summary>Urls to try in order: the mirror first, Mojang as a safety net.</summary>
    IReadOnlyList<string> Candidates(string url);
}

public sealed class OfficialDownloadSource : IDownloadSource
{
    public static readonly OfficialDownloadSource Instance = new();

    public string DisplayName => "官方源";

    public string VersionManifestUrl => "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";

    public string Map(string url) => url;

    public IReadOnlyList<string> Candidates(string url) => new[] { url };
}

/// <summary>
/// BMCLAPI is a community mirror sponsored by bangbang93; the launcher must credit it wherever the
/// source is selectable.
/// </summary>
public sealed class BmclapiDownloadSource : IDownloadSource
{
    public const string Host = "bmclapi2.bangbang93.com";

    public static readonly BmclapiDownloadSource Instance = new();

    private static readonly Dictionary<string, string> HostMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["launchermeta.mojang.com"] = Host,
        ["launcher.mojang.com"] = Host,
        ["piston-meta.mojang.com"] = Host,
        ["piston-data.mojang.com"] = Host,
        ["sessionserver.mojang.com"] = Host,
        ["authserver.mojang.com"] = Host,
        ["resources.download.minecraft.net"] = Host + "/assets",
        ["libraries.minecraft.net"] = Host + "/maven",
        ["maven.minecraftforge.net"] = Host + "/maven",
        ["files.minecraftforge.net"] = Host + "/maven",
        ["maven.neoforged.net"] = Host + "/maven",
        ["meta.fabricmc.net"] = Host + "/fabric-meta",
        ["maven.fabricmc.net"] = Host + "/maven",
        ["maven.quiltmc.org"] = Host + "/maven",
    };

    public string DisplayName => "镜像源";

    public string VersionManifestUrl => $"https://{Host}/mc/game/version_manifest_v2.json";

    public string Map(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return url;

        if (!HostMap.TryGetValue(uri.Host, out var replacement)) return url;

        var builder = new UriBuilder(uri) { Host = Host, Port = -1 };
        var path = uri.AbsolutePath;
        // maven.neoforged.net 的制品路径带 /releases/ 前缀，BMCLAPI 镜像下直接挂在 /maven/ 后面。
        if (string.Equals(uri.Host, "maven.neoforged.net", StringComparison.OrdinalIgnoreCase) &&
            path.StartsWith("/releases/", StringComparison.OrdinalIgnoreCase))
        {
            path = path["/releases".Length..];
        }
        var suffix = replacement.Contains('/') ? replacement[(replacement.IndexOf('/') + 1)..] : "";
        builder.Path = string.IsNullOrEmpty(suffix) ? path : "/" + suffix + path;
        // .NET Uri.ToString() 会把 %2B 还原成 '+'，而 BMCLAPI 对含 '+' 的 Maven 路径路由与 '%2B' 不同；
        // 使用 AbsoluteUri 并显式转义 '+' 可稳定命中健康镜像节点。
        var mapped = builder.Uri.AbsoluteUri;
        return mapped.Contains('+') ? mapped.Replace("+", "%2B") : mapped;
    }

    public IReadOnlyList<string> Candidates(string url)
    {
        var mapped = Map(url);
        if (mapped != url) return new[] { mapped, url };
        return McimMirror.FileCandidates(url);
    }
}

/// <summary>
/// MCIM (mcimirror.top) 镜像：为 Modrinth / CurseForge 的 API 与文件 CDN 提供国内加速。
/// 失败时自动回退至官方地址。
/// </summary>
public static class McimMirror
{
    public const string Host = "mod.mcimirror.top";
    public const string ModrinthApiRoot = "https://mod.mcimirror.top/modrinth/v2";
    public const string CurseForgeApiRoot = "https://mod.mcimirror.top/curseforge/v1";

    /// <summary>由设置层同步：版本列表源（含模组/光影/资源包信息 API）是否使用镜像源。</summary>
    public static bool UseMirrorForMetadata { get; set; } = true;

    /// <summary>由设置层同步：下载源（含模组/光影/资源包 CDN）是否使用镜像源。</summary>
    public static bool UseMirrorForDownloads { get; set; } = true;

    public static IReadOnlyList<string> ModrinthApiCandidates(string officialUrl)
    {
        if (!UseMirrorForMetadata) return new[] { officialUrl };
        var mirrored = officialUrl.Replace("https://api.modrinth.com/v2", ModrinthApiRoot, StringComparison.OrdinalIgnoreCase);
        return mirrored == officialUrl ? new[] { officialUrl } : new[] { mirrored, officialUrl };
    }

    public static IReadOnlyList<string> CurseForgeApiCandidates(string officialUrl)
    {
        if (!UseMirrorForMetadata) return new[] { officialUrl };
        var mirrored = officialUrl.Replace("https://api.curseforge.com/v1", CurseForgeApiRoot, StringComparison.OrdinalIgnoreCase);
        return mirrored == officialUrl ? new[] { officialUrl } : new[] { mirrored, officialUrl };
    }

    public static IReadOnlyList<string> FileCandidates(string url)
    {
        if (!UseMirrorForDownloads) return new[] { url };
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return new[] { url };
        // mediafilez.forgecdn.net 不替换，仅替换 cdn.modrinth.com 与 edge.forgecdn.net。
        if (!uri.Host.Equals("cdn.modrinth.com", StringComparison.OrdinalIgnoreCase) &&
            !uri.Host.Equals("edge.forgecdn.net", StringComparison.OrdinalIgnoreCase))
        {
            return new[] { url };
        }
        var builder = new UriBuilder(uri) { Host = Host, Port = -1 };
        var mirrored = builder.Uri.AbsoluteUri;
        return mirrored == url ? new[] { url } : new[] { mirrored, url };
    }
}

public static class DownloadSources
{
    public static IDownloadSource Resolve(DownloadSource source) => source switch
    {
        DownloadSource.Official => OfficialDownloadSource.Instance,
        _ => BmclapiDownloadSource.Instance,
    };

    public static IEnumerable<(DownloadSource Value, string Label)> Selectable { get; } = new[]
    {
        (DownloadSource.Official, OfficialDownloadSource.Instance.DisplayName),
        (DownloadSource.Bmclapi, BmclapiDownloadSource.Instance.DisplayName),
    };
}

public sealed record SourceLatency(string Name, int? LatencyMs);

/// <summary>
/// "自动" resolves once per run by timing the version manifest on each source, then behaves like the winner.
/// </summary>
public sealed class AutoDownloadSource : IDownloadSource
{
    private static readonly Lazy<AutoDownloadSource> LazyInstance = new(() => new AutoDownloadSource());
    public static AutoDownloadSource Current => LazyInstance.Value;

    private IDownloadSource? _winner;

    public IDownloadSource Winner => _winner ??= OfficialDownloadSource.Instance;

    public IReadOnlyList<SourceLatency> LastProbeResults { get; private set; } = Array.Empty<SourceLatency>();

    public void SetWinner(IDownloadSource source) => _winner = source;

    public string DisplayName => Winner.DisplayName;
    public string VersionManifestUrl => Winner.VersionManifestUrl;
    public string Map(string url) => Winner.Map(url);
    public IReadOnlyList<string> Candidates(string url)
    {
        if (Winner is BmclapiDownloadSource)
        {
            return BmclapiDownloadSource.Instance.Candidates(url);
        }

        // 官方胜出时也保留 BMCLAPI 作为兜底回退，避免单个文件卡死或失败。
        var mapped = BmclapiDownloadSource.Instance.Map(url);
        return mapped == url ? new[] { url } : new[] { url, mapped };
    }

    public static async Task<IDownloadSource> ProbeAsync(HttpClient http, CancellationToken ct = default)
    {
        var candidates = new IDownloadSource[] { OfficialDownloadSource.Instance, BmclapiDownloadSource.Instance };
        var probeTimeout = TimeSpan.FromSeconds(4);

        var timings = await Task.WhenAll(candidates.Select(async source =>
        {
            using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probeCts.CancelAfter(probeTimeout);
            var started = Stopwatch.GetTimestamp();
            try
            {
                // BMCLAPI 的中心入口会 302 到随机社区节点；测速时只探测中心响应，避免单个坏节点
                // TLS RST 就误判整个 BMCLAPI 不可达。
                var isBmclapi = source is BmclapiDownloadSource && ReferenceEquals(http, NclHttp.Shared);
                var client = isBmclapi ? NclHttp.SharedNoRedirect : http;
                using var response = await client.GetAsync(source.VersionManifestUrl,
                    HttpCompletionOption.ResponseHeadersRead, probeCts.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                    return Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (isBmclapi &&
                    response.StatusCode is System.Net.HttpStatusCode.Found or System.Net.HttpStatusCode.MovedPermanently
                        or System.Net.HttpStatusCode.TemporaryRedirect or System.Net.HttpStatusCode.PermanentRedirect &&
                    response.Headers.Location is not null)
                    return Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                // 429 说明节点可达但短时限流，不应据此把整次会话永久切去国内可能不通的官源。
                if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                    return Stopwatch.GetElapsedTime(started).TotalMilliseconds + 100;
                return double.MaxValue;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                return double.MaxValue;
            }
        })).ConfigureAwait(false);

        var results = new SourceLatency[candidates.Length];
        var bestIndex = 0;
        for (var i = 0; i < candidates.Length; i++)
        {
            results[i] = new SourceLatency(
                candidates[i].DisplayName,
                timings[i] < double.MaxValue ? Math.Max(1, (int)Math.Round(timings[i])) : null);
            if (i > 0 && timings[i] < timings[bestIndex]) bestIndex = i;
        }

        var best = candidates[bestIndex];
        Current.LastProbeResults = results;
        Current.SetWinner(best);
        return best;
    }
}
