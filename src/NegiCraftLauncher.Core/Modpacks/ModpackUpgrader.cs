using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NegiCraftLauncher.Core.Modpacks;

public sealed record ModpackUpgradePlan(
    IReadOnlyList<string> ModsToAdd,
    IReadOnlyList<string> ModsToRemove,
    IReadOnlyList<string> ModsKept,
    IReadOnlyList<string> PreservedUserPaths);

/// <summary>
/// Computes a non-destructive upgrade plan comparing an existing instance's <c>mods/</c>
/// against a new modpack release's declared mod file names. Always protects user saves,
/// options, server list, screenshots, resourcepacks, and shaderpacks.
/// </summary>
public static class ModpackUpgrader
{
    private static readonly string[] AlwaysPreservedPaths =
    {
        "saves",
        "options.txt",
        "servers.dat",
        "screenshots",
        "resourcepacks",
        "shaderpacks",
        "backups",
    };

    public static ModpackUpgradePlan BuildPlan(
        string instanceGameDirectory,
        IEnumerable<string> previousManagedModFiles,
        IEnumerable<string> nextManagedModFiles)
    {
        var previousSet = new HashSet<string>(
            previousManagedModFiles.Select(NormaliseFileName).Where(n => n.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        var nextSet = new HashSet<string>(
            nextManagedModFiles.Select(NormaliseFileName).Where(n => n.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        var modsToAdd = nextSet.Where(f => !previousSet.Contains(f))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var modsToRemove = previousSet.Where(f => !nextSet.Contains(f))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var modsKept = nextSet.Where(previousSet.Contains)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Any mod currently on disk that was NOT managed by the previous pack version is user-added and preserved.
        var preserved = new List<string>();
        foreach (var rel in AlwaysPreservedPaths)
        {
            var full = Path.Combine(instanceGameDirectory, rel);
            if (Directory.Exists(full) || File.Exists(full))
            {
                preserved.Add(rel);
            }
        }

        var modsDir = Path.Combine(instanceGameDirectory, "mods");
        if (Directory.Exists(modsDir))
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(modsDir, "*", SearchOption.TopDirectoryOnly))
                {
                    var name = NormaliseFileName(file);
                    if (name.Length > 0 && !previousSet.Contains(name) && !nextSet.Contains(name))
                    {
                        preserved.Add(Path.Combine("mods", name));
                    }
                }
            }
            catch { }
        }

        return new ModpackUpgradePlan(modsToAdd, modsToRemove, modsKept, preserved);
    }

    public static int ApplyRemovals(string instanceGameDirectory, ModpackUpgradePlan plan)
    {
        var modsDir = Path.Combine(instanceGameDirectory, "mods");
        if (!Directory.Exists(modsDir)) return 0;

        var removed = 0;
        foreach (var name in plan.ModsToRemove)
        {
            var safe = NormaliseFileName(name);
            if (safe.Length == 0) continue;

            var candidate = Path.Combine(modsDir, safe);
            var disabledCandidate = candidate + ".disabled";
            foreach (var target in new[] { candidate, disabledCandidate })
            {
                if (!File.Exists(target)) continue;
                try
                {
                    RecycleBin.Delete(target);
                    removed++;
                }
                catch { }
            }
        }

        return removed;
    }

    private static string NormaliseFileName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var name = Path.GetFileName(raw.Trim());
        if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^".disabled".Length];
        }
        return name;
    }
}
