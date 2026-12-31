using System;
using System.IO;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.Core.Settings;

public sealed record CacheStorageSnapshot(
    long ImageCacheBytes,
    long VideoCacheBytes,
    long TempDownloadBytes,
    long LogsBytes)
{
    public long TotalBytes => ImageCacheBytes + VideoCacheBytes + TempDownloadBytes + LogsBytes;
}

/// <summary>
/// Scans and safely cleans ephemeral launcher storage under <c>NCL/cache</c> and <c>NCL/logs</c>.
/// Preserves <c>crash-history.json</c>, settings, accounts, version metadata, and authlib-injector jars.
/// </summary>
public static class CacheStorageManager
{
    private static readonly string[] TempSubdirectories =
    {
        "modpack-loader",
        "modrinth-packs",
        "update",
    };

    public static string VideoCacheDirectory => Path.Combine(NclPaths.CacheDirectory, "background-video");

    public static CacheStorageSnapshot Scan()
    {
        var imageBytes = ImageDiskCache.GetStats().Bytes;
        var videoBytes = ComputeDirectoryBytes(VideoCacheDirectory);
        long tempBytes = 0;
        foreach (var sub in TempSubdirectories)
        {
            tempBytes += ComputeDirectoryBytes(Path.Combine(NclPaths.CacheDirectory, sub));
        }

        var logsBytes = ComputeLogsBytes(NclPaths.LogDirectory);
        return new CacheStorageSnapshot(imageBytes, videoBytes, tempBytes, logsBytes);
    }

    public static long CleanAll()
    {
        var before = Scan().TotalBytes;

        ImageDiskCache.Clear();
        ClearDirectoryFiles(VideoCacheDirectory);
        foreach (var sub in TempSubdirectories)
        {
            ClearDirectoryFiles(Path.Combine(NclPaths.CacheDirectory, sub));
        }

        ClearLogFiles(NclPaths.LogDirectory);

        var after = Scan().TotalBytes;
        return Math.Max(0, before - after);
    }

    private static long ComputeDirectoryBytes(string path)
    {
        if (!Directory.Exists(path)) return 0;
        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; } catch { }
            }
        }
        catch { }
        return total;
    }

    private static long ComputeLogsBytes(string logsRoot)
    {
        if (!Directory.Exists(logsRoot)) return 0;
        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(logsRoot, "*", SearchOption.AllDirectories))
            {
                if (IsPreservedLogFile(file)) continue;
                try { total += new FileInfo(file).Length; } catch { }
            }
        }
        catch { }
        return total;
    }

    private static void ClearDirectoryFiles(string path)
    {
        if (!Directory.Exists(path)) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try { File.Delete(file); } catch { }
            }
            foreach (var dir in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories))
            {
                try
                {
                    if (Directory.Exists(dir) &&
                        !Directory.EnumerateFileSystemEntries(dir).GetEnumerator().MoveNext())
                    {
                        Directory.Delete(dir, recursive: false);
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    private static void ClearLogFiles(string logsRoot)
    {
        if (!Directory.Exists(logsRoot)) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(logsRoot, "*", SearchOption.AllDirectories))
            {
                if (IsPreservedLogFile(file)) continue;
                try { File.Delete(file); } catch { }
            }
        }
        catch { }
    }

    private static bool IsPreservedLogFile(string path) =>
        string.Equals(Path.GetFileName(path), "crash-history.json", StringComparison.OrdinalIgnoreCase);
}
