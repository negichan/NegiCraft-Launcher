using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NegiCraftLauncher.Core.Instances;

public sealed record ImportConfigOptions(
    bool ImportOptionsTxt,
    bool KeybindsOnly,
    bool ImportServersDat,
    bool OverwriteExisting);

public sealed record ImportConfigResult(
    bool CopiedOptions,
    int KeybindsMerged,
    bool CopiedServers,
    int SkippedCount);

/// <summary>
/// Imports user configuration files (<c>options.txt</c> full or <c>key_*</c> keybinds only, and <c>servers.dat</c>)
/// from another Minecraft instance directory into the target instance directory.
/// </summary>
public static class InstanceConfigImporter
{
    public static ImportConfigResult Import(string sourceGameDir, string targetGameDir, ImportConfigOptions options)
    {
        if (string.IsNullOrWhiteSpace(sourceGameDir) || string.IsNullOrWhiteSpace(targetGameDir))
            return new ImportConfigResult(false, 0, false, 0);

        Directory.CreateDirectory(targetGameDir);

        var copiedOptions = false;
        var keybindsMerged = 0;
        var copiedServers = false;
        var skipped = 0;

        if (options.ImportOptionsTxt)
        {
            var srcOptions = Path.Combine(sourceGameDir, "options.txt");
            var dstOptions = Path.Combine(targetGameDir, "options.txt");
            if (File.Exists(srcOptions))
            {
                if (options.KeybindsOnly)
                {
                    keybindsMerged = MergeKeybinds(srcOptions, dstOptions, options.OverwriteExisting, out var skippedKeys);
                    skipped += skippedKeys;
                }
                else if (options.OverwriteExisting || !File.Exists(dstOptions))
                {
                    File.Copy(srcOptions, dstOptions, overwrite: true);
                    copiedOptions = true;
                }
                else
                {
                    skipped++;
                }
            }
        }

        if (options.ImportServersDat)
        {
            var srcServers = Path.Combine(sourceGameDir, "servers.dat");
            var dstServers = Path.Combine(targetGameDir, "servers.dat");
            if (File.Exists(srcServers))
            {
                if (options.OverwriteExisting || !File.Exists(dstServers))
                {
                    File.Copy(srcServers, dstServers, overwrite: true);
                    copiedServers = true;
                }
                else
                {
                    skipped++;
                }
            }
        }

        return new ImportConfigResult(copiedOptions, keybindsMerged, copiedServers, skipped);
    }

    private static int MergeKeybinds(string srcPath, string dstPath, bool overwrite, out int skipped)
    {
        skipped = 0;
        var srcKeys = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in File.ReadAllLines(srcPath))
        {
            if (!TrySplitOption(raw, out var key, out var value)) continue;
            if (key.StartsWith("key_", StringComparison.Ordinal))
                srcKeys[key] = value;
        }

        if (srcKeys.Count == 0) return 0;

        var lines = File.Exists(dstPath) ? File.ReadAllLines(dstPath).ToList() : new List<string>();
        var indexByKey = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < lines.Count; i++)
        {
            if (TrySplitOption(lines[i], out var key, out _))
                indexByKey[key] = i;
        }

        var merged = 0;
        foreach (var (key, value) in srcKeys)
        {
            if (indexByKey.TryGetValue(key, out var idx))
            {
                if (!overwrite)
                {
                    skipped++;
                    continue;
                }
                var updated = $"{key}:{value}";
                if (!string.Equals(lines[idx], updated, StringComparison.Ordinal))
                {
                    lines[idx] = updated;
                    merged++;
                }
            }
            else
            {
                indexByKey[key] = lines.Count;
                lines.Add($"{key}:{value}");
                merged++;
            }
        }

        if (merged > 0 || !File.Exists(dstPath))
        {
            File.WriteAllLines(dstPath, lines);
        }

        return merged;
    }

    private static bool TrySplitOption(string line, out string key, out string value)
    {
        var idx = line.IndexOf(':');
        if (idx <= 0)
        {
            key = "";
            value = "";
            return false;
        }
        key = line[..idx];
        value = line[(idx + 1)..];
        return true;
    }
}
