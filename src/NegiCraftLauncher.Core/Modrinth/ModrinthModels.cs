using System;
using System.Collections.Generic;
using System.IO;

namespace NegiCraftLauncher.Core.Modrinth;

public sealed record ModrinthSearchPage(
    IReadOnlyList<ModrinthProject> Hits, int TotalHits);

public sealed record ModrinthProject(
    string Id,
    string Title,
    string Description,
    int Downloads,
    string ProjectType,
    string Author = "",
    string? IconUrl = null,
    string? CoverUrl = null,
    IReadOnlyList<string>? Categories = null,
    IReadOnlyList<string>? DisplayCategories = null,
    IReadOnlyList<string>? Versions = null,
    int Follows = 0,
    DateTimeOffset? DateModified = null);

public sealed record ModrinthLicense(
    string? Id,
    string? Name,
    string? Url);

public sealed record ModrinthGalleryImage(
    string Url,
    bool Featured,
    string? Title,
    string? Description,
    DateTimeOffset? Created,
    int Ordering,
    string? RawUrl = null);

public sealed record ModrinthProjectDetail(
    string Id,
    string Slug,
    string ProjectType,
    string Title,
    string Description,
    string Body,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> Loaders,
    IReadOnlyList<string> GameVersions,
    string ClientSide,
    string ServerSide,
    long Downloads,
    long Followers,
    DateTimeOffset? Updated,
    DateTimeOffset? Published,
    string? IconUrl,
    ModrinthLicense? License,
    string? SourceUrl,
    string? IssuesUrl,
    string? WikiUrl,
    string? DiscordUrl,
    IReadOnlyList<ModrinthGalleryImage> Gallery,
    IReadOnlyList<string> AdditionalCategories,
    string? Status = null);

public sealed record ModrinthVersionFile(
    string Url,
    string FileName,
    bool Primary,
    long Size,
    string? Sha1,
    string? Sha512)
{
    /// <summary>Keeps a hostile server from writing outside the target directory.</summary>
    public string SafeFileName => ModrinthVersion.SanitizeFileName(FileName, Sha1 ?? "file");
}

public sealed record ModrinthDependency(
    string? VersionId,
    string? ProjectId,
    string DependencyType,
    string? FileName = null)
{
    public bool IsRequired => string.Equals(DependencyType, "required", StringComparison.OrdinalIgnoreCase);
    public bool IsOptional => string.Equals(DependencyType, "optional", StringComparison.OrdinalIgnoreCase);
    public bool IsIncompatible => string.Equals(DependencyType, "incompatible", StringComparison.OrdinalIgnoreCase);
    public bool IsEmbedded => string.Equals(DependencyType, "embedded", StringComparison.OrdinalIgnoreCase);
}

public sealed record ModrinthVersion(
    string Id,
    string Name,
    string Url,
    string FileName,
    string? Sha1,
    long Size,
    string? ProjectId = null,
    string VersionNumber = "",
    string VersionType = "release",
    string? Changelog = null,
    DateTimeOffset? DatePublished = null,
    long Downloads = 0,
    IReadOnlyList<string>? GameVersions = null,
    IReadOnlyList<string>? Loaders = null,
    IReadOnlyList<ModrinthVersionFile>? Files = null,
    IReadOnlyList<ModrinthDependency>? Dependencies = null,
    string? Sha512 = null)
{
    /// <summary>Keeps a hostile server from writing outside the target directory.</summary>
    public string SafeFileName => SanitizeFileName(FileName, Id + ".jar");

    internal static string SanitizeFileName(string? fileName, string fallback)
    {
        var name = Path.GetFileName((fileName ?? "").Replace('\\', '/'));
        foreach (var invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
        return string.IsNullOrWhiteSpace(name) ? fallback : name;
    }
}

public sealed record ModrinthInstalledItem(
    string ProjectId,
    string VersionId,
    string DisplayName,
    string FilePath,
    bool IsDependency,
    bool Reused);

public sealed record ModrinthInstallResult(
    string PrimaryFilePath,
    IReadOnlyList<ModrinthInstalledItem> Items,
    IReadOnlyList<string> Warnings);
