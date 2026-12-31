using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NegiCraftLauncher.Core.Instances;

public sealed record WorldDatapackEntry(
    string FileName,
    string FilePath,
    long SizeBytes,
    bool IsEnabled,
    bool IsDirectory);

/// <summary>
/// Manages per-world datapacks under <c>&lt;worldFolder&gt;/datapacks</c>.
/// Disabling appends <c>.disabled</c> (consistent with mod/resourcepack toggles).
/// </summary>
public static class WorldDatapackManager
{
    public const string DisabledSuffix = ".disabled";

    public static string DatapacksDirectory(string worldFolder) =>
        Path.Combine(worldFolder, "datapacks");

    public static IReadOnlyList<WorldDatapackEntry> ListDatapacks(string worldFolder)
    {
        var dir = DatapacksDirectory(worldFolder);
        if (!Directory.Exists(dir)) return Array.Empty<WorldDatapackEntry>();

        var result = new List<WorldDatapackEntry>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(file);
                var isDisabled = name.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase);
                var baseName = isDisabled ? name[..^DisabledSuffix.Length] : name;
                if (!baseName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;

                try
                {
                    var fi = new FileInfo(file);
                    result.Add(new WorldDatapackEntry(baseName, fi.FullName, fi.Length, !isDisabled, IsDirectory: false));
                }
                catch { }
            }

            foreach (var sub in Directory.EnumerateDirectories(dir, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(sub);
                var isDisabled = name.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase);
                var baseName = isDisabled ? name[..^DisabledSuffix.Length] : name;
                if (!File.Exists(Path.Combine(sub, "pack.mcmeta"))) continue;

                result.Add(new WorldDatapackEntry(baseName, sub, ComputeDirectorySize(sub), !isDisabled, IsDirectory: true));
            }
        }
        catch { }

        return result
            .OrderByDescending(d => d.IsEnabled)
            .ThenBy(d => d.FileName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static bool SetEnabled(WorldDatapackEntry entry, bool enabled, out string updatedPath)
    {
        updatedPath = entry.FilePath;
        if (entry.IsEnabled == enabled) return true;

        var current = entry.FilePath;
        string target;
        if (enabled)
        {
            if (!current.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase)) return true;
            target = current[..^DisabledSuffix.Length];
        }
        else
        {
            if (current.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase)) return true;
            target = current + DisabledSuffix;
        }

        try
        {
            if (entry.IsDirectory)
            {
                if (!Directory.Exists(current) || Directory.Exists(target)) return false;
                Directory.Move(current, target);
            }
            else
            {
                if (!File.Exists(current) || File.Exists(target)) return false;
                File.Move(current, target);
            }

            updatedPath = target;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string ImportZip(string worldFolder, string sourceZipPath)
    {
        if (string.IsNullOrWhiteSpace(sourceZipPath) || !File.Exists(sourceZipPath))
            throw new FileNotFoundException("找不到数据包压缩包。", sourceZipPath);

        var dir = DatapacksDirectory(worldFolder);
        Directory.CreateDirectory(dir);
        var fileName = Path.GetFileName(sourceZipPath);
        var dest = Path.Combine(dir, fileName);
        File.Copy(sourceZipPath, dest, overwrite: true);
        return dest;
    }

    public static bool Delete(WorldDatapackEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.FilePath)) return false;
        try
        {
            RecycleBin.Delete(entry.FilePath);
            return entry.IsDirectory ? !Directory.Exists(entry.FilePath) : !File.Exists(entry.FilePath);
        }
        catch
        {
            return false;
        }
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
        catch { }
        return total;
    }
}
