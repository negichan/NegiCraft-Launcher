using System;
using System.Collections.Generic;

namespace NegiCraftLauncher.Core.CurseForge;

public sealed record CurseForgeProject(
    int Id,
    string Slug,
    string Name,
    string Summary,
    long DownloadCount,
    int ClassId,
    string Author,
    string? IconUrl,
    string? WebsiteUrl,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> GameVersions,
    DateTimeOffset? DateModified);

public sealed record CurseForgeSearchPage(
    IReadOnlyList<CurseForgeProject> Projects,
    int TotalCount);

public sealed record CurseForgeFileInfo(
    int Id,
    int ModId,
    string DisplayName,
    string FileName,
    long FileLength,
    string? DownloadUrl,
    DateTimeOffset? FileDate,
    int ReleaseType,
    IReadOnlyList<string> GameVersions,
    long DownloadCount = 0);
