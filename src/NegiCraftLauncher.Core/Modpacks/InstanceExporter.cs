using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Instances;
using NegiCraftLauncher.Core.Modrinth;
using NegiCraftLauncher.Core.Versions;

namespace NegiCraftLauncher.Core.Modpacks;

/// <summary>
/// 导出的结果：总文件数、overrides 写入字节数、以及通过 Modrinth 索引免打包的文件数与节省字节数。
/// </summary>
public sealed record InstanceExportResult(
    int FileCount,
    long TotalBytes,
    int IndexedFileCount = 0,
    long SavedBytes = 0);

/// <summary>
///     把一个实例打包成 Modrinth 的 <c>.mrpack</c>：
///     <list type="bullet">
///       <item>智能模式下（默认开启），会扫描 <c>mods/</c>、<c>resourcepacks/</c>、<c>shaderpacks/</c>
///             中的 <c>.jar</c>/<c>.zip</c> 文件，计算 SHA-1 并批量向 Modrinth 查询；命中项直接写入
///             <c>modrinth.index.json</c> 的 <c>files</c> 下载清单，不塞进 <c>overrides/</c>。</item>
///       <item>未命中或断网时优雅回退到 <c>overrides/</c>，确保任何情况下导出都不会因网络失败。</item>
///       <item>不打包版本本体（json / jar / natives）、日志与崩溃报告、存档与截图、启动器元数据。</item>
///     </list>
/// </summary>
public static class InstanceExporter
{
    private static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static readonly HashSet<string> SharedRootExcludedFolders = new(NameComparer)
    {
        "versions", "libraries", "assets", "runtime",
        "logs", "crash-reports", "natives",
        "saves", "screenshots",
    };

    private static readonly HashSet<string> InstanceExcludedFolders = new(NameComparer)
    {
        "logs", "crash-reports", "natives",
        "saves", "screenshots",
    };

    private static readonly HashSet<string> SharedRootExcludedFiles = new(NameComparer)
    {
        "launcher_profiles.json",
        "launcher_accounts.json",
        "launcher_accounts_microsoft_store.json",
        "launcher_settings.json",
        "usercache.json",
        "icon.png",
    };

    private static readonly HashSet<string> IndexableDirectories = new(NameComparer)
    {
        "mods", "resourcepacks", "shaderpacks",
    };

    private static readonly HashSet<string> IndexableExtensions = new(NameComparer)
    {
        ".jar", ".zip",
    };

    /// <summary>已经是压缩格式的资源，再压一遍白费 CPU，直接 store。</summary>
    private static readonly HashSet<string> StoredExtensions = new(NameComparer)
    {
        ".jar", ".zip", ".mrpack", ".7z", ".rar", ".gz", ".xz",
        ".png", ".jpg", ".jpeg", ".webp", ".gif",
        ".ogg", ".mp3", ".mp4", ".webm",
        ".mca", ".mcr",
    };

    private static readonly HashSet<string> JunkFiles = new(NameComparer)
    {
        ".DS_Store", "Thumbs.db", "desktop.ini",
    };

    public static Task<InstanceExportResult> ExportAsync(
        InstanceManager instances,
        Instance instance,
        string targetPath,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default) =>
        ExportAsync(instances, instance, targetPath, resolveModrinth: true, modrinthClient: null, progress, ct);

    public static Task<InstanceExportResult> ExportAsync(
        InstanceManager instances,
        Instance instance,
        string targetPath,
        bool resolveModrinth,
        ModrinthClient? modrinthClient = null,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instances);
        ArgumentNullException.ThrowIfNull(instance);
        if (string.IsNullOrWhiteSpace(targetPath)) throw new ArgumentException("没有选择导出位置。", nameof(targetPath));

        return Task.Run(() => ExportAsyncCore(instances, instance, targetPath, resolveModrinth, modrinthClient, progress, ct), ct);
    }

    private static async Task<InstanceExportResult> ExportAsyncCore(
        InstanceManager instances,
        Instance instance,
        string targetPath,
        bool resolveModrinth,
        ModrinthClient? modrinthClient,
        IProgress<InstallProgress>? progress,
        CancellationToken ct)
    {
        var source = instances.GameDirectoryFor(instance);
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException($"实例目录不存在：{source}");

        var resolved = instances.Repository.Load(instance.Id);
        var minecraft = ResolveMinecraftVersion(instance, resolved);
        var loader = ResolveLoader(instance, resolved);

        var target = Path.GetFullPath(targetPath);
        var temp = target + ".part";

        progress?.Report(new InstallProgress("扫描实例文件", 0));
        var files = CollectFiles(source, instance, target, temp, ct);
        if (files.Count == 0) throw new InvalidDataException("这个实例没有可导出的文件。");

        var indexedFiles = new List<ModrinthIndexFile>();
        var indexedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var savedBytes = 0L;

        if (resolveModrinth)
        {
            var candidates = files.Where(IsIndexableCandidate).ToList();
            if (candidates.Count > 0)
            {
                progress?.Report(new InstallProgress("匹配 Modrinth 资源清单", 0.05, $"0 / {candidates.Count}"));
                try
                {
                    var hashesByPath = new Dictionary<string, (string Sha1, string Sha512)>(StringComparer.OrdinalIgnoreCase);
                    var hashList = new List<string>(candidates.Count);
                    for (var i = 0; i < candidates.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var file = candidates[i];
                        var (sha1, sha512) = ComputeHashes(file.FullPath);
                        hashesByPath[file.RelativePath] = (sha1, sha512);
                        hashList.Add(sha1);

                        if (i % 8 == 0 || i == candidates.Count - 1)
                        {
                            var frac = 0.05 + 0.12 * ((i + 1.0) / candidates.Count);
                            progress?.Report(new InstallProgress("匹配 Modrinth 资源清单", frac, $"{i + 1} / {candidates.Count}"));
                        }
                    }

                    var client = modrinthClient ?? new ModrinthClient();
                    var matched = await client.GetVersionsByHashesAsync(hashList, ct).ConfigureAwait(false);

                    foreach (var file in candidates)
                    {
                        if (!hashesByPath.TryGetValue(file.RelativePath, out var hashes)) continue;
                        if (!matched.TryGetValue(hashes.Sha1, out var version)) continue;

                        var remoteFiles = version.Files ?? Array.Empty<ModrinthVersionFile>();
                        var remote = remoteFiles.FirstOrDefault(f =>
                                         string.Equals(f.Sha1, hashes.Sha1, StringComparison.OrdinalIgnoreCase))
                                     ?? remoteFiles.FirstOrDefault(f => f.Primary);
                        if (remote is null || string.IsNullOrWhiteSpace(remote.Url)) continue;

                        var sha512 = !string.IsNullOrWhiteSpace(remote.Sha512) ? remote.Sha512 : hashes.Sha512;
                        indexedFiles.Add(new ModrinthIndexFile
                        {
                            Path = file.RelativePath,
                            Hashes = new ModrinthIndexHashes
                            {
                                Sha1 = hashes.Sha1,
                                Sha512 = sha512,
                            },
                            Env = new ModrinthIndexEnv
                            {
                                Client = "required",
                                Server = "required",
                            },
                            Downloads = new[] { remote.Url },
                            FileSize = remote.Size > 0 ? remote.Size : file.Size,
                        });
                        indexedPaths.Add(file.RelativePath);
                        savedBytes += file.Size;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception)
                {
                    // Offline / rate-limit / API error: gracefully fall back to full overrides/.
                    indexedFiles.Clear();
                    indexedPaths.Clear();
                    savedBytes = 0;
                }
            }
        }

        var overrideFiles = indexedPaths.Count > 0
            ? files.Where(f => !indexedPaths.Contains(f.RelativePath)).ToList()
            : files;
        var overrideBytes = overrideFiles.Sum(f => f.Size);
        var indexJson = BuildIndexJson(instance, minecraft, loader, indexedFiles);

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        try
        {
            WriteArchive(temp, indexJson, overrideFiles, overrideBytes, resolveModrinth ? 0.2 : 0.0, progress, ct);
            File.Move(temp, target, overwrite: true);
        }
        catch (Exception)
        {
            TryDelete(temp);
            throw;
        }

        var detail = indexedFiles.Count > 0
            ? $"{files.Count} 个文件（{indexedFiles.Count} 个已索引，省 {FormatSize(savedBytes)}）"
            : $"{files.Count} 个文件 · {FormatSize(overrideBytes)}";
        progress?.Report(new InstallProgress("导出完成", 1, detail));
        return new InstanceExportResult(files.Count, overrideBytes, indexedFiles.Count, savedBytes);
    }

    private static bool IsIndexableCandidate(ExportFile file)
    {
        var slash = file.RelativePath.IndexOf('/');
        if (slash <= 0) return false;
        var topDir = file.RelativePath[..slash];
        if (!IndexableDirectories.Contains(topDir)) return false;
        // Modrinth index files support direct children of mods/, resourcepacks/, shaderpacks/.
        if (file.RelativePath.IndexOf('/', slash + 1) >= 0) return false;
        return IndexableExtensions.Contains(Path.GetExtension(file.RelativePath));
    }

    private static (string Sha1, string Sha512) ComputeHashes(string filePath)
    {
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            sha1.AppendData(buffer, 0, read);
            sha512.AppendData(buffer, 0, read);
        }

        return (
            Convert.ToHexString(sha1.GetHashAndReset()).ToLowerInvariant(),
            Convert.ToHexString(sha512.GetHashAndReset()).ToLowerInvariant());
    }

    private static void WriteArchive(
        string path,
        string indexJson,
        List<ExportFile> files,
        long totalBytes,
        double baseProgress,
        IProgress<InstallProgress>? progress,
        CancellationToken ct)
    {
        var done = 0L;
        var watch = Stopwatch.StartNew();
        var buffer = new byte[128 * 1024];

        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);

        var index = zip.CreateEntry("modrinth.index.json", CompressionLevel.Optimal);
        using (var writer = new StreamWriter(index.Open(), new UTF8Encoding(false)))
        {
            writer.Write(indexJson);
        }

        progress?.Report(new InstallProgress("打包实例", baseProgress, $"{files.Count} 个 overrides 文件"));

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();

            var entry = zip.CreateEntry("overrides/" + file.RelativePath, CompressionFor(file.RelativePath));
            entry.LastWriteTime = ClampStamp(file.LastWriteTime);

            using (var input = new FileStream(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var output = entry.Open())
            {
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                    done += read;

                    if (watch.ElapsedMilliseconds < 100) continue;
                    ReportFile(file.RelativePath, done, totalBytes, baseProgress, progress);
                    watch.Restart();
                }
            }

            if (watch.ElapsedMilliseconds >= 100)
            {
                ReportFile(file.RelativePath, done, totalBytes, baseProgress, progress);
                watch.Restart();
            }
        }

        progress?.Report(new InstallProgress("打包实例", 0.99, "写入压缩包…"));
    }

    private static void ReportFile(
        string relativePath, long done, long totalBytes, double baseProgress, IProgress<InstallProgress>? progress)
    {
        var span = 0.99 - baseProgress;
        var ratio = totalBytes > 0 ? Math.Min(1.0, (double)done / totalBytes) : 1.0;
        var fraction = Math.Min(0.99, baseProgress + span * ratio);
        progress?.Report(new InstallProgress("打包实例", fraction, relativePath));
    }

    private static CompressionLevel CompressionFor(string relativePath) =>
        StoredExtensions.Contains(Path.GetExtension(relativePath))
            ? CompressionLevel.NoCompression
            : CompressionLevel.Optimal;

    private static DateTimeOffset ClampStamp(DateTime time)
    {
        if (time.Year < 1980) time = new DateTime(1980, 1, 1);
        if (time.Year > 2107) time = new DateTime(2107, 12, 31);
        return new DateTimeOffset(time);
    }

    private static string BuildIndexJson(
        Instance instance,
        string minecraft,
        VersionMetadataHelper.DetectedLoader? loader,
        IReadOnlyList<ModrinthIndexFile> indexedFiles)
    {
        var name = string.IsNullOrWhiteSpace(instance.DisplayName) ? instance.Id : instance.DisplayName.Trim();

        var dependencies = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["minecraft"] = minecraft,
        };

        if (loader is not null) dependencies[loader.DependencyKey] = loader.Version;

        var index = new ModrinthIndex
        {
            VersionId = DateTime.UtcNow.ToString("yyyy.MM.dd", CultureInfo.InvariantCulture),
            Name = name,
            Files = indexedFiles,
            Dependencies = dependencies,
        };

        return NclJson.Serialize(index);
    }

    private static string ResolveMinecraftVersion(Instance instance, ResolvedVersion resolved) =>
        VersionMetadataHelper.ResolveMinecraftVersion(resolved, instance.VersionId);

    private static VersionMetadataHelper.DetectedLoader? ResolveLoader(Instance instance, ResolvedVersion resolved)
    {
        var loader = VersionMetadataHelper.FindLoader(resolved, throwOnIncomplete: true);

        if (loader is null && instance.Loader.StartsWith("OptiFine", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException("OptiFine 实例还不能导出成整合包。");
        }

        return loader;
    }

    private static List<ExportFile> CollectFiles(
        string root,
        Instance instance,
        string target,
        string temp,
        CancellationToken ct)
    {
        var files = new List<ExportFile>();
        var shared = !instance.Isolated;
        var excludedFolders = shared ? SharedRootExcludedFolders : InstanceExcludedFolders;
        var versionJson = instance.Id + ".json";
        var versionJar = instance.Id + ".jar";

        Walk(root, "");
        return files;

        void Walk(string directory, string relativeDirectory)
        {
            ct.ThrowIfCancellationRequested();

            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(directory);
            }
            catch (Exception)
            {
                return;
            }

            foreach (var path in entries)
            {
                ct.ThrowIfCancellationRequested();

                var name = Path.GetFileName(path);
                var relative = relativeDirectory.Length == 0 ? name : relativeDirectory + "/" + name;

                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(path);
                }
                catch (Exception)
                {
                    continue;
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (relativeDirectory.Length == 0 && IsExcludedFolder(name, shared, excludedFolders)) continue;

                    Walk(path, relative);
                    continue;
                }

                if (JunkFiles.Contains(name)) continue;

                if (relativeDirectory.Length == 0)
                {
                    if (shared && SharedRootExcludedFiles.Contains(name)) continue;
                    if (!shared && NameComparer.Equals(name, "icon.png")) continue;
                    if (!shared && NameComparer.Equals(name, versionJson)) continue;
                    if (!shared && NameComparer.Equals(name, versionJar)) continue;
                }

                var full = Path.GetFullPath(path);
                if (PathComparer.Equals(full, target) || PathComparer.Equals(full, temp)) continue;

                long size;
                DateTime lastWrite;
                try
                {
                    var info = new FileInfo(path);
                    size = info.Length;
                    lastWrite = info.LastWriteTime;
                }
                catch (Exception)
                {
                    continue;
                }

                files.Add(new ExportFile(full, relative, size, lastWrite));
            }
        }
    }

    private static bool IsExcludedFolder(string name, bool shared, HashSet<string> excluded)
    {
        if (excluded.Contains(name)) return true;
        return !shared && name.EndsWith("-natives", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        _ => $"{bytes / (1024.0 * 1024.0):F1} MB",
    };

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception)
        {
        }
    }

    private sealed record ExportFile(string FullPath, string RelativePath, long Size, DateTime LastWriteTime);

    private sealed class ModrinthIndex
    {
        [JsonPropertyName("formatVersion")]
        public int FormatVersion { get; } = 1;

        [JsonPropertyName("game")]
        public string Game { get; } = "minecraft";

        [JsonPropertyName("versionId")]
        public string VersionId { get; init; } = "1.0.0";

        [JsonPropertyName("name")]
        public string Name { get; init; } = "";

        [JsonPropertyName("files")]
        public IReadOnlyList<ModrinthIndexFile> Files { get; init; } = Array.Empty<ModrinthIndexFile>();

        [JsonPropertyName("dependencies")]
        public Dictionary<string, string> Dependencies { get; init; } = new();
    }

    private sealed class ModrinthIndexFile
    {
        [JsonPropertyName("path")]
        public string Path { get; init; } = "";

        [JsonPropertyName("hashes")]
        public ModrinthIndexHashes Hashes { get; init; } = new();

        [JsonPropertyName("env")]
        public ModrinthIndexEnv Env { get; init; } = new();

        [JsonPropertyName("downloads")]
        public IReadOnlyList<string> Downloads { get; init; } = Array.Empty<string>();

        [JsonPropertyName("fileSize")]
        public long FileSize { get; init; }
    }

    private sealed class ModrinthIndexHashes
    {
        [JsonPropertyName("sha1")]
        public string Sha1 { get; init; } = "";

        [JsonPropertyName("sha512")]
        public string Sha512 { get; init; } = "";
    }

    private sealed class ModrinthIndexEnv
    {
        [JsonPropertyName("client")]
        public string Client { get; init; } = "required";

        [JsonPropertyName("server")]
        public string Server { get; init; } = "required";
    }
}
