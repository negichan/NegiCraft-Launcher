using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Net;
using NegiCraftLauncher.Core.Versions;

namespace NegiCraftLauncher.Core.Modrinth;

/// <summary>Where each resource kind belongs inside a game directory.</summary>
public static class ResourceFolders
{
    public static string For(string category) => category switch
    {
        "mod" => "mods",
        "rp" => "resourcepacks",
        "shader" => "shaderpacks",
        "datapack" => "datapacks",
        _ => throw new ArgumentException($"未知的资源类别 {category}", nameof(category)),
    };
}

/// <summary>
/// Downloads published Modrinth files into an instance's game directory (with size/SHA-1/SHA-512
/// verification and optional required dependency resolution) or caches <c>.mrpack</c> archives for
/// <see cref="Modpacks.ModpackInstaller"/>.
/// </summary>
public sealed class ModrinthInstaller
{
    private const int MaxDependencies = 64;
    private const string ReplaceTempSuffix = ".ncldl";

    private readonly HttpClient _http;
    private readonly Downloader _downloader;

    public ModrinthInstaller(HttpClient? http = null, int concurrency = 4)
    {
        _http = http ?? NclHttp.Shared;
        _downloader = new Downloader(_http, concurrency);
    }

    public async Task<string> InstallAsync(
        ModrinthVersion version,
        string gameDirectory,
        string category,
        IDownloadSource source,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        ThrowIfModpackCategory(category);
        var directory = Path.Combine(gameDirectory, ResourceFolders.For(category));
        var target = Path.Combine(directory, version.SafeFileName);

        await DownloadVerifiedFileAsync(version, target, source, "下载资源", progress, ct)
            .ConfigureAwait(false);
        return target;
    }

    /// <summary>
    /// Downloads a Modrinth modpack (<c>.mrpack</c>) into the launcher cache, verifying size and
    /// SHA-1/SHA-512 before reusing or committing, and returns the local archive path so callers
    /// can pass it directly to <see cref="Modpacks.ModpackInstaller.ImportAsync"/>.
    /// </summary>
    public async Task<string> DownloadModpackAsync(
        ModrinthVersion version,
        IDownloadSource source,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        var cacheDir = Path.Combine(NclPaths.CacheDirectory, "modrinth-packs");
        var safeId = ModrinthVersion.SanitizeFileName(version.Id, "pack");
        var fileName = ModrinthVersion.SanitizeFileName(version.FileName, safeId + ".mrpack");
        if (!fileName.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase) &&
            !fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            fileName += ".mrpack";
        }

        var target = Path.Combine(cacheDir, $"{safeId}-{fileName}");
        await DownloadVerifiedFileAsync(version, target, source, "下载整合包", progress, ct)
            .ConfigureAwait(false);
        return target;
    }

    /// <summary>
    /// Validates a world folder name under <c>&lt;gameDirectory&gt;/saves/&lt;worldFolder&gt;</c>
    /// and returns its <c>datapacks</c> directory path.
    /// </summary>
    public static string ResolveWorldDatapacksDirectory(string gameDirectory, string worldFolder)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory))
            throw new ArgumentException("游戏目录不能为空。", nameof(gameDirectory));
        if (string.IsNullOrWhiteSpace(worldFolder))
            throw new ArgumentException("请先选择目标世界。", nameof(worldFolder));

        var trimmed = worldFolder.Trim();
        if (Path.IsPathRooted(trimmed) ||
            trimmed is "." or ".." ||
            trimmed.Contains('/') ||
            trimmed.Contains('\\') ||
            trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException($"无效的世界目录名称：{worldFolder}", nameof(worldFolder));
        }

        var savesRoot = Path.GetFullPath(Path.Combine(gameDirectory, "saves"));
        var worldDir = Path.GetFullPath(Path.Combine(savesRoot, trimmed));
        var prefix = savesRoot.EndsWith(Path.DirectorySeparatorChar)
            ? savesRoot
            : savesRoot + Path.DirectorySeparatorChar;
        if (!worldDir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"无效的世界目录路径：{worldFolder}", nameof(worldFolder));
        }

        if (!Directory.Exists(worldDir))
        {
            throw new DirectoryNotFoundException($"目标世界目录不存在：{worldDir}");
        }

        return Path.Combine(worldDir, ResourceFolders.For("datapack"));
    }

    /// <summary>
    /// Installs a Modrinth datapack (<c>.zip</c>) and optional transitive <c>required</c>
    /// datapack dependencies into <c>&lt;gameDirectory&gt;/saves/&lt;worldFolder&gt;/datapacks/</c>.
    /// </summary>
    public Task<ModrinthInstallResult> InstallDatapackAsync(
        ModrinthVersion version,
        string gameDirectory,
        string worldFolder,
        IDownloadSource source,
        bool installDependencies = true,
        string? gameVersion = null,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default,
        ModrinthClient? client = null)
    {
        if (string.IsNullOrWhiteSpace(worldFolder))
            throw new ArgumentException("请先选择目标世界。", nameof(worldFolder));

        return InstallWithDependenciesAsync(
            version, gameDirectory, "datapack", source,
            installDependencies, gameVersion, loader: "datapack",
            progress, ct, client, worldFolder);
    }

    /// <summary>
    /// Installs a chosen <see cref="ModrinthVersion"/> and optionally resolves/installs transitive
    /// <c>required</c> dependencies (preventing cycles, matching game version and loader, reusing
    /// verified local files, and avoiding duplicate project/version/file downloads).
    /// When <paramref name="category"/> is <c>"datapack"</c> and <paramref name="worldFolder"/> is
    /// provided, files are placed in <c>&lt;gameDirectory&gt;/saves/&lt;worldFolder&gt;/datapacks/</c>.
    /// </summary>
    public async Task<ModrinthInstallResult> InstallWithDependenciesAsync(
        ModrinthVersion version,
        string gameDirectory,
        string category,
        IDownloadSource source,
        bool installDependencies = true,
        string? gameVersion = null,
        string? loader = null,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default,
        ModrinthClient? client = null,
        string? worldFolder = null)
    {
        ThrowIfModpackCategory(category);
        var isDatapack = string.Equals(category, "datapack", StringComparison.OrdinalIgnoreCase);
        var directory = isDatapack && !string.IsNullOrWhiteSpace(worldFolder)
            ? ResolveWorldDatapacksDirectory(gameDirectory, worldFolder)
            : Path.Combine(gameDirectory, ResourceFolders.For(category));
        NclPaths.EnsureDirectory(directory);

        var rootTarget = Path.Combine(directory, version.SafeFileName);
        var plan = new List<(ModrinthVersion Version, bool IsDependency, string TargetPath)>
        {
            (version, false, rootTarget),
        };
        var warnings = new List<string>();

        var hasDependencyCandidates = installDependencies &&
                                      version.Dependencies is { Count: > 0 } deps &&
                                      deps.Any(d => d.IsRequired);

        if (hasDependencyCandidates)
        {
            var effectiveGameVersion = !string.IsNullOrWhiteSpace(gameVersion)
                ? gameVersion.Trim()
                : (version.GameVersions?.Count == 1 ? version.GameVersions[0] : null);
            var effectiveLoader = !string.IsNullOrWhiteSpace(loader)
                ? loader.Trim().ToLowerInvariant()
                : (isDatapack
                    ? "datapack"
                    : (version.Loaders?.Count == 1 ? version.Loaders[0].ToLowerInvariant() : null));

            progress?.Report(new InstallProgress("解析依赖", 0.02, version.Name, StepFraction: 0));
            var api = client ?? new ModrinthClient(_http);

            var visitedVersionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { version.Id };
            var visitedProjectIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(version.ProjectId)) visitedProjectIds.Add(version.ProjectId);
            var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { rootTarget };

            var queue = new Queue<ModrinthVersion>();
            queue.Enqueue(version);
            var resolvedCount = 0;

            while (queue.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var current = queue.Dequeue();
                if (current.Dependencies is null || current.Dependencies.Count == 0) continue;

                foreach (var dep in current.Dependencies)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!dep.IsRequired) continue;

                    if (!string.IsNullOrWhiteSpace(dep.VersionId) && visitedVersionIds.Contains(dep.VersionId))
                        continue;
                    if (!string.IsNullOrWhiteSpace(dep.ProjectId) && visitedProjectIds.Contains(dep.ProjectId))
                        continue;

                    if (plan.Count - 1 >= MaxDependencies)
                    {
                        warnings.Add($"必要依赖数量超过上限（{MaxDependencies}），已跳过其余依赖。");
                        queue.Clear();
                        break;
                    }

                    ModrinthVersion? depVersion = null;
                    string? resolveError = null;
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(dep.VersionId))
                        {
                            visitedVersionIds.Add(dep.VersionId);
                            depVersion = await api.GetVersionAsync(dep.VersionId, ct).ConfigureAwait(false);
                        }

                        if (depVersion is null && !string.IsNullOrWhiteSpace(dep.ProjectId))
                        {
                            depVersion = await api.FindVersionAsync(dep.ProjectId, effectiveGameVersion, effectiveLoader, ct)
                                .ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        resolveError = ex.Message;
                    }

                    if (!string.IsNullOrWhiteSpace(dep.ProjectId)) visitedProjectIds.Add(dep.ProjectId);

                    if (depVersion is null || string.IsNullOrWhiteSpace(depVersion.Url))
                    {
                        var label = dep.ProjectId ?? dep.VersionId ?? "未知依赖";
                        warnings.Add(resolveError is null
                            ? $"未找到兼容的必要依赖：{label}"
                            : $"解析必要依赖失败（{label}）：{resolveError}");
                        continue;
                    }

                    if (!visitedVersionIds.Add(depVersion.Id) &&
                        !string.Equals(depVersion.Id, dep.VersionId, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(depVersion.ProjectId) &&
                        !string.Equals(depVersion.ProjectId, dep.ProjectId, StringComparison.OrdinalIgnoreCase) &&
                        !visitedProjectIds.Add(depVersion.ProjectId))
                    {
                        continue;
                    }

                    var depTarget = Path.Combine(directory, depVersion.SafeFileName);
                    if (!seenTargets.Add(depTarget)) continue;

                    plan.Add((depVersion, true, depTarget));
                    queue.Enqueue(depVersion);
                    resolvedCount++;
                    progress?.Report(new InstallProgress(
                        "解析依赖",
                        Math.Min(0.14, 0.02 + 0.02 * resolvedCount),
                        depVersion.SafeFileName,
                        StepFraction: Math.Min(0.95, 0.1 * resolvedCount)));
                }
            }

            progress?.Report(new InstallProgress(
                "解析依赖",
                0.15,
                plan.Count > 1 ? $"共 {plan.Count - 1} 个必要依赖" : "无额外必要依赖",
                StepFraction: 1));
        }

        var items = new List<ModrinthInstalledItem>(plan.Count);
        var pending = new List<(ModrinthVersion Version, bool IsDependency, string FinalPath, string DownloadPath)>();

        foreach (var (ver, isDep, finalPath) in plan)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(finalPath))
            {
                if (IsExistingFileValid(finalPath, ver.Size > 0 ? ver.Size : null, ver.Sha1, ver.Sha512))
                {
                    items.Add(new ModrinthInstalledItem(
                        ver.ProjectId ?? "", ver.Id, ver.Name, finalPath, isDep, Reused: true));
                    continue;
                }

                // Existing file failed size/hash check: download beside it so Downloader will not
                // mistakenly reuse a SHA-512-mismatched file and we keep the old file on failure.
                pending.Add((ver, isDep, finalPath, finalPath + ReplaceTempSuffix));
            }
            else
            {
                pending.Add((ver, isDep, finalPath, finalPath));
            }
        }

        if (pending.Count == 0)
        {
            progress?.Report(new InstallProgress(
                "校验文件",
                1.0,
                $"已存在 {items.Count} 个完整文件，无需重复下载",
                StepFraction: 1));
            return new ModrinthInstallResult(rootTarget, items, warnings);
        }

        var downloadStart = hasDependencyCandidates ? 0.15 : 0.0;
        var downloadEnd = 0.96;
        var downloadSpan = downloadEnd - downloadStart;

        var downloadItems = pending.Select(p =>
            new DownloadItem(
                source.Candidates(p.Version.Url),
                p.DownloadPath,
                p.Version.Size > 0 ? p.Version.Size : null,
                NormalizeHash(p.Version.Sha1),
                p.Version.SafeFileName)
            {
                CheckExistingHash = !string.IsNullOrWhiteSpace(p.Version.Sha1),
            }).ToList();

        var downloadStage = pending.Count > 1 ? $"下载文件（{pending.Count} 个）" : "下载资源";
        var downloadProgress = progress is null
            ? null
            : new CallbackProgress<DownloadProgress>(d =>
                progress.Report(new InstallProgress(
                    downloadStage,
                    downloadStart + downloadSpan * d.Percent,
                    d.CurrentItem,
                    d.BytesPerSecond,
                    d.EstimatedSecondsRemaining,
                    d.Percent)));

        var report = await _downloader.RunAsync(downloadStage, downloadItems, downloadProgress, ct)
            .ConfigureAwait(false);
        report.ThrowIfFailed(downloadStage);

        progress?.Report(new InstallProgress("校验文件", downloadEnd, $"0/{pending.Count}", StepFraction: 0));
        for (var i = 0; i < pending.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (ver, isDep, finalPath, downloadPath) = pending[i];

            VerifyDownloadedAndCommit(downloadPath, finalPath, ver, "下载资源");
            items.Add(new ModrinthInstalledItem(
                ver.ProjectId ?? "", ver.Id, ver.Name, finalPath, isDep, Reused: false));

            var verifyFraction = (double)(i + 1) / pending.Count;
            progress?.Report(new InstallProgress(
                "校验文件",
                downloadEnd + (1.0 - downloadEnd) * verifyFraction,
                $"{i + 1}/{pending.Count} · {ver.SafeFileName}",
                StepFraction: verifyFraction));
        }

        // Keep primary file first for predictable caller display.
        items.Sort((a, b) => a.IsDependency.CompareTo(b.IsDependency));

        var reusedCount = items.Count(i => i.Reused);
        var summary = items.Count > 1
            ? $"已安装主文件及 {items.Count - 1} 个依赖" + (reusedCount > 0 ? $"（复用 {reusedCount} 个）" : "")
            : version.SafeFileName;
        progress?.Report(new InstallProgress("完成", 1.0, summary, StepFraction: 1));

        return new ModrinthInstallResult(rootTarget, items, warnings);
    }

    private async Task<bool> DownloadVerifiedFileAsync(
        ModrinthVersion version,
        string target,
        IDownloadSource source,
        string stage,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        NclPaths.EnsureDirectory(Path.GetDirectoryName(target)!);

        var expectedSize = version.Size > 0 ? version.Size : (long?)null;
        var sha1 = NormalizeHash(version.Sha1);
        var sha512 = NormalizeHash(version.Sha512);

        string downloadPath;
        if (File.Exists(target))
        {
            if (IsExistingFileValid(target, expectedSize, sha1, sha512))
            {
                var length = expectedSize ?? new FileInfo(target).Length;
                progress?.Report(new DownloadProgress(stage, 1, 1, length, length, version.SafeFileName));
                return true;
            }

            downloadPath = target + ReplaceTempSuffix;
        }
        else
        {
            downloadPath = target;
        }

        var report = await _downloader.RunAsync(stage, new[]
        {
            new DownloadItem(
                source.Candidates(version.Url),
                downloadPath,
                expectedSize,
                sha1,
                version.SafeFileName)
            {
                CheckExistingHash = sha1 is not null,
            },
        }, progress, ct).ConfigureAwait(false);

        report.ThrowIfFailed(stage);
        VerifyDownloadedAndCommit(downloadPath, target, version, stage);
        return false;
    }

    private static void VerifyDownloadedAndCommit(
        string downloadPath, string finalPath, ModrinthVersion version, string stage)
    {
        var expectedSize = version.Size > 0 ? version.Size : (long?)null;
        var sha512 = NormalizeHash(version.Sha512);
        var sha1 = NormalizeHash(version.Sha1);

        // Downloader already verified size and SHA-1 when provided; verify SHA-512 (and re-check
        // size cheaply) before replacing an existing file or returning success.
        var (ok, reason) = VerifyFileIntegrity(downloadPath, expectedSize, sha1: sha512 is null ? null : sha1, sha512);
        if (!ok)
        {
            TryDelete(downloadPath);
            throw new IOException($"{stage}校验失败：{version.SafeFileName} — {reason}");
        }

        if (!string.Equals(downloadPath, finalPath, StringComparison.OrdinalIgnoreCase))
        {
            File.Move(downloadPath, finalPath, overwrite: true);
        }
    }

    public static bool IsExistingFileValid(
        string path, long? expectedSize, string? expectedSha1, string? expectedSha512) =>
        VerifyFileIntegrity(path, expectedSize, expectedSha1, expectedSha512).Ok;

    private static (bool Ok, string? Reason) VerifyFileIntegrity(
        string path, long? expectedSize, string? sha1, string? sha512)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0) return (false, "文件缺失或为空");
            if (expectedSize is > 0 && info.Length != expectedSize.Value)
                return (false, $"大小不符（期望 {expectedSize.Value}，实际 {info.Length}）");

            var normSha1 = NormalizeHash(sha1);
            var normSha512 = NormalizeHash(sha512);
            if (normSha1 is null && normSha512 is null) return (true, null);

            using var sha1Alg = normSha1 is not null ? SHA1.Create() : null;
            using var sha512Alg = normSha512 is not null ? SHA512.Create() : null;
            using var stream = File.OpenRead(path);
            var buffer = new byte[81920];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                sha1Alg?.TransformBlock(buffer, 0, read, null, 0);
                sha512Alg?.TransformBlock(buffer, 0, read, null, 0);
            }

            if (sha1Alg is not null && normSha1 is not null)
            {
                sha1Alg.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                var actualSha1 = Convert.ToHexString(sha1Alg.Hash!).ToLowerInvariant();
                if (!string.Equals(actualSha1, normSha1, StringComparison.OrdinalIgnoreCase))
                    return (false, "SHA-1 校验和不符");
            }

            if (sha512Alg is not null && normSha512 is not null)
            {
                sha512Alg.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                var actualSha512 = Convert.ToHexString(sha512Alg.Hash!).ToLowerInvariant();
                if (!string.Equals(actualSha512, normSha512, StringComparison.OrdinalIgnoreCase))
                    return (false, "SHA-512 校验和不符");
            }

            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static string? NormalizeHash(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

    private static void ThrowIfModpackCategory(string category)
    {
        if (string.Equals(category, "pack", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(category, "modpack", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("整合包请使用 DownloadModpackAsync 下载到缓存后再调用 ModpackInstaller.ImportAsync 导入。", nameof(category));
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
        }
    }
}
