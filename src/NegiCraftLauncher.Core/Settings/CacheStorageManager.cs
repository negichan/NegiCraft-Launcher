using System;
using System.Collections.Generic;
using System.IO;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.Core.Settings;

public sealed record CacheStorageSnapshot(
    long ImageCacheBytes,
    long VideoCacheBytes,
    long TempDownloadBytes,
    long LogsBytes,
    long SkinCacheBytes = 0)
{
    public long TotalBytes => ImageCacheBytes + VideoCacheBytes + TempDownloadBytes + LogsBytes;
}

/// <summary>
/// Scans and safely cleans ephemeral launcher storage under <c>NCL/cache</c> and <c>NCL/logs</c>.
/// Preserves <c>crash-history.json</c>, settings, accounts, version metadata, managed Java, and authlib-injector jars.
/// </summary>
public static class CacheStorageManager
{
    private static readonly string[] TempSubdirectories =
    {
        "modpack-loader",
        "modpack-stage",
        "modrinth-packs",
        "loaders",
        "update",
    };

    private static readonly string[] StrayTempExtensions =
    {
        ".nclpart",
        ".nclseg",
        ".ncldl",
    };

    public static string VideoCacheDirectory => Path.Combine(NclPaths.CacheDirectory, "background-video");

    public static CacheStorageSnapshot Scan()
    {
        var imageBytes = ImageDiskCache.GetStats().Bytes;
        var videoBytes = ComputeDirectoryBytes(VideoCacheDirectory);
        long tempBytes = 0;
        var coveredRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.GetFullPath(Path.Combine(NclPaths.CacheDirectory, "images")),
            Path.GetFullPath(VideoCacheDirectory),
        };
        foreach (var skinDir in EnumerateSkinCacheDirectories())
        {
            coveredRoots.Add(Path.GetFullPath(skinDir));
        }

        foreach (var sub in TempSubdirectories)
        {
            var dir = Path.Combine(NclPaths.CacheDirectory, sub);
            coveredRoots.Add(Path.GetFullPath(dir));
            tempBytes += ComputeDirectoryBytes(dir);
        }

        foreach (var stageDir in EnumerateUpgradeStageDirectories())
        {
            coveredRoots.Add(Path.GetFullPath(stageDir));
            tempBytes += ComputeDirectoryBytes(stageDir);
        }

        tempBytes += ComputeStrayTempFileBytes(NclPaths.CacheDirectory, coveredRoots);

        var logsBytes = ComputeLogsBytes(NclPaths.LogDirectory);
        foreach (var crashLog in EnumerateLauncherCrashLogs())
        {
            try { if (File.Exists(crashLog)) logsBytes += new FileInfo(crashLog).Length; } catch { }
        }

        long skinBytes = 0;
        foreach (var skinDir in EnumerateSkinCacheDirectories())
        {
            skinBytes += ComputeDirectoryBytes(skinDir);
        }

        return new CacheStorageSnapshot(imageBytes, videoBytes, tempBytes, logsBytes, skinBytes);
    }

    public static long CleanAll(bool includeSkins = false)
    {
        var beforeSnap = Scan();
        var before = beforeSnap.TotalBytes + (includeSkins ? beforeSnap.SkinCacheBytes : 0);

        ImageDiskCache.Clear();
        ClearDirectoryFiles(VideoCacheDirectory);

        var coveredRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.GetFullPath(Path.Combine(NclPaths.CacheDirectory, "images")),
            Path.GetFullPath(VideoCacheDirectory),
        };
        foreach (var skinDir in EnumerateSkinCacheDirectories())
        {
            coveredRoots.Add(Path.GetFullPath(skinDir));
        }

        foreach (var sub in TempSubdirectories)
        {
            var dir = Path.Combine(NclPaths.CacheDirectory, sub);
            coveredRoots.Add(Path.GetFullPath(dir));
            ClearDirectoryFiles(dir);
        }

        foreach (var stageDir in EnumerateUpgradeStageDirectories())
        {
            coveredRoots.Add(Path.GetFullPath(stageDir));
            try { Directory.Delete(stageDir, recursive: true); } catch { ClearDirectoryFiles(stageDir); }
        }

        DeleteStrayTempFiles(NclPaths.CacheDirectory, coveredRoots);

        ClearLogFiles(NclPaths.LogDirectory);
        foreach (var crashLog in EnumerateLauncherCrashLogs())
        {
            try { if (File.Exists(crashLog)) File.Delete(crashLog); } catch { }
        }

        if (includeSkins)
        {
            foreach (var skinDir in EnumerateSkinCacheDirectories())
            {
                ClearDirectoryFiles(skinDir);
            }
        }

        var afterSnap = Scan();
        var after = afterSnap.TotalBytes + (includeSkins ? afterSnap.SkinCacheBytes : 0);
        return Math.Max(0, before - after);
    }

    private static IEnumerable<string> EnumerateUpgradeStageDirectories()
    {
        if (!Directory.Exists(NclPaths.CacheDirectory)) yield break;
        string[] dirs;
        try { dirs = Directory.GetDirectories(NclPaths.CacheDirectory, "upgrade-stage-*", SearchOption.TopDirectoryOnly); }
        catch { yield break; }
        foreach (var dir in dirs) yield return dir;
    }

    private static IEnumerable<string> EnumerateSkinCacheDirectories()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { NclPaths.CacheDirectory, Path.Combine(NclPaths.GlobalAppDataRoot, "cache") })
        {
            var dir = Path.Combine(root, "skins");
            if (seen.Add(Path.GetFullPath(dir))) yield return dir;
        }
    }

    private static IEnumerable<string> EnumerateLauncherCrashLogs()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { NclPaths.AppDataRoot, NclPaths.GlobalAppDataRoot })
        {
            var file = Path.Combine(root, "crash.log");
            if (seen.Add(Path.GetFullPath(file))) yield return file;
        }
    }

    private static bool IsStrayTempFile(string path)
    {
        var ext = Path.GetExtension(path);
        foreach (var target in StrayTempExtensions)
        {
            if (string.Equals(ext, target, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static bool IsUnderAnyRoot(string path, HashSet<string> roots)
    {
        var full = Path.GetFullPath(path);
        foreach (var root in roots)
        {
            if (full.Equals(root, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static long ComputeStrayTempFileBytes(string cacheRoot, HashSet<string> coveredRoots)
    {
        if (!Directory.Exists(cacheRoot)) return 0;
        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(cacheRoot, "*", SearchOption.AllDirectories))
            {
                if (IsUnderAnyRoot(file, coveredRoots) || !IsStrayTempFile(file)) continue;
                try { total += new FileInfo(file).Length; } catch { }
            }
        }
        catch { }
        return total;
    }

    private static void DeleteStrayTempFiles(string cacheRoot, HashSet<string> coveredRoots)
    {
        if (!Directory.Exists(cacheRoot)) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(cacheRoot, "*", SearchOption.AllDirectories))
            {
                if (IsUnderAnyRoot(file, coveredRoots) || !IsStrayTempFile(file)) continue;
                try { File.Delete(file); } catch { }
            }
        }
        catch { }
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
