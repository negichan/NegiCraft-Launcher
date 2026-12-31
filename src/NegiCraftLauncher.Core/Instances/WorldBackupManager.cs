using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NegiCraftLauncher.Core.Instances;

public sealed record WorldBackupEntry(string FileName, string FilePath, long SizeBytes, DateTime CreatedAt);

/// <summary>
/// Wraps <see cref="WorldManager.BackupWorldAsync"/> with automatic multi-world backups
/// and retention pruning by both backup count and total size cap.
/// </summary>
public static class WorldBackupManager
{
    public static string BackupsDirectory(string gameDirectory) =>
        Path.Combine(gameDirectory, "backups");

    public static IReadOnlyList<WorldBackupEntry> ListBackups(string gameDirectory)
    {
        var dir = BackupsDirectory(gameDirectory);
        if (!Directory.Exists(dir)) return Array.Empty<WorldBackupEntry>();

        var result = new List<WorldBackupEntry>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.zip", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var fi = new FileInfo(file);
                result.Add(new WorldBackupEntry(fi.Name, fi.FullName, fi.Length, fi.LastWriteTime));
            }
            catch { }
        }

        return result.OrderByDescending(b => b.CreatedAt).ToList();
    }

    public static async Task<IReadOnlyList<string>> BackupAllWorldsAsync(
        string gameDirectory,
        int maxCount = 5,
        long maxTotalBytes = 1024L * 1024L * 1024L,
        CancellationToken ct = default)
    {
        var worlds = WorldManager.ListWorlds(gameDirectory);
        if (worlds.Count == 0) return Array.Empty<string>();

        var backupDir = BackupsDirectory(gameDirectory);
        var created = new List<string>(worlds.Count);

        foreach (var world in worlds)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var archive = await WorldManager.BackupWorldAsync(world.FolderPath, backupDir, ct)
                    .ConfigureAwait(false);
                created.Add(archive);
            }
            catch
            {
                // Best-effort per world; never block launch if one world is locked or unreadable.
            }
        }

        PruneBackups(backupDir, maxCount, maxTotalBytes);
        return created;
    }

    public static int PruneBackups(string backupDirectory, int maxCount, long maxTotalBytes)
    {
        if (!Directory.Exists(backupDirectory)) return 0;

        var files = new List<FileInfo>();
        foreach (var path in Directory.EnumerateFiles(backupDirectory, "*.zip", SearchOption.TopDirectoryOnly))
        {
            try { files.Add(new FileInfo(path)); } catch { }
        }

        files.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));

        var deleted = 0;
        long keptBytes = 0;
        var keptCount = 0;

        foreach (var fi in files)
        {
            var overCount = maxCount > 0 && keptCount >= maxCount;
            var overSize = maxTotalBytes > 0 && keptBytes + fi.Length > maxTotalBytes && keptCount > 0;

            if (overCount || overSize)
            {
                try
                {
                    fi.Delete();
                    deleted++;
                }
                catch { }
                continue;
            }

            keptCount++;
            keptBytes += fi.Length;
        }

        return deleted;
    }
}
