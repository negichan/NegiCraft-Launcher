using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Auth;
using NegiCraftLauncher.Core.Instances;
using NegiCraftLauncher.Core.Launch;
using NegiCraftLauncher.Core.Modpacks;
using NegiCraftLauncher.Core.Net;
using NegiCraftLauncher.Core.Settings;
using NegiCraftLauncher.Core.Versions;

namespace NegiCraftLauncher.Core;

/// <summary>
/// The single entry point the UI talks to: owns settings, accounts and instances, resolves the
/// download source once per run, and drives install and launch.
///
/// <para>The launcher can watch several game folders at once. <see cref="Instances"/> is the manager
/// for the folder the instances page is currently looking at; switching folders swaps it and rescans,
/// so a manager never holds instances from two roots.</para>
/// </summary>
public sealed class Launcher
{
    private IDownloadSource? _source;

    public LauncherSettings Settings { get; }
    public AccountStore Accounts { get; }
    public InstanceManager Instances { get; private set; }
    public VersionManifestProvider Manifests { get; } = new();

    private readonly object _sessionsLock = new();
    private readonly List<GameSession> _runningSessions = [];

    public GameSession? RunningSession
    {
        get
        {
            lock (_sessionsLock)
            {
                PruneExitedSessionsLocked();
                return _runningSessions.LastOrDefault();
            }
        }
    }

    public IReadOnlyList<GameSession> RunningSessions
    {
        get
        {
            lock (_sessionsLock)
            {
                PruneExitedSessionsLocked();
                return _runningSessions.ToArray();
            }
        }
    }

    public bool IsGameRunning
    {
        get
        {
            lock (_sessionsLock)
            {
                PruneExitedSessionsLocked();
                return _runningSessions.Count > 0;
            }
        }
    }

    public bool IsInstanceRunning(string instanceId)
    {
        lock (_sessionsLock)
        {
            PruneExitedSessionsLocked();
            return _runningSessions.Any(s => string.Equals(s.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase));
        }
    }

    public GameSession? GetRunningSession(string instanceId)
    {
        lock (_sessionsLock)
        {
            PruneExitedSessionsLocked();
            return _runningSessions.LastOrDefault(s => string.Equals(s.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase));
        }
    }

    private void PruneExitedSessionsLocked() => _runningSessions.RemoveAll(s => s.HasExited);

    /// <summary>
    /// 主屏大小，给游戏窗口的默认值封顶用（见 <c>GameWindowSize</c>）。问屏幕得走界面层、还得在 UI 线程上问，
    /// 所以由 VM 在每次启动前读好写进来；<c>null</c> ＝ 读不到，不封顶。
    /// </summary>
    public ScreenSize? PrimaryScreen { get; set; }

    public static string AppVersion { get; } =
        (Assembly.GetEntryAssembly()?.GetName().Version
         ?? typeof(Launcher).Assembly.GetName().Version)?.ToString(3)
        ?? "0.0.0";

    public string Version => AppVersion;

    public Launcher()
    {
        NclPaths.EnsureLauncherDirectories();
        Settings = LauncherSettings.Load();
        Accounts = new AccountStore();
        Instances = CreateManager(Settings.ActiveFolder.Path);
    }

    public void Initialize()
    {
        NclHttp.ConfigureProxy(Settings.ProxyEnabled, Settings.ProxyUrl);

        // 官方目录的接管要排在最前：它可能换掉默认与当前目录，后面挂旧元数据、
        // 建实例管理器都得跟着新默认走。
        AdoptOfficialLauncherFolders();
        AdoptLocalMinecraftFolder();

        // 老那份不分目录的元数据先挂到默认目录下，之后每个目录只读自己那段。
        InstanceManager.AdoptLegacyMetadata(Settings.DefaultFolder.Path);
        Accounts.Load();

        // 接管可能改了当前目录（ctor 时还是旧的）：管理器跟着换，再扫。
        if (!string.Equals(Instances.GameRoot, Settings.ActiveFolder.Path, StringComparison.OrdinalIgnoreCase))
        {
            Instances = CreateManager(Settings.ActiveFolder.Path);
        }
        Instances.Load();
    }

    /// <summary>
    /// 第一次启动看一眼官方启动器把游戏装在哪（桌面版 / 商店版），在就挂进目录列表，
    /// 条目带 <c>IsOfficial</c>（由启动器托管，不许移除）。
    ///
    /// <para>默认目录策略：官方目录在、而我们自己的默认还只是个没用过的占位（盘上根本不存在），
    /// 就把默认与当前都交给官方目录、撤掉占位 —— 不自己另起炉灶。用户已经用自己的目录装过东西
    /// （目录在盘上存在）就不动，只把官方目录加进列表备选。</para>
    /// </summary>
    private void AdoptOfficialLauncherFolders()
    {
        if (Settings.OfficialFolderProbed) return;

        Settings.OfficialFolderProbed = true;
        var roots = OfficialMinecraft.LocateGameRoots();
        foreach (var root in roots)
        {
            if (Settings.FindFolder(root.Path) is not null) continue;
            if (Settings.TryAddFolder(root.Path, root.Name, out var added, out _)) added!.IsOfficial = true;
        }

        var official = roots
            .Select(r => Settings.FindFolder(r.Path))
            .FirstOrDefault(f => f is not null);
        var placeholder = Settings.DefaultFolder;
        var pristine = string.Equals(placeholder.Path, NclPaths.DefaultGameRoot, StringComparison.OrdinalIgnoreCase) &&
                       !Directory.Exists(placeholder.Path);
        if (official is not null && pristine && !ReferenceEquals(official, placeholder))
        {
            Settings.TrySetDefaultFolder(official.Path);
            Settings.ActiveGameFolder = official.Path;
            if (!placeholder.IsOfficial) Settings.GameFolders.Remove(placeholder);
        }

        Settings.Save();
    }

    /// <summary>
    /// 如果启动器同级目录存在 <c>.minecraft</c>，自动加入目录列表并优先设为默认/当前目录
    /// （若该目录此前已在列表中，则保留用户手动切换的选择，不强制覆盖）。
    /// </summary>
    private void AdoptLocalMinecraftFolder()
    {
        var local = NclPaths.LocalMinecraftDirectory;
        if (string.IsNullOrWhiteSpace(local) || !Directory.Exists(local)) return;
        if (Settings.FindFolder(local) is not null) return;

        var previousDefault = Settings.DefaultFolder;
        var name = Localization.Loc.Current.Get("folder.localDefault");
        if (!Settings.TryAddFolder(local, name, out _, out _)) return;

        Settings.TrySetDefaultFolder(local);
        Settings.ActiveGameFolder = local;
        if (string.Equals(previousDefault.Path, NclPaths.DefaultGameRoot, StringComparison.OrdinalIgnoreCase) &&
            !Directory.Exists(previousDefault.Path) &&
            !previousDefault.IsOfficial)
        {
            Settings.GameFolders.Remove(previousDefault);
        }

        Settings.Save();
    }

    public IReadOnlyList<GameFolder> Folders => Settings.GameFolders;

    public GameFolder ActiveFolder => Settings.ActiveFolder;

    private static InstanceManager CreateManager(string gameRoot) => new(gameRoot);

    /// <summary>
    /// 数一数某个目录里现在有几个实例 —— "添加已有目录"那句校验提示要看它。
    /// 不缓存：目录列表本来就短，扫一次比留着一份可能过期的计数便宜。
    /// </summary>
    public int CountInstancesIn(string path)
    {
        var manager = CreateManager(NclPaths.NormaliseGameRoot(path));
        manager.Load();
        return manager.Instances.Count;
    }

    /// <summary>在后台线程预扫描目标游戏目录，避免切换目录时阻塞 UI 线程。</summary>
    public InstanceManager PrepareFolder(string path)
    {
        var manager = CreateManager(NclPaths.NormaliseGameRoot(path));
        manager.Load();
        return manager;
    }

    /// <summary>将后台预扫描好的目录状态原子应用到当前启动器，并合并保存设置。</summary>
    public bool ApplyPreparedFolder(string path, InstanceManager manager, bool setDefault = false)
    {
        var changed = false;
        if (Settings.TrySetActiveFolder(path)) changed = true;
        if (setDefault && Settings.TrySetDefaultFolder(path)) changed = true;

        var rootChanged = !string.Equals(Instances.GameRoot, manager.GameRoot, StringComparison.OrdinalIgnoreCase);
        if (rootChanged)
        {
            Instances = manager;
            changed = true;
        }

        if (changed) Settings.Save();
        return changed;
    }

    /// <summary>切到另一个游戏目录：重扫它自己的 <c>versions/</c>，并带出它记住的那个当前实例。</summary>
    public void SelectFolder(string path)
    {
        if (!Settings.TrySetActiveFolder(path) ||
            string.Equals(Instances.GameRoot, Settings.ActiveFolder.Path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Settings.Save();
        Instances = CreateManager(Settings.ActiveFolder.Path);
        Instances.Load();
    }

    public bool TryAddFolder(string path, string? name, out GameFolder? folder, out string error)
    {
        if (!Settings.TryAddFolder(path, name, out folder, out error)) return false;

        Settings.Save();
        return true;
    }

    public bool TryRenameFolder(string path, string name)
    {
        if (!Settings.TryRenameFolder(path, name)) return false;

        Settings.Save();
        return true;
    }

    public bool TrySetDefaultFolder(string path)
    {
        if (!Settings.TrySetDefaultFolder(path)) return false;

        Settings.Save();
        return true;
    }

    /// <summary>移除只是注销：硬盘上的文件与这个目录的实例元数据都留着，添加回来名字还在。</summary>
    public bool TryRemoveFolder(string path, out string error)
    {
        if (!Settings.TryRemoveFolder(path, out error)) return false;

        Settings.Save();
        return true;
    }

    /// <summary>当前已解析的下载源（未探测时为 null）。</summary>
    public IDownloadSource? CachedSource => _source;

    /// <summary>将设置里的版本列表源与下载源同步到 MCIM 镜像开关。</summary>
    public void SyncMirrorFlags()
    {
        McimMirror.UseMirrorForMetadata = Settings.VersionListSource != DownloadSource.Official;
        McimMirror.UseMirrorForDownloads = Settings.DownloadSource != DownloadSource.Official;
    }

    /// <summary>解析版本列表与模组信息 API 源（官方源 / 镜像源）。</summary>
    public IDownloadSource ResolveVersionListSource()
    {
        SyncMirrorFlags();
        return Settings.VersionListSource == DownloadSource.Official
            ? OfficialDownloadSource.Instance
            : BmclapiDownloadSource.Instance;
    }

    /// <summary>解析资源与游戏文件下载源（官方源 / 镜像源；历史配置中的 Auto 默认视作镜像源）。</summary>
    public Task<IDownloadSource> ResolveSourceAsync(CancellationToken ct = default)
    {
        SyncMirrorFlags();
        _source = Settings.DownloadSource == DownloadSource.Official
            ? OfficialDownloadSource.Instance
            : BmclapiDownloadSource.Instance;
        return Task.FromResult(_source);
    }

    /// <summary>重新并发测速所有下载源。</summary>
    public async Task<IDownloadSource> ReprobeSourceAsync(CancellationToken ct = default) =>
        await AutoDownloadSource.ProbeAsync(NclHttp.Shared, ct).ConfigureAwait(false);

    /// <summary>Drops the resolved source so a settings change takes effect immediately.</summary>
    public void InvalidateSource() => _source = null;

    /// <summary>当前那个目录的当前实例；目录自己记的 id 找不到时退回它第一个实例。</summary>
    public Instance? CurrentInstance =>
        Instances.Find(ActiveFolder.CurrentInstanceId)
        ?? (Instances.Instances.Count > 0 ? Instances.Instances[0] : null);

    public void SelectInstance(Instance? instance)
    {
        ActiveFolder.CurrentInstanceId = instance?.Id;
        Settings.Save();
    }

    /// <summary>重新扫一遍当前目录：导入或删实例之后，卡片上的模组数要跟着变。</summary>
    public void ReloadInstances() => Instances.Load();

    /// <summary>
    /// 导入一份整合包。<paramref name="targetFolderPath"/> 为空就落进正在看的目录；
    /// 普通压缩包那种会返回 <see cref="ModpackImportResult.NewGameFolder"/>，登记与切换交给调用方。
    /// </summary>
    public async Task<ModpackImportResult> ImportModpackAsync(
        string archivePath, string? targetFolderPath, string? displayName,
        IProgress<InstallProgress>? progress = null, CancellationToken ct = default)
    {
        var target = Settings.FindFolder(targetFolderPath) ?? Settings.ActiveFolder;
        var manager = string.Equals(target.Path, Instances.GameRoot, StringComparison.OrdinalIgnoreCase)
            ? Instances
            : CreateManager(target.Path);

        var source = await ResolveSourceAsync(ct).ConfigureAwait(false);
        return await new ModpackInstaller(Settings)
            .ImportAsync(manager, archivePath, displayName, source, progress, ct)
            .ConfigureAwait(false);
    }

    /// <summary>把实例打包成 .mrpack。文件 IO 与压缩在导出器里跑线程池，这里只转交当前目录的管理器。</summary>
    public Task<InstanceExportResult> ExportInstanceAsync(
        Instance instance, string targetPath,
        IProgress<InstallProgress>? progress = null, CancellationToken ct = default) =>
        InstanceExporter.ExportAsync(Instances, instance, targetPath, progress, ct);

    /// <summary>
    /// Creates the instance folder and downloads everything it needs, so the result can be launched
    /// straight away.
    /// </summary>
    public async Task<Instance> CreateInstanceAsync(
        string versionId,
        string? displayName = null,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        var instance = Instances.Create(versionId, displayName);
        instance.Isolated = Settings.VersionIsolation;

        var source = await ResolveSourceAsync(ct).ConfigureAwait(false);
        var installer = new VersionInstaller(Instances.GameRoot, concurrency: Settings.DownloadThreads);
        await installer.InstallAsync(instance.Id, versionId, source, progress, ct).ConfigureAwait(false);

        Instances.Save();
        return instance;
    }

    public async Task<GameSession> LaunchAsync(
        Instance instance,
        GameAccount account,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default,
        string? quickPlayServer = null)
    {
        if (IsInstanceRunning(instance.Id))
        {
            throw new LaunchException($"「{instance.DisplayName}」已经在运行中。");
        }

        if (account.ShouldRefresh(TimeSpan.FromMinutes(5)))
        {
            account = await RefreshMicrosoftAccountForLaunchAsync(account, progress, ct).ConfigureAwait(false);
        }

        var source = await ResolveSourceAsync(ct).ConfigureAwait(false);
        var launcher = new GameLauncher(Settings, Instances, source, Version) { PrimaryScreen = PrimaryScreen };

        var session = await launcher.LaunchAsync(instance, account, progress, ct, quickPlayServer).ConfigureAwait(false);

        lock (_sessionsLock)
        {
            _runningSessions.Add(session);
        }
        session.Exited += _ =>
        {
            lock (_sessionsLock)
            {
                _runningSessions.Remove(session);
            }
        };
        return session;
    }

    private async Task<GameAccount> RefreshMicrosoftAccountForLaunchAsync(
        GameAccount account,
        IProgress<InstallProgress>? progress,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(account.RefreshToken))
        {
            if (account.IsExpired)
            {
                throw new LaunchException("微软账户登录已过期且缺少刷新令牌，请重新登录微软账户。");
            }

            return account;
        }

        progress?.Report(new InstallProgress("刷新微软登录令牌", 0));
        try
        {
            var status = progress is null
                ? null
                : new CallbackProgress<string>(msg => progress.Report(new InstallProgress(msg, 0)));
            var refreshed = await new MicrosoftAuthClient()
                .RefreshAccountAsync(account, status, ct)
                .ConfigureAwait(false);
            Accounts.Update(refreshed);
            return refreshed;
        }
        catch (MicrosoftAuthException ex)
        {
            if (!account.IsExpired)
            {
                return account;
            }

            throw new LaunchException($"微软账户令牌已过期，自动刷新失败：{ex.Message}", ex);
        }
    }

    public void SaveSettings()
    {
        NclHttp.ConfigureProxy(Settings.ProxyEnabled, Settings.ProxyUrl);
        Settings.Save();
    }
}
