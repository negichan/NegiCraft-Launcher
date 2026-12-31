using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Java;
using NegiCraftLauncher.Core.Launch;
using NegiCraftLauncher.Core.Net;
using NegiCraftLauncher.Core.Versions;

namespace NegiCraftLauncher.Core.Modpacks;

/// <summary>
/// 把整合包要求的加载器装成一份能用的版本 JSON：写成继承原版的那一个，
/// 剩下的库与资源交给 <see cref="VersionInstaller"/>，它按坐标去重、该下的自己会下。
///
/// <para>Fabric / Quilt 的官方 meta 直接给合并好的 profile，取其中的 mainClass 与 libraries 就够。
/// Forge / NeoForge 没有这种端点，只能把官方安装包（installer jar，本身就是 zip）下载下来，
/// 读它的 <c>install_profile.json</c> —— 里面 <c>versionInfo</c> 就是那份 profile，
/// <c>libraries</c> 是带下载地址的清单，而通用 jar 之类只揣在安装包内部，得搬进 libraries/。</para>
/// </summary>
public static class LoaderInstaller
{
    public static async Task InstallAsync(
        VersionRepository repository,
        string instanceId,
        string minecraftVersion,
        LoaderRequirement loader,
        IDownloadSource source,
        HttpClient http,
        CancellationToken ct,
        string? preferredJavaPath = null,
        IProgress<InstallProgress>? progress = null,
        int downloadThreads = 4)
    {
        switch (loader.Kind)
        {
            case "fabric":
            case "quilt":
                await InstallFabricLike(repository, instanceId, minecraftVersion, loader, source, http, ct)
                    .ConfigureAwait(false);
                break;
            case "forge":
            case "neoforge":
                await InstallForgeLike(repository, instanceId, minecraftVersion, loader, source, http,
                        preferredJavaPath, progress, ct, downloadThreads)
                    .ConfigureAwait(false);
                break;
            default:
                throw new NotSupportedException(
                    $"{loader.Kind} 加载器还不能自动安装（{minecraftVersion}）。先手动装好这个加载器再导入这份包。");
        }
    }

    private static async Task InstallFabricLike(
        VersionRepository repository, string instanceId, string minecraftVersion,
        LoaderRequirement loader, IDownloadSource source, HttpClient http, CancellationToken ct)
    {
        // Quilt 的 meta 不在 BMCLAPI 的映射表里，Candidates() 会原样退回官方地址。
        var meta = loader.Kind == "quilt" ? "https://meta.quiltmc.org/v3" : "https://meta.fabricmc.net/v2";
        var version = loader.Version ?? await LatestLoaderVersion(meta, minecraftVersion, source, http, ct)
            .ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(version))
        {
            throw new InvalidDataException($"查不到 {minecraftVersion} 的 {loader.Kind} 加载器版本。");
        }

        var json = await HttpText.FetchAsync(http,
            source.Candidates($"{meta}/versions/loader/{minecraftVersion}/{version}/profile/json"), ct).ConfigureAwait(false);

        var merged = VersionProfile.Parse(json);

        // 这份 profile 是"原版 + 加载器"合并后的结果，只挑加载器自己的那几样：
        // 参数留在原版那一份里，两边都写一遍会变成每个参数出现两次。
        repository.Save(instanceId, new VersionProfile
        {
            Id = instanceId,
            InheritsFrom = minecraftVersion,
            MainClass = merged.MainClass,
            Libraries = merged.Libraries,
            JavaVersion = merged.JavaVersion,
        });
    }

    private static async Task<string?> LatestLoaderVersion(
        string meta, string minecraftVersion, IDownloadSource source, HttpClient http, CancellationToken ct)
    {
        var json = await HttpText.FetchAsync(http, source.Candidates($"{meta}/versions/loader/{minecraftVersion}"), ct)
            .ConfigureAwait(false);

        using var document = JsonDocument.Parse(json);
        foreach (var entry in document.RootElement.EnumerateArray())
        {
            // 这个端点的第一项就是最新的一版；Fabric 与 Quilt 的形状一致。
            if (entry.TryGetProperty("loader", out var loader) &&
                loader.TryGetProperty("version", out var value) &&
                !string.IsNullOrWhiteSpace(value.GetString()))
            {
                return value.GetString();
            }
        }

        return null;
    }

    private static async Task InstallForgeLike(
        VersionRepository repository, string instanceId, string minecraftVersion,
        LoaderRequirement loader, IDownloadSource source, HttpClient http,
        string? preferredJavaPath, IProgress<InstallProgress>? progress, CancellationToken ct,
        int downloadThreads = 4)
    {
        var version = (loader.Version ?? "").Trim();
        if (version.Length == 0)
        {
            throw new InvalidDataException(
                $"{minecraftVersion} 的这份包没写 {loader.Kind} 版本（CurseForge 的 recommended）。请换一份带明确版本的包。");
        }

        var workId = Guid.NewGuid().ToString("N");
        var safeVersion = string.Concat(version.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        var cachedInstaller = Path.Combine(NclPaths.CacheDirectory, "modpack-loader", $"{loader.Kind}-{safeVersion}-installer.jar");
        var workDir = Path.Combine(NclPaths.CacheDirectory, "modpack-loader", $"{workId}-work");
        NclPaths.EnsureDirectory(Path.GetDirectoryName(cachedInstaller)!);

        try
        {
            if (!IsValidInstallerZip(cachedInstaller))
            {
                TryDelete(cachedInstaller);
                progress?.Report(new InstallProgress($"下载 {loader.Kind} 安装包", 0.02, version));
                await FetchInstallerAsync(cachedInstaller, minecraftVersion, version, loader.Kind, source, http, progress, ct)
                    .ConfigureAwait(false);
            }

            using var archive = ZipFile.OpenRead(cachedInstaller);
            var (profile, installerLibraries, dataEntries, processors) =
                ParseInstallerArchive(archive, instanceId, minecraftVersion, loader.Kind);

            repository.Save(instanceId, profile);

            // 先解出安装包内置的 jar（如 universal / maven/ 下的本地制品），再补全缺失的处理器依赖库。
            var allLibraries = new List<LibraryEntry>(profile.Libraries.Count + installerLibraries.Count);
            allLibraries.AddRange(profile.Libraries);
            allLibraries.AddRange(installerLibraries);
            CopyEmbeddedJars(archive, allLibraries, repository.GameRoot);

            if (installerLibraries.Count > 0)
            {
                await DownloadInstallerLibrariesAsync(installerLibraries, repository.GameRoot, source, http, progress, ct, downloadThreads)
                    .ConfigureAwait(false);
            }

            var clientProcessors = processors.Where(ShouldRunOnClient).ToList();
            if (clientProcessors.Count > 0)
            {
                NclPaths.EnsureDirectory(workDir);
                await RunClientProcessorsAsync(
                    archive, cachedInstaller, workDir, repository, minecraftVersion, loader.Kind,
                    dataEntries, clientProcessors, preferredJavaPath, progress, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            if (!IsValidInstallerZip(cachedInstaller)) TryDelete(cachedInstaller);
            TryDelete(cachedInstaller + ".nclpart");
            TryDeleteDirectory(workDir);
        }
    }

    private static bool IsValidInstallerZip(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0) return false;
            using var zip = ZipFile.OpenRead(path);
            return zip.GetEntry("install_profile.json") is not null || zip.GetEntry("version.json") is not null;
        }
        catch
        {
            return false;
        }
    }

    private sealed record ProcessorSpec(
        string Jar,
        IReadOnlyList<string> Classpath,
        IReadOnlyList<string> Args,
        IReadOnlyList<string>? Sides);

    /// <summary>依次试可能的下载地址 —— 优先 BMCLAPI 专用端点与 Maven 镜像，保留官方源与旧路径回退。</summary>
    private static async Task FetchInstallerAsync(
        string target, string minecraftVersion, string version, string kind,
        IDownloadSource source, HttpClient http, IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        var primaryUrls = new List<string>();
        var legacyUrls = new List<string>();

        if (kind == "neoforge")
        {
            var officialPrimary = $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{version}/neoforge-{version}-installer.jar";
            if (source is not OfficialDownloadSource)
            {
                primaryUrls.Add($"https://{BmclapiDownloadSource.Host}/neoforge/version/{Uri.EscapeDataString(version)}/download/installer.jar");
            }
            primaryUrls.AddRange(source.Candidates(officialPrimary));
            // 仅在主地址确定不存在（如早期 1.20.1 NeoForge）时再尝试旧 forge 坐标。
            legacyUrls.AddRange(source.Candidates($"https://maven.neoforged.net/releases/net/neoforged/forge/{version}/forge-{version}-installer.jar"));
            legacyUrls.AddRange(source.Candidates($"https://maven.neoforged.net/releases/net/neoforged/forge/{minecraftVersion}-{version}/forge-{minecraftVersion}-{version}-installer.jar"));
        }
        else
        {
            primaryUrls.AddRange(source.Candidates($"https://maven.minecraftforge.net/net/minecraftforge/forge/{minecraftVersion}-{version}/forge-{minecraftVersion}-{version}-installer.jar"));
            legacyUrls.AddRange(source.Candidates($"https://maven.minecraftforge.net/net/minecraftforge/forge/{version}/forge-{version}-installer.jar"));
        }

        var failures = new List<string>();
        var stage = $"下载 {kind} 安装包";
        var downloader = new Downloader(http, maxConcurrency: 1, maxAttemptsPerUrl: 2);

        foreach (var group in new[] { primaryUrls, legacyUrls })
        {
            var distinct = group.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (distinct.Count == 0) continue;

            var report = await downloader.RunAsync(
                stage,
                new[] { new DownloadItem(distinct, target, Label: version) },
                progress is null
                    ? null
                    : new CallbackProgress<DownloadProgress>(d =>
                        progress.Report(new InstallProgress(stage, 0.02 + 0.13 * d.Percent,
                            d.CurrentItem ?? version, d.BytesPerSecond, d.EstimatedSecondsRemaining, d.Percent))),
                ct).ConfigureAwait(false);

            if (report.Success && IsValidInstallerZip(target)) return;

            foreach (var f in report.Failures)
            {
                failures.Add($"{Path.GetFileName(f.Url)}: {f.Reason}");
            }

            // 主地址失败且原因不是 404 时（例如限流/超时），继续试备用但保留真实失败原因。
            if (report.Success)
            {
                failures.Add("安装包损坏或为空");
                TryDelete(target);
            }
        }

        throw new IOException($"下载 {kind} {version} 的安装包失败：{string.Join("；", failures)}");
    }

    private static (
        VersionProfile Profile,
        List<LibraryEntry> InstallerLibraries,
        Dictionary<string, string> ClientData,
        List<ProcessorSpec> Processors) ParseInstallerArchive(
        ZipArchive archive, string instanceId, string minecraftVersion, string kind)
    {
        var installProfileText = ReadEntry(archive, "install_profile.json");
        var versionJsonText = ReadEntry(archive, "version.json");

        if (installProfileText is null && versionJsonText is null)
        {
            throw new NotSupportedException("这个安装包里没有 install_profile.json / version.json，认不出来。");
        }

        VersionProfile profile;
        var installerLibraries = new List<LibraryEntry>();
        var clientData = new Dictionary<string, string>(StringComparer.Ordinal);
        var processors = new List<ProcessorSpec>();

        if (installProfileText is not null)
        {
            using var document = JsonDocument.Parse(installProfileText);
            var root = document.RootElement;

            if (root.TryGetProperty("libraries", out var libraries) && libraries.ValueKind == JsonValueKind.Array)
            {
                installerLibraries = libraries.Deserialize<List<LibraryEntry>>(NclJson.Options) ?? new List<LibraryEntry>();
            }

            if (root.TryGetProperty("versionInfo", out var legacyInfo) && legacyInfo.ValueKind == JsonValueKind.Object)
            {
                // 旧版 Forge（1.12.2 及以前）：versionInfo 直接嵌在 install_profile.json 内。
                profile = legacyInfo.Deserialize<VersionProfile>(NclJson.Options)!;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var merged = new List<LibraryEntry>(installerLibraries.Count + profile.Libraries.Count);
                foreach (var library in installerLibraries.Concat(profile.Libraries))
                {
                    if (seen.Add(library.Name)) merged.Add(library);
                }
                profile.Libraries = merged;
                installerLibraries = new List<LibraryEntry>();
            }
            else
            {
                // 现代 Forge（1.13+）与全部 NeoForge（spec: 1）：profile 在 version.json，install_profile.json 只放处理器。
                var jsonPath = root.TryGetProperty("json", out var jsonEl) && jsonEl.ValueKind == JsonValueKind.String
                    ? jsonEl.GetString()?.TrimStart('/')
                    : null;
                var targetVersionText = (!string.IsNullOrWhiteSpace(jsonPath) ? ReadEntry(archive, jsonPath!) : null)
                                        ?? versionJsonText
                                        ?? throw new NotSupportedException($"{kind} 安装包缺少 version.json。");

                profile = VersionProfile.Parse(targetVersionText);

                if (root.TryGetProperty("data", out var dataObj) && dataObj.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in dataObj.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.Object &&
                            prop.Value.TryGetProperty("client", out var clientEl) &&
                            clientEl.ValueKind == JsonValueKind.String)
                        {
                            clientData[prop.Name] = clientEl.GetString() ?? "";
                        }
                    }
                }

                if (root.TryGetProperty("processors", out var procArr) && procArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var procEl in procArr.EnumerateArray())
                    {
                        if (procEl.ValueKind != JsonValueKind.Object) continue;
                        var jar = procEl.TryGetProperty("jar", out var jarEl) ? jarEl.GetString() ?? "" : "";
                        if (jar.Length == 0) continue;

                        var cp = ReadStringArray(procEl, "classpath");
                        var args = ReadStringArray(procEl, "args");
                        var sides = procEl.TryGetProperty("sides", out var sidesEl) && sidesEl.ValueKind == JsonValueKind.Array
                            ? ReadStringArray(procEl, "sides")
                            : null;
                        processors.Add(new ProcessorSpec(jar, cp, args, sides));
                    }
                }
            }
        }
        else
        {
            profile = VersionProfile.Parse(versionJsonText!);
        }

        profile.Id = instanceId;
        if (string.IsNullOrWhiteSpace(profile.InheritsFrom)) profile.InheritsFrom = minecraftVersion;
        if (string.IsNullOrWhiteSpace(profile.MainClass))
        {
            throw new NotSupportedException($"{kind} 的元数据没写 mainClass，装完也起不来。");
        }

        return (profile, installerLibraries, clientData, processors);
    }

    private static List<string> ReadStringArray(JsonElement obj, string property)
    {
        var result = new List<string>();
        if (!obj.TryGetProperty(property, out var arr) || arr.ValueKind != JsonValueKind.Array) return result;
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s) result.Add(s);
        }
        return result;
    }

    private static bool ShouldRunOnClient(ProcessorSpec proc) =>
        proc.Sides is null || proc.Sides.Count == 0 ||
        proc.Sides.Any(s => string.Equals(s, "client", StringComparison.OrdinalIgnoreCase));

    private static async Task DownloadInstallerLibrariesAsync(
        List<LibraryEntry> libraries,
        string gameRoot,
        IDownloadSource source,
        HttpClient http,
        IProgress<InstallProgress>? progress,
        CancellationToken ct,
        int downloadThreads = 4)
    {
        var librariesRoot = NclPaths.LibrariesDirectory(gameRoot);
        var resolution = LibraryResolver.Resolve(libraries, librariesRoot, source);
        var items = resolution.All
            .Where(l => l.NeedsDownload && (!File.Exists(l.LocalPath) || (l.Size > 0 && new FileInfo(l.LocalPath).Length != l.Size)))
            .Select(l => new DownloadItem(l.Urls, l.LocalPath, l.Size > 0 ? l.Size : null, l.Sha1,
                Path.GetFileName(l.RelativePath))
            {
                CheckExistingHash = true,
            })
            .ToList();

        if (items.Count == 0) return;

        var downloader = new Downloader(http, maxConcurrency: Math.Max(4, downloadThreads));
        var report = await downloader.RunAsync("下载处理器依赖", items,
            progress is null
                ? null
                : new CallbackProgress<DownloadProgress>(d =>
                    progress.Report(new InstallProgress("下载处理器依赖", 0.15 + 0.35 * d.Percent,
                        d.CurrentItem, d.BytesPerSecond, d.EstimatedSecondsRemaining, d.Percent))),
            ct).ConfigureAwait(false);
        report.ThrowIfFailed("下载处理器依赖");
    }

    private static async Task RunClientProcessorsAsync(
        ZipArchive archive,
        string installerJarPath,
        string workDir,
        VersionRepository repository,
        string minecraftVersion,
        string kind,
        Dictionary<string, string> rawData,
        List<ProcessorSpec> processors,
        string? preferredJavaPath,
        IProgress<InstallProgress>? progress,
        CancellationToken ct)
    {
        var librariesRoot = NclPaths.LibrariesDirectory(repository.GameRoot);
        var minecraftJar = Path.Combine(repository.DirectoryOf(minecraftVersion), minecraftVersion + ".jar");
        if (!File.Exists(minecraftJar))
        {
            throw new FileNotFoundException($"找不到 Minecraft {minecraftVersion} 核心 jar，无法执行 {kind} 安装步骤。", minecraftJar);
        }

        var requiredMajor = repository.ProfileExists(minecraftVersion)
            ? repository.Load(minecraftVersion).RequiredJavaMajor
            : 17;
        var java = JavaRuntimeLocator.FindSuitable(requiredMajor, preferredJavaPath, refresh: true)
                   ?? JavaRuntimeLocator.FindSuitable(requiredMajor, preferredJavaPath)
                   ?? JavaRuntimeLocator.FindAll(refresh: true).OrderByDescending(j => j.MajorVersion).FirstOrDefault();
        if (java is null)
        {
            throw new MissingJavaException(requiredMajor, null,
                $"安装 {kind} 需要 Java {requiredMajor} 或更新的运行时，请先安装或下载 Java 后重试。");
        }

        var javaExe = ResolveConsoleJavaExecutable(java.ExecutablePath);
        var placeholders = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SIDE"] = "client",
            ["ROOT"] = repository.GameRoot,
            ["INSTALLER"] = installerJarPath,
            ["MINECRAFT_JAR"] = minecraftJar,
            ["LIBRARY_DIR"] = librariesRoot,
            ["MINECRAFT_VERSION"] = minecraftVersion,
        };

        foreach (var (key, rawValue) in rawData)
        {
            placeholders[key] = ResolveDataValue(rawValue, archive, workDir, librariesRoot);
        }

        for (var i = 0; i < processors.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var proc = processors[i];
            progress?.Report(new InstallProgress($"执行 {kind} 安装步骤",
                0.55 + 0.40 * i / processors.Count, $"{i + 1}/{processors.Count}"));

            var jarPath = Path.Combine(librariesRoot, LibraryResolver.BuildRelativePath(proc.Jar).Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(jarPath))
            {
                throw new FileNotFoundException($"缺少 {kind} 处理器 jar：{proc.Jar}", jarPath);
            }

            var mainClass = ReadJarMainClass(jarPath)
                ?? throw new InvalidDataException($"{kind} 处理器 {proc.Jar} 缺少 Main-Class。");

            var cpPaths = new List<string> { jarPath };
            foreach (var coord in proc.Classpath)
            {
                var cpJar = Path.Combine(librariesRoot, LibraryResolver.BuildRelativePath(coord).Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(cpJar))
                {
                    throw new FileNotFoundException($"缺少 {kind} 处理器依赖：{coord}", cpJar);
                }
                if (!cpPaths.Contains(cpJar, StringComparer.OrdinalIgnoreCase)) cpPaths.Add(cpJar);
            }

            var psi = new ProcessStartInfo
            {
                FileName = javaExe,
                WorkingDirectory = repository.GameRoot,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-cp");
            psi.ArgumentList.Add(string.Join(Path.PathSeparator, cpPaths));
            psi.ArgumentList.Add(mainClass);

            foreach (var rawArg in proc.Args)
            {
                psi.ArgumentList.Add(ResolveProcessorArg(rawArg, placeholders, librariesRoot));
            }

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException($"无法启动 {kind} 安装处理器。");
            var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);

            if (process.ExitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                var trimmed = detail.Trim();
                if (trimmed.Length > 400) trimmed = trimmed[^400..];
                throw new IOException($"{kind} 安装步骤失败（退出码 {process.ExitCode}）：{trimmed}");
            }
        }
    }

    private static string ResolveDataValue(string rawValue, ZipArchive archive, string workDir, string librariesRoot)
    {
        if (rawValue.Length >= 2 && rawValue[0] == '\'' && rawValue[^1] == '\'')
        {
            return rawValue[1..^1];
        }

        if (rawValue.Length >= 2 && rawValue[0] == '[' && rawValue[^1] == ']')
        {
            var coord = rawValue[1..^1];
            return Path.Combine(librariesRoot, LibraryResolver.BuildRelativePath(coord).Replace('/', Path.DirectorySeparatorChar));
        }

        if (rawValue.StartsWith('/'))
        {
            var entryPath = rawValue.TrimStart('/');
            var entry = archive.GetEntry(entryPath)
                        ?? archive.Entries.FirstOrDefault(e =>
                            string.Equals(e.FullName.Replace('\\', '/'), entryPath, StringComparison.OrdinalIgnoreCase));
            if (entry is not null)
            {
                var dest = Path.Combine(workDir, entryPath.Replace('/', Path.DirectorySeparatorChar));
                NclPaths.EnsureDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, overwrite: true);
                return dest;
            }
        }

        return rawValue;
    }

    private static string ResolveProcessorArg(
        string rawArg, IReadOnlyDictionary<string, string> placeholders, string librariesRoot)
    {
        if (rawArg.Length >= 2 && rawArg[0] == '[' && rawArg[^1] == ']')
        {
            var coord = rawArg[1..^1];
            return Path.Combine(librariesRoot, LibraryResolver.BuildRelativePath(coord).Replace('/', Path.DirectorySeparatorChar));
        }

        var result = rawArg;
        foreach (var (key, value) in placeholders)
        {
            result = result.Replace("{" + key + "}", value, StringComparison.Ordinal);
        }
        return result;
    }

    private static string? ReadJarMainClass(string jarPath)
    {
        using var zip = ZipFile.OpenRead(jarPath);
        var manifest = ReadEntry(zip, "META-INF/MANIFEST.MF");
        if (manifest is null) return null;

        foreach (var rawLine in manifest.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("Main-Class:", StringComparison.OrdinalIgnoreCase))
            {
                return line["Main-Class:".Length..].Trim();
            }
        }
        return null;
    }

    private static string ResolveConsoleJavaExecutable(string javawPath)
    {
        if (!OperatingSystem.IsWindows()) return javawPath;
        var dir = Path.GetDirectoryName(javawPath);
        if (string.IsNullOrEmpty(dir)) return javawPath;
        var console = Path.Combine(dir, "java.exe");
        return File.Exists(console) ? console : javawPath;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch { }
    }

    /// <summary>
    /// 安装包内部那些 <c>…_forge-x.y.z-universal.jar</c> 只存在于包里，元数据只给了坐标。
    /// 按文件名对上号搬进 libraries/，之后 <see cref="LibraryResolver"/> 就当它们本来就在盘上 ——
    /// 这些条目下载不到，缺一个就是启动时报"库文件缺失"。
    /// </summary>
    private static void CopyEmbeddedJars(ZipArchive archive, IReadOnlyList<LibraryEntry> libraries, string gameRoot)
    {
        var librariesRoot = NclPaths.LibrariesDirectory(gameRoot);
        var byFileName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var library in libraries)
        {
            var relative = (library.Downloads?.Artifact?.Path ?? library.Path ??
                            LibraryResolver.BuildRelativePath(library.Name)).Replace('\\', '/');
            byFileName[Path.GetFileName(relative)] = relative;
        }

        foreach (var entry in archive.Entries)
        {
            var name = Path.GetFileName(entry.FullName.Replace('\\', '/'));
            if (name.Length == 0 || !name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue;
            if (!byFileName.TryGetValue(name, out var relative)) continue;

            var target = Path.Combine(librariesRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(target)) continue;

            NclPaths.EnsureDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    public static async Task InstallCompanionModAsync(
        string gameDirectory,
        LoaderBuildEntry build,
        IDownloadSource source,
        HttpClient http,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(build.DownloadUrl))
        {
            throw new InvalidDataException($"缺少 {build.Version} 的下载地址。");
        }

        var modsDirectory = Path.Combine(gameDirectory, "mods");
        NclPaths.EnsureDirectory(modsDirectory);

        var fileName = Path.GetFileName(string.IsNullOrWhiteSpace(build.FileName) ? $"{build.Version}.jar" : build.FileName);
        var target = Path.Combine(modsDirectory, fileName);
        if (File.Exists(target) && new FileInfo(target).Length > 0) return;

        var downloader = new Downloader(http, maxConcurrency: 2);
        var report = await downloader.RunAsync("下载前置文件", new[]
        {
            new DownloadItem(source.Candidates(build.DownloadUrl), target,
                build.Size > 0 ? build.Size : null, build.Sha1, fileName),
        }, ct: ct).ConfigureAwait(false);
        report.ThrowIfFailed("下载前置文件");
    }

    public static async Task InstallOptiFineStandaloneAsync(
        VersionRepository repository,
        string instanceId,
        string minecraftVersion,
        LoaderBuildEntry optifine,
        string? preferredJavaPath,
        HttpClient http,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(optifine.DownloadUrl) ||
            string.IsNullOrWhiteSpace(optifine.RawType) ||
            string.IsNullOrWhiteSpace(optifine.RawPatch))
        {
            throw new InvalidDataException($"缺少 {minecraftVersion} OptiFine {optifine.Version} 的安装信息。");
        }

        var clientJar = Path.Combine(repository.DirectoryOf(minecraftVersion), minecraftVersion + ".jar");
        if (!File.Exists(clientJar))
        {
            clientJar = Path.Combine(repository.DirectoryOf(instanceId), instanceId + ".jar");
        }
        if (!File.Exists(clientJar))
        {
            throw new FileNotFoundException($"找不到 Minecraft {minecraftVersion} 的核心 jar，无法修补独立 OptiFine。", clientJar);
        }

        var resolvedParent = repository.Load(repository.ProfileExists(minecraftVersion) ? minecraftVersion : instanceId);
        var java = JavaRuntimeLocator.FindSuitable(resolvedParent.RequiredJavaMajor, preferredJavaPath)
                   ?? JavaRuntimeLocator.FindAll().FirstOrDefault();
        if (java is null)
        {
            throw new InvalidOperationException("独立安装 OptiFine 需要可用的 Java 运行时；请在「设置 → Java」中选择 Java，或改用「Forge + OptiFine」。");
        }

        var tempJar = Path.Combine(NclPaths.CacheDirectory, "modpack-loader", $"{Guid.NewGuid():N}-optifine.jar");
        NclPaths.EnsureDirectory(Path.GetDirectoryName(tempJar)!);

        try
        {
            using (var response = await http.GetAsync(optifine.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var file = File.Create(tempJar);
                await response.Content.CopyToAsync(file, ct).ConfigureAwait(false);
            }

            var librariesRoot = NclPaths.LibrariesDirectory(repository.GameRoot);
            var ofVersionToken = $"{minecraftVersion}-{optifine.RawType}_{optifine.RawPatch}";
            var ofCoordinate = $"optifine:OptiFine:{ofVersionToken}";
            var ofRelative = LibraryResolver.BuildRelativePath(ofCoordinate).Replace('/', Path.DirectorySeparatorChar);
            var ofTarget = Path.Combine(librariesRoot, ofRelative);
            NclPaths.EnsureDirectory(Path.GetDirectoryName(ofTarget)!);

            string? launchwrapperCoordinate = null;
            using (var archive = ZipFile.OpenRead(tempJar))
            {
                var lwVersion = ReadEntry(archive, "launchwrapper-of.txt")?.Trim();
                if (!string.IsNullOrWhiteSpace(lwVersion))
                {
                    var lwJarName = $"launchwrapper-of-{lwVersion}.jar";
                    var lwEntry = archive.Entries.FirstOrDefault(e =>
                        string.Equals(Path.GetFileName(e.FullName), lwJarName, StringComparison.OrdinalIgnoreCase));
                    if (lwEntry is not null)
                    {
                        launchwrapperCoordinate = $"optifine:launchwrapper-of:{lwVersion}";
                        var lwTarget = Path.Combine(librariesRoot, LibraryResolver.BuildRelativePath(launchwrapperCoordinate).Replace('/', Path.DirectorySeparatorChar));
                        NclPaths.EnsureDirectory(Path.GetDirectoryName(lwTarget)!);
                        lwEntry.ExtractToFile(lwTarget, overwrite: true);
                    }
                }
            }

            var psi = new ProcessStartInfo
            {
                FileName = java.ExecutablePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-cp");
            psi.ArgumentList.Add(tempJar);
            psi.ArgumentList.Add("optifine.Patcher");
            psi.ArgumentList.Add(clientJar);
            psi.ArgumentList.Add(tempJar);
            psi.ArgumentList.Add(ofTarget);

            using var process = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 OptiFine 修补进程。");
            var stderrTask = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);

            if (process.ExitCode != 0 || !File.Exists(ofTarget))
            {
                throw new InvalidOperationException($"OptiFine 修补失败（退出码 {process.ExitCode}）：{stderr.Trim()}");
            }

            var libraries = new List<LibraryEntry> { new() { Name = ofCoordinate } };
            if (launchwrapperCoordinate is not null)
            {
                libraries.Add(new LibraryEntry { Name = launchwrapperCoordinate });
            }
            else
            {
                libraries.Add(new LibraryEntry { Name = "net.minecraft:launchwrapper:1.12" });
            }

            var profile = new VersionProfile
            {
                Id = instanceId,
                InheritsFrom = minecraftVersion,
                MainClass = "net.minecraft.launchwrapper.Launch",
                Libraries = libraries,
                JavaVersion = resolvedParent.Profile.JavaVersion,
            };

            if (resolvedParent.Profile.HasModernArguments)
            {
                profile.Arguments = new ArgumentsBlock
                {
                    Game = new List<ArgumentValue>
                    {
                        new() { Value = JsonSerializer.SerializeToElement("--tweakClass") },
                        new() { Value = JsonSerializer.SerializeToElement("optifine.OptiFineTweaker") },
                    },
                };
            }
            else
            {
                profile.MinecraftArguments = string.IsNullOrWhiteSpace(resolvedParent.Profile.MinecraftArguments)
                    ? "--tweakClass optifine.OptiFineTweaker"
                    : $"{resolvedParent.Profile.MinecraftArguments} --tweakClass optifine.OptiFineTweaker";
            }

            repository.Save(instanceId, profile);
        }
        finally
        {
            TryDelete(tempJar);
        }
    }

    private static string? ReadEntry(ZipArchive archive, string name)
    {
        var entry = archive.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/'), name, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;

        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception)
        {
            // 缓存里留一个安装包不影响下次导入（每次都是新的 GUID）。
        }
    }
}
