using System;
using System.IO;

namespace NegiCraftLauncher.Core;

/// <summary>
/// Launcher-owned locations. Launcher state (settings, accounts, instance index, logs, caches,
/// managed tools/java) lives under <c>&lt;exe&gt;\.negicl</c> when writable, falling back to
/// <c>%APPDATA%\NCL</c> on read-only locations. Game data (<see cref="DefaultGameRoot"/>) stays
/// independent under <c>%APPDATA%\NCL\minecraft</c> so <c>.negicl</c> stays compact.
/// </summary>
public static class NclPaths
{
    public const string PortableFolderName = ".negicl";

    private const string MigrationMarkerFile = ".migrated";

    private static readonly string[] MigratedFiles =
    {
        "settings.json",
        "accounts.json",
        "instances.json",
        "crash.log",
    };

    private static readonly string[] MigratedDirectories =
    {
        "logs",
        "cache",
        "tools",
        "java",
        "imported",
    };

    public static readonly string LegacyAppDataRoot =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NCL");

    public static readonly string DefaultGameRoot = Path.Combine(LegacyAppDataRoot, "minecraft");

    public static readonly string LocalMinecraftDirectory =
        NormaliseGameRoot(Path.Combine(AppContext.BaseDirectory, ".minecraft"));

    public static readonly string AppDataRoot = ResolveAppDataRoot();

    public static readonly string SettingsFile = Path.Combine(AppDataRoot, "settings.json");
    public static readonly string AccountsFile = Path.Combine(AppDataRoot, "accounts.json");
    public static readonly string InstancesFile = Path.Combine(AppDataRoot, "instances.json");
    public static readonly string LogDirectory = Path.Combine(AppDataRoot, "logs");
    public static readonly string CacheDirectory = Path.Combine(AppDataRoot, "cache");
    public static readonly string ToolsDirectory = Path.Combine(AppDataRoot, "tools");

    public static readonly string VersionManifestCache =
        Path.Combine(CacheDirectory, "version_manifest_v2.json");

    private static string ResolveAppDataRoot()
    {
        try
        {
            var baseDir = AppContext.BaseDirectory;
            if (!string.IsNullOrWhiteSpace(baseDir))
            {
                var localRoot = Path.Combine(baseDir, PortableFolderName);
                if (!string.Equals(NormaliseGameRoot(localRoot), NormaliseGameRoot(LegacyAppDataRoot), StringComparison.OrdinalIgnoreCase)
                    && CanWriteToDirectory(localRoot))
                {
                    MigrateFromLegacyIfNeeded(LegacyAppDataRoot, localRoot);
                    return localRoot;
                }
            }
        }
        catch (Exception)
        {
            // Fall back to %APPDATA%\NCL if probing fails for any reason.
        }

        return LegacyAppDataRoot;
    }

    private static bool CanWriteToDirectory(string dir)
    {
        var existed = Directory.Exists(dir);
        string? probe = null;
        try
        {
            if (!existed) Directory.CreateDirectory(dir);
            probe = Path.Combine(dir, $".probe-{Guid.NewGuid():N}");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception)
        {
            if (!existed)
            {
                try { Directory.Delete(dir, recursive: false); } catch { }
            }
            return false;
        }
        finally
        {
            if (probe is not null && File.Exists(probe))
            {
                try { File.Delete(probe); } catch { }
            }
        }
    }

    private static void MigrateFromLegacyIfNeeded(string legacyRoot, string localRoot)
    {
        if (!Directory.Exists(legacyRoot)) return;

        var marker = Path.Combine(localRoot, MigrationMarkerFile);
        if (File.Exists(marker)) return;

        // If the user already has state files in .negicl, just mark migrated and leave them untouched.
        var hasExistingState = false;
        foreach (var file in MigratedFiles)
        {
            if (File.Exists(Path.Combine(localRoot, file)))
            {
                hasExistingState = true;
                break;
            }
        }

        if (!hasExistingState)
        {
            foreach (var file in MigratedFiles)
            {
                var src = Path.Combine(legacyRoot, file);
                var dst = Path.Combine(localRoot, file);
                try
                {
                    if (File.Exists(src) && !File.Exists(dst))
                        File.Copy(src, dst, overwrite: false);
                }
                catch { }
            }

            foreach (var subDir in MigratedDirectories)
            {
                var srcDir = Path.Combine(legacyRoot, subDir);
                var dstDir = Path.Combine(localRoot, subDir);
                if (Directory.Exists(srcDir))
                    CopyDirectoryNonDestructive(srcDir, dstDir);
            }
        }

        try { File.WriteAllText(marker, DateTime.UtcNow.ToString("O")); } catch { }
    }

    private static void CopyDirectoryNonDestructive(string sourceDir, string targetDir)
    {
        try
        {
            Directory.CreateDirectory(targetDir);
            foreach (var file in Directory.EnumerateFiles(sourceDir))
            {
                var dst = Path.Combine(targetDir, Path.GetFileName(file));
                if (!File.Exists(dst))
                {
                    try { File.Copy(file, dst, overwrite: false); } catch { }
                }
            }
            foreach (var dir in Directory.EnumerateDirectories(sourceDir))
            {
                var dst = Path.Combine(targetDir, Path.GetFileName(dir));
                CopyDirectoryNonDestructive(dir, dst);
            }
        }
        catch { }
    }

    /// <summary>
    ///     游戏目录路径的规范形：绝对路径、去掉尾部分隔符。<b>路径就是目录的身份</b>（重命名只改显示名），
    ///     所以登记、比较、元数据分组都先过这里；比较一律 <c>OrdinalIgnoreCase</c>，Windows 不区分大小写，
    ///     别的平台也不会因为大小写撞车。
    ///
    ///     <para>空路径或非法路径返回空串，调用方按"没有这个目录"处理；盘根（<c>D:\</c>）保留尾部分隔符，
    ///     因为 <c>D:</c> 在 Windows 上是"D 盘当前目录"而不是 D 盘根。</para>
    /// </summary>
    public static string NormaliseGameRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";

        try
        {
            var full = Path.GetFullPath(path.Trim().Trim('"'));
            var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed.Length == 2 && trimmed[1] == ':' ? trimmed + Path.DirectorySeparatorChar : trimmed;
        }
        catch (Exception)
        {
            return "";
        }
    }

    public static string VersionsDirectory(string gameRoot) => Path.Combine(gameRoot, "versions");
    public static string LibrariesDirectory(string gameRoot) => Path.Combine(gameRoot, "libraries");
    public static string AssetsDirectory(string gameRoot) => Path.Combine(gameRoot, "assets");
    public static string AssetIndexesDirectory(string gameRoot) => Path.Combine(AssetsDirectory(gameRoot), "indexes");
    public static string AssetObjectsDirectory(string gameRoot) => Path.Combine(AssetsDirectory(gameRoot), "objects");

    public static string InstanceDirectory(string gameRoot, string instanceId) =>
        Path.Combine(VersionsDirectory(gameRoot), instanceId);

    public static string InstanceVersionJson(string gameRoot, string instanceId) =>
        Path.Combine(InstanceDirectory(gameRoot, instanceId), instanceId + ".json");

    public static string InstanceClientJar(string gameRoot, string instanceId) =>
        Path.Combine(InstanceDirectory(gameRoot, instanceId), instanceId + ".jar");

    /// <summary>Directory the JVM process is started in; kept inside the game tree so relative log paths land there.</summary>
    public static string RuntimeDirectory(string gameRoot) => Path.Combine(gameRoot, "runtime");

    public static string NativesDirectory(string gameRoot, string instanceId) =>
        Path.Combine(RuntimeDirectory(gameRoot), "natives", instanceId);

    public static void EnsureDirectory(string path)
    {
        if (!Directory.Exists(path)) Directory.CreateDirectory(path);
    }

    public static void EnsureLauncherDirectories()
    {
        EnsureDirectory(AppDataRoot);
        EnsureDirectory(LogDirectory);
    }
}
