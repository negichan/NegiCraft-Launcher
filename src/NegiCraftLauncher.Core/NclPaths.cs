using System;
using System.IO;

namespace NegiCraftLauncher.Core;

/// <summary>
/// Launcher-owned locations split cleanly into two tiers:
/// <list type="bullet">
///   <item><b>Global tier (<see cref="GlobalAppDataRoot"/>, <c>%APPDATA%\NCL</c>)</b>: user-scoped
///     state shared across every copy of the launcher — <c>accounts.json</c>, <c>settings.json</c>,
///     <c>instances.json</c>, <c>tools/</c> (ffmpeg, Terracotta), and <c>java/</c>.</item>
///   <item><b>Local tier (<see cref="AppDataRoot"/>, <c>&lt;exe&gt;\NCL</c> when writable, else
///     <c>%APPDATA%\NCL</c>)</b>: ephemeral per-location <c>logs/</c> and <c>cache/</c>.</item>
/// </list>
/// Game data (<see cref="DefaultGameRoot"/>) stays independent under <c>%APPDATA%\NCL\minecraft</c>.
/// </summary>
public static class NclPaths
{
    public const string PortableFolderName = "NCL";

    private static readonly string[] GlobalStateFiles =
    {
        "settings.json",
        "accounts.json",
        "instances.json",
    };

    public static readonly string LegacyAppDataRoot =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NCL");

    /// <summary>User-scoped global launcher root (<c>%APPDATA%\NCL</c>).</summary>
    public static readonly string GlobalAppDataRoot = LegacyAppDataRoot;

    public static readonly string DefaultGameRoot = Path.Combine(GlobalAppDataRoot, "minecraft");

    public static readonly string LocalMinecraftDirectory =
        NormaliseGameRoot(Path.Combine(AppContext.BaseDirectory, ".minecraft"));

    /// <summary>Local root for logs and caches (<c>&lt;exe&gt;\NCL</c> when writable, else <c>%APPDATA%\NCL</c>).</summary>
    public static readonly string AppDataRoot = ResolveLocalRoot();

    // Global tier: shared across launcher locations (DPAPI tokens are user-scoped anyway).
    public static readonly string SettingsFile = Path.Combine(GlobalAppDataRoot, "settings.json");
    public static readonly string AccountsFile = Path.Combine(GlobalAppDataRoot, "accounts.json");
    public static readonly string InstancesFile = Path.Combine(GlobalAppDataRoot, "instances.json");
    public static readonly string ToolsDirectory = Path.Combine(GlobalAppDataRoot, "tools");

    // Local tier: logs & caches.
    public static readonly string LogDirectory = Path.Combine(AppDataRoot, "logs");
    public static readonly string CacheDirectory = Path.Combine(AppDataRoot, "cache");

    public static readonly string VersionManifestCache =
        Path.Combine(CacheDirectory, "version_manifest_v2.json");

    private static string ResolveLocalRoot()
    {
        try
        {
            var baseDir = AppContext.BaseDirectory;
            if (!string.IsNullOrWhiteSpace(baseDir))
            {
                var localRoot = Path.Combine(baseDir, PortableFolderName);
                if (!string.Equals(NormaliseGameRoot(localRoot), NormaliseGameRoot(GlobalAppDataRoot), StringComparison.OrdinalIgnoreCase)
                    && CanWriteToDirectory(localRoot))
                {
                    MigrateLocalStateToGlobalIfMissing(localRoot, GlobalAppDataRoot);
                    return localRoot;
                }
            }
        }
        catch (Exception)
        {
            // Fall back to %APPDATA%\NCL if probing fails for any reason.
        }

        return GlobalAppDataRoot;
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

    /// <summary>
    /// Non-destructively restores global state files (<c>settings.json</c>, <c>accounts.json</c>,
    /// <c>instances.json</c>) from a previous portable <c>&lt;exe&gt;\NCL</c> folder when the
    /// global <c>%APPDATA%\NCL</c> copy does not exist yet.
    /// </summary>
    private static void MigrateLocalStateToGlobalIfMissing(string localRoot, string globalRoot)
    {
        if (!Directory.Exists(localRoot)) return;

        try
        {
            Directory.CreateDirectory(globalRoot);
            foreach (var file in GlobalStateFiles)
            {
                var src = Path.Combine(localRoot, file);
                var dst = Path.Combine(globalRoot, file);
                if (File.Exists(src) && !File.Exists(dst))
                {
                    try { File.Copy(src, dst, overwrite: false); } catch { }
                }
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
        EnsureDirectory(GlobalAppDataRoot);
        EnsureDirectory(AppDataRoot);
        EnsureDirectory(LogDirectory);
    }
}
