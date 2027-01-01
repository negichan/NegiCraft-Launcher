using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace NegiCraftLauncher.Core.Settings;

/// <summary>
/// Batched disk cache for local mod jar metadata under <c>NCL/cache/mod-meta-cache.json</c>.
/// Merges updates atomically so concurrent scans across multiple instances never overwrite each other.
/// </summary>
public static class ModMetaDiskCache
{
    public sealed record CachedEntry(string Stamp, ModMeta? Meta);

    private const int MaxEntries = 3000;
    private static readonly object FileLock = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
    };

    public static string FilePath => Path.Combine(NclPaths.CacheDirectory, "mod-meta-cache.json");

    public static Dictionary<string, (string Stamp, ModMeta? Meta)> Load()
    {
        lock (FileLock)
        {
            var result = new Dictionary<string, (string Stamp, ModMeta? Meta)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(FilePath)) return result;
                var json = File.ReadAllText(FilePath);
                var data = JsonSerializer.Deserialize<Dictionary<string, CachedEntry>>(json, JsonOptions);
                if (data is null) return result;
                foreach (var (key, entry) in data)
                {
                    if (!string.IsNullOrEmpty(key) && entry is not null)
                        result[key] = (entry.Stamp, entry.Meta);
                }
            }
            catch
            {
                // Corrupt cache falls back cleanly to fresh scan.
            }
            return result;
        }
    }

    public static void MergeAndSave(IEnumerable<KeyValuePair<string, (string Stamp, ModMeta? Meta)>> updates)
    {
        var list = updates.ToList();
        if (list.Count == 0) return;

        lock (FileLock)
        {
            try
            {
                Directory.CreateDirectory(NclPaths.CacheDirectory);
                var merged = new Dictionary<string, CachedEntry>(StringComparer.OrdinalIgnoreCase);
                if (File.Exists(FilePath))
                {
                    try
                    {
                        var oldJson = File.ReadAllText(FilePath);
                        var existing = JsonSerializer.Deserialize<Dictionary<string, CachedEntry>>(oldJson, JsonOptions);
                        if (existing is not null)
                        {
                            foreach (var (k, v) in existing)
                            {
                                if (!string.IsNullOrEmpty(k) && v is not null)
                                    merged[k] = v;
                            }
                        }
                    }
                    catch { }
                }

                foreach (var (path, (stamp, meta)) in list)
                {
                    if (!string.IsNullOrEmpty(path))
                        merged[path] = new CachedEntry(stamp, meta);
                }

                // Prune stale paths if cache grows beyond limit.
                if (merged.Count > MaxEntries)
                {
                    foreach (var key in merged.Keys.ToList())
                    {
                        if (!File.Exists(key)) merged.Remove(key);
                        if (merged.Count <= MaxEntries) break;
                    }
                    if (merged.Count > MaxEntries)
                    {
                        foreach (var key in merged.Keys.Take(merged.Count - MaxEntries).ToList())
                            merged.Remove(key);
                    }
                }

                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(merged, JsonOptions));
                File.Move(tmp, FilePath, overwrite: true);
            }
            catch
            {
                // Never fail mod list refresh if disk cache cannot be written.
            }
        }
    }
}
