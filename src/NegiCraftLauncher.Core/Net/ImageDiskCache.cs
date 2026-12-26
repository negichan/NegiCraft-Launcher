using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace NegiCraftLauncher.Core.Net;

/// <summary>
/// 远程图标与封面图的跨平台磁盘缓存（位于 <c>cache/images</c>）。
/// <para>文件名使用 URL 的 SHA-256 哈希，原子落盘避免并发半写；<c>maxCacheMb &lt;= 0</c> 表示不限容量。</para>
/// </summary>
public static class ImageDiskCache
{
    private static readonly object PruneLock = new();
    private static int _writesSincePrune;

    public static string CacheRoot => Path.Combine(NclPaths.CacheDirectory, "images");

    public static string PathForUrl(string url)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(url));
        var name = Convert.ToHexString(hash).ToLowerInvariant();
        return Path.Combine(CacheRoot, name + ".img");
    }

    public static byte[]? TryRead(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        try
        {
            var path = PathForUrl(url);
            if (!File.Exists(path)) return null;
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0) return null;

            // 低频刷新 mtime 以近似 LRU，避免每次命中都写磁盘元数据。
            try
            {
                var now = DateTime.UtcNow;
                if ((now - File.GetLastWriteTimeUtc(path)).TotalHours >= 1)
                {
                    File.SetLastWriteTimeUtc(path, now);
                }
            }
            catch
            {
            }

            return bytes;
        }
        catch
        {
            return null;
        }
    }

    public static void Save(string url, byte[] bytes, int maxCacheMb)
    {
        if (string.IsNullOrWhiteSpace(url) || bytes.Length == 0) return;
        try
        {
            Directory.CreateDirectory(CacheRoot);
            var target = PathForUrl(url);
            var tmp = $"{target}.{Environment.CurrentManagedThreadId}.{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, target, overwrite: true);

            if (maxCacheMb > 0 && Interlocked.Increment(ref _writesSincePrune) >= 24)
            {
                Interlocked.Exchange(ref _writesSincePrune, 0);
                Prune(maxCacheMb);
            }
        }
        catch
        {
        }
    }

    public static (long Bytes, int Files) GetStats()
    {
        try
        {
            if (!Directory.Exists(CacheRoot)) return (0, 0);
            long total = 0;
            var count = 0;
            foreach (var file in Directory.EnumerateFiles(CacheRoot, "*.img", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    total += new FileInfo(file).Length;
                    count++;
                }
                catch
                {
                }
            }
            return (total, count);
        }
        catch
        {
            return (0, 0);
        }
    }

    public static void Prune(int maxCacheMb)
    {
        if (maxCacheMb <= 0) return;
        var limitBytes = maxCacheMb * 1024L * 1024L;
        lock (PruneLock)
        {
            try
            {
                if (!Directory.Exists(CacheRoot)) return;
                var files = new DirectoryInfo(CacheRoot)
                    .EnumerateFiles("*.img", SearchOption.TopDirectoryOnly)
                    .Select(f =>
                    {
                        try { return (Info: f, Length: f.Length, Time: f.LastWriteTimeUtc); }
                        catch { return (Info: f, Length: 0L, Time: DateTime.MaxValue); }
                    })
                    .OrderBy(x => x.Time)
                    .ToList();

                var total = files.Sum(x => x.Length);
                if (total <= limitBytes) return;

                foreach (var item in files)
                {
                    if (total <= limitBytes) break;
                    try
                    {
                        item.Info.Delete();
                        total -= item.Length;
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }
    }

    public static void Clear()
    {
        lock (PruneLock)
        {
            try
            {
                if (!Directory.Exists(CacheRoot)) return;
                foreach (var file in Directory.EnumerateFiles(CacheRoot))
                {
                    try { File.Delete(file); } catch { }
                }
            }
            catch
            {
            }
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024L * 1024L) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024L * 1024L) return $"{bytes / (1024.0 * 1024.0):F1} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }
}
