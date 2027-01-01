using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NegiCraftLauncher.Core.Instances;

public sealed record WorldInfo(
    string FolderName,
    string FolderPath,
    long SizeBytes,
    DateTime LastModifiedUtc,
    bool HasIcon);

/// <summary>
/// Manages singleplayer save folders under <c>&lt;gameDirectory&gt;/saves</c>:
/// listing, ZIP backup, safe ZIP restore (Zip Slip protected), and recycle-bin deletion.
/// </summary>
public static class WorldManager
{
    public static string SavesDirectory(string gameDirectory) => Path.Combine(gameDirectory, "saves");

    public static IReadOnlyList<WorldInfo> ListWorlds(string gameDirectory)
    {
        var saves = SavesDirectory(gameDirectory);
        if (!Directory.Exists(saves)) return Array.Empty<WorldInfo>();

        var result = new List<WorldInfo>();
        foreach (var dir in Directory.EnumerateDirectories(saves))
        {
            var levelDat = Path.Combine(dir, "level.dat");
            if (!File.Exists(levelDat)) continue;

            var lastWrite = File.GetLastWriteTimeUtc(levelDat);
            var size = ComputeDirectorySize(dir);
            var hasIcon = File.Exists(Path.Combine(dir, "icon.png"));
            result.Add(new WorldInfo(Path.GetFileName(dir), dir, size, lastWrite, hasIcon));
        }

        return result
            .OrderByDescending(w => w.LastModifiedUtc)
            .ToList();
    }

    public static Task<string> BackupWorldAsync(
        string worldFolder,
        string backupDirectory,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(worldFolder) || !Directory.Exists(worldFolder))
            throw new DirectoryNotFoundException($"存档目录不存在：{worldFolder}");

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(backupDirectory);
            var name = Path.GetFileName(worldFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var archivePath = Path.Combine(backupDirectory, $"{name}_{DateTime.Now:yyyyMMdd-HHmmss}.zip");
            ZipFile.CreateFromDirectory(worldFolder, archivePath, CompressionLevel.Optimal, includeBaseDirectory: true);
            return archivePath;
        }, ct);
    }

    public static string DuplicateWorld(string worldFolder, string copySuffix = "副本")
    {
        if (string.IsNullOrWhiteSpace(worldFolder) || !Directory.Exists(worldFolder))
            throw new DirectoryNotFoundException($"存档目录不存在：{worldFolder}");

        var trimmed = worldFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parent = Path.GetDirectoryName(trimmed) ?? throw new InvalidOperationException("Cannot resolve saves directory.");
        var baseName = Path.GetFileName(trimmed);
        var suffix = string.IsNullOrWhiteSpace(copySuffix) ? "copy" : copySuffix.Trim();

        var candidate = Path.Combine(parent, $"{baseName} ({suffix})");
        var index = 2;
        while (Directory.Exists(candidate))
        {
            candidate = Path.Combine(parent, $"{baseName} ({suffix} {index})");
            index++;
        }

        CopyDirectory(trimmed, candidate);
        return candidate;
    }

    /// <summary>将指定维度目录（如 <c>DIM-1</c> 下界、<c>DIM1</c> 末地）移入回收站。</summary>
    public static bool ResetDimension(string worldFolder, string dimensionFolder)
    {
        if (string.IsNullOrWhiteSpace(worldFolder) || string.IsNullOrWhiteSpace(dimensionFolder)) return false;
        if (dimensionFolder is not ("DIM-1" or "DIM1")) return false;
        var target = Path.Combine(worldFolder, dimensionFolder);
        if (!Directory.Exists(target)) return false;
        RecycleBin.Delete(target);
        return !Directory.Exists(target);
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            var name = Path.GetFileName(file);
            if (string.Equals(name, "session.lock", StringComparison.OrdinalIgnoreCase)) continue;
            File.Copy(file, Path.Combine(destDir, name), overwrite: true);
        }
        foreach (var sub in Directory.EnumerateDirectories(sourceDir))
        {
            CopyDirectory(sub, Path.Combine(destDir, Path.GetFileName(sub)));
        }
    }

    public static Task<string> RestoreWorldAsync(
        string zipPath,
        string gameDirectory,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            throw new FileNotFoundException("找不到备份文件。", zipPath);

        return Task.Run(() =>
        {
            var savesRoot = Path.GetFullPath(SavesDirectory(gameDirectory));
            Directory.CreateDirectory(savesRoot);

            using var archive = ZipFile.OpenRead(zipPath);
            var firstRoot = archive.Entries
                .Select(e => e.FullName.Split('/', '\\')[0])
                .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
            var targetRoot = firstRoot is not null && archive.Entries.All(e =>
                e.FullName.StartsWith(firstRoot + "/", StringComparison.Ordinal) ||
                e.FullName.StartsWith(firstRoot + "\\", StringComparison.Ordinal))
                ? savesRoot
                : Path.Combine(savesRoot, Path.GetFileNameWithoutExtension(zipPath));

            var targetFull = Path.GetFullPath(targetRoot);
            Directory.CreateDirectory(targetFull);

            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var destPath = Path.GetFullPath(Path.Combine(targetFull, entry.FullName));
                if (!destPath.StartsWith(targetFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(destPath, targetFull, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"备份包含非法路径：{entry.FullName}");
                }

                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(destPath);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                entry.ExtractToFile(destPath, overwrite: true);
            }

            return firstRoot is not null && targetRoot == savesRoot
                ? Path.Combine(savesRoot, firstRoot)
                : targetFull;
        }, ct);
    }

    public static bool DeleteWorld(string worldFolder)
    {
        if (string.IsNullOrWhiteSpace(worldFolder) || !Directory.Exists(worldFolder)) return false;
        RecycleBin.Delete(worldFolder);
        return !Directory.Exists(worldFolder);
    }

    private static long ComputeDirectorySize(string directory)
    {
        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; } catch { }
            }
        }
        catch
        {
        }

        return total;
    }
}
