using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Net;
using NegiCraftLauncher.Core.Versions;

namespace NegiCraftLauncher.Core.Java;

/// <summary>官方 Java 运行时索引中的一个可下载版本。</summary>
public sealed record AvailableJavaRuntime(
    string Component,
    string Platform,
    string VersionName,
    int MajorVersion,
    string ManifestUrl,
    string? ManifestSha1)
{
    public string InstallDirectory =>
        Path.Combine(JavaRuntimeLocator.OfficialRuntimeRoot, Component, Platform, Component);

    public string ExecutablePath =>
        Path.Combine(InstallDirectory, "bin", JavaRuntimeLocator.JavaExecutableName());
}

/// <summary>
/// 从 Mojang 官方 <c>java-runtime/all.json</c> 清单下载完整的 JRE 运行时（经过
/// <see cref="IDownloadSource"/> 镜像加速与回退），安装到与官方启动器及 PCL 相同的
/// <c>.minecraft\runtime\&lt;component&gt;\&lt;platform&gt;\&lt;component&gt;</c> 目录。
/// </summary>
public sealed class JavaRuntimeInstaller
{
    public const string AllManifestUrl =
        "https://piston-meta.mojang.com/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json";

    private const double IndexWeight = 0.04;
    private const double ManifestWeight = 0.04;
    private const double FilesWeight = 0.90;

    private readonly HttpClient _http;
    private readonly int _concurrency;

    public JavaRuntimeInstaller(HttpClient? http = null, int concurrency = 16)
    {
        _http = http ?? NclHttp.Shared;
        _concurrency = Math.Max(1, concurrency);
    }

    public static string GetPlatformKey()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return RuntimeInformation.OSArchitecture switch
            {
                Architecture.Arm64 => "windows-arm64",
                Architecture.X86 => "windows-x86",
                _ => "windows-x64",
            };
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            return RuntimeInformation.OSArchitecture == Architecture.Arm64
                ? "mac-os-arm64"
                : "mac-os";
        }

        return RuntimeInformation.OSArchitecture == Architecture.X86
            ? "linux-i386"
            : "linux";
    }

    public async Task<IReadOnlyList<AvailableJavaRuntime>> GetAvailableAsync(
        IDownloadSource source,
        CancellationToken ct = default)
    {
        var json = await HttpText.FetchAsync(_http, source.Candidates(AllManifestUrl), ct)
            .ConfigureAwait(false);
        return ParseAllManifest(json, GetPlatformKey());
    }

    public static IReadOnlyList<AvailableJavaRuntime> ParseAllManifest(string json, string platformKey)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Java 运行时清单格式无效。");
        }

        var byComponent = new Dictionary<string, AvailableJavaRuntime>(StringComparer.OrdinalIgnoreCase);

        void Collect(string key)
        {
            if (!root.TryGetProperty(key, out var platformObj) || platformObj.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (var prop in platformObj.EnumerateObject())
            {
                var component = prop.Name;
                // minecraft-java-exe 只是官方老启动器的引导 stub，不是完整 JRE。
                if (string.Equals(component, "minecraft-java-exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (byComponent.ContainsKey(component)) continue;
                if (prop.Value.ValueKind != JsonValueKind.Array || prop.Value.GetArrayLength() == 0) continue;

                var first = prop.Value[0];
                if (!first.TryGetProperty("manifest", out var manifestEl) ||
                    manifestEl.ValueKind != JsonValueKind.Object ||
                    !manifestEl.TryGetProperty("url", out var urlEl))
                {
                    continue;
                }

                var manifestUrl = urlEl.GetString();
                if (string.IsNullOrWhiteSpace(manifestUrl)) continue;

                var manifestSha1 = manifestEl.TryGetProperty("sha1", out var sha1El) ? sha1El.GetString() : null;
                var versionName = first.TryGetProperty("version", out var verEl) &&
                                  verEl.ValueKind == JsonValueKind.Object &&
                                  verEl.TryGetProperty("name", out var nameEl)
                    ? nameEl.GetString() ?? ""
                    : "";

                var major = ResolveMajorVersion(component, versionName);
                if (major <= 0) continue;

                byComponent[component] = new AvailableJavaRuntime(
                    component, key, versionName, major, manifestUrl!, manifestSha1);
            }
        }

        Collect(platformKey);
        // Windows ARM64 缺少旧版组件（如 Java 8）时回退至 windows-x64 仿真运行。
        if (string.Equals(platformKey, "windows-arm64", StringComparison.OrdinalIgnoreCase))
        {
            Collect("windows-x64");
        }

        return byComponent.Values
            .OrderByDescending(r => r.MajorVersion)
            .ThenBy(r => ComponentPreferenceOrder(r.Component))
            .ToList();
    }

    public static AvailableJavaRuntime? PickBest(
        IReadOnlyList<AvailableJavaRuntime> available,
        int requiredMajor,
        string? preferredComponent = null)
    {
        if (!string.IsNullOrWhiteSpace(preferredComponent))
        {
            var exactComponent = available.FirstOrDefault(r =>
                string.Equals(r.Component, preferredComponent, StringComparison.OrdinalIgnoreCase) &&
                r.MajorVersion >= requiredMajor);
            if (exactComponent is not null) return exactComponent;
        }

        var exactMajor = available
            .Where(r => r.MajorVersion == requiredMajor)
            .OrderBy(r => ComponentPreferenceOrder(r.Component))
            .FirstOrDefault();
        if (exactMajor is not null) return exactMajor;

        return available
            .Where(r => r.MajorVersion > requiredMajor)
            .OrderBy(r => r.MajorVersion)
            .ThenBy(r => ComponentPreferenceOrder(r.Component))
            .FirstOrDefault();
    }

    public async Task<JavaRuntime> InstallForMajorAsync(
        int requiredMajor,
        string? preferredComponent,
        IDownloadSource source,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        progress?.Report(new InstallProgress("获取 Java 清单", 0));
        var available = await GetAvailableAsync(source, ct).ConfigureAwait(false);
        var selected = PickBest(available, requiredMajor, preferredComponent)
            ?? throw new IOException($"官方清单中找不到 Java {requiredMajor} 或更新的运行时（当前平台：{GetPlatformKey()}）。");

        return await InstallAsync(selected, source, progress, ct).ConfigureAwait(false);
    }

    public async Task<JavaRuntime> InstallAsync(
        AvailableJavaRuntime target,
        IDownloadSource source,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        var manifestStart = IndexWeight;
        var filesStart = manifestStart + ManifestWeight;

        progress?.Report(new InstallProgress(
            $"准备下载 Java {target.MajorVersion}", manifestStart, target.Component));

        var manifestJson = await HttpText.FetchAsync(_http, source.Candidates(target.ManifestUrl), ct)
            .ConfigureAwait(false);

        if (!string.IsNullOrEmpty(target.ManifestSha1))
        {
            var actualSha1 = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(manifestJson))).ToLowerInvariant();
            if (!string.Equals(actualSha1, target.ManifestSha1, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"Java {target.MajorVersion} 文件清单校验失败，请更换下载源后重试。");
            }
        }

        var installRoot = target.InstallDirectory;
        var fullRoot = Path.GetFullPath(installRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        NclPaths.EnsureDirectory(installRoot);

        var downloadItems = new List<DownloadItem>();
        var executablePaths = new List<string>();
        var links = new List<(string LinkPath, string Target)>();

        using (var document = JsonDocument.Parse(manifestJson))
        {
            if (!document.RootElement.TryGetProperty("files", out var filesObj) ||
                filesObj.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"Java {target.MajorVersion} 清单缺少 files 字段。");
            }

            foreach (var entry in filesObj.EnumerateObject())
            {
                var relative = entry.Name.Replace('\\', '/').TrimStart('/');
                if (string.IsNullOrWhiteSpace(relative)) continue;

                var localPath = Path.GetFullPath(Path.Combine(installRoot,
                    relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!localPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"Java 清单包含非法路径：{entry.Name}");
                }

                var info = entry.Value;
                if (info.ValueKind != JsonValueKind.Object) continue;

                var type = info.TryGetProperty("type", out var typeEl) ? typeEl.GetString() : null;
                if (type == "directory")
                {
                    NclPaths.EnsureDirectory(localPath);
                    continue;
                }

                if (type == "link")
                {
                    if (info.TryGetProperty("target", out var targetEl) && targetEl.GetString() is { Length: > 0 } linkTarget)
                    {
                        links.Add((localPath, linkTarget));
                    }
                    continue;
                }

                if (type != "file") continue;

                if (!info.TryGetProperty("downloads", out var downloadsEl) ||
                    downloadsEl.ValueKind != JsonValueKind.Object ||
                    !downloadsEl.TryGetProperty("raw", out var rawEl) ||
                    rawEl.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var rawUrl = rawEl.TryGetProperty("url", out var urlEl) ? urlEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(rawUrl)) continue;

                var size = rawEl.TryGetProperty("size", out var sizeEl) && sizeEl.TryGetInt64(out var s) ? s : 0;
                var sha1 = rawEl.TryGetProperty("sha1", out var sha1El) ? sha1El.GetString() : null;
                var isExecutable = info.TryGetProperty("executable", out var execEl) && execEl.ValueKind == JsonValueKind.True;

                downloadItems.Add(new DownloadItem(
                    source.Candidates(rawUrl!),
                    localPath,
                    size > 0 ? size : null,
                    sha1,
                    Path.GetFileName(relative)));

                if (isExecutable) executablePaths.Add(localPath);
            }
        }

        if (downloadItems.Count == 0)
        {
            throw new IOException($"Java {target.MajorVersion} 清单中没有可下载的文件。");
        }

        var downloader = new Downloader(_http, _concurrency);
        var stage = $"下载 Java {target.MajorVersion}";
        var report = await downloader.RunAsync(
            stage,
            downloadItems,
            new CallbackProgress<DownloadProgress>(d =>
                progress?.Report(new InstallProgress(
                    stage,
                    filesStart + FilesWeight * d.Percent,
                    d.CurrentItem,
                    d.BytesPerSecond,
                    d.EstimatedSecondsRemaining))),
            ct).ConfigureAwait(false);

        report.ThrowIfFailed(stage);

        progress?.Report(new InstallProgress($"完成 Java {target.MajorVersion}", 0.98, target.Component));
        ApplyPostInstall(installRoot, target, executablePaths, links);

        JavaRuntimeLocator.InvalidateCache();
        var runtime = JavaRuntimeLocator.Probe(target.ExecutablePath, $"官方 · {target.Component}")
            ?? throw new IOException($"Java {target.MajorVersion} 已下载，但无法验证 {target.ExecutablePath}。");

        progress?.Report(new InstallProgress($"Java {target.MajorVersion} 已就绪", 1, target.VersionName));
        return runtime;
    }

    private static void ApplyPostInstall(
        string installRoot,
        AvailableJavaRuntime target,
        List<string> executablePaths,
        List<(string LinkPath, string Target)> links)
    {
        if (!OperatingSystem.IsWindows())
        {
            foreach (var execPath in executablePaths)
            {
                try
                {
                    if (!File.Exists(execPath)) continue;
                    var mode = File.GetUnixFileMode(execPath);
                    File.SetUnixFileMode(execPath, mode |
                        UnixFileMode.UserExecute |
                        UnixFileMode.GroupExecute |
                        UnixFileMode.OtherExecute);
                }
                catch
                {
                }
            }

            foreach (var (linkPath, linkTarget) in links)
            {
                try
                {
                    NclPaths.EnsureDirectory(Path.GetDirectoryName(linkPath)!);
                    if (File.Exists(linkPath) || Directory.Exists(linkPath))
                    {
                        var attr = File.GetAttributes(linkPath);
                        if ((attr & FileAttributes.ReparsePoint) != 0) File.Delete(linkPath);
                        else continue;
                    }
                    File.CreateSymbolicLink(linkPath, linkTarget);
                }
                catch
                {
                }
            }
        }

        // 与官方启动器目录结构保持一致，记录已安装版本号。
        try
        {
            var platformDir = Directory.GetParent(installRoot)?.FullName;
            if (!string.IsNullOrEmpty(platformDir) && !string.IsNullOrEmpty(target.VersionName))
            {
                File.WriteAllText(Path.Combine(platformDir, ".version"), target.VersionName);
            }
        }
        catch
        {
        }
    }

    private static int ResolveMajorVersion(string component, string versionName)
    {
        switch (component.ToLowerInvariant())
        {
            case "jre-legacy": return 8;
            case "java-runtime-alpha": return 16;
            case "java-runtime-beta":
            case "java-runtime-gamma":
            case "java-runtime-gamma-snapshot": return 17;
            case "java-runtime-delta": return 21;
            case "java-runtime-epsilon": return 25;
        }

        if (string.IsNullOrWhiteSpace(versionName)) return 0;

        var trimmed = versionName.Trim();
        var digits = new string(trimmed.TakeWhile(char.IsDigit).ToArray());
        if (digits.Length > 0 && int.TryParse(digits, out var major) && major > 0)
        {
            return major;
        }

        return 0;
    }

    private static int ComponentPreferenceOrder(string component) => component.ToLowerInvariant() switch
    {
        "jre-legacy" => 0,
        "java-runtime-gamma" => 0,
        "java-runtime-delta" => 0,
        "java-runtime-epsilon" => 0,
        "java-runtime-alpha" => 0,
        "java-runtime-beta" => 1,
        "java-runtime-gamma-snapshot" => 2,
        _ => 10,
    };
}
