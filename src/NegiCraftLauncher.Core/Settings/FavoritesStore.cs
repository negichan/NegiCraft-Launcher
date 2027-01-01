using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace NegiCraftLauncher.Core.Settings;

public sealed record FavoriteResourceEntry(
    string ProjectId,
    string Source,
    string Category,
    string Name,
    string Author,
    string? IconUrl,
    string? Summary,
    DateTime AddedAt)
{
    public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim()[..1].ToUpperInvariant();
}

/// <summary>
/// Persists user-bookmarked download resources (mods, modpacks, shaders, resource packs, datapacks)
/// in <c>%APPDATA%\NCL\favorites.json</c>.
/// </summary>
public static class FavoritesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    public static string FilePath => Path.Combine(NclPaths.GlobalAppDataRoot, "favorites.json");

    public static List<FavoriteResourceEntry> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new List<FavoriteResourceEntry>();
            var json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<List<FavoriteResourceEntry>>(json, JsonOptions) ?? new List<FavoriteResourceEntry>();
        }
        catch
        {
            return new List<FavoriteResourceEntry>();
        }
    }

    public static void Save(IReadOnlyList<FavoriteResourceEntry> items)
    {
        try
        {
            Directory.CreateDirectory(NclPaths.GlobalAppDataRoot);
            var json = JsonSerializer.Serialize(items, JsonOptions);
            File.WriteAllText(FilePath, json);
        }
        catch
        {
            // Non-fatal; never crash UI on bookmark write failure.
        }
    }

    public static bool Matches(FavoriteResourceEntry entry, string source, string projectId) =>
        string.Equals(entry.Source, source, StringComparison.OrdinalIgnoreCase)
        && string.Equals(entry.ProjectId, projectId, StringComparison.OrdinalIgnoreCase);
}
