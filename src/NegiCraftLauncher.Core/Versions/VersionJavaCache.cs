using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.Core.Versions;

/// <summary>
/// Caches each Minecraft version's real <c>javaVersion.majorVersion</c> from its version JSON
/// (since <c>version_manifest_v2.json</c> does not include Java requirements), with an instant
/// local fallback rule for initial display and offline use.
/// </summary>
public static class VersionJavaCache
{
    private static readonly object Sync = new();
    private static readonly string CachePath = Path.Combine(NclPaths.CacheDirectory, "version-java-map.json");
    private static Dictionary<string, int>? _cache;
    private static int _saveScheduled;

    private static Dictionary<string, int> EnsureLoadedLocked()
    {
        if (_cache is not null) return _cache;

        var loaded = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(CachePath))
            {
                var json = File.ReadAllText(CachePath);
                var parsed = JsonSerializer.Deserialize<Dictionary<string, int>>(json);
                if (parsed is not null)
                {
                    foreach (var (k, v) in parsed)
                    {
                        if (!string.IsNullOrWhiteSpace(k) && v >= 8)
                            loaded[k] = v;
                    }
                }
            }
        }
        catch
        {
            // Corrupted cache should never break version browsing; it will repopulate cleanly.
        }

        _cache = loaded;
        return loaded;
    }

    public static bool TryGet(string versionId, out int major)
    {
        if (string.IsNullOrWhiteSpace(versionId))
        {
            major = 0;
            return false;
        }

        lock (Sync)
        {
            return EnsureLoadedLocked().TryGetValue(versionId, out major);
        }
    }

    public static void Set(string versionId, int major)
    {
        if (string.IsNullOrWhiteSpace(versionId) || major < 8) return;

        var changed = false;
        lock (Sync)
        {
            var cache = EnsureLoadedLocked();
            if (!cache.TryGetValue(versionId, out var existing) || existing != major)
            {
                cache[versionId] = major;
                changed = true;
            }
        }

        if (changed) ScheduleSave();
    }

    private static void ScheduleSave()
    {
        if (Interlocked.Exchange(ref _saveScheduled, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(600).ConfigureAwait(false);
                Dictionary<string, int> snapshot;
                lock (Sync)
                {
                    Interlocked.Exchange(ref _saveScheduled, 0);
                    snapshot = new Dictionary<string, int>(EnsureLoadedLocked(), StringComparer.OrdinalIgnoreCase);
                }

                Directory.CreateDirectory(NclPaths.CacheDirectory);
                var temp = CachePath + ".tmp";
                var json = JsonSerializer.Serialize(snapshot);
                await File.WriteAllTextAsync(temp, json).ConfigureAwait(false);
                File.Move(temp, CachePath, overwrite: true);
            }
            catch
            {
                Interlocked.Exchange(ref _saveScheduled, 0);
            }
        });
    }

    /// <summary>
    /// Instant local rule used before the real version JSON is fetched (or while offline).
    /// Minecraft 26.1 Snapshot 1 (2025-12-16) raised the minimum runtime to Java 25.
    /// </summary>
    public static int FallbackMajor(VersionSummary version)
    {
        if (version.Type == "release")
        {
            var parts = version.Id.Split('.');
            if (parts.Length >= 1 && int.TryParse(parts[0], out var major))
            {
                if (major >= 26) return 25;
                if (major == 1 && parts.Length >= 2 && int.TryParse(parts[1], out var minor))
                {
                    if (minor >= 21) return 21;
                    if (minor == 20 && parts.Length >= 3 && int.TryParse(parts[2], out var patch))
                        return patch >= 5 ? 21 : 17;
                    if (minor >= 18) return 17;
                    if (minor == 17) return 16;
                    return 8;
                }
            }
        }

        var released = version.EffectiveDate.UtcDateTime;
        if (released >= new DateTime(2025, 12, 16, 0, 0, 0, DateTimeKind.Utc)) return 25;
        if (released >= new DateTime(2024, 4, 1, 0, 0, 0, DateTimeKind.Utc)) return 21;
        if (released >= new DateTime(2021, 11, 1, 0, 0, 0, DateTimeKind.Utc)) return 17;
        if (released >= new DateTime(2021, 6, 1, 0, 0, 0, DateTimeKind.Utc)) return 16;
        return 8;
    }

    /// <summary>
    /// Fetches <c>javaVersion.majorVersion</c> from the version's manifest JSON via the active
    /// download source (with mirror fallback) and caches the result locally.
    /// Returns <c>null</c> if all candidates fail.
    /// </summary>
    public static async Task<int?> FetchMajorAsync(
        string versionId,
        string versionUrl,
        IDownloadSource source,
        HttpClient http,
        CancellationToken ct = default)
    {
        if (TryGet(versionId, out var cached)) return cached;
        if (string.IsNullOrWhiteSpace(versionUrl)) return null;

        foreach (var candidate in source.Candidates(versionUrl))
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, candidate);
                using var res = await http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
                if (!res.IsSuccessStatusCode) continue;

                await using var stream = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

                var major = 8;
                if (doc.RootElement.TryGetProperty("javaVersion", out var jv) &&
                    jv.ValueKind == JsonValueKind.Object &&
                    jv.TryGetProperty("majorVersion", out var mv) &&
                    mv.TryGetInt32(out var parsed) &&
                    parsed >= 8)
                {
                    major = parsed;
                }

                Set(versionId, major);
                return major;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Try the next mirror candidate.
            }
        }

        return null;
    }
}
