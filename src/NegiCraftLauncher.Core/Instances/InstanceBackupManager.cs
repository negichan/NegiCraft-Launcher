using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;

namespace NegiCraftLauncher.Core.Instances;

/// <summary>
/// Creates a local full-instance ZIP backup (distinct from shareable <c>.mrpack</c> export),
/// optionally including <c>saves/</c>. Skips recursive <c>backups/</c>, <c>logs/</c>, <c>crash-reports/</c>, and lock files.
/// </summary>
public static class InstanceBackupManager
{
    public static string BackupsDirectory => Path.Combine(NclPaths.GlobalAppDataRoot, "instance-backups");

    private static readonly HashSet<string> ExcludedTopDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "backups",
        "logs",
        "crash-reports",
        ".mixin.out",
    };

    public static async Task<string> BackupInstanceAsync(
        string instanceGameDirectory,
        string instanceName,
        string outputDirectory,
        bool includeSaves,
        CancellationToken ct = default)
    {
        if (!Directory.Exists(instanceGameDirectory))
            throw new DirectoryNotFoundException($"Instance directory not found: {instanceGameDirectory}");

        Directory.CreateDirectory(outputDirectory);
        var safeName = SanitizeFileName(string.IsNullOrWhiteSpace(instanceName) ? "instance" : instanceName);
        var timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var archivePath = Path.Combine(outputDirectory, $"{safeName}-backup-{timestamp}.zip");

        await Task.Run(() =>
        {
            var root = Path.GetFullPath(instanceGameDirectory);
            using var fs = File.Create(archivePath);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                var sep = rel.IndexOf('/');
                var topDir = sep > 0 ? rel[..sep] : "";
                if (topDir.Length > 0 && ExcludedTopDirectories.Contains(topDir)) continue;
                if (!includeSaves && string.Equals(topDir, "saves", StringComparison.OrdinalIgnoreCase)) continue;

                var fileName = Path.GetFileName(file);
                if (string.Equals(fileName, "session.lock", StringComparison.OrdinalIgnoreCase)
                    || fileName.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    zip.CreateEntryFromFile(file, rel, CompressionLevel.Fastest);
                }
                catch (IOException)
                {
                    // Skip files locked by a running process rather than failing the whole backup.
                }
            }
        }, ct).ConfigureAwait(false);

        return archivePath;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Trim().ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(invalid, chars[i]) >= 0) chars[i] = '_';
        }
        var result = new string(chars).Trim(' ', '.');
        return result.Length > 0 ? result : "instance";
    }
}
