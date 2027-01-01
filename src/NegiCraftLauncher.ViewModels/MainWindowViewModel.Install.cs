using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NegiCraftLauncher.Core;
using NegiCraftLauncher.Core.Auth;
using NegiCraftLauncher.Core.Instances;
using NegiCraftLauncher.Core.Java;
using NegiCraftLauncher.Core.Launch;
using NegiCraftLauncher.Core.Modrinth;
using NegiCraftLauncher.Core.Modpacks;
using NegiCraftLauncher.Core.Net;
using NegiCraftLauncher.Core.Versions;
using NegiCraftLauncher.Core.WallpaperEngine;
using NegiCraftLauncher.Raster;
using SourceKind = NegiCraftLauncher.Core.Settings.DownloadSource;
using GameFolder = NegiCraftLauncher.Core.Settings.GameFolder;
using DetectedRegion = NegiCraftLauncher.Core.Settings.DetectedRegion;

namespace NegiCraftLauncher.ViewModels;

public partial class MainWindowViewModel
{
    // ==========================================================
    // Download page — game versions
    // ==========================================================

    public BatchObservableCollection<GameVersionModel> GameVersions { get; } = new();

    /// <summary>
    /// 官方清单里愚人节版本仍是 snapshot —— 这个类型只存在于玩家口径里，所以按根 ID 认。
    /// 名单是历代官方愚人节快照（2015 起；更早的只是官网玩笑，没有可下载版本）。
    /// </summary>
    private static readonly HashSet<string> AprilFoolsIds = new(StringComparer.Ordinal)
    {
        "15w14a",
        "1.RV-Pre1",
        "3D Shareware v1.34",
        "20w14infinite",
        "22w13oneblockatatime",
        "23w13a_or_b",
        "24w14potato",
        "25w14craftmine",
        "26w14a",
    };

    private readonly List<GameVersionModel> _allGameVersions = new();
    private CancellationTokenSource? _gameSearchDebounce;
    private PixelBuffer? _gameIcon;
    private string? _gameLoadError;

    [ObservableProperty]
    private string _gameKind = "release";

    [ObservableProperty]
    private string _gameSort = "date";

    [ObservableProperty]
    private string _gameSearch = "";

    [ObservableProperty]
    private bool _isGameLoading;

    [ObservableProperty]
    private string _gameEmptyText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.loadingVersionList");

    [ObservableProperty]
    private bool _isGameSortPopOpen;

    public bool IsGameTab => CurrentResCategory == "game";

    public bool IsResTab => CurrentResCategory is "mod" or "pack" or "rp" or "shader" or "datapack";

    public bool IsModTab => CurrentResCategory == "mod";

    public bool IsDatapackTab => CurrentResCategory == "datapack";

    public bool IsRowResTab => CurrentResCategory is "mod" or "datapack";

    public bool IsPackTab => CurrentResCategory == "pack";

    public bool IsRpTab => CurrentResCategory == "rp";

    public bool IsShaderTab => CurrentResCategory == "shader";

    public bool IsDownloadPlaceholder => false;

    public bool HasGameVersions => GameVersions.Count > 0;

    public bool IsGameEmpty => !HasGameVersions && !IsGameLoading;

    public bool IsGameListVisible => IsGameTab && HasGameVersions;

    public bool IsGameEmptyVisible => IsGameTab && !HasGameVersions;

    public int GameRailCount => _allGameVersions.Count;

    public PixelBuffer GameTabIcon => _gameIcon ??= BlockAssets.Load("grass", 64)
                                                    ?? PixelArt.CreateBlockCube("grass", BlockIconSize);

    public string GameSortLabel => GameSort switch
    {
        "version" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.sort.version"),
        "name" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.sort.name"),
        _ => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.sort.newest"),
    };

    public string DownloadPlaceholderText => "这个分类还没接到新页面。";

    partial void OnGameKindChanged(string value)
    {
        _gameSearchDebounce?.Cancel();
        ApplyGameFilter();
    }

    partial void OnGameSortChanged(string value)
    {
        _gameSearchDebounce?.Cancel();
        OnPropertyChanged(nameof(GameSortLabel));
        ApplyGameFilter();
    }

    partial void OnGameSearchChanged(string value)
    {
        _gameSearchDebounce?.Cancel();
        if (string.IsNullOrWhiteSpace(value))
        {
            ApplyGameFilter();
            return;
        }

        var cts = new CancellationTokenSource();
        _gameSearchDebounce = cts;
        _ = ApplyGameFilterDebouncedAsync(cts.Token);
    }

    private async Task ApplyGameFilterDebouncedAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(120, ct).ConfigureAwait(true);
            if (!ct.IsCancellationRequested) ApplyGameFilter();
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer keystroke or filter change.
        }
    }

    partial void OnIsGameSortPopOpenChanged(bool value) => OnPropertyChanged(nameof(HasOpenPopover));

    [RelayCommand]
    private void SelectGameKind(string kind) => GameKind = kind;

    [RelayCommand]
    private void ToggleGameSortPop() => IsGameSortPopOpen = !IsGameSortPopOpen;

    [RelayCommand]
    private void SelectGameSort(string sort)
    {
        GameSort = sort;
        IsGameSortPopOpen = false;
    }

    [RelayCommand]
    private void RefreshGameVersions() => _ = LoadGameVersionsAsync(force: true);

    private void ApplyGameFilter()
    {
        var query = GameSearch.Trim();
        IEnumerable<GameVersionModel> items = GameKind == "other"
            ? _allGameVersions.Where(v => v.Kind is "old" or "april")
            : _allGameVersions.Where(v => v.Kind == GameKind);

        if (query.Length > 0)
        {
            items = items.Where(v => v.Id.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        items = GameSort switch
        {
            "name" => items.OrderBy(v => v.Id, StringComparer.OrdinalIgnoreCase),
            "version" => items.OrderBy(v => v.Id, Comparer<string>.Create(CompareVersionIds)).Reverse(),
            _ => items.OrderByDescending(v => v.ReleasedAt),
        };

        GameVersions.ReplaceAll(items);

        if (GameVersions.Count == 0)
        {
            GameEmptyText = _gameLoadError
                            ?? (query.Length > 0 ? $"没有和「{query}」匹配的版本" : "这个筛选下没有版本");
        }

        OnPropertyChanged(nameof(HasGameVersions));
        OnPropertyChanged(nameof(HasGameLoadError));
        OnPropertyChanged(nameof(IsGameEmpty));
        OnPropertyChanged(nameof(IsGameListVisible));
        OnPropertyChanged(nameof(IsGameEmptyVisible));
        WarmVisibleJavaVersions();
    }

    public bool HasGameLoadError => !IsGameLoading && _gameLoadError is not null;

    /// <summary>1.21.11 &gt; 1.21.2 &gt; 1.9 — plain string ordering puts 1.9 above 1.21.</summary>
    private static int CompareVersionIds(string? left, string? right)
    {
        var a = (left ?? "").AsSpan();
        var b = (right ?? "").AsSpan();
        int ai = 0, bi = 0;

        while (true)
        {
            var hasA = TryNextVersionSegment(a, ref ai, out var segA);
            var hasB = TryNextVersionSegment(b, ref bi, out var segB);
            if (!hasA && !hasB) return 0;
            if (!hasA) return -1;
            if (!hasB) return 1;

            var numericA = int.TryParse(segA, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numberA);
            var numericB = int.TryParse(segB, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numberB);

            var comparison = numericA && numericB
                ? numberA.CompareTo(numberB)
                : segA.CompareTo(segB, StringComparison.OrdinalIgnoreCase);

            if (comparison != 0) return comparison;
        }
    }

    private static bool TryNextVersionSegment(ReadOnlySpan<char> source, ref int index, out ReadOnlySpan<char> segment)
    {
        if (index > source.Length)
        {
            segment = default;
            return false;
        }

        var start = index;
        while (index < source.Length)
        {
            var ch = source[index];
            if (ch is '.' or '-' or '_' or ' ') break;
            index++;
        }

        segment = source[start..index];
        // Mirror string.Split: emit empty segments between/after delimiters until past the end.
        index = index < source.Length ? index + 1 : source.Length + 1;
        return true;
    }

    // ==========================================================
    // Install sheet
    // ==========================================================

    private sealed record LoaderDescriptor(string Kind, string Label, string NameSlug, string[] IncompatibleWith);

    private static readonly LoaderDescriptor[] LoaderDescriptors =
    {
        new("forge", "Forge", "Forge", new[] { "neoforge", "fabric", "fabricapi", "quilt", "qsl" }),
        new("neoforge", "NeoForge", "NeoForge", new[] { "forge", "optifine", "fabric", "fabricapi", "quilt", "qsl" }),
        new("optifine", "OptiFine", "OptiFine", new[] { "neoforge", "fabric", "fabricapi", "quilt", "qsl" }),
        new("fabric", "Fabric", "Fabric", new[] { "forge", "neoforge", "optifine", "quilt", "qsl" }),
        new("fabricapi", "Fabric API", "FabricAPI", new[] { "forge", "neoforge", "optifine", "quilt", "qsl" }),
        new("quilt", "Quilt", "Quilt", new[] { "forge", "neoforge", "optifine", "fabric", "fabricapi" }),
        new("qsl", "QSL/QFAPI", "QSL", new[] { "forge", "neoforge", "optifine", "fabric", "fabricapi" }),
    };

    private static readonly string[] PrimaryTileKinds = { "forge", "neoforge", "optifine", "fabric", "quilt" };
    private static readonly HashSet<string> PrimaryTileKindSet = new(PrimaryTileKinds, StringComparer.Ordinal);

    private static readonly Dictionary<string, LoaderDescriptor> LoaderDescriptorMap =
        LoaderDescriptors.ToDictionary(d => d.Kind, StringComparer.Ordinal);

    /// <summary>磁贴的固定排位（<see cref="LoaderDescriptors"/> 的下标）。谁先拿到数据不影响谁排在前面。</summary>
    private static readonly Dictionary<string, int> LoaderOrder =
        LoaderDescriptors.Select((d, i) => (d.Kind, i)).ToDictionary(t => t.Kind, t => t.i, StringComparer.Ordinal);

    public ObservableCollection<LoaderChoiceModel> InstallLoaders { get; } = new();
    public ObservableCollection<InstallVersionRowModel> InstallVersionRows { get; } = new();
    public ObservableCollection<InstallTagModel> InstallFooterTags { get; } = new();
    public ObservableCollection<BlockIconModel> InstallIconPresets { get; } = new();

    [ObservableProperty]
    private bool _isInstallSheetOpen;

    [ObservableProperty]
    private string _installName = "";

    [ObservableProperty]
    private string _installVersionId = "";

    [ObservableProperty]
    private PixelBuffer? _installIconBitmap;

    [ObservableProperty]
    private string? _installIconPreset;

    private byte[]? _installCustomIconPng;

    public bool HasInstallCustomIcon => _installCustomIconPng is { Length: > 0 };

    [ObservableProperty]
    private bool _isInstallIconPickerOpen;

    [ObservableProperty]
    private bool _isEditingInstallName;

    [ObservableProperty]
    private bool _isInstallCatalogLoading;

    [ObservableProperty]
    private string _installSummary = "";

    public bool HasAnySelectedLoader => _selectedLoaderBuilds.Count > 0 || _pendingSelectKinds.Count > 0;

    /// <summary>目录都拿到了、却一个加载器都列不出来 —— 这才是「这个版本没有加载器」。目录还没到的不算。</summary>
    public bool HasNoAvailableLoaders =>
        !IsInstallCatalogLoading && _loadingLoaderKinds.Count == 0 && _failedLoaderKinds.Count == 0 && InstallLoaders.Count <= 1;

    /// <summary>
    /// 一个加载器都列不出来，是因为目录压根没拿到（没网、超时），不是这个版本不支持 ——
    /// 两句话对用户的意思完全不同，得分开说。
    /// </summary>
    public bool HasInstallCatalogFailure =>
        _loadingLoaderKinds.Count == 0 && _failedLoaderKinds.Count > 0 && InstallLoaders.Count <= 1;

    /// <summary>部分加载器拿到、部分加载器失败时给出一行轻提示与重试按钮，不吞错。</summary>
    public bool HasPartialCatalogFailure =>
        _loadingLoaderKinds.Count == 0 && _failedLoaderKinds.Count > 0 && InstallLoaders.Count > 1;

    public string PartialCatalogFailureText
    {
        get
        {
            if (_failedLoaderKinds.Count == 0) return "";
            var labels = LoaderDescriptors
                .Where(d => _failedLoaderKinds.Contains(d.Kind) && PrimaryTileKindSet.Contains(d.Kind))
                .Select(d => d.Label)
                .ToArray();
            return labels.Length > 0
                ? $"未获取到 {string.Join(" / ", labels)}"
                : "部分伴生组件列表未获取到";
        }
    }

    public bool HasInstallVersionRows => InstallVersionRows.Count > 0;

    /// <summary>只要没有正在加载中的「已选中」加载器，就能立刻安装（不等待无关的慢端点）。</summary>
    public bool CanConfirmInstall => _pendingSelectKinds.Count == 0;

    partial void OnIsInstallCatalogLoadingChanged(bool value)
    {
        OnPropertyChanged(nameof(HasNoAvailableLoaders));
        OnPropertyChanged(nameof(HasInstallCatalogFailure));
        OnPropertyChanged(nameof(HasPartialCatalogFailure));
        OnPropertyChanged(nameof(PartialCatalogFailureText));
        OnPropertyChanged(nameof(CanConfirmInstall));
    }

    /// <summary>目录相关的状态位：还在拿吗、列不出来是不是因为没拿到。</summary>
    private void RefreshInstallCatalogFlags()
    {
        IsInstallCatalogLoading = _loadingLoaderKinds.Count > 0;
        OnPropertyChanged(nameof(HasNoAvailableLoaders));
        OnPropertyChanged(nameof(HasInstallCatalogFailure));
        OnPropertyChanged(nameof(HasPartialCatalogFailure));
        OnPropertyChanged(nameof(PartialCatalogFailureText));
        OnPropertyChanged(nameof(CanConfirmInstall));
    }

    private GameVersionModel? _installTarget;
    private CancellationTokenSource? _loaderSheetCts;
    private readonly Dictionary<string, IReadOnlyList<LoaderBuildEntry>> _availableLoaderBuilds =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _loadingLoaderKinds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failedLoaderKinds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pendingSelectKinds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _declinedApiKinds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LoaderBuildEntry> _selectedLoaderBuilds = new(StringComparer.Ordinal);
    private bool _suppressInlineVersionChange;
    private string _installNameBeforeEdit = "";
    private bool _hasCustomInstallName;

    private PixelBuffer GameBlockIcon =>
        _gameIcon ??= BlockAssets.Load("grass", 64) ?? PixelArt.CreateBlockCube("grass", BlockIconSize);

    private PixelBuffer IconForLoaderKind(string kind) => kind switch
    {
        "forge" => BlockAssets.Load(ForgeBlockType, IconPresetThumbSize) ?? GameBlockIcon,
        "neoforge" => BuiltinIcons.Load(NeoForgeIcon) ?? GameBlockIcon,
        "optifine" => BuiltinIcons.Load("optifine") ?? GameBlockIcon,
        "fabric" or "fabricapi" => BuiltinIcons.Load("fabric") ?? GameBlockIcon,
        "quilt" or "qsl" => BuiltinIcons.Load("quilt") ?? GameBlockIcon,
        _ => GameBlockIcon,
    };

    private void EnsureInstallIconPresets()
    {
        if (InstallIconPresets.Count > 0) return;

        EnsureIconPresets();
        foreach (var preset in IconPresets)
        {
            InstallIconPresets.Add(new BlockIconModel(preset.Key, preset.Name, preset.Bitmap));
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task OpenInstallSheetAsync(GameVersionModel? version)
    {
        if (version is null) return;

        _installTarget = version;
        InstallVersionId = version.Id;
        _hasCustomInstallName = false;
        InstallName = version.Id;
        _installNameBeforeEdit = version.Id;
        InstallIconPreset = null;
        _installCustomIconPng = null;
        OnPropertyChanged(nameof(HasInstallCustomIcon));
        _selectedLoaderBuilds.Clear();
        _availableLoaderBuilds.Clear();
        _loadingLoaderKinds.Clear();
        _failedLoaderKinds.Clear();
        _pendingSelectKinds.Clear();
        _declinedApiKinds.Clear();
        InstallVersionRows.Clear();
        IsGameSortPopOpen = false;
        IsInstallIconPickerOpen = false;
        IsEditingInstallName = false;
        IsInstallCatalogLoading = false;

        _loaderSheetCts?.Cancel();
        _loaderSheetCts = new CancellationTokenSource();
        var sheetToken = _loaderSheetCts.Token;

        InstallLoaders.Clear();
        InstallLoaders.Add(new LoaderChoiceModel
        {
            Kind = "vanilla",
            Label = "原版",
            Icon = GameBlockIcon,
            IsSelected = true,
            IsEnabled = true,
            SubText = version.Id,
        });

        // 目录就绪的种类现在就能定：有版本才有磁贴。还没就绪的（头一回运行、磁盘上也没缓存）先不放 ——
        // 放一块占位的「加载中」，等会儿发现这个版本没有它又得撤掉，那就是一闪。
        // 开软件时已经从磁盘读过一遍（见构造函数），所以这条「没就绪」的路基本只有首次运行会走。
        foreach (var desc in LoaderDescriptors)
        {
            if (!LoaderCatalog.CouldSupportMinecraftVersion(desc.Kind, version.Id, version.ReleasedAt))
            {
                continue;
            }

            if (LoaderCatalog.TryGetCachedEntries(desc.Kind, version.Id, out var cachedEntries))
            {
                if (cachedEntries.Count == 0) continue;

                _availableLoaderBuilds[desc.Kind] = cachedEntries;
                if (PrimaryTileKindSet.Contains(desc.Kind)) InsertLoaderTile(desc.Kind);
                continue;
            }

            _loadingLoaderKinds.Add(desc.Kind);
            // 预留该加载器的固定槽位（半透加载态），避免稍后返回时突然插入导致右侧磁贴集体右移。
            if (PrimaryTileKindSet.Contains(desc.Kind)) InsertLoaderTile(desc.Kind, isLoading: true);
        }

        RefreshInstallCatalogFlags();

        RefreshInstallTilesState();
        RebuildInstallVersionRows();
        UpdateInstallPreview();
        UpdateInstallFooterAndSummary();
        IsInstallSheetOpen = true;

        // 弹窗开着的时候后台刷新回来了（比如这个游戏版本刚出了 NeoForge）：按新目录再对一遍，补上该出现的磁贴。
        if (LoaderCatalog.CurrentRefresh is { } refresh)
        {
            _ = ReapplyCatalogAfterRefreshAsync(refresh, version.Id, sheetToken);
        }

        if (_loadingLoaderKinds.Count == 0) return;

        try
        {
            var source = _launcher.ResolveVersionListSource();
            if (sheetToken.IsCancellationRequested || !IsInstallSheetOpen || InstallVersionId != version.Id)
            {
                return;
            }

            // 缓存可能已过期：丢到后台条件刷新（304 很快），不阻塞当前弹窗显示。
            _ = LoaderCatalog.EnsureFreshAsync(source, NclHttp.Shared);

            var pendingKinds = _loadingLoaderKinds.ToArray();
            foreach (var kind in pendingKinds)
            {
                _ = ResolveInstallLoaderKindAsync(kind, version.Id, source, sheetToken, ignoreRetryCooldown: false);
            }
        }
        catch (OperationCanceledException)
        {
            // Sheet closed or switched to another version.
        }
        catch (Exception)
        {
            if (sheetToken.IsCancellationRequested || !IsInstallSheetOpen || InstallVersionId != version.Id) return;
            foreach (var kind in _loadingLoaderKinds)
            {
                _failedLoaderKinds.Add(kind);
                RemoveLoadingPlaceholderTile(kind);
            }
            _loadingLoaderKinds.Clear();
            RefreshInstallCatalogFlags();
            RefreshInstallTilesState();
        }
    }

    private void RemoveLoadingPlaceholderTile(string kind)
    {
        if (_availableLoaderBuilds.ContainsKey(kind)) return;
        var tile = InstallLoaders.FirstOrDefault(t => t.Kind == kind);
        if (tile is not null) InstallLoaders.Remove(tile);
    }

    [RelayCommand]
    private async Task RetryInstallCatalogAsync()
    {
        if (!IsInstallSheetOpen || _installTarget is not { } version || _failedLoaderKinds.Count == 0) return;

        var sheetToken = _loaderSheetCts?.Token ?? CancellationToken.None;
        var retryKinds = _failedLoaderKinds.ToArray();
        _failedLoaderKinds.Clear();
        foreach (var kind in retryKinds)
        {
            _loadingLoaderKinds.Add(kind);
            if (PrimaryTileKindSet.Contains(kind) && InstallLoaders.All(t => t.Kind != kind))
            {
                InsertLoaderTile(kind, isLoading: true);
            }
        }
        RefreshInstallCatalogFlags();
        RefreshInstallTilesState();

        try
        {
            var source = _launcher.ResolveVersionListSource();
            if (sheetToken.IsCancellationRequested || !IsInstallSheetOpen || InstallVersionId != version.Id) return;

            foreach (var kind in retryKinds)
            {
                _ = ResolveInstallLoaderKindAsync(kind, version.Id, source, sheetToken, ignoreRetryCooldown: true);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            if (sheetToken.IsCancellationRequested || !IsInstallSheetOpen || InstallVersionId != version.Id) return;
            foreach (var kind in retryKinds)
            {
                _loadingLoaderKinds.Remove(kind);
                _failedLoaderKinds.Add(kind);
                RemoveLoadingPlaceholderTile(kind);
            }
            RefreshInstallCatalogFlags();
            RefreshInstallTilesState();
        }
    }

    /// <summary>按固定排位把磁贴插进去（见 <see cref="LoaderOrder"/>），不管它是开弹窗时就有、还是预留加载位。</summary>
    private void InsertLoaderTile(string kind, bool isLoading = false)
    {
        var desc = LoaderDescriptorMap[kind];
        var order = LoaderOrder[kind];
        var index = 1;                                   // 0 是原版
        while (index < InstallLoaders.Count &&
               LoaderOrder.GetValueOrDefault(InstallLoaders[index].Kind, int.MaxValue) < order)
        {
            index++;
        }

        InstallLoaders.Insert(index, new LoaderChoiceModel
        {
            Kind = desc.Kind,
            Label = desc.Label,
            NameSlug = desc.NameSlug,
            Icon = IconForLoaderKind(desc.Kind),
            IsSelected = false,
            IsEnabled = true,
            IsLoading = isLoading,
            SubText = isLoading ? "加载中…" : "不安装",
        });
    }

    private async Task ResolveInstallLoaderKindAsync(
        string kind, string versionId, IDownloadSource source, CancellationToken ct, bool ignoreRetryCooldown)
    {
        var completed = false;
        try
        {
            var entries = await LoaderCatalog.ListEntriesAsync(
                kind, versionId, source, NclHttp.Shared, ct, ignoreRetryCooldown);
            if (ct.IsCancellationRequested || !IsInstallSheetOpen || InstallVersionId != versionId)
            {
                return;
            }

            completed = true;
            _loadingLoaderKinds.Remove(kind);
            // 没拿到（没网 / 超时）不等于这个版本没有它：记下来，界面才不会说成「没有可用的加载器」。
            if (!LoaderCatalog.IsKindReadyForVersion(kind, versionId)) _failedLoaderKinds.Add(kind);
            else _failedLoaderKinds.Remove(kind);

            if (!PrimaryTileKindSet.Contains(kind))
            {
                if (entries.Count > 0)
                {
                    _availableLoaderBuilds[kind] = entries;
                }

                RefreshInstallCatalogFlags();
                if (kind == "fabricapi" && TryAutoSelectLatestFabricApi())
                {
                    RefreshInstallStateAfterLoaderChange();
                }
                else if ((kind == "fabricapi" && (_selectedLoaderBuilds.ContainsKey("fabric") || _pendingSelectKinds.Contains("fabric"))) ||
                    (kind == "qsl" && (_selectedLoaderBuilds.ContainsKey("quilt") || _pendingSelectKinds.Contains("quilt"))))
                {
                    RebuildInstallVersionRows();
                }
                return;
            }

            if (entries.Count > 0)
            {
                _availableLoaderBuilds[kind] = entries;
                var tile = InstallLoaders.FirstOrDefault(t => t.Kind == kind);
                if (tile is null)
                {
                    InsertLoaderTile(kind);              // 开弹窗时目录还没到，当时没给它放磁贴
                }
                else
                {
                    tile.IsLoading = false;
                }

                if (_pendingSelectKinds.Remove(kind))
                {
                    _selectedLoaderBuilds[kind] = entries[0];
                    if (kind == "fabric") TryAutoSelectLatestFabricApi();
                }
            }
            else
            {
                _pendingSelectKinds.Remove(kind);
                var tile = InstallLoaders.FirstOrDefault(t => t.Kind == kind);
                if (tile is not null) InstallLoaders.Remove(tile);
            }

            RefreshInstallCatalogFlags();
            RefreshInstallStateAfterLoaderChange();
        }
        catch (OperationCanceledException)
        {
            // Sheet closed or switched to another version.
        }
        catch (Exception)
        {
            if (ct.IsCancellationRequested || !IsInstallSheetOpen || InstallVersionId != versionId) return;
            _loadingLoaderKinds.Remove(kind);
            _pendingSelectKinds.Remove(kind);
            _failedLoaderKinds.Add(kind);
            completed = true;
            RefreshInstallCatalogFlags();
        }
        finally
        {
            if (!completed && !ct.IsCancellationRequested && IsInstallSheetOpen && InstallVersionId == versionId)
            {
                _loadingLoaderKinds.Remove(kind);
                RefreshInstallCatalogFlags();
            }
        }
    }

    /// <summary>
    /// 弹窗打开时后台刷新还没回来：等它回来，按新目录再对一遍。只补不删 —— 已经列出来的磁贴不会消失，
    /// 用户刚点开的下拉也不会被重置（<see cref="RebuildInstallVersionRows"/> 按版本号认得原来的选择）。
    /// </summary>
    private async Task ReapplyCatalogAfterRefreshAsync(Task refresh, string versionId, CancellationToken ct)
    {
        try
        {
            await refresh;
        }
        catch (Exception)
        {
            return;
        }

        if (ct.IsCancellationRequested || !IsInstallSheetOpen || InstallVersionId != versionId) return;

        var touched = false;
        foreach (var desc in LoaderDescriptors)
        {
            if (!LoaderCatalog.CouldSupportMinecraftVersion(desc.Kind, versionId, _installTarget?.ReleasedAt) ||
                !LoaderCatalog.TryGetCachedEntries(desc.Kind, versionId, out var entries))
            {
                continue;
            }

            _availableLoaderBuilds[desc.Kind] = entries;
            if (_failedLoaderKinds.Remove(desc.Kind)) touched = true;
            if (entries.Count > 0 && PrimaryTileKindSet.Contains(desc.Kind) &&
                InstallLoaders.All(t => t.Kind != desc.Kind))
            {
                InsertLoaderTile(desc.Kind);
                touched = true;
            }
        }

        if (TryAutoSelectLatestFabricApi()) touched = true;
        RefreshInstallCatalogFlags();
        if (touched || HasAnySelectedLoader) RefreshInstallStateAfterLoaderChange();
    }

    [RelayCommand]
    private void CloseInstallSheet()
    {
        IsInstallSheetOpen = false;
        IsInstallIconPickerOpen = false;
        IsInstallCatalogLoading = false;
        IsEditingInstallName = false;
        _loadingLoaderKinds.Clear();
        _failedLoaderKinds.Clear();
        _pendingSelectKinds.Clear();
        _declinedApiKinds.Clear();
        _loaderSheetCts?.Cancel();
    }

    [RelayCommand]
    private void BeginEditInstallName()
    {
        _installNameBeforeEdit = InstallName;
        IsEditingInstallName = true;
    }

    [RelayCommand]
    private void CommitEditInstallName()
    {
        if (!IsEditingInstallName) return;
        var trimmed = InstallName.Trim();
        var autoName = ComputeAutoInstallName();
        if (trimmed.Length == 0 || string.Equals(trimmed, autoName, StringComparison.Ordinal))
        {
            InstallName = autoName;
            _hasCustomInstallName = false;
        }
        else
        {
            InstallName = trimmed;
            _hasCustomInstallName = true;
        }
        IsEditingInstallName = false;
    }

    [RelayCommand]
    private void CancelEditInstallName()
    {
        if (!IsEditingInstallName) return;
        InstallName = _installNameBeforeEdit.Length > 0 ? _installNameBeforeEdit : ComputeAutoInstallName();
        IsEditingInstallName = false;
    }

    [RelayCommand]
    private void OpenInstallIconPicker()
    {
        if (IsInstallIconPickerOpen)
        {
            IsInstallIconPickerOpen = false;
            return;
        }

        EnsureInstallIconPresets();
        var primaryKind = LoaderDescriptors.FirstOrDefault(d => _selectedLoaderBuilds.ContainsKey(d.Kind))?.Kind;
        var active = InstallIconPreset
                     ?? (primaryKind switch
                     {
                         "neoforge" => LoaderPresetPrefix + NeoForgeIcon,
                         "fabric" or "fabricapi" => LoaderPresetPrefix + "fabric",
                         "quilt" or "qsl" => LoaderPresetPrefix + "quilt",
                         "optifine" => LoaderPresetPrefix + "optifine",
                         "forge" => ForgeBlockType,
                         _ => null,
                     });

        foreach (var preset in InstallIconPresets)
        {
            preset.IsSelected = preset.Key == active;
        }

        IsInstallIconPickerOpen = true;
    }

    [RelayCommand]
    private void CloseInstallIconPicker() => IsInstallIconPickerOpen = false;

    [RelayCommand]
    private void SetInstallIconPreset(BlockIconModel? preset)
    {
        if (preset is null) return;

        InstallIconPreset = preset.Key;
        _installCustomIconPng = null;
        OnPropertyChanged(nameof(HasInstallCustomIcon));
        foreach (var item in InstallIconPresets) item.IsSelected = item.Key == preset.Key;
        IsInstallIconPickerOpen = false;
        UpdateInstallPreview();
    }

    [RelayCommand]
    private void SetInstallCustomIconPng(byte[]? pngBytes)
    {
        if (pngBytes is not { Length: > 0 }) return;
        try
        {
            var decoded = PngCodec.Decode(pngBytes).ToPixelBuffer();
            InstallIconBitmap = PixelBuffer.Downsample(decoded, IconFileMaxEdge);
        }
        catch (Exception ex)
        {
            ShowBanner($"无法解析图片：{ex.Message}");
            return;
        }

        _installCustomIconPng = pngBytes;
        InstallIconPreset = null;
        foreach (var item in InstallIconPresets) item.IsSelected = false;
        IsInstallIconPickerOpen = false;
        OnPropertyChanged(nameof(HasInstallCustomIcon));
    }

    [RelayCommand]
    private void ClearInstallCustomIcon()
    {
        _installCustomIconPng = null;
        InstallIconPreset = null;
        foreach (var item in InstallIconPresets) item.IsSelected = false;
        IsInstallIconPickerOpen = false;
        OnPropertyChanged(nameof(HasInstallCustomIcon));
        UpdateInstallPreview();
    }

    [RelayCommand]
    private void SelectInstallLoader(LoaderChoiceModel? loader)
    {
        if (loader is null || !loader.IsEnabled) return;

        if (loader.Kind == "vanilla")
        {
            if (HasAnySelectedLoader) ResetInstallLoaders();
            return;
        }

        if (_selectedLoaderBuilds.Remove(loader.Kind) || _pendingSelectKinds.Remove(loader.Kind))
        {
            ClearCompanionApiIfNeeded(loader.Kind);
            RefreshInstallStateAfterLoaderChange();
            return;
        }

        if (_availableLoaderBuilds.TryGetValue(loader.Kind, out var list) && list.Count > 0)
        {
            _selectedLoaderBuilds[loader.Kind] = list[0];
            if (loader.Kind == "fabric") TryAutoSelectLatestFabricApi();
        }
        else if (_loadingLoaderKinds.Contains(loader.Kind))
        {
            _pendingSelectKinds.Add(loader.Kind);
        }
        else
        {
            return;
        }

        RefreshInstallStateAfterLoaderChange();
    }

    [RelayCommand]
    private void ClearInstallLoader(LoaderChoiceModel? loader)
    {
        if (loader is null || loader.Kind == "vanilla") return;
        var changed = _selectedLoaderBuilds.Remove(loader.Kind) | _pendingSelectKinds.Remove(loader.Kind);
        if (changed)
        {
            ClearCompanionApiIfNeeded(loader.Kind);
            RefreshInstallStateAfterLoaderChange();
        }
    }

    [RelayCommand]
    private void ResetInstallLoaders()
    {
        if (!HasAnySelectedLoader) return;
        _selectedLoaderBuilds.Clear();
        _pendingSelectKinds.Clear();
        _declinedApiKinds.Clear();
        RefreshInstallStateAfterLoaderChange();
    }

    private void ClearCompanionApiIfNeeded(string loaderKind)
    {
        if (loaderKind == "fabric")
        {
            _selectedLoaderBuilds.Remove("fabricapi");
            _declinedApiKinds.Remove("fabricapi");
        }
        else if (loaderKind == "quilt") _selectedLoaderBuilds.Remove("qsl");
    }

    private bool TryAutoSelectLatestFabricApi()
    {
        if (!_selectedLoaderBuilds.ContainsKey("fabric") ||
            _declinedApiKinds.Contains("fabricapi") ||
            _selectedLoaderBuilds.ContainsKey("fabricapi") ||
            !_availableLoaderBuilds.TryGetValue("fabricapi", out var apiBuilds) ||
            apiBuilds.Count == 0)
        {
            return false;
        }

        _selectedLoaderBuilds["fabricapi"] = apiBuilds[0];
        return true;
    }

    private void RefreshInstallStateAfterLoaderChange()
    {
        SyncAutoInstallName();
        RefreshInstallTilesState();
        RebuildInstallVersionRows();
        UpdateInstallPreview();
        UpdateInstallFooterAndSummary();
    }

    private void RebuildInstallVersionRows()
    {
        _suppressInlineVersionChange = true;
        try
        {
            InstallVersionRows.Clear();

            var activePrimary = PrimaryTileKinds
                .Where(k => _selectedLoaderBuilds.ContainsKey(k) || _pendingSelectKinds.Contains(k))
                .ToArray();
            if (activePrimary.Length == 0) return;

            foreach (var kind in activePrimary)
            {
                var desc = LoaderDescriptorMap[kind];
                var row = new InstallVersionRowModel
                {
                    Kind = kind,
                    Label = activePrimary.Length == 1 ? "加载器版本" : $"{desc.Label} 版本",
                    IsOptionalApi = false,
                    Placeholder = "加载中…",
                    OnSelectionChanged = OnInlineVersionOptionChanged,
                };

                if (_loadingLoaderKinds.Contains(kind))
                {
                    row.IsLoading = true;
                }
                else if (_availableLoaderBuilds.TryGetValue(kind, out var entries) && entries.Count > 0)
                {
                    _selectedLoaderBuilds.TryGetValue(kind, out var current);
                    LoaderVersionModel? match = null;
                    for (var i = 0; i < entries.Count; i++)
                    {
                        var opt = new LoaderVersionModel
                        {
                            Version = entries[i].Version,
                            Build = entries[i],
                            IsLatest = i == 0,
                        };
                        row.Options.Add(opt);
                        if (current is not null && string.Equals(current.Version, entries[i].Version, StringComparison.Ordinal))
                        {
                            match = opt;
                        }
                    }

                    row.SelectedOption = match ?? row.Options[0];
                }

                InstallVersionRows.Add(row);
            }

            var hasFabric = activePrimary.Contains("fabric", StringComparer.Ordinal);
            var hasQuilt = activePrimary.Contains("quilt", StringComparer.Ordinal);
            if (hasFabric || hasQuilt)
            {
                var apiKind = hasFabric ? "fabricapi" : "qsl";
                var apiLabel = hasFabric ? "Fabric API 版本" : "QSL/QFAPI 版本";
                if (LoaderCatalog.CouldSupportMinecraftVersion(apiKind, InstallVersionId, _installTarget?.ReleasedAt))
                {
                    if (_loadingLoaderKinds.Contains(apiKind))
                    {
                        InstallVersionRows.Add(new InstallVersionRowModel
                        {
                            Kind = apiKind,
                            Label = apiLabel,
                            IsOptionalApi = true,
                            IsLoading = true,
                            Placeholder = "加载中…",
                            OnSelectionChanged = OnInlineVersionOptionChanged,
                        });
                    }
                    else if (_availableLoaderBuilds.TryGetValue(apiKind, out var apiBuilds) && apiBuilds.Count > 0)
                    {
                        var apiRow = new InstallVersionRowModel
                        {
                            Kind = apiKind,
                            Label = apiLabel,
                            IsOptionalApi = true,
                            IsLoading = false,
                            Placeholder = NegiCraftLauncher.Core.Localization.Loc.Current.Get("loader.notInstalled"),
                            OnSelectionChanged = OnInlineVersionOptionChanged,
                        };

                        var noneOpt = new LoaderVersionModel
                        {
                            Version = NegiCraftLauncher.Core.Localization.Loc.Current.Get("loader.notInstalled"),
                            Build = null,
                            IsLatest = false,
                        };
                        apiRow.Options.Add(noneOpt);

                        _selectedLoaderBuilds.TryGetValue(apiKind, out var activeApi);
                        LoaderVersionModel? matchApi = null;
                        for (var i = 0; i < apiBuilds.Count; i++)
                        {
                            var opt = new LoaderVersionModel
                            {
                                Version = apiBuilds[i].Version,
                                Build = apiBuilds[i],
                                IsLatest = i == 0,
                            };
                            apiRow.Options.Add(opt);
                            if (activeApi is not null && string.Equals(activeApi.Version, apiBuilds[i].Version, StringComparison.Ordinal))
                            {
                                matchApi = opt;
                            }
                        }

                        apiRow.SelectedOption = matchApi ?? noneOpt;
                        InstallVersionRows.Add(apiRow);
                    }
                }
            }
        }
        finally
        {
            _suppressInlineVersionChange = false;
            OnPropertyChanged(nameof(HasInstallVersionRows));
        }
    }

    private void OnInlineVersionOptionChanged(InstallVersionRowModel row, LoaderVersionModel? option)
    {
        if (_suppressInlineVersionChange || option is null) return;

        if (row.IsOptionalApi)
        {
            if (option.Build is null)
            {
                _selectedLoaderBuilds.Remove(row.Kind);
                _declinedApiKinds.Add(row.Kind);
            }
            else
            {
                _selectedLoaderBuilds[row.Kind] = option.Build;
                _declinedApiKinds.Remove(row.Kind);
            }
        }
        else if (option.Build is not null)
        {
            _selectedLoaderBuilds[row.Kind] = option.Build;
        }

        SyncAutoInstallName();
        RefreshInstallTilesState();
        UpdateInstallPreview();
        UpdateInstallFooterAndSummary();
    }

    private void RefreshInstallTilesState()
    {
        var anySelected = HasAnySelectedLoader;
        OnPropertyChanged(nameof(HasAnySelectedLoader));
        OnPropertyChanged(nameof(HasNoAvailableLoaders));
        OnPropertyChanged(nameof(CanConfirmInstall));

        foreach (var tile in InstallLoaders)
        {
            if (tile.Kind == "vanilla")
            {
                tile.IsSelected = !anySelected;
                tile.IsEnabled = true;
                tile.IsLoading = false;
                tile.SubText = InstallVersionId;
                continue;
            }

            if (_selectedLoaderBuilds.TryGetValue(tile.Kind, out var selectedBuild))
            {
                tile.IsSelected = true;
                tile.IsEnabled = true;
                tile.IsLoading = false;
                tile.SubText = selectedBuild.Version;
                continue;
            }

            if (_pendingSelectKinds.Contains(tile.Kind))
            {
                tile.IsSelected = true;
                tile.IsEnabled = true;
                tile.IsLoading = true;
                tile.SubText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("common.loading");
                continue;
            }

            tile.IsSelected = false;
            var conflict = FindConflictLabel(tile.Kind);
            if (conflict is not null)
            {
                tile.IsEnabled = false;
                tile.SubText = $"与{conflict}互斥";
            }
            else if (tile.IsLoading)
            {
                tile.IsEnabled = true;
                tile.SubText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("common.loading");
            }
            else
            {
                tile.IsEnabled = true;
                tile.SubText = NegiCraftLauncher.Core.Localization.Loc.Current.Get(anySelected ? "loader.stackable" : "loader.notInstalled");
            }
        }
    }

    private string? FindConflictLabel(string candidateKind)
    {
        if (!LoaderDescriptorMap.TryGetValue(candidateKind, out var desc)) return null;
        foreach (var active in LoaderDescriptors)
        {
            if ((!_selectedLoaderBuilds.ContainsKey(active.Kind) && !_pendingSelectKinds.Contains(active.Kind)) ||
                active.Kind == candidateKind)
            {
                continue;
            }

            if (desc.IncompatibleWith.Contains(active.Kind, StringComparer.Ordinal))
            {
                return active.Label;
            }
        }
        return null;
    }

    private string ComputeAutoInstallName()
    {
        if (_selectedLoaderBuilds.Count == 0) return InstallVersionId;
        var slugs = LoaderDescriptors
            .Where(d => _selectedLoaderBuilds.ContainsKey(d.Kind) &&
                        !(d.Kind == "fabricapi" && _selectedLoaderBuilds.ContainsKey("fabric")))
            .Select(d => d.NameSlug);
        return $"{InstallVersionId}-{string.Join("-", slugs)}";
    }

    private void SyncAutoInstallName()
    {
        if (!_hasCustomInstallName)
        {
            InstallName = ComputeAutoInstallName();
        }
    }

    private void UpdateInstallPreview()
    {
        if (_installCustomIconPng is { Length: > 0 }) return;

        if (InstallIconPreset is { Length: > 0 } preset)
        {
            InstallIconBitmap = preset.StartsWith(LoaderPresetPrefix, StringComparison.Ordinal)
                ? BuiltinIcons.Load(preset[LoaderPresetPrefix.Length..])
                : BlockAssets.Load(preset, IconPresetThumbSize);
            return;
        }

        var primaryKind = LoaderDescriptors.FirstOrDefault(d => _selectedLoaderBuilds.ContainsKey(d.Kind))?.Kind;
        InstallIconBitmap = primaryKind is not null ? IconForLoaderKind(primaryKind) : GameBlockIcon;
    }

    private void UpdateInstallFooterAndSummary()
    {
        InstallFooterTags.Clear();
        InstallFooterTags.Add(new InstallTagModel(InstallVersionId, "mc"));

        var parts = new List<string>();
        foreach (var desc in LoaderDescriptors)
        {
            if (!_selectedLoaderBuilds.TryGetValue(desc.Kind, out var build)) continue;
            InstallFooterTags.Add(new InstallTagModel(desc.Label, desc.Kind));
            InstallFooterTags.Add(new InstallTagModel(build.Version, "neutral"));
            parts.Add($"{desc.Label} {build.Version}");
        }

        var loaderText = parts.Count > 0 ? string.Join(" + ", parts) : "原版";
        InstallSummary = $"Minecraft {InstallVersionId} · {loaderText}";
    }

    [RelayCommand]
    private async Task ConfirmInstallAsync()
    {
        if (!IsInstallSheetOpen || _installTarget is not { } version || _pendingSelectKinds.Count > 0) return;

        var name = InstallName.Trim();
        if (name.Length == 0) name = ComputeAutoInstallName();

        var selections = new Dictionary<string, LoaderBuildEntry>(_selectedLoaderBuilds, StringComparer.Ordinal);
        var preset = InstallIconPreset;
        var customIconPng = _installCustomIconPng;

        IsEditingInstallName = false;
        IsInstallIconPickerOpen = false;
        IsInstallSheetOpen = false;

        var task = BeginTask($"安装 {name}");
        task.RetryPayloadJson = SerializeRetrySpec(new DownloadRetrySpec
        {
            Kind = "sheet_install",
            VersionId = version.Id,
            VersionKind = version.Kind,
            ReleasedAt = version.ReleasedAt,
            ManifestUrl = version.ManifestUrl,
            InstanceName = name,
            Selections = selections,
            IconPreset = preset,
            CustomIconBase64 = customIconPng is { Length: > 0 } ? Convert.ToBase64String(customIconPng) : null,
        });
        task.Retry = ct => RunSheetInstallAsync(version, name, selections, preset, customIconPng, task, ct);
        await RunSheetInstallAsync(version, name, selections, preset, customIconPng, task, task.Cts!.Token);
    }

    private async Task RunSheetInstallAsync(
        GameVersionModel version, string name, Dictionary<string, LoaderBuildEntry> selections,
        string? iconPreset, byte[]? customIconPng, DownloadTaskModel task, CancellationToken ct)
    {
        try
        {
            var primaryKind = new[] { "forge", "neoforge", "fabric", "quilt" }
                .FirstOrDefault(k => selections.ContainsKey(k));
            selections.TryGetValue("optifine", out var optifine);
            var companionKinds = new[] { "fabricapi", "qsl" }
                .Where(k => selections.ContainsKey(k))
                .ToList();

            Instance instance;
            if (primaryKind is null && optifine is null && companionKinds.Count == 0)
            {
                instance = await _launcher.CreateInstanceAsync(version.Id, name, Track(task), ct);
            }
            else
            {
                var source = await ResolveSourceWithHintAsync(ct);
                var installer = new VersionInstaller(_launcher.Instances.GameRoot, NclHttp.Shared, _launcher.Settings.DownloadThreads);

                // 所有加载器/独立 OptiFine 均生成 inheritsFrom 指向原版的 profile，因此先确保原版核心与资源就绪。
                await installer.InstallAsync(version.Id, source, WindowInstallProgress(task, 0.0, 0.72), ct);

                var existingIds = new HashSet<string>(
                    _launcher.Instances.Instances.Select(i => i.Id), StringComparer.OrdinalIgnoreCase);
                var loaderTag = BuildInstanceLoaderLabel(primaryKind, optifine, selections);
                instance = _launcher.Instances.Create(version.Id, name, loaderTag);
                instance.Isolated = _launcher.Settings.VersionIsolation;
                _launcher.Instances.Save();

                try
                {
                    if (primaryKind is not null)
                    {
                        var desc = LoaderDescriptorMap[primaryKind];
                        var build = selections[primaryKind];
                        task.Status = $"正在安装 {desc.Label}";
                        task.Detail = build.Version;
                        task.Progress = Math.Max(task.Progress, 72);
                        task.PercentText = $"{(int)task.Progress}%";
                        task.RecordStep($"安装 {desc.Label}", build.Version, 0);

                        await LoaderInstaller.InstallAsync(
                            installer.Repository, instance.Id, version.Id,
                            new LoaderRequirement(primaryKind, build.Version), source, NclHttp.Shared, ct,
                            _launcher.Settings.JavaPath, WindowInstallProgress(task, 0.72, 0.84));
                        await installer.InstallAsync(instance.Id, version.Id, source, WindowInstallProgress(task, 0.84, 0.92), ct);
                    }

                    var gameDir = _launcher.Instances.GameDirectoryFor(instance);
                    if (optifine is not null)
                    {
                        task.Status = "正在安装 OptiFine";
                        task.Detail = optifine.Version;
                        task.Progress = Math.Max(task.Progress, 93);
                        task.PercentText = $"{(int)task.Progress}%";
                        task.RecordStep("安装 OptiFine", optifine.Version, 0.1);

                        if (primaryKind == "forge")
                        {
                            await LoaderInstaller.InstallCompanionModAsync(gameDir, optifine, source, NclHttp.Shared, ct);
                        }
                        else
                        {
                            await LoaderInstaller.InstallOptiFineStandaloneAsync(
                                installer.Repository, instance.Id, version.Id, optifine,
                                _launcher.Settings.JavaPath, NclHttp.Shared, ct);
                        }

                        task.RecordStep("安装 OptiFine", optifine.Version, 1.0);
                    }

                    foreach (var modKind in companionKinds)
                    {
                        var desc = LoaderDescriptorMap[modKind];
                        var build = selections[modKind];
                        var stepTitle = $"下载 {desc.Label}";
                        task.Status = $"正在下载 {desc.Label}";
                        task.Detail = build.Version;
                        task.Progress = Math.Max(task.Progress, 96);
                        task.PercentText = $"{(int)task.Progress}%";
                        task.RecordStep(stepTitle, build.Version, 0.1);
                        await LoaderInstaller.InstallCompanionModAsync(gameDir, build, source, NclHttp.Shared, ct);
                        task.RecordStep(stepTitle, build.Version, 1.0);
                    }
                }
                catch
                {
                    // 安装半途失败时回收本次新建的空壳实例，避免列表里残留点不开的项。
                    if (!existingIds.Contains(instance.Id))
                    {
                        _launcher.Instances.Delete(instance.Id);
                        RefreshInstances();
                    }
                    throw;
                }

                _launcher.Instances.Load();
            }

            var installed = _launcher.Instances.Instances.FirstOrDefault(i => i.Id == instance.Id) ?? instance;
            if (customIconPng is { Length: > 0 })
            {
                _launcher.Instances.SetCustomIconBytes(installed, customIconPng);
            }
            else if (!string.IsNullOrEmpty(iconPreset))
            {
                _launcher.Instances.SetIconPreset(installed, iconPreset);
            }

            FinishTask(task, NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done"));
            _launcher.SelectInstance(installed);
            RefreshInstances();
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.installReady"), installed.DisplayName));
        }
        catch (Exception ex)
        {
            EndTask(task, ex);
            if (task.TaskState != "paused")
            {
                AppendInstallLog($"安装 {name} ({version.Id})", ex);
                ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.installVersionFailed"), version.Id, ex.Message));
            }
        }
    }

    private static void AppendInstallLog(string context, Exception ex)
    {
        try
        {
            NclPaths.EnsureDirectory(NclPaths.LogDirectory);
            var logPath = Path.Combine(NclPaths.LogDirectory, "install.log");
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context} 失败：{ex}\n\n";
            File.AppendAllText(logPath, line);
        }
        catch { }
    }

    private static string BuildInstanceLoaderLabel(
        string? primaryKind, LoaderBuildEntry? optifine, Dictionary<string, LoaderBuildEntry> selections)
    {
        if (primaryKind is not null && LoaderDescriptorMap.TryGetValue(primaryKind, out var desc))
        {
            return $"{desc.Label} {selections[primaryKind].Version}";
        }
        if (optifine is not null) return $"OptiFine {optifine.Version}";
        return "原版";
    }

    private static IProgress<InstallProgress> WindowInstallProgress(DownloadTaskModel task, double from, double to) =>
        new CallbackProgress<InstallProgress>(p => AppDispatcher.Current.Post(() =>
        {
            if (task.IsFinished) return;
            var pct = Math.Clamp((from + (to - from) * Math.Clamp(p.Fraction, 0, 1)) * 100.0, 0, 100);
            pct = Math.Max(task.Progress, pct);
            if (!string.Equals(p.Stage, "完成", StringComparison.Ordinal))
            {
                task.Status = p.Stage;
            }
            task.Progress = pct;
            task.PercentText = $"{(int)pct}%";
            task.SpeedText = FormatSpeed(p.BytesPerSecond);
            task.EtaText = FormatEta(p.EstimatedSecondsRemaining);
            if (!string.IsNullOrWhiteSpace(p.Detail)) task.Detail = p.Detail;
            task.RecordStep(p.Stage, p.Detail, p.StepFraction ?? p.Fraction);
        }));

    // ==========================================================
    // Downloads
    // ==========================================================

    public event Action<string>? CopyTextRequested;
    public event Action? ResScrollToTopRequested;

    public ObservableCollection<DownloadTaskModel> Downloads { get; } = new();

    public bool HasDownloads => Downloads.Count > 0;

    public bool HasCompletedDownloads => Downloads.Any(t => t.IsSucceeded);

    public string DownloadBadgeText => Downloads.Count.ToString();

    public int ActiveDownloadCount => Downloads.Count(t => t.IsRunning);

    public bool HasActiveDownloads => ActiveDownloadCount > 0;

    public string ActiveDownloadBadgeText => ActiveDownloadCount.ToString();

    public double ActiveDownloadProgress
    {
        get
        {
            var running = Downloads.Where(t => t.IsRunning).ToList();
            if (running.Count == 0) return 0;
            return Math.Clamp(running.Average(t => t.Progress), 0, 100);
        }
    }

    public void RefreshHasDownloads()
    {
        OnPropertyChanged(nameof(HasDownloads));
        OnPropertyChanged(nameof(HasCompletedDownloads));
        OnPropertyChanged(nameof(DownloadBadgeText));
        NotifyActiveDownloadState();
    }

    private void NotifyActiveDownloadState()
    {
        OnPropertyChanged(nameof(ActiveDownloadCount));
        OnPropertyChanged(nameof(HasActiveDownloads));
        OnPropertyChanged(nameof(ActiveDownloadBadgeText));
        OnPropertyChanged(nameof(ActiveDownloadProgress));
        OnPropertyChanged(nameof(HasCompletedDownloads));
    }

    private void OnDownloadsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (DownloadTaskModel task in e.OldItems)
                task.PropertyChanged -= OnDownloadTaskPropertyChanged;
        }
        if (e.NewItems is not null)
        {
            foreach (DownloadTaskModel task in e.NewItems)
                task.PropertyChanged += OnDownloadTaskPropertyChanged;
        }
        NotifyActiveDownloadState();
    }

    private void OnDownloadTaskPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DownloadTaskModel.Progress) or nameof(DownloadTaskModel.IsFinished) or nameof(DownloadTaskModel.Status))
        {
            NotifyActiveDownloadState();
        }
        if (e.PropertyName == nameof(DownloadTaskModel.IsFinished) && sender is DownloadTaskModel task && task.IsFinished && !_loadingDownloadHistory)
        {
            task.CompletedAt ??= DateTime.Now;
            SaveDownloadHistory();
        }
    }

    private const int MaxDownloadHistoryItems = 50;
    private static string DownloadHistoryFile => Path.Combine(NclPaths.LogDirectory, "download-history.json");
    private bool _loadingDownloadHistory;

    private sealed class DownloadHistoryRecord
    {
        public string Name { get; set; } = "";
        public string Status { get; set; } = "";
        public string? Outcome { get; set; }
        public double Progress { get; set; }
        public string PercentText { get; set; } = "";
        public string Detail { get; set; } = "";
        public string ErrorDetail { get; set; } = "";
        public string? RetryPayloadJson { get; set; }
        public DateTime CompletedAt { get; set; }
        public List<DownloadHistoryStepRecord> Steps { get; set; } = new();
    }

    private sealed class DownloadRetrySpec
    {
        public string Kind { get; set; } = "";
        public string? Title { get; set; }
        public string? Category { get; set; }
        public string? ProjectId { get; set; }
        public string? VersionId { get; set; }
        public string? VersionKind { get; set; }
        public DateTimeOffset? ReleasedAt { get; set; }
        public string? ManifestUrl { get; set; }
        public string? InstanceName { get; set; }
        public string? TargetFolder { get; set; }
        public string? TargetGameDirectory { get; set; }
        public string? TargetInstanceId { get; set; }
        public string? TargetLoader { get; set; }
        public string? TargetLoaderFacet { get; set; }
        public string? WorldFolderPath { get; set; }
        public string? WorldFolderName { get; set; }
        public string? WorldDisplayName { get; set; }
        public bool AutoDeps { get; set; }
        public string? IconUrl { get; set; }
        public string? IconPreset { get; set; }
        public string? CustomIconBase64 { get; set; }
        public int JavaMajor { get; set; }
        public string? JavaComponent { get; set; }
        public Dictionary<string, LoaderBuildEntry>? Selections { get; set; }
        public ModrinthVersion? ModrinthVersion { get; set; }
    }

    private static string? SerializeRetrySpec(DownloadRetrySpec spec)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Serialize(spec);
        }
        catch
        {
            return null;
        }
    }

    private Func<CancellationToken, Task>? BuildRetryAction(string? json, DownloadTaskModel task)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        DownloadRetrySpec? spec;
        try
        {
            spec = System.Text.Json.JsonSerializer.Deserialize<DownloadRetrySpec>(json);
        }
        catch
        {
            return null;
        }
        if (spec is null || string.IsNullOrWhiteSpace(spec.Kind)) return null;

        switch (spec.Kind)
        {
            case "sheet_install" when !string.IsNullOrWhiteSpace(spec.VersionId):
            {
                var ver = new GameVersionModel
                {
                    Id = spec.VersionId!,
                    Kind = string.IsNullOrWhiteSpace(spec.VersionKind) ? "release" : spec.VersionKind!,
                    ReleasedAt = spec.ReleasedAt ?? DateTimeOffset.UtcNow,
                    ReleaseText = "",
                    ManifestUrl = spec.ManifestUrl ?? "",
                    Icon = new PixelBuffer(1, 1),
                };
                var name = string.IsNullOrWhiteSpace(spec.InstanceName) ? spec.VersionId! : spec.InstanceName!;
                var selections = spec.Selections is null
                    ? new Dictionary<string, LoaderBuildEntry>(StringComparer.Ordinal)
                    : new Dictionary<string, LoaderBuildEntry>(spec.Selections, StringComparer.Ordinal);
                byte[]? iconBytes = null;
                if (!string.IsNullOrEmpty(spec.CustomIconBase64))
                {
                    try { iconBytes = Convert.FromBase64String(spec.CustomIconBase64); } catch { }
                }
                return ct => RunSheetInstallAsync(ver, name, selections, spec.IconPreset, iconBytes, task, ct);
            }
            case "modpack" when spec.ModrinthVersion is not null:
            {
                var title = spec.Title ?? spec.InstanceName ?? "Modpack";
                var targetFolder = spec.TargetFolder ?? ActiveFolderPath;
                var instanceName = string.IsNullOrWhiteSpace(spec.InstanceName) ? title : spec.InstanceName!;
                var version = spec.ModrinthVersion;
                return ct => RunModrinthPackInstallAsync(title, version, targetFolder, instanceName, task, ct);
            }
            case "datapack" when spec.ModrinthVersion is not null && !string.IsNullOrWhiteSpace(spec.TargetGameDirectory) && !string.IsNullOrWhiteSpace(spec.WorldFolderName):
            {
                var title = spec.Title ?? "Datapack";
                var version = spec.ModrinthVersion;
                var target = new ResTargetInstanceModel
                {
                    Id = spec.TargetInstanceId ?? "",
                    Name = spec.InstanceName ?? "",
                    VersionId = spec.VersionId ?? "",
                    Loader = spec.TargetLoader ?? "",
                    LoaderFacet = spec.TargetLoaderFacet ?? "",
                    GameDirectory = spec.TargetGameDirectory!,
                };
                var world = new ResTargetWorldModel
                {
                    FolderName = spec.WorldFolderName!,
                    DisplayName = spec.WorldDisplayName ?? spec.WorldFolderName!,
                    FolderPath = spec.WorldFolderPath ?? Path.Combine(spec.TargetGameDirectory!, "saves", spec.WorldFolderName!),
                    DatapacksPath = Path.Combine(spec.TargetGameDirectory!, "saves", spec.WorldFolderName!, "datapacks"),
                };
                return ct => RunModrinthDatapackInstallAsync(title, version, target, world, task, ct);
            }
            case "resource" when spec.ModrinthVersion is not null && !string.IsNullOrWhiteSpace(spec.TargetGameDirectory):
            {
                var title = spec.Title ?? "Resource";
                var category = string.IsNullOrWhiteSpace(spec.Category) ? "mod" : spec.Category!;
                var version = spec.ModrinthVersion;
                var target = new ResTargetInstanceModel
                {
                    Id = spec.TargetInstanceId ?? "",
                    Name = spec.InstanceName ?? "",
                    VersionId = spec.VersionId ?? "",
                    Loader = spec.TargetLoader ?? "",
                    LoaderFacet = spec.TargetLoaderFacet ?? "",
                    GameDirectory = spec.TargetGameDirectory!,
                };
                var autoDeps = spec.AutoDeps;
                var iconUrl = spec.IconUrl;
                var projectId = spec.ProjectId;
                return ct => RunModrinthResourceInstallAsync(title, category, version, target, autoDeps, task, ct, iconUrl, projectId);
            }
            case "version" when !string.IsNullOrWhiteSpace(spec.VersionId):
            {
                var verId = spec.VersionId!;
                var res = new ResourceModel
                {
                    Name = spec.InstanceName ?? verId,
                    VersionId = verId,
                };
                var name = string.IsNullOrWhiteSpace(spec.InstanceName) ? verId : spec.InstanceName!;
                return ct => RunVersionInstallAsync(res, name, task, ct);
            }
            case "quick_modrinth" when !string.IsNullOrWhiteSpace(spec.ProjectId):
            {
                var res = new ResourceModel
                {
                    Name = spec.Title ?? spec.ProjectId!,
                    ProjectId = spec.ProjectId!,
                    Category = string.IsNullOrWhiteSpace(spec.Category) ? "mod" : spec.Category!,
                };
                return ct => RunModrinthInstallAsync(res, task, ct);
            }
            case "java" when spec.JavaMajor > 0:
            {
                var major = spec.JavaMajor;
                var component = spec.JavaComponent;
                return ct => RunJavaDownloadAsync(task, major, component, showBannerOnSuccess: true, mirrorToLaunch: false, ct);
            }
            default:
                return null;
        }
    }

    private sealed class DownloadHistoryStepRecord
    {
        public string Title { get; set; } = "";
        public string Detail { get; set; } = "";
        public double Progress { get; set; }
        public string PercentText { get; set; } = "";
        public string State { get; set; } = "done";
    }

    private void LoadDownloadHistory()
    {
        var path = DownloadHistoryFile;
        if (!File.Exists(path)) return;
        _loadingDownloadHistory = true;
        try
        {
            var json = File.ReadAllText(path);
            var records = System.Text.Json.JsonSerializer.Deserialize<List<DownloadHistoryRecord>>(json);
            if (records is null || records.Count == 0) return;
            foreach (var rec in records.Take(MaxDownloadHistoryItems))
            {
                if (string.IsNullOrWhiteSpace(rec.Name)) continue;
                var task = new DownloadTaskModel
                {
                    Name = rec.Name,
                    Status = rec.Status,
                    Outcome = rec.Outcome,
                    Progress = rec.Progress,
                    PercentText = rec.PercentText,
                    Detail = rec.Detail,
                    ErrorDetail = rec.ErrorDetail,
                    RetryPayloadJson = rec.RetryPayloadJson,
                    CompletedAt = rec.CompletedAt == default ? null : rec.CompletedAt,
                    IsFinished = true,
                };
                task.Retry = BuildRetryAction(task.RetryPayloadJson, task);
                foreach (var s in rec.Steps)
                {
                    task.Steps.Add(new DownloadStepModel
                    {
                        Title = s.Title,
                        Detail = s.Detail,
                        Progress = s.Progress,
                        PercentText = s.PercentText,
                        State = s.State,
                    });
                }
                Downloads.Add(task);
            }
            RefreshHasDownloads();
        }
        catch { }
        finally
        {
            _loadingDownloadHistory = false;
        }
    }

    private void SaveDownloadHistory()
    {
        if (_loadingDownloadHistory) return;
        try
        {
            var records = Downloads
                .Where(t => t.IsFinished && !string.IsNullOrWhiteSpace(t.Name))
                .OrderByDescending(t => t.CompletedAt ?? DateTime.MinValue)
                .Take(MaxDownloadHistoryItems)
                .Select(t => new DownloadHistoryRecord
                {
                    Name = t.Name,
                    Status = t.Status,
                    Outcome = t.Outcome,
                    Progress = t.Progress,
                    PercentText = t.PercentText,
                    Detail = t.Detail,
                    ErrorDetail = t.ErrorDetail,
                    RetryPayloadJson = t.RetryPayloadJson,
                    CompletedAt = t.CompletedAt ?? DateTime.Now,
                    Steps = t.Steps.Select(s => new DownloadHistoryStepRecord
                    {
                        Title = s.Title,
                        Detail = s.Detail,
                        Progress = s.Progress,
                        PercentText = s.PercentText,
                        State = s.State,
                    }).ToList(),
                })
                .ToList();

            Directory.CreateDirectory(NclPaths.LogDirectory);
            File.WriteAllText(DownloadHistoryFile, System.Text.Json.JsonSerializer.Serialize(records, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    /// <summary>The task list hangs off the download page as a popover instead of owning a page.</summary>
    [ObservableProperty]
    private bool _isDlPopOpen;

    [RelayCommand]
    private void ToggleDlPop()
    {
        IsDlPopOpen = !IsDlPopOpen;
        IsAccPopOpen = false;
        IsInstPopOpen = false;
    }

    [RelayCommand]
    private void PauseAllDownloads()
    {
        foreach (var task in Downloads.Where(t => t.IsRunning).ToList())
        {
            task.PauseRequested = true;
            task.Cts?.Cancel();
        }
    }

    [RelayCommand]
    private void ClearDownloads()
    {
        foreach (var task in Downloads.Where(t => t.IsSucceeded).ToList())
        {
            task.Cts?.Dispose();
            Downloads.Remove(task);
        }
        RefreshHasDownloads();
        SaveDownloadHistory();
    }

    [RelayCommand]
    private void RemoveDownloadTask(DownloadTaskModel? task)
    {
        if (task is null || !task.IsFinished) return;
        task.Cts?.Dispose();
        Downloads.Remove(task);
        RefreshHasDownloads();
        SaveDownloadHistory();
    }

    [RelayCommand]
    private void OpenInstallLog()
    {
        var logPath = Path.Combine(NclPaths.LogDirectory, "install.log");
        if (File.Exists(logPath))
        {
            try
            {
                Process.Start(new ProcessStartInfo(logPath) { UseShellExecute = true });
                return;
            }
            catch { }
        }
        OpenFolder(NclPaths.LogDirectory);
    }

    [RelayCommand]
    private void CopyDownloadError(DownloadTaskModel? task)
    {
        if (task is null) return;
        var text = !string.IsNullOrWhiteSpace(task.ErrorDetail)
            ? $"[{task.Name}]\n{task.ErrorDetail}"
            : $"[{task.Name}]\n{task.Detail}";
        if (string.IsNullOrWhiteSpace(text)) return;
        CopyTextRequested?.Invoke(text);
        ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.copiedError"));
    }

    private DownloadTaskModel BeginTask(string name)
    {
        var task = new DownloadTaskModel { Name = name, Cts = new CancellationTokenSource() };
        Downloads.Insert(0, task);
        RefreshHasDownloads();
        return task;
    }

    private static void FinishTask(DownloadTaskModel task, string status)
    {
        task.CompleteSteps();
        task.Outcome = "done";
        task.Status = status;
        task.Progress = 100;
        task.PercentText = "100%";
        task.SpeedText = "";
        task.EtaText = "";
        task.Detail = "";
        task.IsFinished = true;
    }

    private static void FailTask(DownloadTaskModel task, Exception ex)
    {
        task.ErrorDetail = ex.ToString();
        task.FailCurrentStep(ex.Message);
        task.IsExpanded = true;
        task.Outcome = "failed";
        task.Status = NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.failed");
        task.SpeedText = "";
        task.EtaText = "";
        task.Detail = ex.Message;
        task.IsFinished = true;
    }

    /// <summary>An aborted run is not a failure: keep the row resumable instead of red.</summary>
    private static void EndTask(DownloadTaskModel task, Exception ex)
    {
        if (task.Cts?.IsCancellationRequested == true)
        {
            task.CancelCurrentStep(task.PauseRequested);
            task.Outcome = "paused";
            task.Status = NegiCraftLauncher.Core.Localization.Loc.Current.Get(task.PauseRequested ? "task.state.paused" : "task.state.cancelled");
            task.SpeedText = "";
            task.EtaText = "";
            task.Detail = task.PauseRequested ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.pauseDetail") : "";
            task.IsFinished = true;
            return;
        }

        FailTask(task, ex);
    }

    [RelayCommand]
    private void ToggleDownloadTaskExpanded(DownloadTaskModel task) => task.IsExpanded = !task.IsExpanded;

    [RelayCommand]
    private void PauseDownloadTask(DownloadTaskModel task)
    {
        task.PauseRequested = true;
        task.Cts?.Cancel();
    }

    [RelayCommand]
    private void CancelDownloadTask(DownloadTaskModel task)
    {
        task.PauseRequested = false;
        task.Cts?.Cancel();
    }

    [RelayCommand]
    private async Task ResumeDownloadTaskAsync(DownloadTaskModel task)
    {
        if (task.Retry is not { } retry) return;

        task.Cts?.Dispose();
        task.Cts = new CancellationTokenSource();
        task.PauseRequested = false;
        task.IsFinished = false;
        task.ClearSteps();
        task.Status = "等待中";
        task.SpeedText = "";
        task.EtaText = "";
        task.Detail = "";
        task.ErrorDetail = "";

        try
        {
            await retry(task.Cts.Token);
        }
        catch (Exception ex)
        {
            EndTask(task, ex);
        }
    }

    /// <summary>Progress reports arrive on downloader threads, so they are posted to the UI thread.</summary>
    private static IProgress<InstallProgress> Track(DownloadTaskModel task) =>
        new CallbackProgress<InstallProgress>(p => AppDispatcher.Current.Post(() => Apply(task, p)));

    /// <summary>Updates only the home launch progress bar without creating a download task entry.</summary>
    private IProgress<InstallProgress> TrackLaunchOnly() =>
        new CallbackProgress<InstallProgress>(p => AppDispatcher.Current.Post(() =>
        {
            if (IsWaitingForWindow) return;
            LaunchStepText = p.Stage;
            LaunchProgress = Math.Clamp(p.Fraction * 100, 0, 100);
            LaunchPctText = $"{(int)LaunchProgress}%";
        }));

    /// <summary>The launch button's progress card mirrors the same reports the download page shows.</summary>
    private IProgress<InstallProgress> TrackLaunch(DownloadTaskModel task) =>
        new CallbackProgress<InstallProgress>(p => AppDispatcher.Current.Post(() =>
        {
            if (IsWaitingForWindow || task.IsFinished) return;
            Apply(task, p);
            LaunchStepText = p.Stage;
            LaunchProgress = Math.Clamp(p.Fraction * 100, 0, 100);
            LaunchPctText = $"{(int)LaunchProgress}%";
        }));

    private static void Apply(DownloadTaskModel task, InstallProgress progress)
    {
        if (task.IsFinished) return;
        var pct = Math.Clamp(progress.Fraction * 100, 0, 100);
        if (!string.Equals(progress.Stage, "完成", StringComparison.Ordinal) || pct >= 100)
        {
            task.Status = progress.Stage;
        }
        task.Progress = pct;
        task.PercentText = $"{(int)pct}%";
        task.SpeedText = FormatSpeed(progress.BytesPerSecond);
        task.EtaText = FormatEta(progress.EstimatedSecondsRemaining);
        task.Detail = progress.Detail ?? "";
        task.RecordStep(progress.Stage, progress.Detail, progress.StepFraction ?? progress.Fraction);
    }

    private static string FormatSpeed(double bytesPerSecond)
    {
        if (double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond) || bytesPerSecond < 1024) return "";
        if (bytesPerSecond >= 1024 * 1024) return $"{bytesPerSecond / (1024 * 1024):0.0} MB/s";
        return $"{bytesPerSecond / 1024:0} KB/s";
    }

    private static string FormatEta(double? seconds)
    {
        if (seconds is not { } s || double.IsNaN(s) || double.IsInfinity(s) || s <= 0) return "";
        var total = (int)Math.Ceiling(s);
        if (total < 60) return $"剩余 {total}s";
        var minutes = total / 60;
        var rem = total % 60;
        if (minutes < 60) return rem == 0 ? $"剩余 {minutes}m" : $"剩余 {minutes}m {rem}s";
        return $"剩余 {minutes / 60}h {minutes % 60}m";
    }

    private async Task<IDownloadSource> ResolveSourceWithHintAsync(CancellationToken ct = default)
    {
        var source = await _launcher.ResolveSourceAsync(ct).ConfigureAwait(true);
        OnPropertyChanged(nameof(SourceHint));
        return source;
    }

}
