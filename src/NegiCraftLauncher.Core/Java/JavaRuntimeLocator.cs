using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NegiCraftLauncher.Core.Java;

public sealed partial class JavaRuntime
{
    /// <summary>Absolute path to the console-less launcher used to start the game.</summary>
    public required string ExecutablePath { get; init; }

    public required int MajorVersion { get; init; }

    public required string Label { get; init; }

    public bool Is64Bit { get; init; } = true;

    public string HomeDirectory => Directory.GetParent(Directory.GetParent(ExecutablePath)!.FullName)!.FullName;

    public override string ToString() => $"Java {MajorVersion} — {Label}";
}

/// <summary>
/// Finds installed Java runtimes and picks one that can run a given Minecraft version.
/// </summary>
public static partial class JavaRuntimeLocator
{
    private static readonly string[] WindowsVendorRoots =
    [
        @"C:\Program Files\Java",
        @"C:\Program Files (x86)\Java",
        @"C:\Program Files\Eclipse Adoptium",
        @"C:\Program Files\Microsoft",
        @"C:\Program Files\Zulu",
        @"C:\Program Files\BellSoft",
        @"C:\Program Files\Amazon Corretto",
        @"C:\Program Files\JetBrains",
        @"C:\Program Files\Android\Android Studio\jbr",
    ];

    private static readonly object _cacheGate = new();
    private static List<JavaRuntime>? _cache;
    private static string? _cachedExtraKey;

    public static bool HasCache
    {
        get
        {
            lock (_cacheGate) return _cache is not null;
        }
    }

    /// <summary>官方启动器与 PCL 共用的 Java 运行时根目录（Windows: <c>%APPDATA%\.minecraft\runtime</c>）。</summary>
    public static string OfficialRuntimeRoot
    {
        get
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    ".minecraft", "runtime");
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library", "Application Support", "minecraft", "runtime");
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".minecraft", "runtime");
        }
    }

    /// <summary>微软商店版官方启动器的运行时目录（Roaming 与 Local 两种布局），仅用于扫描识别。</summary>
    public static string? OfficialStoreRuntimeRoot =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Packages", "Microsoft.4297127D64EC6_8wekyb3d8bbwe",
                "LocalCache", "Roaming", ".minecraft", "runtime")
            : null;

    public static string? OfficialStoreRuntimeLocalRoot =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Packages", "Microsoft.4297127D64EC6_8wekyb3d8bbwe",
                "LocalCache", "Local", "runtime")
            : null;

    public static string ManagedJavaRoot => Path.Combine(NclPaths.AppDataRoot, "java");

    public static void InvalidateCache()
    {
        lock (_cacheGate)
        {
            _cache = null;
            _cachedExtraKey = null;
        }
    }

    public static IReadOnlyList<JavaRuntime> FindAll(bool refresh = false, IEnumerable<string>? extraRoots = null)
    {
        var extraList = extraRoots?
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p =>
            {
                try { return Path.GetFullPath(p).TrimEnd('\\', '/'); }
                catch { return ""; }
            })
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var extraKey = extraList is { Count: > 0 } ? string.Join("|", extraList) : "";

        lock (_cacheGate)
        {
            if (_cache is not null && !refresh &&
                (extraList is null || extraList.Count == 0 || string.Equals(_cachedExtraKey, extraKey, StringComparison.OrdinalIgnoreCase)))
            {
                return _cache;
            }
        }

        var found = new List<JavaRuntime>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Consider(string? executable, string? label = null)
        {
            if (string.IsNullOrWhiteSpace(executable)) return;
            try
            {
                var full = Path.GetFullPath(executable!);
                if (!File.Exists(full)) return;
                if (!seenPaths.Add(full)) return;

                var runtime = Probe(full, label);
                if (runtime is not null) found.Add(runtime);
            }
            catch (Exception)
            {
            }
        }

        Consider(PathFromJavaHome());
        foreach (var fromPath in FromSearchPath()) Consider(fromPath);

        var exeName = JavaExecutableName();

        void ScanRuntimeTree(string? root, string sourceTag)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return;

            // 官方与 PCL 布局：<root>\<component>\<platform>\<component>\bin\javaw.exe
            foreach (var componentDir in SafeDirectories(root!))
            {
                var componentName = Path.GetFileName(componentDir);
                foreach (var platformDir in SafeDirectories(componentDir))
                {
                    Consider(Path.Combine(platformDir, componentName, "bin", exeName),
                        $"{sourceTag} · {componentName}");
                    foreach (var nested in SafeDirectories(platformDir))
                    {
                        Consider(Path.Combine(nested, "bin", exeName),
                            $"{sourceTag} · {Path.GetFileName(nested)}");
                    }

                    Consider(Path.Combine(platformDir, "bin", exeName),
                        $"{sourceTag} · {componentName}");
                }

                Consider(Path.Combine(componentDir, "bin", exeName),
                    $"{sourceTag} · {componentName}");
            }
        }

        ScanRuntimeTree(OfficialRuntimeRoot, "官方");
        ScanRuntimeTree(OfficialStoreRuntimeRoot, "官方(商店版)");
        ScanRuntimeTree(OfficialStoreRuntimeLocalRoot, "官方(商店版)");

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            foreach (var regHome in QueryRegistryJavaHomes())
            {
                Consider(Path.Combine(regHome, "bin", exeName), Path.GetFileName(regHome.TrimEnd('\\', '/')));
            }
        }

        var scannedRoots = new List<string>();
        bool IsAlreadyCovered(string path)
        {
            try
            {
                var full = Path.GetFullPath(path).TrimEnd('\\', '/');
                return scannedRoots.Any(r =>
                    string.Equals(r, full, StringComparison.OrdinalIgnoreCase) ||
                    full.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return true;
            }
        }

        foreach (var root in CandidateRoots())
        {
            if (!Directory.Exists(root) || IsAlreadyCovered(root)) continue;
            var full = Path.GetFullPath(root).TrimEnd('\\', '/');
            scannedRoots.Add(full);
            ScanDirectoryForJava(full, exeName, maxDepth: 5, Consider);
        }

        if (extraList is not null)
        {
            foreach (var extra in extraList)
            {
                if (!Directory.Exists(extra) || IsAlreadyCovered(extra)) continue;
                scannedRoots.Add(extra);
                ScanDirectoryForJava(extra, exeName, maxDepth: 5, Consider);
            }
        }

        Consider(Path.Combine(ManagedJavaRoot, "bin", exeName), "NCL 托管");
        if (!IsAlreadyCovered(ManagedJavaRoot))
        {
            ScanDirectoryForJava(ManagedJavaRoot, exeName, maxDepth: 4, Consider);
        }

        var sorted = found
            .OrderByDescending(r => r.MajorVersion)
            .ThenBy(r => r.ExecutablePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        lock (_cacheGate)
        {
            _cache = sorted;
            _cachedExtraKey = extraKey;
        }

        return sorted;
    }

    /// <summary>
    /// Exact major version wins; a newer runtime is acceptable because Minecraft tolerates it, but an
    /// older one is never offered — running 1.12 on Java 17 fails inside the game, not in the launcher.
    /// </summary>
    public static JavaRuntime? FindSuitable(int requiredMajor, string? preferredPath = null, bool refresh = false)
    {
        if (!string.IsNullOrWhiteSpace(preferredPath))
        {
            var preferred = Probe(Path.GetFullPath(preferredPath!), null);
            if (preferred is not null && preferred.MajorVersion >= requiredMajor) return preferred;
        }

        var all = FindAll(refresh);
        return all.FirstOrDefault(r => r.MajorVersion == requiredMajor)
               ?? all.Where(r => r.MajorVersion > requiredMajor).OrderBy(r => r.MajorVersion).FirstOrDefault();
    }

    public static JavaRuntime? Probe(string executablePath, string? label)
    {
        if (!File.Exists(executablePath)) return null;

        var major = ReadVersionFromReleaseFile(executablePath) ?? RunVersionCommand(executablePath);
        if (major is null or <= 0) return null;

        return new JavaRuntime
        {
            ExecutablePath = executablePath,
            MajorVersion = major.Value,
            Label = string.IsNullOrWhiteSpace(label)
                ? Path.GetFileName(Directory.GetParent(Directory.GetParent(executablePath)!.FullName)!.FullName)
                : label!,
        };
    }

    /// <summary>JDK 9 and later ship a machine-readable <c>release</c> file next to bin/, avoiding a process spawn.</summary>
    private static int? ReadVersionFromReleaseFile(string executablePath)
    {
        try
        {
            var home = Directory.GetParent(Directory.GetParent(executablePath)!.FullName)!.FullName;
            var release = Path.Combine(home, "release");
            if (!File.Exists(release)) return null;

            foreach (var line in File.ReadLines(release))
            {
                var match = ReleaseVersionPattern().Match(line);
                if (match.Success && TryParseMajor(match.Groups[1].Value, out var major)) return major;
            }
        }
        catch (Exception)
        {
        }

        return null;
    }

    private static int? RunVersionCommand(string executablePath)
    {
        // javaw has no console, so the probe has to use the sibling java executable.
        var consoleExe = Path.Combine(Path.GetDirectoryName(executablePath)!,
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "java.exe" : "java");
        if (!File.Exists(consoleExe)) return null;

        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = consoleExe,
                ArgumentList = { "-version" },
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            });

            if (process is null) return null;

            // Concurrent async pipe reads prevent stdout/stderr buffer deadlocks.
            var stderrTask = process.StandardError.ReadToEndAsync();
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(5_000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return null;
            }

            Task.WaitAll([stderrTask, stdoutTask], TimeSpan.FromSeconds(1));
            var output = (stderrTask.IsCompletedSuccessfully ? stderrTask.Result : "") +
                         (stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : "");

            var match = VersionOutputPattern().Match(output);
            return match.Success && TryParseMajor(match.Groups[1].Value, out var major) ? major : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool TryParseMajor(string raw, out int major)
    {
        major = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var parts = raw.Split('.', '-');
        if (parts.Length == 0) return false;

        if (parts[0] == "1" && parts.Length > 1 && int.TryParse(parts[1], out var legacy))
        {
            // 1.8.0_402 is Java 8; everything from 9 on drops the leading "1.".
            major = legacy;
            return legacy > 0;
        }

        if (int.TryParse(parts[0], out major)) return major > 0;
        return false;
    }

    private static string? PathFromJavaHome()
    {
        var home = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (string.IsNullOrWhiteSpace(home)) return null;
        return Path.Combine(home!, "bin", JavaExecutableName());
    }

    private static IEnumerable<string> FromSearchPath()
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) yield break;

        var name = JavaExecutableName();
        foreach (var entry in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = entry.Trim().Trim('"');
            if (trimmed.Length == 0) continue;

            var candidate = Path.GetFileName(trimmed).Equals(name, StringComparison.OrdinalIgnoreCase)
                ? trimmed
                : Path.Combine(trimmed, name);
            if (File.Exists(candidate)) yield return candidate;
        }
    }

    private static readonly HashSet<string> SkippedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "assets", "libraries", "mods", "saves", "resourcepacks", "shaderpacks",
        "logs", "crash-reports", "screenshots", "versions", "backups",
        ".git", "node_modules", "cache", "caches", "temp", "tmp",
        "config", "defaultconfigs", "kubejs", "world", "world_nether", "world_the_end",
        "plugins", "$RECYCLE.BIN", "System Volume Information",
    };

    private static void ScanDirectoryForJava(
        string root,
        string exeName,
        int maxDepth,
        Action<string?, string?> consider,
        int depth = 0)
    {
        if (depth > maxDepth || !Directory.Exists(root)) return;

        var directExe = Path.Combine(root, "bin", exeName);
        if (File.Exists(directExe))
        {
            var folderName = Path.GetFileName(root.TrimEnd('\\', '/'));
            if (string.Equals(folderName, "jre", StringComparison.OrdinalIgnoreCase))
            {
                var parentName = Path.GetFileName(Path.GetDirectoryName(root.TrimEnd('\\', '/')) ?? "");
                folderName = string.IsNullOrEmpty(parentName) ? "jre" : $"{parentName} (JRE)";
            }

            consider(directExe, folderName);

            // JDK 目录下常内置独立的 jre\bin\javaw.exe（与 PCL2 一致也一并识别）。
            var nestedJreExe = Path.Combine(root, "jre", "bin", exeName);
            if (File.Exists(nestedJreExe))
            {
                var parentName = Path.GetFileName(root.TrimEnd('\\', '/'));
                consider(nestedJreExe, $"{parentName} (JRE)");
            }

            return;
        }

        if (depth == maxDepth) return;
        foreach (var child in SafeDirectories(root))
        {
            var name = Path.GetFileName(child);
            if (string.IsNullOrEmpty(name) || SkippedDirectoryNames.Contains(name)) continue;
            // Skip junctions/symlinks to avoid infinite or exponential directory cycles.
            try
            {
                if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue;
            }
            catch
            {
                continue;
            }
            ScanDirectoryForJava(child, exeName, maxDepth, consider, depth + 1);
        }
    }

    private static IEnumerable<string> QueryRegistryJavaHomes()
    {
        var keys = new[]
        {
            @"HKLM\SOFTWARE\JavaSoft\JDK",
            @"HKLM\SOFTWARE\JavaSoft\Java Development Kit",
            @"HKLM\SOFTWARE\JavaSoft\Java Runtime Environment",
            @"HKLM\SOFTWARE\WOW6432Node\JavaSoft\JDK",
            @"HKLM\SOFTWARE\WOW6432Node\JavaSoft\Java Runtime Environment",
            @"HKLM\SOFTWARE\Eclipse Adoptium\JDK",
            @"HKLM\SOFTWARE\Eclipse Foundation\JDK",
            @"HKLM\SOFTWARE\Azul Systems\Zulu",
            @"HKLM\SOFTWARE\BellSoft\Liberica",
            @"HKLM\SOFTWARE\Microsoft\JDK",
        };

        var results = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in keys)
        {
            try
            {
                using var proc = Process.Start(new ProcessStartInfo("reg.exe", $"query \"{key}\" /s /v JavaHome")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                });
                if (proc is null) continue;
                var stderrTask = proc.StandardError.ReadToEndAsync();
                var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                if (!proc.WaitForExit(1500))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    continue;
                }

                Task.WaitAll([stdoutTask, stderrTask], TimeSpan.FromMilliseconds(500));
                if (!stdoutTask.IsCompletedSuccessfully) continue;
                var output = stdoutTask.Result;

                foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                {
                    var idx = line.IndexOf("REG_SZ", StringComparison.OrdinalIgnoreCase);
                    if (idx < 0) continue;
                    var path = line[(idx + 6)..].Trim();
                    if (path.Length > 0 && Directory.Exists(path)) results.Add(path);
                }
            }
            catch
            {
            }
        }

        return results;
    }

    private static IEnumerable<string> CandidateRoots()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            foreach (var root in WindowsVendorRoots) yield return root;

            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            if (!string.IsNullOrEmpty(localAppData))
            {
                yield return Path.Combine(localAppData, "Programs", "Eclipse Adoptium");
                yield return Path.Combine(localAppData, "Programs", "Microsoft");
                yield return Path.Combine(localAppData, "Programs", "Zulu");
                yield return Path.Combine(localAppData, "Programs", "Java");
                yield return Path.Combine(localAppData, "PCL");
            }

            if (!string.IsNullOrEmpty(appData))
            {
                yield return Path.Combine(appData, ".hmcl", "java");
                yield return Path.Combine(appData, "PrismLauncher", "java");
                yield return Path.Combine(appData, "PCL");
            }

            if (!string.IsNullOrEmpty(userProfile))
            {
                yield return Path.Combine(userProfile, ".jdks");
                yield return Path.Combine(userProfile, ".gradle", "jdks");
                yield return Path.Combine(userProfile, "scoop", "apps");
            }

            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                var d = drive.RootDirectory.FullName;
                yield return Path.Combine(d, "Java");
                yield return Path.Combine(d, "JDK");
                yield return Path.Combine(d, "JRE");
                yield return Path.Combine(d, "Minecraft");
                yield return Path.Combine(d, "MC");
                yield return Path.Combine(d, "PCL");
                yield return Path.Combine(d, "HMCL");
                if (!d.StartsWith("C:", StringComparison.OrdinalIgnoreCase))
                {
                    yield return Path.Combine(d, "Program Files", "Java");
                    yield return Path.Combine(d, "Program Files", "Eclipse Adoptium");
                    yield return Path.Combine(d, "Program Files", "Microsoft");
                    yield return Path.Combine(d, "Program Files", "Zulu");
                    yield return Path.Combine(d, "Program Files", "BellSoft");
                    yield return Path.Combine(d, "Program Files", "Amazon Corretto");
                }
            }
        }
        else
        {
            yield return "/usr/lib/jvm";
            yield return "/Library/Java/JavaVirtualMachines";
        }
    }

    public static string JavaExecutableName() =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "javaw.exe" : "java";

    private static IEnumerable<string> SafeDirectories(string root)
    {
        try
        {
            return Directory.Exists(root) ? Directory.GetDirectories(root) : Array.Empty<string>();
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }

    [GeneratedRegex(@"^JAVA_VERSION=""([^""]+)""", RegexOptions.Multiline)]
    private static partial Regex ReleaseVersionPattern();

    [GeneratedRegex(@"version\s+""([^""]+)""")]
    private static partial Regex VersionOutputPattern();
}
