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
    // Resources
    // ==========================================================

    private sealed class ResTabState
    {
        public string Search = "";
        public string Source = "全部";
        public string Version = "全部";
        public string Loader = "全部";
        public string Type = "全部";
        public string Sort = "downloads";
        public string ViewMode;
        public int Page = 1;
        public int TotalHits;
        public bool Loaded;
        public bool LoadFailed;
        public string CacheKey = "";
        public readonly Dictionary<int, ModrinthSearchPage> PageCache = new();
        public readonly Dictionary<int, (int TotalHits, List<ResourceModel> Items)> BuiltCache = new();

        public ResTabState(string defaultViewMode = "list")
        {
            ViewMode = defaultViewMode;
        }

        public int PageSize => ResPageItemCount;

        public void EnsureCacheKey(string key)
        {
            if (string.Equals(CacheKey, key, StringComparison.Ordinal)) return;
            CacheKey = key;
            PageCache.Clear();
            BuiltCache.Clear();
        }
    }

    private const int ResGridRowsPerPage = 8;
    private const int ResGridColumns = 3;
    private const int ResPageItemCount = ResGridRowsPerPage * ResGridColumns;
    private const int ResPrefetchAheadPages = 2;
    private CancellationTokenSource? _resPrefetchCts;
    private readonly Dictionary<string, Task<ModrinthSearchPage>> _inFlightResPages = new();

    private readonly Dictionary<string, ResTabState> _resTabStates = new()
    {
        ["mod"] = new("list"),
        ["pack"] = new("grid"),
        ["rp"] = new("grid"),
        ["shader"] = new("grid"),
        ["datapack"] = new("list"),
    };

    private static readonly string[] ResSourceChoices = { "全部", "Modrinth", "CurseForge" };

    private static readonly Dictionary<string, (string Label, string Slug)[]> ResLoaderChoices = new()
    {
        ["mod"] = new[]
        {
            ("全部", ""),
            ("Fabric", "fabric"),
            ("NeoForge", "neoforge"),
            ("Forge", "forge"),
            ("Quilt", "quilt"),
        },
        ["pack"] = new[]
        {
            ("全部", ""),
            ("Fabric", "fabric"),
            ("NeoForge", "neoforge"),
            ("Forge", "forge"),
            ("Quilt", "quilt"),
        },
        ["shader"] = new[]
        {
            ("全部", ""),
            ("Iris", "iris"),
            ("OptiFine", "optifine"),
        },
    };

    private static readonly Dictionary<string, (string Label, string Slug)[]> ResTypeChoices = new()
    {
        ["mod"] = new[]
        {
            ("全部", ""),
            ("优化", "optimization"),
            ("前置库", "library"),
            ("实用", "utility"),
            ("装饰", "decoration"),
            ("冒险", "adventure"),
            ("科技", "technology"),
            ("食物", "food"),
        },
        ["pack"] = new[]
        {
            ("全部", ""),
            ("优化", "optimization"),
            ("冒险", "adventure"),
            ("科技", "technology"),
            ("魔法", "magic"),
            ("轻量", "lightweight"),
            ("生存", "challenging"),
        },
        ["rp"] = new[]
        {
            ("全部", ""),
            ("原版风格", "vanilla-like"),
            ("写实", "realistic"),
            ("简约", "simplistic"),
            ("界面", "gui"),
            ("实体", "entities"),
            ("方块", "tweaks"),
            ("汉化", "utility"),
        },
        ["shader"] = new[]
        {
            ("全部", ""),
            ("原版风格", "vanilla-like"),
            ("奇幻", "fantasy"),
            ("半写实", "semi-realistic"),
            ("卡通", "cartoon"),
        },
        ["datapack"] = new[]
        {
            ("全部", ""),
            ("冒险", "adventure"),
            ("游戏机制", "game-mechanics"),
            ("世界生成", "worldgen"),
            ("实用", "utility"),
            ("装备", "equipment"),
            ("食物", "food"),
            ("魔法", "magic"),
            ("优化", "optimization"),
        },
    };

    private static readonly (string Start, string End)[] PackCoverPalettes =
    {
        ("#2FB35A", "#2B6F63"),
        ("#8B46D6", "#7D2F5D"),
        ("#6B389D", "#4D2859"),
        ("#C25B2D", "#7D6721"),
        ("#2B83A8", "#3B4F91"),
        ("#95C033", "#3F7C27"),
        ("#B6472C", "#6D5521"),
        ("#32946D", "#2A5F72"),
    };

    private static readonly (string Start, string End)[] ShaderCoverPalettes =
    {
        ("#86CF28", "#16301B"),
        ("#E09C46", "#22172A"),
        ("#279FE6", "#0D1D40"),
        ("#C2D629", "#182B18"),
        ("#32A88A", "#122138"),
        ("#8B47C9", "#1F1436"),
    };

    [ObservableProperty]
    private string _currentResCategory = "game";

    public BatchObservableCollection<ResourceModel> FilteredResources { get; } = new();

    public BatchObservableCollection<ResourceCardRow> ResourceCardRows { get; } = new();

    public BatchObservableCollection<object> ResListEntries { get; } = new();

    public BatchObservableCollection<object> ResGridEntries { get; } = new();

    private static readonly ResPaginationFooter PaginationFooterMarker = new();

    public ObservableCollection<ResFilterOptionModel> ResFilterPopOptions { get; } = new();

    public BatchObservableCollection<ResPageButtonModel> ResPaginationItems { get; } = new();

    [ObservableProperty]
    private string _resourceSearch = "";

    [ObservableProperty]
    private bool _isLoadingResources;

    [ObservableProperty]
    private string _resourceEmptyText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.empty");

    [ObservableProperty]
    private bool _isResSortPopOpen;

    [ObservableProperty]
    private bool _isResFilterPopOpen;

    [ObservableProperty]
    private string _activeResFilterSlot = "";

    private bool _syncingResState;

    public bool HasResources => IsResTab && (ActiveResState.ViewMode == "grid" ? ResourceCardRows.Count > 0 : FilteredResources.Count > 0);

    public bool IsResListView => IsResTab && ActiveResState.ViewMode == "list";

    public bool IsResGridView => IsResTab && ActiveResState.ViewMode == "grid";

    public bool IsResListVisible => IsResTab && HasResources;

    public bool IsResEmptyVisible => IsResTab && !HasResources;

    private ResTabState ActiveResState =>
        _resTabStates.TryGetValue(CurrentResCategory, out var s) ? s : _resTabStates["mod"];

    public string ResSearchPlaceholder => CurrentResCategory switch
    {
        "pack" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.search.pack"),
        "rp" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.search.rp"),
        "shader" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.search.shader"),
        "datapack" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.search.datapack"),
        _ => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.search.mod"),
    };

    public string ResSourceFilter => ActiveResState.Source;

    public string ResSourceFilterLabel => LocalizeResAll(ActiveResState.Source);

    public string ResVersionFilter => ActiveResState.Version;

    public string ResVersionFilterLabel => LocalizeResAll(ActiveResState.Version);

    public string ResLoaderFilter => ActiveResState.Loader;

    public string ResLoaderFilterLabel => LocalizeResAll(ActiveResState.Loader);

    public bool HasResLoaderFilter => CurrentResCategory is "mod" or "pack" or "shader";

    public string ResTypeFilter => ActiveResState.Type;

    public string ResTypeFilterLabel => LocalizeResTypeLabel(CurrentResCategory, ActiveResState.Type);

    public string ResSort => ActiveResState.Sort;

    public string ResSortLabel => ActiveResState.Sort switch
    {
        "relevance" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.sort.relevance"),
        "follows" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.sort.follows"),
        "modified" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.sort.modified"),
        _ => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.sort.downloads"),
    };

    private static string LocalizeResAll(string value) =>
        value == "全部" ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("common.all") : value;

    private static string LocalizeResTypeLabel(string category, string rawLabel)
    {
        if (rawLabel == "全部") return NegiCraftLauncher.Core.Localization.Loc.Current.Get("common.all");
        if (rawLabel == "汉化") return NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.type.translation");
        var slug = LookupCategorySlug(category, rawLabel);
        if (string.IsNullOrEmpty(slug)) return rawLabel;
        var key = $"download.type.{slug}";
        var localized = NegiCraftLauncher.Core.Localization.Loc.Current.Get(key);
        return localized == key ? rawLabel : localized;
    }

    private void RefreshLocalizedMainUi()
    {
        // Home
        if (!IsLaunching)
            LaunchBtnText = NegiCraftLauncher.Core.Localization.Loc.Current.Get(CurrentInstance is { IsRunning: true } ? "home.launch.running" : "home.launch");

        // Accounts
        foreach (var acc in Accounts) acc.RefreshLocalized();
        OnPropertyChanged(nameof(AccountInfoName));
        OnPropertyChanged(nameof(AccountInfoType));
        OnPropertyChanged(nameof(AccountInfoTypeShort));
        OnPropertyChanged(nameof(AccountInfoHint));
        OnPropertyChanged(nameof(OfflineConfirmButtonText));
        OnPropertyChanged(nameof(OfflineInlineHintText));
        OnPropertyChanged(nameof(ExternalAuthConfirmText));

        // Instances, Backgrounds, Mods, ResourcePacks, Settings choices
        foreach (var inst in Instances) inst.RefreshLocalized();
        foreach (var bg in BackgroundLibrary) bg.RefreshLocalized();
        CurrentBackground?.RefreshLocalized();
        foreach (var mod in EditingMods) mod.RefreshLocalized();
        foreach (var rp in EditingResourcePacks) rp.RefreshLocalized();
        foreach (var gv in _allGameVersions) gv.RefreshLocalized();
        foreach (var tgt in ResTargetInstances) tgt.RefreshLocalized();
        RebuildInstSettingChoices();
        OnPropertyChanged(nameof(MemoryAllocatedLabel));
        OnPropertyChanged(nameof(InstMemoryAllocatedLabel));
        OnPropertyChanged(nameof(SelectedModCountText));
        OnPropertyChanged(nameof(SelectAllModsButtonText));
        OnPropertyChanged(nameof(EditingPinActionText));
        EditingResourcePackCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.rp.countFmt"), EditingResourcePacks.Count);
        EditingWorldCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.worlds.countFmt"), EditingWorlds.Count);
        var enabledModCount = EditingMods.Count(m => m.IsEnabled);
        EditingModCountText = EditingMods.Count == enabledModCount
            ? string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.countFmt"), EditingMods.Count)
            : string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.countEnabledFmt"), enabledModCount, EditingMods.Count);
        OnPropertyChanged(nameof(ResDetailInstallButtonText));
        OnPropertyChanged(nameof(ResDetailHintText));
        OnPropertyChanged(nameof(ResDetailHintActionText));
        if (IsResDetailOpen)
        {
            RebuildResDetailLinks();
            if (_allResDetailVersions.Count > 0)
            {
                PopulateResDetailFilterOptions(_allResDetailVersions);
                ApplyResDetailVersionFilters();
            }
            UpdateResTargetInstanceFit();
            ApplySelectedResTargetInstance(SelectedResTargetInstance());
            (ResDetailClientBadge, ResDetailClientSideKind) = FormatSideBadge(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.side.client"), _lastResClientSide);
            (ResDetailServerBadge, ResDetailServerSideKind) = FormatSideBadge(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.side.server"), _lastResServerSide);
        }

        // Instances
        OnPropertyChanged(nameof(InstanceSortLabel));
        OnPropertyChanged(nameof(InstanceLoaderLabel));
        OnPropertyChanged(nameof(InstanceVersionLabel));
        OnPropertyChanged(nameof(InstanceEmptyHint));
        foreach (var opt in LoaderChoices) opt.RefreshLabel();
        foreach (var opt in VersionChoices) opt.RefreshLabel();

        // Download
        OnPropertyChanged(nameof(GameSortLabel));
        OnPropertyChanged(nameof(ResSortLabel));
        OnPropertyChanged(nameof(ResSearchPlaceholder));
        OnPropertyChanged(nameof(ResSourceFilterLabel));
        OnPropertyChanged(nameof(ResVersionFilterLabel));
        OnPropertyChanged(nameof(ResLoaderFilterLabel));
        OnPropertyChanged(nameof(ResTypeFilterLabel));
        foreach (var st in _resTabStates.Values) st.BuiltCache.Clear();
        if (IsResTab && ActiveResState.PageCache.TryGetValue(ActiveResState.Page, out var cachedPage))
        {
            ApplyModrinthPage(CurrentResCategory, ActiveResState, ResourceSearch.Trim(), cachedPage, notify: true);
        }
        else if (!HasResources && !ActiveResState.LoadFailed)
        {
            ResourceEmptyText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.empty");
        }

        // Java
        if (JavaRuntimeLocator.HasCache)
        {
            var runtimes = JavaRuntimeLocator.FindAll(refresh: false, BuildJavaExtraRoots());
            ApplyGlobalJavaRuntimes(runtimes);
            ApplyInstJavaRuntimes(runtimes);
        }
        else
        {
            JavaCountText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("java.scanning");
        }
    }

    public bool IsResSourceActive => ActiveResState.Source != "全部";

    public bool IsResVersionActive => ActiveResState.Version != "全部";

    public bool IsResLoaderActive => HasResLoaderFilter && ActiveResState.Loader != "全部";

    public bool IsResTypeActive => ActiveResState.Type != "全部";

    public bool IsResLoadFailed => IsResTab && ActiveResState.LoadFailed;

    public bool HasActiveResFilter =>
        ResourceSearch.Trim().Length > 0 || IsResSourceActive || IsResVersionActive || IsResLoaderActive || IsResTypeActive;

    public int ResPage => ActiveResState.Page;

    public int ResPageSize => ActiveResState.PageSize;

    public int ResTotalPages => Math.Max(1, (int)Math.Ceiling(ActiveResState.TotalHits / (double)ResPageSize));

    public bool HasResPagination => IsResTab && HasResources && ResTotalPages > 1;

    partial void OnIsResSortPopOpenChanged(bool value) => OnPropertyChanged(nameof(HasOpenPopover));

    partial void OnIsResFilterPopOpenChanged(bool value) => OnPropertyChanged(nameof(HasOpenPopover));

    partial void OnCurrentResCategoryChanged(string value)
    {
        _resourceLoad?.Cancel();
        IsGameSortPopOpen = false;
        IsResSortPopOpen = false;
        IsResFilterPopOpen = false;

        ResTabState? nextState = null;
        if (_resTabStates.TryGetValue(value, out nextState))
        {
            _syncingResState = true;
            ResourceSearch = nextState.Search;
            _syncingResState = false;
        }

        // Prepare displayed items BEFORE flipping tab flags so the newly active ListBox
        // never transiently realizes containers from the previous tab's items.
        ModrinthSearchPage? cachedPage = null;
        (int TotalHits, List<ResourceModel> Items) cachedBuilt = default;
        string cacheKey = "";
        var query = ResourceSearch.Trim();
        var hasBuiltHit = false;
        var hasCachedHit = false;
        if (IsResTab && nextState is not null)
        {
            cacheKey = BuildResCacheKey(nextState);
            if (string.Equals(nextState.CacheKey, cacheKey, StringComparison.Ordinal))
            {
                if (nextState.BuiltCache.TryGetValue(nextState.Page, out cachedBuilt))
                {
                    hasBuiltHit = true;
                    hasCachedHit = true;
                    ApplyBuiltResourcePage(nextState, query, value, cachedBuilt.TotalHits, cachedBuilt.Items, notify: false);
                }
                else if (nextState.PageCache.TryGetValue(nextState.Page, out cachedPage))
                {
                    hasCachedHit = true;
                    ApplyModrinthPage(value, nextState, query, cachedPage, notify: false);
                }
                else
                {
                    ClearDisplayedResources();
                }
            }
            else
            {
                ClearDisplayedResources();
            }
        }

        NotifyResPropertiesChanged(rebuildPagination: hasCachedHit);

        if (IsResTab)
        {
            ResScrollToTopRequested?.Invoke();
            if ((hasBuiltHit || hasCachedHit) && nextState is not null)
            {
                StartResPrefetch(value, nextState, query, cacheKey, nextState.Page);
            }
            else
            {
                UpdateFilteredResources(delayMs: 0);
            }
        }
    }

    partial void OnResourceSearchChanged(string value)
    {
        if (_syncingResState) return;
        if (_resTabStates.TryGetValue(CurrentResCategory, out var tabState))
        {
            tabState.Search = value;
            tabState.Page = 1;
            OnPropertyChanged(nameof(HasActiveResFilter));
        }

        if (IsResTab)
        {
            ResScrollToTopRequested?.Invoke();
            UpdateFilteredResources(delayMs: 320);
        }
    }

    private void NotifyResPropertiesChanged(bool rebuildPagination = true)
    {
        OnPropertyChanged(nameof(IsGameTab));
        OnPropertyChanged(nameof(IsResTab));
        OnPropertyChanged(nameof(IsModTab));
        OnPropertyChanged(nameof(IsDatapackTab));
        OnPropertyChanged(nameof(IsRowResTab));
        OnPropertyChanged(nameof(IsPackTab));
        OnPropertyChanged(nameof(IsRpTab));
        OnPropertyChanged(nameof(IsShaderTab));
        OnPropertyChanged(nameof(ShowDownloadTargetInstancePicker));
        OnPropertyChanged(nameof(ShowDownloadTargetWorldPicker));
        OnPropertyChanged(nameof(IsResListView));
        OnPropertyChanged(nameof(IsResGridView));
        OnPropertyChanged(nameof(IsDownloadPlaceholder));
        OnPropertyChanged(nameof(IsGameListVisible));
        OnPropertyChanged(nameof(IsGameEmptyVisible));
        OnPropertyChanged(nameof(IsResListVisible));
        OnPropertyChanged(nameof(IsResEmptyVisible));
        OnPropertyChanged(nameof(DownloadPlaceholderText));
        OnPropertyChanged(nameof(ResSearchPlaceholder));
        OnPropertyChanged(nameof(ResSourceFilter));
        OnPropertyChanged(nameof(ResSourceFilterLabel));
        OnPropertyChanged(nameof(ResVersionFilter));
        OnPropertyChanged(nameof(ResVersionFilterLabel));
        OnPropertyChanged(nameof(ResLoaderFilter));
        OnPropertyChanged(nameof(ResLoaderFilterLabel));
        OnPropertyChanged(nameof(HasResLoaderFilter));
        OnPropertyChanged(nameof(ResTypeFilter));
        OnPropertyChanged(nameof(ResTypeFilterLabel));
        OnPropertyChanged(nameof(ResSort));
        OnPropertyChanged(nameof(ResSortLabel));
        OnPropertyChanged(nameof(IsResSourceActive));
        OnPropertyChanged(nameof(IsResVersionActive));
        OnPropertyChanged(nameof(IsResLoaderActive));
        OnPropertyChanged(nameof(IsResTypeActive));
        OnPropertyChanged(nameof(IsResLoadFailed));
        OnPropertyChanged(nameof(HasActiveResFilter));
        OnPropertyChanged(nameof(ResPage));
        OnPropertyChanged(nameof(ResTotalPages));
        OnPropertyChanged(nameof(HasResPagination));
        if (rebuildPagination) RebuildResPagination();
    }

    [RelayCommand]
    private void SelectResCategory(string category) => CurrentResCategory = category;

    [RelayCommand]
    private void SelectResViewMode(string mode)
    {
        if (!IsResTab) return;
        var normalized = mode == "grid" ? "grid" : "list";
        var st = ActiveResState;
        if (st.ViewMode == normalized) return;

        st.ViewMode = normalized;
        if (st.BuiltCache.TryGetValue(st.Page, out var built))
        {
            ApplyBuiltResourcePage(st, st.Search.Trim(), CurrentResCategory, built.TotalHits, built.Items, notify: false);
            NotifyResPropertiesChanged(rebuildPagination: true);
        }
        else if (st.PageCache.TryGetValue(st.Page, out var cachedPage))
        {
            ApplyModrinthPage(CurrentResCategory, st, st.Search.Trim(), cachedPage, notify: false);
            NotifyResPropertiesChanged(rebuildPagination: true);
        }
        else
        {
            ClearDisplayedResources();
            NotifyResPropertiesChanged(rebuildPagination: false);
            UpdateFilteredResources(delayMs: 0);
        }
        ResScrollToTopRequested?.Invoke();
    }

    [RelayCommand]
    private void RefreshDownloadHeader()
    {
        if (IsGameTab)
        {
            RefreshGameVersions();
        }
        else if (IsResTab)
        {
            _resPrefetchCts?.Cancel();
            ActiveResState.PageCache.Clear();
            UpdateFilteredResources(delayMs: 0);
        }
    }

    [RelayCommand]
    private void SearchResources()
    {
        if (!IsResTab) return;
        ActiveResState.Search = ResourceSearch;
        ActiveResState.Page = 1;
        ResScrollToTopRequested?.Invoke();
        UpdateFilteredResources(delayMs: 0);
    }

    [RelayCommand]
    private void RetryResources()
    {
        if (!IsResTab) return;
        ActiveResState.LoadFailed = false;
        ActiveResState.PageCache.Clear();
        UpdateFilteredResources(delayMs: 0);
    }

    [RelayCommand]
    private void ResetResFilters()
    {
        if (!IsResTab) return;
        var st = ActiveResState;
        st.Search = "";
        st.Source = "全部";
        st.Version = "全部";
        st.Loader = "全部";
        st.Type = "全部";
        st.Page = 1;
        st.LoadFailed = false;
        _syncingResState = true;
        ResourceSearch = "";
        _syncingResState = false;
        IsResFilterPopOpen = false;
        NotifyResPropertiesChanged();
        ResScrollToTopRequested?.Invoke();
        UpdateFilteredResources(delayMs: 0);
    }

    [RelayCommand]
    private void ToggleResSortPop()
    {
        var next = !IsResSortPopOpen;
        IsResFilterPopOpen = false;
        IsResSortPopOpen = next;
    }

    [RelayCommand]
    private void SelectResSort(string sort)
    {
        ActiveResState.Sort = sort;
        ActiveResState.Page = 1;
        IsResSortPopOpen = false;
        NotifyResPropertiesChanged();
        ResScrollToTopRequested?.Invoke();
        UpdateFilteredResources(delayMs: 0);
    }

    [RelayCommand]
    private void ToggleResFilterPop(string slot)
    {
        if (IsResFilterPopOpen && ActiveResFilterSlot == slot)
        {
            IsResFilterPopOpen = false;
            return;
        }

        IsResSortPopOpen = false;
        ActiveResFilterSlot = slot;
        ResFilterPopOptions.Clear();

        if (slot == "source")
        {
            foreach (var opt in ResSourceChoices)
                ResFilterPopOptions.Add(new ResFilterOptionModel(opt, LocalizeResAll(opt), opt == ActiveResState.Source));
        }
        else if (slot == "version")
        {
            ResFilterPopOptions.Add(new ResFilterOptionModel("全部", LocalizeResAll("全部"), ActiveResState.Version == "全部"));
            foreach (var ver in _allGameVersions
                         .Where(v => v.Kind == "release")
                         .Select(v => v.Id)
                         .Distinct(StringComparer.Ordinal)
                         .OrderByDescending(v => v, Comparer<string>.Create(CompareVersionIds)))
            {
                ResFilterPopOptions.Add(new ResFilterOptionModel(ver, ver, ver == ActiveResState.Version));
            }
        }
        else if (slot == "loader")
        {
            if (ResLoaderChoices.TryGetValue(CurrentResCategory, out var loaders))
            {
                foreach (var (label, _) in loaders)
                    ResFilterPopOptions.Add(new ResFilterOptionModel(label, LocalizeResAll(label), label == ActiveResState.Loader));
            }
        }
        else if (slot == "type")
        {
            if (ResTypeChoices.TryGetValue(CurrentResCategory, out var list))
            {
                foreach (var (label, _) in list)
                    ResFilterPopOptions.Add(new ResFilterOptionModel(label, LocalizeResTypeLabel(CurrentResCategory, label), label == ActiveResState.Type));
            }
        }

        IsResFilterPopOpen = true;
    }

    [RelayCommand]
    private void SelectResFilterOption(string value)
    {
        var st = ActiveResState;
        if (ActiveResFilterSlot == "source") st.Source = value;
        else if (ActiveResFilterSlot == "version") st.Version = value;
        else if (ActiveResFilterSlot == "loader") st.Loader = value;
        else if (ActiveResFilterSlot == "type") st.Type = value;
        st.Page = 1;
        IsResFilterPopOpen = false;
        NotifyResPropertiesChanged();
        ResScrollToTopRequested?.Invoke();
        UpdateFilteredResources(delayMs: 0);
    }

    [RelayCommand]
    private void GoResPage(int page)
    {
        if (!IsResTab) return;
        var clamped = Math.Clamp(page, 1, ResTotalPages);
        if (clamped == ActiveResState.Page) return;
        ActiveResState.Page = clamped;
        OnPropertyChanged(nameof(ResPage));
        ResScrollToTopRequested?.Invoke();
        UpdateFilteredResources(delayMs: 0);
    }

    [RelayCommand]
    private void OpenResItem(ResourceModel? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.ProjectId)) return;

        _resDetailCts?.Cancel();
        _resDetailCts?.Dispose();
        _resDetailCts = new CancellationTokenSource();
        var ct = _resDetailCts.Token;

        _userPickedResVersion = false;
        _autoExpandedResVersionOnce = false;
        _allResDetailVersions.Clear();
        ResDetailVersions.Clear();
        ResDetailVersionGroups.Clear();
        _expandedResVersionGroups.Clear();
        ResDetailTags.Clear();
        ResDetailLinks.Clear();
        ResDetailGallery.Clear();
        ResDetailGameVersionOptions.Clear();
        ResDetailLoaderOptions.Clear();
        ResTargetWorlds.Clear();

        ResDetailProjectId = item.ProjectId;
        ResDetailCategory = string.IsNullOrWhiteSpace(item.Category) ? CurrentResCategory : item.Category;
        ResDetailTitle = item.Name;
        ResDetailAuthor = item.Author;
        ResDetailSummary = item.Desc;
        ResDetailBodyMarkdown = "";
        ResDetailIconUrl = item.IconUrl;
        ResDetailInitial = item.Initial;
        // 头部的统计列自带图标和「下载」标签，这里只要数字
        ResDetailDownloadsText = item.DownloadsShortText;
        ResDetailFollowersText = "";
        ResDetailUpdatedText = item.ModifiedDateText;
        ResDetailLicenseText = "";
        ResDetailClientBadge = "";
        ResDetailServerBadge = "";
        ResDetailClientSideKind = "";
        ResDetailServerSideKind = "";
        _lastResClientSide = null;
        _lastResServerSide = null;
        _lastResDetailTitle = item.Name;
        _lastResDetailSlug = null;
        _lastResDetailProjectType = null;
        _lastResDetailWebsiteUrl = null;
        _lastResDetailSource = item.Source;
        _lastResDetailCategory = ResDetailCategory;
        ResDetailError = "";
        ResDetailTab = "versions";
        ResDetailChannelFilter = "all";
        ResDetailGameVersionFilter = AllGameVersionsFilter;
        ResDetailLoaderFilter = AllLoadersFilter;
        SelectedResDetailVersion = null;
        SelectedResGalleryImage = null;
        ResDetailInstallState = item.InstallState;
        RefreshCurrentResDetailFavoriteState();
        IsResTargetMenuOpen = false;
        IsResWorldMenuOpen = false;
        IsResPackTargetMenuOpen = false;
        IsResPackUpgradeMenuOpen = false;
        ResInstallAutoDeps = true;

        ResPackInstanceName = item.Name;
        ResPackTargetFolder = ActiveFolderPath;
        ResPackUpgradeTargetId = "";
        RebuildResPackUpgradeOptions(item.ProjectId);
        MarkResPackTargetSelected();
        BuildResTargetInstances(Array.Empty<string>());

        IsResDetailLoading = true;
        IsResDetailVersionsLoading = true;
        IsResDetailOpen = true;
        NotifyResDetailComputed();

        _ = LoadResDetailAsync(item.ProjectId, ResDetailCategory, ct);
    }

    // ==========================================================
    // Resource Detail & Install Modal
    // ==========================================================

    private CancellationTokenSource? _resDetailCts;
    private readonly List<ModrinthVersion> _allResDetailVersions = new();
    private bool _userPickedResVersion;
    private bool _autoExpandedResVersionOnce;
    private bool _suppressResFilterApply;
    private IReadOnlyList<string> _resDetailProjectGameVersions = Array.Empty<string>();

    [ObservableProperty]
    private bool _isResDetailOpen;

    [ObservableProperty]
    private bool _isResDetailLoading;

    [ObservableProperty]
    private bool _isResDetailVersionsLoading;

    [ObservableProperty]
    private string _resDetailError = "";

    // 默认停在「版本」页（排在前面），要读介绍再切到「详情」
    [ObservableProperty]
    private string _resDetailTab = "versions";

    [ObservableProperty]
    private string _resDetailCategory = "mod";

    [ObservableProperty]
    private string _resDetailProjectId = "";

    [ObservableProperty]
    private string _resDetailTitle = "";

    [ObservableProperty]
    private string _resDetailAuthor = "";

    [ObservableProperty]
    private string _resDetailSummary = "";

    [ObservableProperty]
    private string _resDetailBodyMarkdown = "";

    [ObservableProperty]
    private string? _resDetailIconUrl;

    [ObservableProperty]
    private string _resDetailInitial = "?";

    [ObservableProperty]
    private string _resDetailDownloadsText = "";

    [ObservableProperty]
    private string _resDetailFollowersText = "";

    [ObservableProperty]
    private string _resDetailUpdatedText = "";

    [ObservableProperty]
    private string _resDetailLicenseText = "";

    [ObservableProperty]
    private string _resDetailClientBadge = "";

    [ObservableProperty]
    private string _resDetailClientSideKind = "";

    [ObservableProperty]
    private string _resDetailServerBadge = "";

    private string? _lastResClientSide;
    private string? _lastResServerSide;
    private string? _lastResDetailTitle;
    private string? _lastResDetailSlug;
    private string? _lastResDetailProjectType;
    private string? _lastResDetailWebsiteUrl;
    private string _lastResDetailSource = "Modrinth";
    private string _lastResDetailCategory = "mod";

    private void RebuildResDetailLinks()
    {
        ResDetailLinks.Clear();
        if (_lastResDetailSource == "CurseForge")
        {
            if (!string.IsNullOrWhiteSpace(_lastResDetailWebsiteUrl))
            {
                ResDetailLinks.Add(new ResDetailLinkModel("CurseForge", _lastResDetailWebsiteUrl, "OpenInNew"));
            }
        }
        else if (!string.IsNullOrWhiteSpace(_lastResDetailSlug) && !string.IsNullOrWhiteSpace(_lastResDetailProjectType))
        {
            ResDetailLinks.Add(new ResDetailLinkModel("Modrinth", $"https://modrinth.com/{_lastResDetailProjectType}/{_lastResDetailSlug}", "OpenInNew"));
        }

        // MC百科仅中文模式且仅「模组」分类显示
        if (string.Equals(NegiCraftLauncher.Core.Localization.Loc.Current.CurrentCulture, NegiCraftLauncher.Core.Localization.Loc.ZhCn, StringComparison.Ordinal)
            && _lastResDetailCategory == "mod"
            && !string.IsNullOrWhiteSpace(_lastResDetailTitle))
        {
            ResDetailLinks.Add(new ResDetailLinkModel("MC百科", BuildMcWikiSearchUrl(_lastResDetailTitle), "OpenInNew"));
        }
    }

    [ObservableProperty]
    private string _resDetailServerSideKind = "";

    public ObservableCollection<ResDetailTagModel> ResDetailTags { get; } = new();

    public ObservableCollection<ResDetailLinkModel> ResDetailLinks { get; } = new();

    public ObservableCollection<ResDetailGalleryItemModel> ResDetailGallery { get; } = new();

    [ObservableProperty]
    private ResDetailGalleryItemModel? _selectedResGalleryImage;

    public BatchObservableCollection<ResDetailVersionModel> ResDetailVersions { get; } = new();

    // 版本页两个筛选下拉的「不过滤」项。带名字是为了让人一眼看出筛的是什么（全部版本 / 全部加载器）。
    private static string AllGameVersionsFilter => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.allGameVersions");
    private static string AllLoadersFilter => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.allLoaders");
    private static bool IsAllGameVersions(string? value) => string.IsNullOrEmpty(value) || value is "全部版本" or "All versions";
    private static bool IsAllLoaders(string? value) => string.IsNullOrEmpty(value) || value is "全部加载器" or "All loaders";
    private static string LocalizeWorldMode(string mode) => mode switch
    {
        "极限" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("world.mode.hardcore"),
        "生存" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("world.mode.survival"),
        "创造" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("world.mode.creative"),
        "冒险" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("world.mode.adventure"),
        "旁观" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("world.mode.spectator"),
        _ => mode,
    };

    // 版本页实际显示的列表：按「加载器 + 游戏版本」折叠分组（ResDetailVersions 是筛出来的平铺列表）
    public BatchObservableCollection<ResDetailVersionGroupModel> ResDetailVersionGroups { get; } = new();

    // 用户手动展开过的组 —— 换筛选条件重建分组时还要记得
    private readonly HashSet<string> _expandedResVersionGroups = new(StringComparer.Ordinal);

    public bool HasResDetailVersionGroups => ResDetailVersionGroups.Count > 0;

    [ObservableProperty]
    private string _resDetailChannelFilter = "all";

    public ObservableCollection<string> ResDetailGameVersionOptions { get; } = new();

    [ObservableProperty]
    private string _resDetailGameVersionFilter = "全部版本";

    public ObservableCollection<string> ResDetailLoaderOptions { get; } = new();

    [ObservableProperty]
    private string _resDetailLoaderFilter = "全部加载器";

    [ObservableProperty]
    private ResDetailVersionModel? _selectedResDetailVersion;

    public ObservableCollection<ResTargetInstanceModel> ResTargetInstances { get; } = new();

    [ObservableProperty]
    private string _resTargetInstanceId = "";

    [ObservableProperty]
    private string _resTargetInstanceName = "";

    [ObservableProperty]
    private string _resTargetInstanceSubtitle = "";

    [ObservableProperty]
    private string _resTargetInstancePickerSub = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResTargetInstanceIcon))]
    private PixelBuffer? _resTargetInstanceIconBitmap;

    public bool HasResTargetInstanceIcon => ResTargetInstanceIconBitmap is not null;

    [ObservableProperty]
    private bool _isResTargetMenuOpen;

    public ObservableCollection<ResTargetWorldModel> ResTargetWorlds { get; } = new();

    [ObservableProperty]
    private string _resTargetWorldFolder = "";

    [ObservableProperty]
    private string _resTargetWorldName = "";

    [ObservableProperty]
    private string _resTargetWorldSubtitle = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResTargetWorldIcon))]
    private PixelBuffer? _resTargetWorldIcon;

    public bool HasResTargetWorldIcon => ResTargetWorldIcon is not null;

    [ObservableProperty]
    private bool _isResWorldMenuOpen;

    [ObservableProperty]
    private bool _resInstallAutoDeps = true;

    [ObservableProperty]
    private string _resPackTargetFolder = "";

    [ObservableProperty]
    private bool _isResPackTargetMenuOpen;

    [ObservableProperty]
    private string _resPackInstanceName = "";

    public ObservableCollection<ResPackTargetOptionModel> ResPackUpgradeOptions { get; } = new();

    [ObservableProperty]
    private string _resPackUpgradeTargetId = "";

    [ObservableProperty]
    private bool _isResPackUpgradeMenuOpen;

    public bool IsResPackUpgradeMode => !string.IsNullOrEmpty(ResPackUpgradeTargetId);
    public bool IsResPackNewMode => string.IsNullOrEmpty(ResPackUpgradeTargetId);
    public bool HasResPackUpgradeOptions => ResPackUpgradeOptions.Count > 1;

    public string ResPackUpgradeTargetName =>
        ResPackUpgradeOptions.FirstOrDefault(o => string.Equals(o.Id, ResPackUpgradeTargetId, StringComparison.OrdinalIgnoreCase))?.Name
        ?? NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.pack.newInstanceOption");

    partial void OnResPackUpgradeTargetIdChanged(string value)
    {
        foreach (var opt in ResPackUpgradeOptions)
        {
            opt.IsSelected = string.Equals(opt.Id, value, StringComparison.OrdinalIgnoreCase);
        }
        OnPropertyChanged(nameof(IsResPackUpgradeMode));
        OnPropertyChanged(nameof(IsResPackNewMode));
        OnPropertyChanged(nameof(ResPackUpgradeTargetName));
        NotifyResDetailComputed();
    }

    private void RebuildResPackUpgradeOptions(string projectId)
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        ResPackUpgradeOptions.Clear();
        ResPackUpgradeOptions.Add(new ResPackTargetOptionModel
        {
            Id = "",
            Name = l.Get("res.pack.newInstanceOption"),
            Subtitle = l.Get("res.pack.newInstanceSub"),
            IsSelected = true,
        });

        var ordered = Instances
            .OrderByDescending(i => !string.IsNullOrWhiteSpace(projectId) &&
                                    string.Equals(i.Source.ModpackProjectId, projectId, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(i => i.Source.LastPlayed ?? DateTime.MinValue)
            .ThenBy(i => i.Name, StringComparer.CurrentCulture);

        foreach (var inst in ordered)
        {
            var isSame = !string.IsNullOrWhiteSpace(projectId) &&
                         string.Equals(inst.Source.ModpackProjectId, projectId, StringComparison.OrdinalIgnoreCase);
            ResPackUpgradeOptions.Add(new ResPackTargetOptionModel
            {
                Id = inst.Source.Id,
                Name = inst.Name,
                Subtitle = string.Format(l.Get("res.pack.upgradeTargetSub"), inst.VersionId, inst.Loader),
                IconBitmap = inst.IconBitmap,
                IsSamePack = isSame,
                BadgeText = isSame ? l.Get("res.pack.upgradeCurrentBadge") : l.Get("res.pack.upgradeBadge"),
                IsSelected = false,
            });
        }

        OnPropertyChanged(nameof(HasResPackUpgradeOptions));
        OnPropertyChanged(nameof(ResPackUpgradeTargetName));
    }

    public bool HasResDetailError => !string.IsNullOrWhiteSpace(ResDetailError);

    public bool HasResDetailBody => !string.IsNullOrWhiteSpace(ResDetailBodyMarkdown);

    public bool HasResDetailLicense => !string.IsNullOrWhiteSpace(ResDetailLicenseText);

    public bool HasResDetailFollowers => !string.IsNullOrWhiteSpace(ResDetailFollowersText);

    public bool HasResDetailUpdated => !string.IsNullOrWhiteSpace(ResDetailUpdatedText);

    public bool HasResDetailClientBadge => !string.IsNullOrWhiteSpace(ResDetailClientBadge);

    public bool HasResDetailServerBadge => !string.IsNullOrWhiteSpace(ResDetailServerBadge);

    public bool HasResDetailTags => ResDetailTags.Count > 0;

    public bool HasResDetailLinks => ResDetailLinks.Count > 0;

    public bool HasResDetailGallery => ResDetailGallery.Count > 0;

    public bool IsResGalleryPreviewOpen => SelectedResGalleryImage is not null;

    public bool IsResDetailMod => ResDetailCategory == "mod";

    public bool IsResDetailShader => ResDetailCategory == "shader";

    public bool IsResDetailPack => ResDetailCategory == "pack";

    public bool IsResDetailDatapack => ResDetailCategory == "datapack";

    public bool IsResDetailNeedsInstance => ResDetailCategory != "pack";

    public bool ShowResDetailLoaderFilter => ResDetailCategory is "mod" or "pack" or "shader" && ResDetailLoaderOptions.Count > 1;

    public bool ShowResDetailAutoDeps => ResDetailCategory == "mod";

    public bool HasResDetailVersions => ResDetailVersions.Count > 0;

    public bool IsResDetailVersionsEmpty => !IsResDetailVersionsLoading && ResDetailVersions.Count == 0;

    public string ResDetailVersionsEmptyText =>
        _allResDetailVersions.Count == 0 ? "该项目暂无可用版本。" : "当前筛选下没有匹配的版本。";

    public bool HasResTargetInstances => ResTargetInstances.Count > 0;

    public bool HasResTargetWorlds => ResTargetWorlds.Count > 0;

    public bool HasSelectedResDetailVersion => SelectedResDetailVersion is not null;

    public string SelectedResDetailVersionLabel
    {
        get
        {
            if (SelectedResDetailVersion is not { } v) return IsResDetailVersionsLoading ? "正在读取版本…" : "未选择版本";
            var ver = string.IsNullOrWhiteSpace(v.VersionNumber) ? v.Name : v.VersionNumber;
            return v.HasLoaders ? $"{ver} · {v.LoadersText}" : ver;
        }
    }

    // 「自动安装依赖」后面的小数字 = 所选版本带的前置模组数
    public int SelectedResVersionDepCount => SelectedResDetailVersion?.RequiredDepCount ?? 0;

    public bool HasSelectedResVersionDeps => SelectedResVersionDepCount > 0;

    public string SelectedResVersionDepCountText => SelectedResVersionDepCount.ToString();

    // 「版本」页签上的数量角标
    public bool HasResDetailVersionCount => ResDetailVersions.Count > 0;

    public string ResDetailVersionCountText => ResDetailVersions.Count.ToString();

    public string ResPackTargetFolderPath => ResPackTargetFolder;

    public string ResPackTargetFolderName =>
        Folders.FirstOrDefault(f => string.Equals(f.Path, ResPackTargetFolder, StringComparison.OrdinalIgnoreCase))?.Name
        ?? Path.GetFileName(ResPackTargetFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

    public string ResDetailInstallButtonText => ResDetailCategory switch
    {
        "pack" => IsResPackUpgradeMode
            ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.install.packUpgrade")
            : NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.install.pack"),
        "datapack" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.install.datapack"),
        _ => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.install.action"),
    };

    // 底部提示 = 文案 + 语气（info 蓝 / warn 黄）+ 可选的一个动作：
    // "versions" 跳到版本页手选，"target" 换个实例
    private (string Text, string Tone, string Action) GetResDetailHint()
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        if (IsResDetailPack)
        {
            if (IsResPackUpgradeMode) return ("", "info", "");
            return (string.IsNullOrWhiteSpace(ResPackTargetFolder) ? l.Get("res.hint.selectFolder") : "", "warn", "");
        }
        if (!HasResTargetInstances)
        {
            return (l.Get("res.hint.noInstances"), "warn", "");
        }
        var target = SelectedResTargetInstance();
        if (IsResDetailDatapack && !HasResTargetWorlds)
        {
            return (l.Get("res.hint.noWorlds"), "warn", "");
        }
        if (SelectedResDetailVersion is null && !IsResDetailVersionsLoading)
        {
            return target is null
                ? (l.Get("res.hint.noVersions"), "warn", "")
                : (string.Format(l.Get("res.hint.noMatchedVersion"), target.VersionId), "info", "versions");
        }
        if (IsResDetailMod && target is not null && !SupportsModsForLoader(target.Loader))
        {
            return (l.Get("res.hint.vanillaMod"), "warn", "target");
        }
        if (IsResDetailShader && target is not null && !SupportsShadersForLoader(target.Loader))
        {
            return (l.Get("res.hint.vanillaShader"), "warn", "target");
        }
        return ("", "", "");
    }

    public string ResDetailHintText => GetResDetailHint().Text;

    public string ResDetailHintTone => GetResDetailHint().Tone;

    public string ResDetailHintActionText => GetResDetailHint().Action switch
    {
        "versions" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.hint.action.versions"),
        "target" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.hint.action.target"),
        _ => "",
    };

    public bool HasResDetailHintAction => ResDetailHintActionText.Length > 0;

    public bool HasResDetailHint => !string.IsNullOrWhiteSpace(ResDetailHintText);

    public bool CanConfirmResInstall
    {
        get
        {
            if (SelectedResDetailVersion is null) return false;
            if (IsResDetailPack) return IsResPackUpgradeMode || !string.IsNullOrWhiteSpace(ResPackTargetFolder);
            if (!HasResTargetInstances || string.IsNullOrEmpty(ResTargetInstanceId)) return false;
            if (IsResDetailDatapack) return HasResTargetWorlds && !string.IsNullOrEmpty(ResTargetWorldFolder);
            return true;
        }
    }

    partial void OnResDetailErrorChanged(string value) => OnPropertyChanged(nameof(HasResDetailError));
    partial void OnResDetailBodyMarkdownChanged(string value) => OnPropertyChanged(nameof(HasResDetailBody));
    partial void OnResDetailLicenseTextChanged(string value) => OnPropertyChanged(nameof(HasResDetailLicense));
    partial void OnResDetailFollowersTextChanged(string value) => OnPropertyChanged(nameof(HasResDetailFollowers));
    partial void OnResDetailUpdatedTextChanged(string value) => OnPropertyChanged(nameof(HasResDetailUpdated));
    partial void OnResDetailClientBadgeChanged(string value) => OnPropertyChanged(nameof(HasResDetailClientBadge));
    partial void OnResDetailServerBadgeChanged(string value) => OnPropertyChanged(nameof(HasResDetailServerBadge));
    partial void OnSelectedResGalleryImageChanged(ResDetailGalleryItemModel? value) => OnPropertyChanged(nameof(IsResGalleryPreviewOpen));
    partial void OnIsResDetailVersionsLoadingChanged(bool value) => NotifyResDetailComputed();
    partial void OnSelectedResDetailVersionChanged(ResDetailVersionModel? value)
    {
        NotifyResDetailComputed();
        ExpandResVersionGroupOf(value);
    }
    partial void OnResPackTargetFolderChanged(string value)
    {
        MarkResPackTargetSelected();
        OnPropertyChanged(nameof(ResPackTargetFolderPath));
        OnPropertyChanged(nameof(ResPackTargetFolderName));
        NotifyResDetailComputed();
    }

    partial void OnResDetailGameVersionFilterChanged(string value)
    {
        if (!_suppressResFilterApply && IsResDetailOpen && _allResDetailVersions.Count > 0) ApplyResDetailVersionFilters();
    }

    partial void OnResDetailLoaderFilterChanged(string value)
    {
        if (!_suppressResFilterApply && IsResDetailOpen && _allResDetailVersions.Count > 0) ApplyResDetailVersionFilters();
    }

    private void NotifyResDetailComputed()
    {
        OnPropertyChanged(nameof(IsResDetailMod));
        OnPropertyChanged(nameof(IsResDetailShader));
        OnPropertyChanged(nameof(IsResDetailPack));
        OnPropertyChanged(nameof(IsResDetailDatapack));
        OnPropertyChanged(nameof(IsResDetailNeedsInstance));
        OnPropertyChanged(nameof(ShowResDetailLoaderFilter));
        OnPropertyChanged(nameof(ShowResDetailAutoDeps));
        OnPropertyChanged(nameof(HasResDetailTags));
        OnPropertyChanged(nameof(HasResDetailLinks));
        OnPropertyChanged(nameof(HasResDetailGallery));
        OnPropertyChanged(nameof(HasResDetailVersions));
        OnPropertyChanged(nameof(IsResDetailVersionsEmpty));
        OnPropertyChanged(nameof(ResDetailVersionsEmptyText));
        OnPropertyChanged(nameof(HasResTargetInstances));
        OnPropertyChanged(nameof(HasResTargetWorlds));
        OnPropertyChanged(nameof(HasSelectedResDetailVersion));
        OnPropertyChanged(nameof(SelectedResDetailVersionLabel));
        OnPropertyChanged(nameof(HasResDetailVersionGroups));
        OnPropertyChanged(nameof(SelectedResVersionDepCount));
        OnPropertyChanged(nameof(HasSelectedResVersionDeps));
        OnPropertyChanged(nameof(SelectedResVersionDepCountText));
        OnPropertyChanged(nameof(HasResDetailVersionCount));
        OnPropertyChanged(nameof(ResDetailVersionCountText));
        OnPropertyChanged(nameof(ResDetailInstallButtonText));
        OnPropertyChanged(nameof(ResDetailHintText));
        OnPropertyChanged(nameof(ResDetailHintTone));
        OnPropertyChanged(nameof(ResDetailHintActionText));
        OnPropertyChanged(nameof(HasResDetailHintAction));
        OnPropertyChanged(nameof(HasResDetailHint));
        OnPropertyChanged(nameof(CanConfirmResInstall));
    }

    private ResTargetInstanceModel? SelectedResTargetInstance() =>
        ResTargetInstances.FirstOrDefault(i => i.Id == ResTargetInstanceId);

    private void MarkResPackTargetSelected()
    {
        foreach (var folder in Folders)
        {
            folder.IsResPackTarget = string.Equals(folder.Path, ResPackTargetFolder, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string NormalizeGameVersionForMatch(string? versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId)) return "";
        var s = versionId.Trim();
        foreach (var marker in new[] { "-neoforge", "-fabric", "-quilt", "-forge", "-optifine", "_optifine" })
        {
            var idx = s.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx > 0)
            {
                s = s[..idx].TrimEnd('-', '_', ' ');
                break;
            }
        }
        return s;
    }

    private static bool GameVersionMatches(ISet<string> supported, string? versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId)) return false;
        if (supported.Contains(versionId)) return true;
        var normalized = NormalizeGameVersionForMatch(versionId);
        return normalized.Length > 0 && supported.Contains(normalized);
    }

    private void BuildResTargetInstances(IReadOnlyList<string> supportedGameVersions)
    {
        var supported = supportedGameVersions.Count > 0
            ? new HashSet<string>(supportedGameVersions, StringComparer.OrdinalIgnoreCase)
            : null;
        var prevId = ResTargetInstanceId;

        ResTargetInstances.Clear();
        foreach (var inst in Instances)
        {
            var facet = LoaderFacet(inst.Source.Loader) ?? "";
            var matched = supported is null || GameVersionMatches(supported, inst.Source.VersionId);
            ResTargetInstances.Add(new ResTargetInstanceModel
            {
                Id = inst.Id,
                Name = inst.Name,
                VersionId = inst.Source.VersionId,
                Loader = inst.Source.Loader,
                LoaderFacet = facet,
                IconBitmap = IconFor(inst.Source),
                ModCount = inst.Source.ModCount,
                GameDirectory = _launcher.Instances.GameDirectoryFor(inst.Source),
                IsMatched = matched,
            });
        }

        UpdateResTargetInstanceFit();

        ResTargetInstanceModel? pick = null;
        if (!string.IsNullOrEmpty(DownloadTargetInstanceId))
            pick = ResTargetInstances.FirstOrDefault(i => i.Id == DownloadTargetInstanceId);
        if (pick is null && !string.IsNullOrEmpty(prevId))
            pick = ResTargetInstances.FirstOrDefault(i => i.Id == prevId);
        if (pick is null && CurrentInstance is { } cur)
            pick = ResTargetInstances.FirstOrDefault(i => i.Id == cur.Id && i.FitTone == "ok");
        pick ??= ResTargetInstances.FirstOrDefault(i => i.FitTone == "ok");
        if (pick is null && CurrentInstance is { } curMatched)
            pick = ResTargetInstances.FirstOrDefault(i => i.Id == curMatched.Id && i.IsMatched);
        pick ??= ResTargetInstances.FirstOrDefault(i => i.IsMatched);
        pick ??= CurrentInstance is { } c ? ResTargetInstances.FirstOrDefault(i => i.Id == c.Id) : null;
        pick ??= ResTargetInstances.FirstOrDefault();

        ApplySelectedResTargetInstance(pick);
    }

    // 实例菜单每一项右侧的适配标签：模组与光影装到纯原版实例上都不会生效，单独标「原版」
    // （光影兼容 OptiFine 与各类模组加载器）；其余看游戏版本对不对得上，模组还要加载器也对得上。
    private void UpdateResTargetInstanceFit()
    {
        var loaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var versionGameVersions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasVersions = _allResDetailVersions.Count > 0;
        var anyVersionUnrestricted = false;
        foreach (var v in _allResDetailVersions)
        {
            foreach (var loader in v.Loaders ?? Array.Empty<string>())
            {
                if (LoaderFacet(loader) is { } facet) loaders.Add(facet);
            }
            if (v.GameVersions is null || v.GameVersions.Count == 0)
            {
                anyVersionUnrestricted = true;
            }
            else
            {
                foreach (var gv in v.GameVersions) versionGameVersions.Add(gv);
            }
        }

        foreach (var inst in ResTargetInstances)
        {
            var versionMatched = hasVersions
                ? anyVersionUnrestricted || GameVersionMatches(versionGameVersions, inst.VersionId)
                : inst.IsMatched;

            if (IsResDetailMod && !SupportsModsForLoader(inst.Loader))
            {
                (inst.FitTone, inst.FitLabel) = ("warn", NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.fit.vanilla"));
            }
            else if (IsResDetailShader && !SupportsShadersForLoader(inst.Loader))
            {
                (inst.FitTone, inst.FitLabel) = ("warn", NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.fit.vanilla"));
            }
            else if (!versionMatched || (IsResDetailMod && loaders.Count > 0 && !loaders.Contains(inst.LoaderFacet)))
            {
                (inst.FitTone, inst.FitLabel) = ("bad", NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.fit.mismatch"));
            }
            else
            {
                (inst.FitTone, inst.FitLabel) = ("ok", NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.fit.matched"));
            }
        }
    }

    private void EnsurePreferredResTargetInstance()
    {
        if (_userPickedResVersion) return;
        var current = SelectedResTargetInstance();
        if (current is not null && current.FitTone == "ok") return;

        ResTargetInstanceModel? pick = null;
        if (CurrentInstance is { } cur)
            pick = ResTargetInstances.FirstOrDefault(i => i.Id == cur.Id && i.FitTone == "ok");
        pick ??= ResTargetInstances.FirstOrDefault(i => i.FitTone == "ok");
        if (pick is not null && !ReferenceEquals(pick, current))
            ApplySelectedResTargetInstance(pick);
    }

    private void ApplySelectedResTargetInstance(ResTargetInstanceModel? pick)
    {
        foreach (var item in ResTargetInstances)
            item.IsSelected = pick is not null && item.Id == pick.Id;

        ResTargetInstanceId = pick?.Id ?? "";
        ResTargetInstanceName = pick?.Name ?? NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.noInstances");
        ResTargetInstanceSubtitle = pick?.Subtitle ?? "";
        // 选择器宽度有限：名字里已经带着版本号（「1.20.4」）就只标加载器
        ResTargetInstancePickerSub = pick is null
            ? ""
            : pick.Name.Contains(pick.VersionId, StringComparison.OrdinalIgnoreCase) ? pick.LoaderLabel : pick.Subtitle;
        ResTargetInstanceIconBitmap = pick?.IconBitmap;

        if (IsResDetailDatapack)
        {
            RefreshResTargetWorlds(pick?.GameDirectory);
        }
    }

    private void RefreshResTargetWorlds(string? gameDirectory)
    {
        var prevFolder = ResTargetWorldFolder;
        ResTargetWorlds.Clear();

        if (!string.IsNullOrWhiteSpace(gameDirectory))
        {
            var savesDir = Path.Combine(gameDirectory, "saves");
            if (Directory.Exists(savesDir))
            {
                try
                {
                    foreach (var dir in Directory.GetDirectories(savesDir).OrderByDescending(d => Directory.GetLastWriteTimeUtc(d)))
                    {
                        var folderName = Path.GetFileName(dir);
                        if (string.IsNullOrWhiteSpace(folderName)) continue;
                        var levelDat = Path.Combine(dir, "level.dat");
                        if (!File.Exists(levelDat)) continue;

                        string display = folderName;
                        string subtitle = folderName;
                        PixelBuffer? iconBitmap = null;
                        try
                        {
                            var (meta, iconBytes) = ModMetaReader.ReadWorldInfo(dir);
                            iconBitmap = DecodeOrCacheItemIcon(dir, isDir: true, iconBytes);
                            if (meta is not null && !string.IsNullOrWhiteSpace(meta.DisplayName))
                            {
                                display = meta.DisplayName;
                                var parts = new List<string>();
                                if (!string.Equals(meta.DisplayName, folderName, StringComparison.Ordinal))
                                    parts.Add(folderName);
                                if (!string.IsNullOrWhiteSpace(meta.GameModeLabel)) parts.Add(meta.GameModeLabel);
                                if (!string.IsNullOrWhiteSpace(meta.VersionName)) parts.Add(meta.VersionName);
                                subtitle = parts.Count > 0 ? string.Join(" · ", parts) : folderName;
                            }
                        }
                        catch { }

                        ResTargetWorlds.Add(new ResTargetWorldModel
                        {
                            FolderName = folderName,
                            DisplayName = display,
                            FolderPath = dir,
                            DatapacksPath = Path.Combine(dir, "datapacks"),
                            Subtitle = subtitle,
                            IconBitmap = iconBitmap,
                        });
                    }
                }
                catch { }
            }
        }

        ResTargetWorldModel? pick = null;
        if (!string.IsNullOrEmpty(DownloadTargetWorldPath))
            pick = ResTargetWorlds.FirstOrDefault(w => string.Equals(w.FolderPath, DownloadTargetWorldPath, StringComparison.OrdinalIgnoreCase));
        if (pick is null && !string.IsNullOrEmpty(prevFolder))
            pick = ResTargetWorlds.FirstOrDefault(w => string.Equals(w.FolderPath, prevFolder, StringComparison.OrdinalIgnoreCase));
        pick ??= ResTargetWorlds.FirstOrDefault();

        ApplySelectedResTargetWorld(pick);
    }

    private void ApplySelectedResTargetWorld(ResTargetWorldModel? pick)
    {
        foreach (var w in ResTargetWorlds)
            w.IsSelected = pick is not null && string.Equals(w.FolderPath, pick.FolderPath, StringComparison.OrdinalIgnoreCase);

        ResTargetWorldFolder = pick?.FolderPath ?? "";
        ResTargetWorldName = pick?.DisplayName ?? "暂无世界";
        ResTargetWorldSubtitle = pick?.Subtitle ?? "";
        ResTargetWorldIcon = pick?.IconBitmap;
    }

    private async Task LoadCurseForgeDetailAsync(int modId, string projectId, string category, CancellationToken ct)
    {
        try
        {
            var cf = new NegiCraftLauncher.Core.CurseForge.CurseForgeClient();
            var projectTask = cf.GetProjectAsync(modId, ct);
            var filesTask = cf.GetFilesAsync(modId, ct: ct);

            var project = await projectTask.ConfigureAwait(true);
            if (ct.IsCancellationRequested || !IsResDetailOpen || ResDetailProjectId != projectId) return;

            if (project is null)
            {
                ResDetailError = "未找到该 CurseForge 项目。";
            }
            else
            {
                ResDetailTitle = project.Name;
                ResDetailAuthor = project.Author;
                ResDetailSummary = project.Summary;
                ResDetailBodyMarkdown = project.Summary;
                if (!string.IsNullOrWhiteSpace(project.IconUrl)) ResDetailIconUrl = project.IconUrl;
                ResDetailDownloadsText = FormatShortDownloads((int)Math.Min(int.MaxValue, project.DownloadCount));
                ResDetailUpdatedText = project.DateModified?.ToLocalTime().ToString("yyyy-MM-dd") ?? "";

                ResDetailTags.Clear();
                foreach (var cat in project.Categories.Take(6))
                    ResDetailTags.Add(new ResDetailTagModel(cat, ""));

                _lastResDetailTitle = project.Name;
                _lastResDetailSlug = null;
                _lastResDetailProjectType = null;
                _lastResDetailWebsiteUrl = project.WebsiteUrl;
                _lastResDetailSource = "CurseForge";
                _lastResDetailCategory = category;
                RebuildResDetailLinks();
            }

            IsResDetailLoading = false;
            NotifyResDetailComputed();

            var files = await filesTask.ConfigureAwait(true);
            if (ct.IsCancellationRequested || !IsResDetailOpen || ResDetailProjectId != projectId) return;

            var mappedVersions = files
                .Where(f => !string.IsNullOrWhiteSpace(f.DownloadUrl))
                .Select(f => new ModrinthVersion(
                    Id: f.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Name: f.DisplayName,
                    Url: f.DownloadUrl!,
                    FileName: f.FileName,
                    Sha1: null,
                    Size: f.FileLength,
                    ProjectId: projectId,
                    VersionNumber: f.FileName,
                    VersionType: f.ReleaseType switch { 2 => "beta", 3 => "alpha", _ => "release" },
                    Changelog: null,
                    DatePublished: f.FileDate,
                    Downloads: f.DownloadCount,
                    GameVersions: f.GameVersions.Where(v => v.Length > 0 && char.IsDigit(v[0])).ToList(),
                    Loaders: f.GameVersions.Where(v => v.Equals("Fabric", StringComparison.OrdinalIgnoreCase)
                                                    || v.Equals("Forge", StringComparison.OrdinalIgnoreCase)
                                                    || v.Equals("NeoForge", StringComparison.OrdinalIgnoreCase)
                                                    || v.Equals("Quilt", StringComparison.OrdinalIgnoreCase))
                        .Select(v => v.ToLowerInvariant()).ToList(),
                    Files: new[] { new ModrinthVersionFile(f.DownloadUrl!, f.FileName, true, f.FileLength, null, null) },
                    Dependencies: Array.Empty<ModrinthDependency>()))
                .ToList();

            _allResDetailVersions.Clear();
            _allResDetailVersions.AddRange(mappedVersions.OrderByDescending(v => v.DatePublished ?? DateTimeOffset.MinValue));
            PopulateResDetailFilterOptions(mappedVersions);
            UpdateResTargetInstanceFit();
            EnsurePreferredResTargetInstance();
            ApplyResDetailVersionFilters();
            if (!_userPickedResVersion) AutoSelectResDetailVersion();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested || !IsResDetailOpen || ResDetailProjectId != projectId) return;
            ResDetailError = $"加载 CurseForge 详情失败：{ex.Message}";
        }
        finally
        {
            if (!ct.IsCancellationRequested && ResDetailProjectId == projectId)
            {
                IsResDetailLoading = false;
                IsResDetailVersionsLoading = false;
                NotifyResDetailComputed();
            }
        }
    }

    private async Task LoadResDetailAsync(string projectId, string category, CancellationToken ct)
    {
        if (projectId.StartsWith("cf:", StringComparison.Ordinal) &&
            int.TryParse(projectId[3..], out var cfModId))
        {
            await LoadCurseForgeDetailAsync(cfModId, projectId, category, ct).ConfigureAwait(true);
            return;
        }

        var versionLoader = category == "datapack" ? "datapack" : null;
        var detailTask = _modrinth.GetProjectAsync(projectId, ct);
        var versionsTask = _modrinth.ListVersionsAsync(projectId, gameVersion: null, loader: versionLoader, ct);

        try
        {
            var detail = await detailTask.ConfigureAwait(true);
            if (ct.IsCancellationRequested || !IsResDetailOpen || ResDetailProjectId != projectId) return;

            if (detail is null)
            {
                ResDetailError = "未找到该项目详情。";
            }
            else
            {
                ApplyResProjectDetail(detail, category);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            ResDetailError = $"详情加载失败：{ex.Message}";
        }
        finally
        {
            if (!ct.IsCancellationRequested && ResDetailProjectId == projectId)
            {
                IsResDetailLoading = false;
                NotifyResDetailComputed();
            }
        }

        try
        {
            var versions = await versionsTask.ConfigureAwait(true);
            if (ct.IsCancellationRequested || !IsResDetailOpen || ResDetailProjectId != projectId) return;

            _allResDetailVersions.Clear();
            _allResDetailVersions.AddRange(versions.OrderByDescending(v => v.DatePublished ?? DateTimeOffset.MinValue));

            PopulateResDetailFilterOptions(versions);
            UpdateResTargetInstanceFit();
            EnsurePreferredResTargetInstance();
            ApplyResDetailVersionFilters();
            if (!_userPickedResVersion) AutoSelectResDetailVersion();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            if (string.IsNullOrEmpty(ResDetailError))
                ResDetailError = $"版本列表加载失败：{ex.Message}";
        }
        finally
        {
            if (!ct.IsCancellationRequested && ResDetailProjectId == projectId)
            {
                IsResDetailVersionsLoading = false;
                NotifyResDetailComputed();
            }
        }
    }

    private void ApplyResProjectDetail(ModrinthProjectDetail detail, string category)
    {
        ResDetailTitle = detail.Title;
        ResDetailSummary = detail.Description;
        ResDetailBodyMarkdown = detail.Body ?? "";
        if (!string.IsNullOrWhiteSpace(detail.IconUrl)) ResDetailIconUrl = detail.IconUrl;
        ResDetailDownloadsText = FormatShortDownloads((int)Math.Min(int.MaxValue, detail.Downloads));
        ResDetailFollowersText = FormatShortDownloads((int)Math.Min(int.MaxValue, detail.Followers));
        ResDetailUpdatedText = detail.Updated?.ToLocalTime().ToString("yyyy-MM-dd") ?? "";
        ResDetailLicenseText = detail.License?.Name is { Length: > 0 } licName ? licName : (detail.License?.Id ?? "");

        _lastResClientSide = detail.ClientSide;
        _lastResServerSide = detail.ServerSide;
        _lastResDetailTitle = detail.Title;
        _lastResDetailSlug = detail.Slug;
        _lastResDetailProjectType = detail.ProjectType;
        _lastResDetailWebsiteUrl = null;
        _lastResDetailSource = "Modrinth";
        _lastResDetailCategory = category;
        (ResDetailClientBadge, ResDetailClientSideKind) = FormatSideBadge(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.side.client"), detail.ClientSide);
        (ResDetailServerBadge, ResDetailServerSideKind) = FormatSideBadge(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.side.server"), detail.ServerSide);

        ResDetailTags.Clear();
        foreach (var l in ExtractLoaders(detail.Loaders.Count > 0 ? detail.Loaders : detail.Categories))
            ResDetailTags.Add(new ResDetailTagModel(l, l.ToLowerInvariant()));
        foreach (var cat in detail.Categories.Concat(detail.AdditionalCategories)
                     .Select(TranslateCategory)
                     .Where(t => !string.IsNullOrEmpty(t))
                     .Distinct(StringComparer.Ordinal)
                     .Take(5))
        {
            ResDetailTags.Add(new ResDetailTagModel(cat, ""));
        }

        RebuildResDetailLinks();

        ResDetailGallery.Clear();
        foreach (var g in detail.Gallery.Where(x => !string.IsNullOrWhiteSpace(x.Url)).Take(12))
        {
            ResDetailGallery.Add(new ResDetailGalleryItemModel(
                g.Url,
                g.RawUrl ?? g.Url,
                g.Title ?? "",
                g.Description ?? "",
                g.Featured));
        }

        _resDetailProjectGameVersions = detail.GameVersions;
        if (IsResDetailNeedsInstance)
        {
            BuildResTargetInstances(detail.GameVersions);
        }

        NotifyResDetailComputed();
    }

    private static (string Label, string Kind) FormatSideBadge(string prefix, string? side) => (side ?? "").ToLowerInvariant() switch
    {
        "required" => (string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.side.required"), prefix), "required"),
        "optional" => (string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.side.optional"), prefix), "optional"),
        "unsupported" => (string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.side.unsupported"), prefix), "unsupported"),
        _ => ("", ""),
    };

    // MC百科没有稳定的项目页可对应，按项目名走站内搜索
    private static string BuildMcWikiSearchUrl(string title) =>
        $"https://search.mcmod.cn/s?key={Uri.EscapeDataString(title.Trim())}";

    private void PopulateResDetailFilterOptions(IReadOnlyList<ModrinthVersion> versions)
    {
        ResDetailGameVersionOptions.Clear();
        ResDetailGameVersionOptions.Add(AllGameVersionsFilter);
        // 选项与分组标题是同一套写法：正式版就是版本号，预发布版归并成「基准版本 预览版」。
        // 这样下拉里不会塞进一长串 -pre1 / -rc1，而且选中哪一项就等于只留哪一组。
        foreach (var gv in versions
                     .SelectMany(v => v.GameVersions ?? Array.Empty<string>())
                     .Where(v => !string.IsNullOrWhiteSpace(v))
                     .Select(GameVersionFilterLabel)
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderByDescending(v => PreviewBaseVersion(v), Comparer<string>.Create(CompareVersionIds))
                     .ThenBy(v => IsPreviewFilterLabel(v) ? 1 : 0))
        {
            ResDetailGameVersionOptions.Add(gv);
        }

        ResDetailLoaderOptions.Clear();
        ResDetailLoaderOptions.Add(AllLoadersFilter);
        foreach (var l in versions
                     .SelectMany(v => v.Loaders ?? Array.Empty<string>())
                     .Where(l => !string.IsNullOrWhiteSpace(l))
                     .Select(FormatLoaderLabel)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ResDetailLoaderOptions.Add(l);
        }

        // 选项集合刚被清空重建：Avalonia 的 ComboBox 这时会把选中文案弄丢，而 SelectedItem 的值没变就不会再刷新。
        // 先拨空再拨回「全部」，强制两边重新认一次选中项（拨动过程里不触发筛选）。
        _suppressResFilterApply = true;
        ResDetailGameVersionFilter = "";
        ResDetailLoaderFilter = "";
        ResDetailGameVersionFilter = AllGameVersionsFilter;
        ResDetailLoaderFilter = AllLoadersFilter;
        _suppressResFilterApply = false;
    }

    private static string FormatLoaderLabel(string loader) => loader.Trim().ToLowerInvariant() switch
    {
        "fabric" => "Fabric",
        "neoforge" => "NeoForge",
        "forge" => "Forge",
        "quilt" => "Quilt",
        "iris" => "Iris",
        "optifine" => "OptiFine",
        "minecraft" => "Minecraft",
        "datapack" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.tab.datapack"),
        var other => other.Length > 0 ? char.ToUpperInvariant(other[0]) + other[1..] : "",
    };

    // ---- 版本页的分组与「按版本筛选」----
    // 列表按「加载器 + 游戏版本」折叠：Fabric 26.4.1 / Fabric 26.4 / Fabric 26.4 预览版 …
    // 预发布版（-pre / -rc / 周目快照）单独一组，挂在去掉后缀的基准版本名下（26.4-rc1 → 「26.4 预览版」）。

    /// <summary>26.4-rc1 / 26.4-pre1 / 25w18a 这类不算正式版的游戏版本号。</summary>
    private static bool IsPreviewGameVersion(string id) =>
        id.Contains('-') || (id.Length > 3 && char.IsDigit(id[0]) && char.IsDigit(id[1]) && id[2] == 'w');

    /// <summary>预发布版所属的基准版本：去掉 -pre1 / -rc1 后缀；周目快照（25w18a）本身就是基准。</summary>
    private static string PreviewBaseVersion(string id)
    {
        var dash = id.IndexOf('-');
        return dash > 0 ? id[..dash] : id;
    }

    /// <summary>分组标题和筛选项共用的写法。</summary>
    private static string GameVersionFilterLabel(string id) =>
        IsPreviewGameVersion(id)
            ? string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.previewSuffix"), PreviewBaseVersion(id))
            : id;

    private static bool IsPreviewFilterLabel(string label) =>
        label.EndsWith(" 预览版", StringComparison.Ordinal) || label.EndsWith(" Preview", StringComparison.Ordinal);

    private static bool GameVersionMatchesFilter(string id, string filter)
    {
        if (IsPreviewFilterLabel(filter))
        {
            var baseId = filter.EndsWith(" Preview", StringComparison.Ordinal)
                ? filter[..^" Preview".Length]
                : filter[..^" 预览版".Length];
            return IsPreviewGameVersion(id) && string.Equals(PreviewBaseVersion(id), baseId, StringComparison.OrdinalIgnoreCase);
        }
        return !IsPreviewGameVersion(id) && string.Equals(id, filter, StringComparison.OrdinalIgnoreCase);
    }

    // 分组标题里的加载器顺序：NeoForge 排在 Fabric 前面
    private static int LoaderGroupOrder(string loader) => loader switch
    {
        "NeoForge" => 0,
        "Forge" => 1,
        "Fabric" => 2,
        "Quilt" => 3,
        _ => 9,
    };

    // 资源包 / 数据包的版本里加载器一栏是 minecraft / datapack，不该出现在标题里
    private static bool IsGroupLoader(string loader) =>
        loader != "Minecraft" && loader != "数据包" && loader != "Data packs";

    private const string OtherVersionsGroupKey = "\0other";

    // 一个文件支持几个游戏版本，就同时出现在那几组里 —— 展开某一版时能用的文件是全的。
    // 几组里放的是同一个模型对象，所以选中态（已选按钮、展开日志）天然是同步的。
    private void RebuildResDetailVersionGroups(IReadOnlyList<ResDetailVersionModel> models, string gvFilter)
    {
        var filtered = !IsAllGameVersions(gvFilter);
        var groups = new Dictionary<string, ResDetailVersionGroupModel>(StringComparer.OrdinalIgnoreCase);

        ResDetailVersionGroupModel Group(string key, string title, string sortId, bool preview, string loader)
        {
            if (!groups.TryGetValue(key, out var group))
            {
                group = new ResDetailVersionGroupModel { Key = key, Title = title, SortId = sortId, IsPreview = preview, Loader = loader };
                groups.Add(key, group);
            }
            return group;
        }

        foreach (var model in models)
        {
            var placed = false;
            var loader = model.Loaders.FirstOrDefault(IsGroupLoader) ?? "";
            foreach (var id in model.Version.GameVersions ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(id) || (filtered && !GameVersionMatchesFilter(id, gvFilter))) continue;
                var label = GameVersionFilterLabel(id);
                var group = Group($"{loader}|{label}", (loader.Length > 0 ? loader + " " : "") + label,
                    PreviewBaseVersion(id), IsPreviewGameVersion(id), loader);
                if (!group.Versions.Contains(model)) group.Versions.Add(model);
                placed = true;
            }
            if (!placed && !filtered)
            {
                // 没写支持哪些游戏版本的文件也得有地方放
                Group(OtherVersionsGroupKey, NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.otherVersions"), "", false, "").Versions.Add(model);
            }
        }

        var ordered = groups.Values
            .OrderByDescending(g => g.SortId, Comparer<string>.Create(CompareVersionIds))
            .ThenBy(g => g.IsPreview ? 1 : 0)
            .ThenBy(g => LoaderGroupOrder(g.Loader))
            .ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var selected = SelectedResDetailVersion;
        // 仅第一次点进弹窗时自动展开目标实例对应的那一组；切换筛选条件时不再自动展开。
        var autoExpand = !_autoExpandedResVersionOnce && selected is not null
            ? PickPreferredGroupForVersion(ordered, selected)
            : null;
        if (autoExpand is not null) _autoExpandedResVersionOnce = true;
        foreach (var group in ordered)
        {
            group.IsExpanded = _expandedResVersionGroups.Contains(group.Key)
                               || ReferenceEquals(group, autoExpand);
        }
        ResDetailVersionGroups.ReplaceAll(ordered);
    }

    // 一个文件可能同时兼容多个 MC 版本（如 1.20.3 和 1.20.4），自动展开时只挑最贴合目标实例的那一组，
    // 不要把其他兼容组也一并展开（否则目标实例是 1.20.4 时 1.20.3 也会被拉开）。
    private ResDetailVersionGroupModel? PickPreferredGroupForVersion(
        IReadOnlyList<ResDetailVersionGroupModel> groups,
        ResDetailVersionModel version)
    {
        ResDetailVersionGroupModel? first = null;
        ResDetailVersionGroupModel? mcMatch = null;
        var target = IsResDetailNeedsInstance ? SelectedResTargetInstance() : null;
        var targetVerLabel = target is not null && !string.IsNullOrWhiteSpace(target.VersionId)
            ? GameVersionFilterLabel(target.VersionId)
            : null;
        var targetLoader = target is not null && !string.IsNullOrEmpty(target.LoaderFacet)
            ? FormatLoaderLabel(target.LoaderFacet)
            : null;

        foreach (var group in groups)
        {
            if (!group.Versions.Contains(version)) continue;
            first ??= group;

            if (targetVerLabel is not null)
            {
                var matchesVersion = string.Equals(group.SortId, PreviewBaseVersion(target!.VersionId), StringComparison.OrdinalIgnoreCase)
                                     && group.IsPreview == IsPreviewGameVersion(target.VersionId);
                if (matchesVersion)
                {
                    if (targetLoader is not null && string.Equals(group.Loader, targetLoader, StringComparison.OrdinalIgnoreCase))
                        return group;
                    mcMatch ??= group;
                }
            }
        }

        return mcMatch ?? first;
    }

    [RelayCommand]
    private void ToggleResVersionGroup(ResDetailVersionGroupModel? group)
    {
        if (group is null) return;
        group.IsExpanded = !group.IsExpanded;
        if (group.IsExpanded) _expandedResVersionGroups.Add(group.Key);
        else _expandedResVersionGroups.Remove(group.Key);
    }

    // 选中版本所在的组自动展开：仅第一次打开弹窗时自动展开最贴合目标实例的那一个组，
    // 切换筛选条件或后续手动点选时不再强制自动展开。
    private void ExpandResVersionGroupOf(ResDetailVersionModel? version)
    {
        if (version is null || _autoExpandedResVersionOnce) return;
        if (PickPreferredGroupForVersion(ResDetailVersionGroups, version) is { } targetGroup)
        {
            targetGroup.IsExpanded = true;
            _autoExpandedResVersionOnce = true;
        }
    }

    private void ApplyResDetailVersionFilters()
    {
        var channel = ResDetailChannelFilter;
        var gvFilter = ResDetailGameVersionFilter;
        var loaderFilter = ResDetailLoaderFilter;
        var selectedId = SelectedResDetailVersion?.Id;

        var filtered = _allResDetailVersions.Where(v =>
        {
            var vt = (v.VersionType ?? "release").ToLowerInvariant();
            if (channel != "all" && vt != channel) return false;
            if (!IsAllGameVersions(gvFilter))
            {
                if (v.GameVersions is null || !v.GameVersions.Any(g => GameVersionMatchesFilter(g, gvFilter)))
                    return false;
            }
            if (!IsAllLoaders(loaderFilter))
            {
                if (v.Loaders is null || !v.Loaders.Any(l => string.Equals(FormatLoaderLabel(l), loaderFilter, StringComparison.OrdinalIgnoreCase)))
                    return false;
            }
            return true;
        });

        var models = filtered
            .OrderByDescending(v => v.DatePublished ?? DateTimeOffset.MinValue)
            .Select(v =>
        {
            var vt = (v.VersionType ?? "release").ToLowerInvariant();
            var loaders = (v.Loaders ?? Array.Empty<string>())
                .Select(FormatLoaderLabel)
                .Where(l => !string.IsNullOrEmpty(l))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var gvs = v.GameVersions ?? Array.Empty<string>();
            var gvText = gvs.Count switch
            {
                0 => "",
                <= 3 => string.Join(", ", gvs),
                _ => string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.gvMoreFmt"), gvs[0], gvs.Count),
            };
            var reqDeps = v.Dependencies?.Count(d => d.IsRequired) ?? 0;

            return new ResDetailVersionModel
            {
                Version = v,
                Name = string.IsNullOrWhiteSpace(v.Name) ? v.VersionNumber : v.Name,
                VersionNumber = v.VersionNumber,
                VersionType = vt,
                ChannelLabel = vt switch
                {
                    "beta" => "Beta",
                    "alpha" => "Alpha",
                    _ => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.channel.release"),
                },
                Changelog = StripMarkdownCompact(v.Changelog),
                PublishedText = v.DatePublished?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "",
                DownloadsText = string.Format(
                    NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.downloadsFmt"),
                    FormatShortDownloads((int)Math.Min(int.MaxValue, v.Downloads))),
                GameVersionsText = gvText,
                Loaders = loaders,
                LoadersText = string.Join(" · ", loaders),
                RequiredDepCount = reqDeps,
                IsSelected = selectedId is not null && v.Id == selectedId,
            };
        }).ToList();

        ResDetailVersions.ReplaceAll(models);
        RebuildResDetailVersionGroups(models, gvFilter);
        if (selectedId is not null && models.FirstOrDefault(m => m.Id == selectedId) is { } reselect)
        {
            SelectedResDetailVersion = reselect;
        }
        NotifyResDetailComputed();
    }

    private void AutoSelectResDetailVersion()
    {
        if (_allResDetailVersions.Count == 0)
        {
            SelectedResDetailVersion = null;
            return;
        }

        ModrinthVersion? match = null;
        if (IsResDetailPack)
        {
            match = _allResDetailVersions.FirstOrDefault(v => string.Equals(v.VersionType, "release", StringComparison.OrdinalIgnoreCase))
                    ?? _allResDetailVersions.FirstOrDefault();
        }
        else if (SelectedResTargetInstance() is { } target)
        {
            var needLoader = IsResDetailMod && !string.IsNullOrEmpty(target.LoaderFacet);
            bool Compatible(ModrinthVersion v, bool requireRelease)
            {
                if (requireRelease && !string.Equals(v.VersionType, "release", StringComparison.OrdinalIgnoreCase)) return false;
                var targetBaseVer = NormalizeGameVersionForMatch(target.VersionId);
                var gvOk = v.GameVersions is null || v.GameVersions.Count == 0 ||
                           v.GameVersions.Any(g => string.Equals(g, target.VersionId, StringComparison.OrdinalIgnoreCase)
                                                   || (targetBaseVer.Length > 0 && string.Equals(g, targetBaseVer, StringComparison.OrdinalIgnoreCase)));
                if (!gvOk) return false;
                if (needLoader && v.Loaders is not null && v.Loaders.Count > 0)
                {
                    if (!v.Loaders.Any(l => string.Equals(l, target.LoaderFacet, StringComparison.OrdinalIgnoreCase)))
                        return false;
                }
                return true;
            }

            match = _allResDetailVersions.FirstOrDefault(v => Compatible(v, true))
                    ?? _allResDetailVersions.FirstOrDefault(v => Compatible(v, false));
        }
        else
        {
            match = _allResDetailVersions.FirstOrDefault(v => string.Equals(v.VersionType, "release", StringComparison.OrdinalIgnoreCase))
                    ?? _allResDetailVersions.FirstOrDefault();
        }

        if (match is null)
        {
            foreach (var row in ResDetailVersions) row.IsSelected = false;
            SelectedResDetailVersion = null;
            return;
        }

        var rowModel = ResDetailVersions.FirstOrDefault(m => m.Id == match.Id)
                       ?? new ResDetailVersionModel
                       {
                           Version = match,
                           Name = string.IsNullOrWhiteSpace(match.Name) ? match.VersionNumber : match.Name,
                           VersionNumber = match.VersionNumber,
                           VersionType = (match.VersionType ?? "release").ToLowerInvariant(),
                           LoadersText = string.Join(" · ", (match.Loaders ?? Array.Empty<string>()).Select(FormatLoaderLabel)),
                       };

        foreach (var row in ResDetailVersions) row.IsSelected = row.Id == rowModel.Id;
        SelectedResDetailVersion = rowModel;
    }

    private static string StripMarkdownCompact(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "";
        var text = System.Net.WebUtility.HtmlDecode(markdown);
        text = text.Replace("\r\n", "\n");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"!\[[^\]]*\]\([^)]+\)", "");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\[([^\]]+)\]\([^)]+\)", "$1");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"(?m)^\s{0,3}#{1,6}\s+", "");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\*\*([^*]+)\*\*", "$1");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"__([^_]+)__", "$1");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"`([^`]+)`", "$1");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"<[^>]+>", "");
        return text.Trim();
    }

    [RelayCommand]
    private void CloseResDetail()
    {
        _resDetailCts?.Cancel();
        SelectedResGalleryImage = null;
        IsResTargetMenuOpen = false;
        IsResWorldMenuOpen = false;
        IsResPackTargetMenuOpen = false;
        IsResDetailOpen = false;
    }

    [RelayCommand]
    private void RetryResDetail()
    {
        if (!IsResDetailOpen || string.IsNullOrWhiteSpace(ResDetailProjectId)) return;
        _resDetailCts?.Cancel();
        _resDetailCts?.Dispose();
        _resDetailCts = new CancellationTokenSource();
        ResDetailError = "";
        IsResDetailLoading = true;
        IsResDetailVersionsLoading = true;
        _ = LoadResDetailAsync(ResDetailProjectId, ResDetailCategory, _resDetailCts.Token);
    }

    [RelayCommand]
    private void SelectResDetailTab(string tab) => ResDetailTab = tab;

    [RelayCommand]
    private void SelectResDetailChannel(string channel)
    {
        ResDetailChannelFilter = channel;
        ApplyResDetailVersionFilters();
    }

    [RelayCommand]
    private void SelectResDetailVersion(ResDetailVersionModel? version)
    {
        if (version is null) return;
        _userPickedResVersion = true;
        foreach (var row in ResDetailVersions) row.IsSelected = row.Id == version.Id;
        SelectedResDetailVersion = version;
    }

    // ---- 下载页收藏夹 ----

    private bool _favoritesLoaded;

    public ObservableCollection<NegiCraftLauncher.Core.Settings.FavoriteResourceEntry> FavoriteResources { get; } = new();

    [ObservableProperty]
    private bool _isFavoritesModalOpen;

    [ObservableProperty]
    private bool _isCurrentResDetailFavorited;

    public bool HasFavoriteResources => FavoriteResources.Count > 0;

    private void EnsureFavoritesLoaded()
    {
        if (_favoritesLoaded) return;
        _favoritesLoaded = true;
        FavoriteResources.Clear();
        foreach (var entry in NegiCraftLauncher.Core.Settings.FavoritesStore.Load())
        {
            FavoriteResources.Add(entry);
        }
        OnPropertyChanged(nameof(HasFavoriteResources));
    }

    private void RefreshCurrentResDetailFavoriteState()
    {
        EnsureFavoritesLoaded();
        var id = ResDetailProjectId;
        var src = _lastResDetailSource ?? "modrinth";
        IsCurrentResDetailFavorited = !string.IsNullOrWhiteSpace(id)
            && FavoriteResources.Any(f => NegiCraftLauncher.Core.Settings.FavoritesStore.Matches(f, src, id));
    }

    [RelayCommand]
    private void ToggleResDetailFavorite()
    {
        if (string.IsNullOrWhiteSpace(ResDetailProjectId)) return;
        EnsureFavoritesLoaded();
        var src = _lastResDetailSource ?? "modrinth";
        var existing = FavoriteResources.FirstOrDefault(f =>
            NegiCraftLauncher.Core.Settings.FavoritesStore.Matches(f, src, ResDetailProjectId));
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        if (existing is not null)
        {
            FavoriteResources.Remove(existing);
            IsCurrentResDetailFavorited = false;
            ShowBanner(string.Format(l.Get("fav.removed"), existing.Name));
        }
        else
        {
            var entry = new NegiCraftLauncher.Core.Settings.FavoriteResourceEntry(
                ResDetailProjectId,
                src,
                string.IsNullOrWhiteSpace(ResDetailCategory) ? CurrentResCategory : ResDetailCategory,
                ResDetailTitle,
                ResDetailAuthor,
                ResDetailIconUrl,
                ResDetailSummary,
                DateTime.Now);
            FavoriteResources.Insert(0, entry);
            IsCurrentResDetailFavorited = true;
            ShowBanner(string.Format(l.Get("fav.added"), entry.Name));
        }
        NegiCraftLauncher.Core.Settings.FavoritesStore.Save(FavoriteResources);
        OnPropertyChanged(nameof(HasFavoriteResources));
    }

    // ---- 下载页目标实例 / 世界选择器（默认不选择）与资源状态标签 ----

    public sealed record DownloadTargetChoice(string Id, string Name, string Subtitle, PixelBuffer? IconBitmap, bool IsSelected)
    {
        public bool HasIcon => IconBitmap is not null;
    }

    public ObservableCollection<DownloadTargetChoice> DownloadTargetChoices { get; } = new();

    public ObservableCollection<DownloadTargetChoice> DownloadTargetWorldChoices { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDownloadTargetInstance))]
    [NotifyPropertyChangedFor(nameof(DownloadTargetInstanceLabel))]
    [NotifyPropertyChangedFor(nameof(DownloadTargetInstanceIcon))]
    [NotifyPropertyChangedFor(nameof(HasDownloadTargetInstanceIcon))]
    [NotifyPropertyChangedFor(nameof(ShowDownloadTargetWorldPicker))]
    private string _downloadTargetInstanceId = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDownloadTargetWorld))]
    [NotifyPropertyChangedFor(nameof(DownloadTargetWorldLabel))]
    [NotifyPropertyChangedFor(nameof(DownloadTargetWorldIcon))]
    [NotifyPropertyChangedFor(nameof(HasDownloadTargetWorldIcon))]
    private string _downloadTargetWorldPath = "";

    [ObservableProperty]
    private bool _isDownloadTargetPopOpen;

    [ObservableProperty]
    private bool _isDownloadTargetWorldPopOpen;

    partial void OnIsDownloadTargetPopOpenChanged(bool value) => OnPropertyChanged(nameof(HasOpenPopover));
    partial void OnIsDownloadTargetWorldPopOpenChanged(bool value) => OnPropertyChanged(nameof(HasOpenPopover));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResDetailInstallState))]
    [NotifyPropertyChangedFor(nameof(ResDetailInstallStateLabel))]
    private string _resDetailInstallState = "";

    public bool ShowDownloadTargetInstancePicker => IsModTab || IsRpTab || IsShaderTab || IsDatapackTab;

    public bool ShowDownloadTargetWorldPicker => IsDatapackTab && HasDownloadTargetInstance;

    public bool HasDownloadTargetInstance => !string.IsNullOrEmpty(DownloadTargetInstanceId);

    public bool HasDownloadTargetWorld => !string.IsNullOrEmpty(DownloadTargetWorldPath);

    public PixelBuffer? DownloadTargetInstanceIcon
    {
        get
        {
            if (string.IsNullOrEmpty(DownloadTargetInstanceId)) return null;
            var inst = Instances.FirstOrDefault(i => i.Id == DownloadTargetInstanceId);
            return inst is null ? null : IconFor(inst.Source);
        }
    }

    public bool HasDownloadTargetInstanceIcon => DownloadTargetInstanceIcon is not null;

    public PixelBuffer? DownloadTargetWorldIcon =>
        DownloadTargetWorldChoices.FirstOrDefault(w => string.Equals(w.Id, DownloadTargetWorldPath, StringComparison.OrdinalIgnoreCase))?.IconBitmap;

    public bool HasDownloadTargetWorldIcon => DownloadTargetWorldIcon is not null;

    public bool HasResDetailInstallState => ResDetailInstallState.Length > 0;

    public string ResDetailInstallStateLabel => ResDetailInstallState switch
    {
        "installed" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("dl.state.installed"),
        "update" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("dl.state.update"),
        "disabled" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("dl.state.disabled"),
        _ => "",
    };

    public string DownloadTargetInstanceLabel
    {
        get
        {
            if (string.IsNullOrEmpty(DownloadTargetInstanceId))
                return NegiCraftLauncher.Core.Localization.Loc.Current.Get("dl.target.pick");
            var inst = Instances.FirstOrDefault(i => i.Id == DownloadTargetInstanceId);
            return inst?.Name ?? NegiCraftLauncher.Core.Localization.Loc.Current.Get("dl.target.pick");
        }
    }

    public string DownloadTargetWorldLabel
    {
        get
        {
            if (string.IsNullOrEmpty(DownloadTargetWorldPath))
                return NegiCraftLauncher.Core.Localization.Loc.Current.Get("dl.target.pickWorld");
            var w = DownloadTargetWorldChoices.FirstOrDefault(x => string.Equals(x.Id, DownloadTargetWorldPath, StringComparison.OrdinalIgnoreCase));
            return w?.Name ?? Path.GetFileName(DownloadTargetWorldPath);
        }
    }

    partial void OnDownloadTargetInstanceIdChanged(string value)
    {
        DownloadTargetWorldPath = "";
        LoadDownloadTargetWorlds();
        RefreshDownloadInstallStates();
    }

    partial void OnDownloadTargetWorldPathChanged(string value)
    {
        RefreshDownloadInstallStates();
    }

    private void LoadDownloadTargetWorlds()
    {
        DownloadTargetWorldChoices.Clear();
        if (string.IsNullOrEmpty(DownloadTargetInstanceId)) return;
        var inst = Instances.FirstOrDefault(i => i.Id == DownloadTargetInstanceId);
        if (inst is null) return;
        var gameDir = _launcher.Instances.GameDirectoryFor(inst.Source);
        _ = Task.Run(() =>
        {
            var list = new List<DownloadTargetChoice>();
            try
            {
                var saves = WorldManager.SavesDirectory(gameDir);
                if (Directory.Exists(saves))
                {
                    foreach (var dir in Directory.EnumerateDirectories(saves))
                    {
                        if (!File.Exists(Path.Combine(dir, "level.dat"))) continue;
                        var (meta, iconBytes) = ModMetaReader.ReadWorldInfo(dir);
                        var name = meta?.DisplayName ?? Path.GetFileName(dir);
                        var sub = meta?.VersionName ?? Path.GetFileName(dir);
                        var bmp = DecodeOrCacheItemIcon(dir, isDir: true, iconBytes);
                        list.Add(new DownloadTargetChoice(dir, name, sub, bmp, false));
                    }
                }
            }
            catch { }
            AppDispatcher.Current.Post(() =>
            {
                if (DownloadTargetInstanceId != inst.Id) return;
                DownloadTargetWorldChoices.Clear();
                foreach (var w in list) DownloadTargetWorldChoices.Add(w);
                OnPropertyChanged(nameof(DownloadTargetWorldLabel));
                OnPropertyChanged(nameof(DownloadTargetWorldIcon));
                OnPropertyChanged(nameof(HasDownloadTargetWorldIcon));
            });
        });
    }

    [RelayCommand]
    private void ToggleDownloadTargetPop()
    {
        if (!IsDownloadTargetPopOpen)
        {
            IsDownloadTargetWorldPopOpen = false;
            DownloadTargetChoices.Clear();
            foreach (var inst in Instances)
            {
                DownloadTargetChoices.Add(new DownloadTargetChoice(
                    inst.Id,
                    inst.Name,
                    inst.MetaText,
                    IconFor(inst.Source),
                    inst.Id == DownloadTargetInstanceId));
            }
            IsDownloadTargetPopOpen = true;
        }
        else
        {
            IsDownloadTargetPopOpen = false;
        }
    }

    [RelayCommand]
    private void ToggleDownloadTargetWorldPop()
    {
        if (!IsDownloadTargetWorldPopOpen)
        {
            IsDownloadTargetPopOpen = false;
            for (var i = 0; i < DownloadTargetWorldChoices.Count; i++)
            {
                var w = DownloadTargetWorldChoices[i];
                DownloadTargetWorldChoices[i] = w with { IsSelected = string.Equals(w.Id, DownloadTargetWorldPath, StringComparison.OrdinalIgnoreCase) };
            }
            IsDownloadTargetWorldPopOpen = true;
        }
        else
        {
            IsDownloadTargetWorldPopOpen = false;
        }
    }

    [RelayCommand]
    private void SelectDownloadTargetInstance(string? id)
    {
        DownloadTargetInstanceId = id ?? "";
        IsDownloadTargetPopOpen = false;
    }

    [RelayCommand]
    private void ClearDownloadTargetInstance()
    {
        DownloadTargetInstanceId = "";
        DownloadTargetWorldPath = "";
        IsDownloadTargetPopOpen = false;
        IsDownloadTargetWorldPopOpen = false;
    }

    [RelayCommand]
    private void SelectDownloadTargetWorld(string? folderPath)
    {
        DownloadTargetWorldPath = folderPath ?? "";
        IsDownloadTargetWorldPopOpen = false;
    }

    [RelayCommand]
    private void ClearDownloadTargetWorld()
    {
        DownloadTargetWorldPath = "";
        IsDownloadTargetWorldPopOpen = false;
    }

    private sealed record InstalledModEntry(string ModId, string Name, string FileBase, bool IsDisabled, bool HasUpdate, string ProjectId);

    private static string NormKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        Span<char> buf = stackalloc char[text.Length];
        var len = 0;
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch)) buf[len++] = char.ToLowerInvariant(ch);
        }
        return new string(buf[..len]);
    }

    private void RefreshDownloadInstallStates()
    {
        var items = FilteredResources.ToList();
        if (string.IsNullOrEmpty(DownloadTargetInstanceId))
        {
            foreach (var item in items) item.InstallState = "";
            if (IsResDetailOpen) ResDetailInstallState = "";
            return;
        }

        var inst = Instances.FirstOrDefault(i => i.Id == DownloadTargetInstanceId);
        if (inst is null)
        {
            foreach (var item in items) item.InstallState = "";
            if (IsResDetailOpen) ResDetailInstallState = "";
            return;
        }

        var gameDir = _launcher.Instances.GameDirectoryFor(inst.Source);
        var category = CurrentResCategory;
        _ = Task.Run(() =>
        {
            var states = new Dictionary<ResourceModel, string>();
            string detailState = "";
            try
            {
                if (category == "mod")
                {
                    var modsDir = Path.Combine(gameDir, "mods");
                    var installed = ScanInstalledModsForState(modsDir, inst);
                    foreach (var item in items)
                    {
                        states[item] = MatchModInstallState(installed, item.ProjectId, item.Name);
                    }
                    if (!string.IsNullOrEmpty(ResDetailProjectId))
                        detailState = MatchModInstallState(installed, ResDetailProjectId, ResDetailTitle);
                }
                else if (category == "rp")
                {
                    var rpNames = ScanInstalledNames(Path.Combine(gameDir, "resourcepacks"));
                    foreach (var item in items)
                        states[item] = rpNames.Contains(NormKey(item.Name)) ? "installed" : "";
                    if (!string.IsNullOrEmpty(ResDetailProjectId))
                        detailState = rpNames.Contains(NormKey(ResDetailTitle)) ? "installed" : "";
                }
                else if (category == "shader")
                {
                    var spNames = ScanInstalledNames(Path.Combine(gameDir, "shaderpacks"));
                    foreach (var item in items)
                        states[item] = spNames.Contains(NormKey(item.Name)) ? "installed" : "";
                    if (!string.IsNullOrEmpty(ResDetailProjectId))
                        detailState = spNames.Contains(NormKey(ResDetailTitle)) ? "installed" : "";
                }
                else if (category == "datapack" && !string.IsNullOrEmpty(DownloadTargetWorldPath))
                {
                    var dps = WorldDatapackManager.ListDatapacks(DownloadTargetWorldPath);
                    var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var dp in dps)
                    {
                        var baseName = dp.FileName;
                        if (baseName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) baseName = baseName[..^9];
                        if (baseName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) baseName = baseName[..^4];
                        var key = NormKey(baseName);
                        if (key.Length > 0) map[key] = dp.IsEnabled ? "installed" : "disabled";
                    }
                    foreach (var item in items)
                    {
                        var k = NormKey(item.Name);
                        states[item] = k.Length > 0 && map.TryGetValue(k, out var st) ? st : "";
                    }
                    if (!string.IsNullOrEmpty(ResDetailProjectId))
                    {
                        var dk = NormKey(ResDetailTitle);
                        detailState = dk.Length > 0 && map.TryGetValue(dk, out var dst) ? dst : "";
                    }
                }
            }
            catch { }

            AppDispatcher.Current.Post(() =>
            {
                if (DownloadTargetInstanceId != inst.Id) return;
                foreach (var (item, st) in states)
                    item.InstallState = st;
                if (IsResDetailOpen) ResDetailInstallState = detailState;
            });
        });
    }

    private List<InstalledModEntry> ScanInstalledModsForState(string modsDir, InstanceModel inst)
    {
        var result = new List<InstalledModEntry>();
        if (!Directory.Exists(modsDir)) return result;

        EnsureModMetaDiskCacheLoaded();
        var updates = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var updateProjectIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        lock (_modUpdateCache)
        {
            if (_modUpdateCache.TryGetValue(inst.Id, out var cached))
            {
                foreach (var cand in cached)
                {
                    var fn = Path.GetFileName(cand.FilePath);
                    if (!string.IsNullOrEmpty(fn))
                    {
                        updates[fn] = true;
                        if (!string.IsNullOrEmpty(cand.ProjectId))
                            updateProjectIds[fn] = cand.ProjectId;
                    }
                }
            }
        }

        var diskUpdates = new List<KeyValuePair<string, (string Stamp, ModMeta? Meta)>>();
        foreach (var file in Directory.EnumerateFiles(modsDir))
        {
            var fileName = Path.GetFileName(file);
            var isDisabled = fileName.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase);
            var isJar = fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
            if (!isJar && !isDisabled) continue;

            var cleanName = isDisabled ? fileName[..^9] : fileName;
            var cleanBase = Path.GetFileNameWithoutExtension(cleanName);

            FileInfo fi;
            try { fi = new FileInfo(file); } catch { continue; }
            var stamp = $"{fi.Length}:{fi.LastWriteTimeUtc.Ticks}";
            ModMeta? meta = null;
            var found = false;
            lock (_modMetaCache)
            {
                if (_modMetaCache.TryGetValue(file, out var entry) && entry.Stamp == stamp)
                {
                    meta = entry.Meta;
                    found = true;
                }
            }
            if (!found)
            {
                meta = ModMetaReader.Read(file);
                lock (_modMetaCache) { _modMetaCache[file] = (stamp, meta); }
                diskUpdates.Add(new KeyValuePair<string, (string, ModMeta?)>(file, (stamp, meta)));
            }

            var hasUpdate = updates.ContainsKey(fileName) || updates.ContainsKey(cleanName);
            updateProjectIds.TryGetValue(fileName, out var pid);
            if (string.IsNullOrEmpty(pid)) updateProjectIds.TryGetValue(cleanName, out pid);
            result.Add(new InstalledModEntry(
                meta?.Id ?? "",
                meta?.Name ?? cleanBase,
                cleanBase,
                isDisabled,
                hasUpdate,
                pid ?? ""));
        }

        if (diskUpdates.Count > 0)
            NegiCraftLauncher.Core.Settings.ModMetaDiskCache.MergeAndSave(diskUpdates);

        return result;
    }

    private static HashSet<string> ScanInstalledNames(string dir)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(dir)) return set;
        foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
        {
            var name = Path.GetFileName(entry);
            if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            var key = NormKey(name);
            if (key.Length > 0) set.Add(key);
        }
        return set;
    }

    private static string MatchModInstallState(List<InstalledModEntry> installed, string? projectId, string? title)
    {
        if (!string.IsNullOrEmpty(projectId))
        {
            foreach (var m in installed)
            {
                if (!string.IsNullOrEmpty(m.ProjectId) && string.Equals(m.ProjectId, projectId, StringComparison.OrdinalIgnoreCase))
                {
                    if (m.IsDisabled) return "disabled";
                    if (m.HasUpdate) return "update";
                    return "installed";
                }
            }
        }
        var targetKey = NormKey(title);
        if (targetKey.Length == 0) return "";
        foreach (var m in installed)
        {
            var nameKey = NormKey(m.Name);
            var idKey = NormKey(m.ModId);
            var fileKey = NormKey(m.FileBase);
            if (nameKey == targetKey || (idKey.Length >= 3 && idKey == targetKey)
                || (fileKey.StartsWith(targetKey, StringComparison.Ordinal) && targetKey.Length >= 4))
            {
                if (m.IsDisabled) return "disabled";
                if (m.HasUpdate) return "update";
                return "installed";
            }
        }
        return "";
    }

    [RelayCommand]
    private void ToggleFavoriteResource(ResourceModel? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.ProjectId)) return;
        EnsureFavoritesLoaded();
        var src = string.IsNullOrWhiteSpace(item.Source) ? "Modrinth" : item.Source;
        var existing = FavoriteResources.FirstOrDefault(f =>
            NegiCraftLauncher.Core.Settings.FavoritesStore.Matches(f, src, item.ProjectId));
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        if (existing is not null)
        {
            FavoriteResources.Remove(existing);
            ShowBanner(string.Format(l.Get("fav.removed"), existing.Name));
        }
        else
        {
            var entry = new NegiCraftLauncher.Core.Settings.FavoriteResourceEntry(
                item.ProjectId,
                src,
                string.IsNullOrWhiteSpace(item.Category) ? CurrentResCategory : item.Category,
                item.Name,
                item.Author,
                item.IconUrl,
                item.Desc,
                DateTime.Now);
            FavoriteResources.Insert(0, entry);
            ShowBanner(string.Format(l.Get("fav.added"), entry.Name));
        }
        NegiCraftLauncher.Core.Settings.FavoritesStore.Save(FavoriteResources);
        RefreshCurrentResDetailFavoriteState();
        OnPropertyChanged(nameof(HasFavoriteResources));
    }

    [RelayCommand]
    private void OpenFavorites()
    {
        EnsureFavoritesLoaded();
        IsFavoritesModalOpen = true;
    }

    [RelayCommand]
    private void CloseFavorites() => IsFavoritesModalOpen = false;

    [RelayCommand]
    private void RemoveFavorite(NegiCraftLauncher.Core.Settings.FavoriteResourceEntry? entry)
    {
        if (entry is null) return;
        FavoriteResources.Remove(entry);
        NegiCraftLauncher.Core.Settings.FavoritesStore.Save(FavoriteResources);
        RefreshCurrentResDetailFavoriteState();
        OnPropertyChanged(nameof(HasFavoriteResources));
    }

    [RelayCommand]
    private void OpenFavoriteItem(NegiCraftLauncher.Core.Settings.FavoriteResourceEntry? entry)
    {
        if (entry is null) return;
        IsFavoritesModalOpen = false;
        var item = new ResourceModel
        {
            Name = entry.Name,
            Author = entry.Author,
            Desc = entry.Summary ?? "",
            IconUrl = entry.IconUrl ?? "",
            ProjectId = entry.ProjectId,
            Category = entry.Category,
            Source = entry.Source,
        };
        OpenResItemCommand.Execute(item);
    }

    [RelayCommand]
    private void ToggleResVersionChangelog(ResDetailVersionModel? version)
    {
        if (version is null) return;
        version.IsChangelogExpanded = !version.IsChangelogExpanded;
    }

    [RelayCommand]
    private void OpenResDetailLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.openLinkFailed"), ex.Message));
        }
    }

    [RelayCommand]
    private void OpenResGalleryImage(ResDetailGalleryItemModel? image)
    {
        if (image is null) return;
        SelectedResGalleryImage = image;
    }

    [RelayCommand]
    private void CloseResGalleryPreview() => SelectedResGalleryImage = null;

    [RelayCommand]
    private void ToggleResTargetMenu()
    {
        IsResWorldMenuOpen = false;
        IsResPackTargetMenuOpen = false;
        IsResTargetMenuOpen = !IsResTargetMenuOpen;
    }

    // 提示行右侧那个动作按钮：没适配版本 → 去版本页手选；原版实例 → 直接展开实例菜单换一个
    [RelayCommand]
    private void RunResDetailHintAction()
    {
        switch (GetResDetailHint().Action)
        {
            case "versions":
                ResDetailTab = "versions";
                break;
            case "target" when !IsResTargetMenuOpen:
                ToggleResTargetMenu();
                break;
        }
    }

    [RelayCommand]
    private void SelectResTargetInstance(string instanceId)
    {
        var pick = ResTargetInstances.FirstOrDefault(i => i.Id == instanceId);
        if (pick is not null)
        {
            ApplySelectedResTargetInstance(pick);
            if (!_userPickedResVersion) AutoSelectResDetailVersion();
            NotifyResDetailComputed();
        }
        IsResTargetMenuOpen = false;
    }

    [RelayCommand]
    private void ToggleResWorldMenu()
    {
        IsResTargetMenuOpen = false;
        IsResPackTargetMenuOpen = false;
        IsResWorldMenuOpen = !IsResWorldMenuOpen;
    }

    [RelayCommand]
    private void SelectResTargetWorld(string folderPath)
    {
        var pick = ResTargetWorlds.FirstOrDefault(w => string.Equals(w.FolderPath, folderPath, StringComparison.OrdinalIgnoreCase));
        if (pick is not null)
        {
            ApplySelectedResTargetWorld(pick);
            NotifyResDetailComputed();
        }
        IsResWorldMenuOpen = false;
    }

    [RelayCommand]
    private void ToggleResPackTargetMenu()
    {
        IsResTargetMenuOpen = false;
        IsResWorldMenuOpen = false;
        IsResPackUpgradeMenuOpen = false;
        IsResPackTargetMenuOpen = !IsResPackTargetMenuOpen;
    }

    [RelayCommand]
    private void SelectResPackTargetFolder(string path)
    {
        if (!string.IsNullOrEmpty(path)) ResPackTargetFolder = path;
        IsResPackTargetMenuOpen = false;
    }

    [RelayCommand]
    private void ToggleResPackUpgradeMenu()
    {
        IsResTargetMenuOpen = false;
        IsResWorldMenuOpen = false;
        IsResPackTargetMenuOpen = false;
        IsResPackUpgradeMenuOpen = !IsResPackUpgradeMenuOpen;
    }

    [RelayCommand]
    private void SelectResPackUpgradeTarget(string? instanceId)
    {
        ResPackUpgradeTargetId = instanceId ?? "";
        IsResPackUpgradeMenuOpen = false;
    }

    [RelayCommand]
    private async Task ConfirmResInstallAsync()
    {
        if (!CanConfirmResInstall || SelectedResDetailVersion is not { } versionModel) return;

        var title = ResDetailTitle;
        var category = ResDetailCategory;
        var version = versionModel.Version;

        if (category == "pack")
        {
            var packSource = string.Equals(_lastResDetailSource, "CurseForge", StringComparison.OrdinalIgnoreCase)
                ? "curseforge"
                : "modrinth";

            if (IsResPackUpgradeMode)
            {
                var targetInst = Instances.FirstOrDefault(i =>
                    string.Equals(i.Source.Id, ResPackUpgradeTargetId, StringComparison.OrdinalIgnoreCase));
                if (targetInst is null) return;

                var projId = string.IsNullOrWhiteSpace(ResDetailProjectId) ? version.ProjectId : ResDetailProjectId;
                CloseResDetail();
                var upTask = BeginTask($"下载整合包 {title}");
                try
                {
                    var dlSource = await ResolveSourceWithHintAsync(upTask.Cts!.Token);
                    var archivePath = await _modrinthInstaller.DownloadModpackAsync(
                        version,
                        dlSource,
                        new CallbackProgress<DownloadProgress>(p => AppDispatcher.Current.Post(() =>
                        {
                            if (upTask.IsFinished) return;
                            upTask.Status = "正在下载整合包";
                            upTask.Progress = Math.Clamp(p.Percent * 100.0, 0, 100);
                            upTask.PercentText = $"{(int)upTask.Progress}%";
                            upTask.SpeedText = FormatSpeed(p.BytesPerSecond);
                            upTask.EtaText = FormatEta(p.EstimatedSecondsRemaining);
                            upTask.Detail = p.CurrentItem ?? version.SafeFileName;
                        })),
                        upTask.Cts.Token);
                    FinishTask(upTask, NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done"));
                    await UpgradeInstanceModpackAsync(
                        targetInst,
                        archivePath,
                        packSource,
                        projId,
                        version.Id,
                        version.VersionNumber);
                }
                catch (Exception ex)
                {
                    EndTask(upTask, ex);
                    ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.upgradePack.failed"), ex.Message));
                }
                return;
            }

            var targetFolder = ResPackTargetFolder;
            var instanceName = ResPackInstanceName.Trim();
            if (instanceName.Length == 0) instanceName = title;
            CloseResDetail();

            var task = BeginTask($"安装整合包 {title}");
            task.RetryPayloadJson = SerializeRetrySpec(new DownloadRetrySpec
            {
                Kind = "modpack",
                Title = title,
                ModrinthVersion = version,
                TargetFolder = targetFolder,
                InstanceName = instanceName,
            });
            task.Retry = ct => RunModrinthPackInstallAsync(title, version, targetFolder, instanceName, task, ct, packSource);
            await RunModrinthPackInstallAsync(title, version, targetFolder, instanceName, task, task.Cts!.Token, packSource);
            return;
        }

        if (SelectedResTargetInstance() is not { } target) return;

        if (category == "datapack")
        {
            var world = ResTargetWorlds.FirstOrDefault(w =>
                string.Equals(w.FolderPath, ResTargetWorldFolder, StringComparison.OrdinalIgnoreCase));
            if (world is null) return;
            CloseResDetail();

            var task = BeginTask($"下载数据包 {title}");
            task.RetryPayloadJson = SerializeRetrySpec(new DownloadRetrySpec
            {
                Kind = "datapack",
                Title = title,
                ModrinthVersion = version,
                TargetInstanceId = target.Id,
                InstanceName = target.Name,
                VersionId = target.VersionId,
                TargetLoader = target.Loader,
                TargetLoaderFacet = target.LoaderFacet,
                TargetGameDirectory = target.GameDirectory,
                WorldFolderPath = world.FolderPath,
                WorldFolderName = world.FolderName,
                WorldDisplayName = world.DisplayName,
            });
            task.Retry = ct => RunModrinthDatapackInstallAsync(title, version, target, world, task, ct);
            await RunModrinthDatapackInstallAsync(title, version, target, world, task, task.Cts!.Token);
            return;
        }

        var autoDeps = category == "mod" && ResInstallAutoDeps;
        var shaderIconUrl = category == "shader" ? ResDetailIconUrl : null;
        var shaderProjectId = category == "shader" ? ResDetailProjectId : null;
        CloseResDetail();

        var resTask = BeginTask($"下载 {title}");
        resTask.RetryPayloadJson = SerializeRetrySpec(new DownloadRetrySpec
        {
            Kind = "resource",
            Title = title,
            Category = category,
            ProjectId = shaderProjectId,
            ModrinthVersion = version,
            TargetInstanceId = target.Id,
            InstanceName = target.Name,
            VersionId = target.VersionId,
            TargetLoader = target.Loader,
            TargetLoaderFacet = target.LoaderFacet,
            TargetGameDirectory = target.GameDirectory,
            AutoDeps = autoDeps,
            IconUrl = shaderIconUrl,
        });
        resTask.Retry = ct => RunModrinthResourceInstallAsync(title, category, version, target, autoDeps, resTask, ct, shaderIconUrl, shaderProjectId);
        await RunModrinthResourceInstallAsync(title, category, version, target, autoDeps, resTask, resTask.Cts!.Token, shaderIconUrl, shaderProjectId);
    }

    private async Task RunModrinthResourceInstallAsync(
        string title, string category, ModrinthVersion version,
        ResTargetInstanceModel target, bool autoDeps, DownloadTaskModel task, CancellationToken ct,
        string? iconUrl = null, string? projectId = null)
    {
        try
        {
            var source = await ResolveSourceWithHintAsync(ct);
            var loader = category == "mod" ? (string.IsNullOrEmpty(target.LoaderFacet) ? null : target.LoaderFacet) : null;
            var result = await _modrinthInstaller.InstallWithDependenciesAsync(
                version, target.GameDirectory, category, source,
                installDependencies: autoDeps,
                gameVersion: target.VersionId,
                loader: loader,
                progress: Track(task),
                ct: ct,
                client: _modrinth);

            if (category == "shader")
                RecordShaderPackMeta(Path.GetFileName(version.SafeFileName), iconUrl, projectId ?? version.ProjectId);

            FinishTask(task, NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done"));
            var depCount = result.Items.Count(i => i.IsDependency);
            var depHint = depCount > 0 ? $"（含 {depCount} 个前置依赖）" : "";
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.installSuccess"), title, target.Name, CategoryName(category), depHint));

            if (result.Warnings.Count > 0)
            {
                AppendInstallLog($"安装 {title} 提示", new InvalidOperationException(string.Join("\n", result.Warnings)));
                ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.depsPartialFail"), result.Warnings.Count));
            }
            else if (category == "mod" && string.IsNullOrEmpty(target.LoaderFacet))
            {
                ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.noModLoaderWarn"));
            }
        }
        catch (Exception ex)
        {
            EndTask(task, ex);
            if (task.TaskState != "paused")
            {
                AppendInstallLog($"安装资源 {title} ({category})", ex);
                ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.installFailed"), ex.Message));
            }
        }
    }

    private async Task RunModrinthDatapackInstallAsync(
        string title, ModrinthVersion version, ResTargetInstanceModel target,
        ResTargetWorldModel world, DownloadTaskModel task, CancellationToken ct)
    {
        try
        {
            var source = await ResolveSourceWithHintAsync(ct);
            var result = await _modrinthInstaller.InstallDatapackAsync(
                version, target.GameDirectory, world.FolderName, source,
                installDependencies: true,
                gameVersion: target.VersionId,
                progress: Track(task),
                ct: ct,
                client: _modrinth);

            FinishTask(task, NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done"));
            var depCount = result.Items.Count(i => i.IsDependency);
            var depHint = depCount > 0 ? $"（含 {depCount} 个前置依赖）" : "";
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.installWorldSuccess"), title, target.Name, world.DisplayName, depHint));
            if (result.Warnings.Count > 0)
            {
                AppendInstallLog($"安装数据包 {title} 提示", new InvalidOperationException(string.Join("\n", result.Warnings)));
                ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.depsPartialFail"), result.Warnings.Count));
            }
        }
        catch (Exception ex)
        {
            EndTask(task, ex);
            if (task.TaskState != "paused")
            {
                AppendInstallLog($"安装数据包 {title}", ex);
                ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.installFailed"), ex.Message));
            }
        }
    }

    private async Task RunModrinthPackInstallAsync(
        string title, ModrinthVersion version, string targetFolder,
        string instanceName, DownloadTaskModel task, CancellationToken ct, string packSource = "modrinth")
    {
        try
        {
            var source = await ResolveSourceWithHintAsync(ct);
            task.Status = "正在下载整合包";
            task.RecordStep("下载整合包", version.SafeFileName, 0);

            var mrpackPath = await _modrinthInstaller.DownloadModpackAsync(
                version, source,
                new CallbackProgress<DownloadProgress>(p => AppDispatcher.Current.Post(() =>
                {
                    if (task.IsFinished) return;
                    var pct = Math.Clamp(p.Percent * 35.0, 0, 35);
                    task.Status = "正在下载整合包";
                    task.Progress = Math.Max(task.Progress, pct);
                    task.PercentText = $"{(int)task.Progress}%";
                    task.SpeedText = FormatSpeed(p.BytesPerSecond);
                    task.EtaText = FormatEta(p.EstimatedSecondsRemaining);
                    task.Detail = p.CurrentItem ?? version.SafeFileName;
                    task.RecordStep("下载整合包", p.CurrentItem ?? version.SafeFileName, p.Percent);
                })), ct);

            task.RecordStep("下载整合包", version.SafeFileName, 1.0);
            var result = await _launcher.ImportModpackAsync(
                mrpackPath, targetFolder, instanceName, WindowInstallProgress(task, 0.35, 1.0), ct);
            OnPropertyChanged(nameof(SourceHint));

            FinishTask(task, NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done"));

            if (result.NewGameFolder is { } extracted)
            {
                if (_launcher.TryAddFolder(extracted, result.Manifest.Name, out var added, out _))
                {
                    _launcher.SelectFolder(added!.Path);
                }
            }
            else if (string.Equals(targetFolder, ActiveFolderPath, StringComparison.OrdinalIgnoreCase))
            {
                _launcher.ReloadInstances();
            }

            // 记录整合包来源与受管模组列表，后续升级可在线检查并保留自装模组。
            if (result.Instance is { } installedInst)
            {
                var tracked = _launcher.Instances.Find(installedInst.Id) ?? installedInst;
                tracked.ModpackSource = result.Manifest.Format == ModpackFormat.CurseForge ? "curseforge" : packSource;
                tracked.ModpackProjectId = version.ProjectId;
                tracked.ModpackVersionId = version.Id;
                tracked.ModpackVersionName = version.VersionNumber;
                tracked.ModpackManagedModFiles = result.Manifest.Files
                    .Where(f => f.RelativePath.StartsWith("mods/", StringComparison.OrdinalIgnoreCase))
                    .Select(f => Path.GetFileName(f.RelativePath))
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                _launcher.Instances.Save();
            }

            RefreshInstances();
            ShowBanner(result.NewGameFolder is { } folder
                ? $"整合包已解压为新目录：{Path.GetFileName(folder)}"
                : $"「{result.Manifest.Name}」安装完成，可以直接启动。");
        }
        catch (Exception ex)
        {
            EndTask(task, ex);
            if (task.TaskState != "paused")
            {
                AppendInstallLog($"安装整合包 {title}", ex);
                ShowBanner($"安装整合包失败：{ex.Message}");
            }
        }
    }

    private void RebuildResPagination()
    {
        if (!IsResTab || !HasResources || ResTotalPages <= 1)
        {
            if (ResPaginationItems.Count > 0) ResPaginationItems.Clear();
            return;
        }

        var next = new List<ResPageButtonModel>(9);
        var current = Math.Clamp(ActiveResState.Page, 1, ResTotalPages);
        next.Add(new ResPageButtonModel(current - 1, "‹", false, false, current > 1));

        if (ResTotalPages <= 7)
        {
            for (var p = 1; p <= ResTotalPages; p++)
                next.Add(new ResPageButtonModel(p, p.ToString(), p == current, false, true));
        }
        else
        {
            next.Add(new ResPageButtonModel(1, "1", current == 1, false, true));
            if (current > 3) next.Add(new ResPageButtonModel(0, "…", false, true, false));
            var start = Math.Max(2, current - 1);
            var end = Math.Min(ResTotalPages - 1, current + 1);
            for (var p = start; p <= end; p++)
                next.Add(new ResPageButtonModel(p, p.ToString(), p == current, false, true));
            if (current < ResTotalPages - 2) next.Add(new ResPageButtonModel(0, "…", false, true, false));
            next.Add(new ResPageButtonModel(ResTotalPages, ResTotalPages.ToString(), current == ResTotalPages, false, true));
        }

        next.Add(new ResPageButtonModel(current + 1, "›", false, false, current < ResTotalPages));

        if (ResPaginationItems.Count == next.Count)
        {
            var same = true;
            for (var i = 0; i < next.Count; i++)
            {
                if (ResPaginationItems[i] != next[i])
                {
                    same = false;
                    break;
                }
            }
            if (same) return;
        }

        ResPaginationItems.ReplaceAll(next);
    }

    private void UpdateFilteredResources(int delayMs = 0)
    {
        _resourceLoad?.Cancel();
        var token = (_resourceLoad = new CancellationTokenSource()).Token;

        if (CurrentResCategory == "game")
        {
            IsLoadingResources = false;
            ResourceEmptyText = _gameResources.Count == 0
            ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.loadingVersionList")
            : NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.noMatchVersions");
            FillFiltered(_gameResources);
            return;
        }

        _ = LoadModrinthAsync(CurrentResCategory, ResourceSearch.Trim(), delayMs, token);
    }

    private void FillFiltered(IEnumerable<ResourceModel> source)
    {
        var query = ResourceSearch.Trim();
        var filtered = CurrentResCategory == "game" && query.Length > 0
            ? source.Where(item => item.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            : source;

        FilteredResources.ReplaceAll(filtered);
        OnPropertyChanged(nameof(HasResources));
    }

    private async Task LoadGameVersionsAsync(bool force = false)
    {
        IsGameLoading = true;
        if (_allGameVersions.Count == 0) GameEmptyText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.loadingVersionList");

        try
        {
            var source = _launcher.ResolveVersionListSource();
            // 目录太旧就在后台刷新（带上次的验证头，没变只回 304）；够新就什么都不做。不等它。
            _ = LoaderCatalog.EnsureFreshAsync(source, NclHttp.Shared);
            var manifest = await _launcher.Manifests.GetAsync(source, force).ConfigureAwait(true);

            var grassIcon = _gameIcon ??= BlockAssets.Load("grass", 64)
                                         ?? PixelArt.CreateBlockCube("grass", BlockIconSize);
            var dirtIcon = BlockAssets.Load("dirt", 64) ?? grassIcon;
            var goldIcon = BlockAssets.Load("gold", 64) ?? grassIcon;
            var cobbleIcon = BlockAssets.Load("cobble", 64) ?? grassIcon;

            _gameDownloadSource = source;
            _gameLoadError = null;
            _allGameVersions.Clear();
            foreach (var version in manifest.Versions)
            {
                var kind = version.Type switch
                {
                    "release" => "release",
                    "snapshot" when AprilFoolsIds.Contains(version.Id) => "april",
                    "snapshot" => "snapshot",
                    _ => "old",
                };
                // 列表图标按版本类型区分：正式版草方块、快照泥土、愚人节金块、远古圆石。
                // 统一取 64px（32 DIP 在 200% 缩放下的物理尺寸，带缓存只解码一次）。
                var icon = kind switch
                {
                    "snapshot" => dirtIcon,
                    "april" => goldIcon,
                    "old" => cobbleIcon,
                    _ => grassIcon,
                };
                _allGameVersions.Add(new GameVersionModel
                {
                    Id = version.Id,
                    Kind = kind,
                    ReleasedAt = version.EffectiveDate,
                    ReleaseText = version.EffectiveDate.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                    ReleaseDateText = version.EffectiveDate.ToLocalTime().ToString("yyyy-MM-dd"),
                    ManifestUrl = version.Url,
                    JavaText = RequiredJavaText(version),
                    Icon = icon,
                    IsLatest = version.Id == manifest.Latest.Release,
                });
            }

            // NeoForge 全量 XML 在无代理国内网络下常不可达，这里低并发预热各正式版的 BMCLAPI 列表，
            // 让点开任意版本都直接秒出而不用点一次拉一次。
            if (!LoaderCatalog.IsKindReady("neoforge"))
            {
                var neoTargets = _allGameVersions
                    .Where(v => v.Kind == "release" &&
                                LoaderCatalog.CouldSupportMinecraftVersion("neoforge", v.Id, v.ReleasedAt))
                    .Select(v => v.Id)
                    .ToArray();
                _ = LoaderCatalog.PrewarmNeoForgeFromBmclapiAsync(neoTargets, NclHttp.Shared);
            }
        }
        catch (Exception ex)
        {
            _gameLoadError = $"版本列表加载失败：{ex.Message}";
        }

        IsGameLoading = false;
        ApplyGameFilter();
        OnPropertyChanged(nameof(GameRailCount));
    }

    private IDownloadSource? _gameDownloadSource;
    private readonly HashSet<string> _javaFetchInFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _javaFetchFailed = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _javaWarmCts;

    /// <summary>
    /// Prefers the real <c>javaVersion.majorVersion</c> cached from the version JSON; falls back to
    /// the instant local rule (including Java 25 for 26.x / 2025-12-16+) until fetched.
    /// </summary>
    private static string RequiredJavaText(VersionSummary version)
    {
        if (VersionJavaCache.TryGet(version.Id, out var cached))
            return $"Java {cached}";
        return $"Java {VersionJavaCache.FallbackMajor(version)}";
    }

    /// <summary>
    /// Lazily fetches real <c>javaVersion.majorVersion</c> values from each visible version's JSON
    /// (up to 40 uncached rows per filter view, max 4 concurrent) and updates row tags in place.
    /// </summary>
    private void WarmVisibleJavaVersions()
    {
        var source = _gameDownloadSource;
        if (source is null || GameVersions.Count == 0) return;

        var targets = new List<GameVersionModel>(40);
        foreach (var v in GameVersions)
        {
            if (targets.Count >= 40) break;
            if (string.IsNullOrWhiteSpace(v.ManifestUrl)) continue;
            if (VersionJavaCache.TryGet(v.Id, out var cached))
            {
                var label = $"Java {cached}";
                if (v.JavaText != label) v.JavaText = label;
                continue;
            }
            lock (_javaFetchInFlight)
            {
                if (_javaFetchInFlight.Contains(v.Id) || _javaFetchFailed.Contains(v.Id)) continue;
                _javaFetchInFlight.Add(v.Id);
            }
            targets.Add(v);
        }

        if (targets.Count == 0) return;

        _javaWarmCts?.Cancel();
        var cts = new CancellationTokenSource();
        _javaWarmCts = cts;
        var ct = cts.Token;

        _ = Task.Run(async () =>
        {
            using var gate = new SemaphoreSlim(4);
            var tasks = targets.Select(async model =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    var major = await VersionJavaCache.FetchMajorAsync(
                        model.Id, model.ManifestUrl, source, NclHttp.Shared, ct).ConfigureAwait(false);
                    if (major is { } resolved)
                    {
                        var text = $"Java {resolved}";
                        _ = AppDispatcher.Current.InvokeAsync(() =>
                        {
                            if (model.JavaText != text) model.JavaText = text;
                        });
                    }
                    else
                    {
                        lock (_javaFetchInFlight) _javaFetchFailed.Add(model.Id);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                }
                finally
                {
                    lock (_javaFetchInFlight) _javaFetchInFlight.Remove(model.Id);
                    gate.Release();
                }
            });
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }, ct);
    }

    private static string BuildResCacheKey(ResTabState st) =>
        $"{st.Search.Trim()}\0{st.Source}\0{st.Version}\0{st.Loader}\0{st.Type}\0{st.Sort}\0{st.PageSize}";

    private async Task LoadModrinthAsync(string category, string query, int delayMs, CancellationToken ct)
    {
        var tabState = _resTabStates[category];
        var cacheKey = BuildResCacheKey(tabState);
        tabState.EnsureCacheKey(cacheKey);
        tabState.LoadFailed = false;

        if (tabState.Source == "CurseForge")
        {
            if (!NegiCraftLauncher.Core.CurseForge.CurseForgeConfig.IsConfigured)
            {
                _resPrefetchCts?.Cancel();
                ClearDisplayedResources();
                tabState.TotalHits = 0;
                IsLoadingResources = false;
                ResourceEmptyText = string.Format(
                NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.curseforgeUnconfigured"),
                NegiCraftLauncher.Core.CurseForge.CurseForgeConfig.EnvVarName);
                NotifyResListChanged();
                return;
            }
        }

        // 命中已构建模型缓存或原始分页缓存时直接瞬切，不闪加载态，并继续向后预载 2 页。
        if (tabState.BuiltCache.TryGetValue(tabState.Page, out var cachedBuilt))
        {
            ApplyBuiltResourcePage(tabState, query, category, cachedBuilt.TotalHits, cachedBuilt.Items);
            StartResPrefetch(category, tabState, query, cacheKey, tabState.Page);
            return;
        }
        if (tabState.PageCache.TryGetValue(tabState.Page, out var cachedPage))
        {
            ApplyModrinthPage(category, tabState, query, cachedPage);
            StartResPrefetch(category, tabState, query, cacheKey, tabState.Page);
            return;
        }

        IsLoadingResources = true;
        ResourceEmptyText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.searching");
        ClearDisplayedResources();
        NotifyResListChanged();

        try
        {
            if (delayMs > 0) await Task.Delay(delayMs, ct).ConfigureAwait(true);

            var page = await FetchResPageSharedAsync(category, tabState, query, tabState.Page, cacheKey, ct)
                .ConfigureAwait(true);

            if (ct.IsCancellationRequested || CurrentResCategory != category) return;
            if (!string.Equals(tabState.CacheKey, cacheKey, StringComparison.Ordinal)) return;

            ApplyModrinthPage(category, tabState, query, page);
            StartResPrefetch(category, tabState, query, cacheKey, tabState.Page);
        }
        catch (OperationCanceledException)
        {
            // A newer search replaced this one.
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            tabState.TotalHits = 0;
            tabState.LoadFailed = true;
            ResourceEmptyText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.loadFailed"), ex.Message);
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                IsLoadingResources = false;
                NotifyResListChanged();
            }
        }
    }

    private async Task<ModrinthSearchPage> FetchResPageSharedAsync(
        string category,
        ResTabState tabState,
        string query,
        int targetPage,
        string cacheKey,
        CancellationToken ct)
    {
        if (tabState.PageCache.TryGetValue(targetPage, out var hit)) return hit;

        var flightKey = $"{category}\0{cacheKey}\0{targetPage}";
        if (!_inFlightResPages.TryGetValue(flightKey, out var task))
        {
            var projectType = category switch
            {
                "mod" => ModrinthClient.ProjectTypeMod,
                "pack" => ModrinthClient.ProjectTypeModpack,
                "rp" => ModrinthClient.ProjectTypeResourcePack,
                "shader" => ModrinthClient.ProjectTypeShader,
                "datapack" => ModrinthClient.ProjectTypeDatapack,
                _ => ModrinthClient.ProjectTypeMod,
            };

            var gameVersion = tabState.Version == "全部" ? null : tabState.Version;
            var loaderSlug = LookupLoaderSlug(category, tabState.Loader);
            var categorySlug = LookupCategorySlug(category, tabState.Type);
            var pageSize = tabState.PageSize;
            var offset = Math.Max(0, (targetPage - 1) * pageSize);
            var sort = tabState.Sort is "relevance" or "follows" or "modified" ? tabState.Sort : "downloads";

            if (tabState.Source == "CurseForge")
            {
                var classId = NegiCraftLauncher.Core.CurseForge.CurseForgeClient.ClassIdForCategory(category);
                task = SearchCurseForgeAsPageAsync(
                    classId,
                    category,
                    query,
                    pageSize,
                    offset,
                    gameVersion,
                    loaderSlug,
                    sort);
            }
            else if (tabState.Source == "全部" && NegiCraftLauncher.Core.CurseForge.CurseForgeConfig.IsConfigured)
            {
                task = SearchMergedAllSourcesAsync(
                    projectType,
                    category,
                    query,
                    pageSize,
                    targetPage,
                    gameVersion,
                    loaderSlug,
                    categorySlug,
                    sort);
            }
            else
            {
                task = _modrinth.SearchAsync(
                    projectType,
                    query,
                    pageSize,
                    offset,
                    gameVersion,
                    loader: loaderSlug,
                    category: categorySlug,
                    sort: sort,
                    ct: CancellationToken.None);
            }

            _inFlightResPages[flightKey] = task;
            _ = RemoveInFlightAsync(flightKey, task, tabState, cacheKey, targetPage);
        }

        return await task.WaitAsync(ct).ConfigureAwait(true);
    }

    private async Task<ModrinthSearchPage> SearchMergedAllSourcesAsync(
        string projectType,
        string category,
        string query,
        int pageSize,
        int targetPage,
        string? gameVersion,
        string? loaderSlug,
        string? categorySlug,
        string sort)
    {
        var modrinthLimit = pageSize / 2;
        var cfLimit = pageSize - modrinthLimit;
        var modrinthOffset = Math.Max(0, (targetPage - 1) * modrinthLimit);
        var cfOffset = Math.Max(0, (targetPage - 1) * cfLimit);
        var classId = NegiCraftLauncher.Core.CurseForge.CurseForgeClient.ClassIdForCategory(category);

        var modrinthTask = _modrinth.SearchAsync(
            projectType, query, modrinthLimit, modrinthOffset,
            gameVersion, loader: loaderSlug, category: categorySlug, sort: sort, ct: CancellationToken.None);
        var cfTask = SearchCurseForgeAsPageAsync(
            classId, category, query, cfLimit, cfOffset, gameVersion, loaderSlug, sort);

        ModrinthSearchPage? mPage = null;
        ModrinthSearchPage? cPage = null;
        try { mPage = await modrinthTask.ConfigureAwait(false); } catch { }
        try { cPage = await cfTask.ConfigureAwait(false); } catch { }

        if (mPage is null && cPage is null)
            return await _modrinth.SearchAsync(
                projectType, query, pageSize, Math.Max(0, (targetPage - 1) * pageSize),
                gameVersion, loader: loaderSlug, category: categorySlug, sort: sort, ct: CancellationToken.None)
                .ConfigureAwait(false);

        var merged = new List<ModrinthProject>(pageSize);
        if (mPage is not null) merged.AddRange(mPage.Hits);
        if (cPage is not null) merged.AddRange(cPage.Hits);

        if (sort == "downloads")
            merged.Sort((a, b) => b.Downloads.CompareTo(a.Downloads));
        else if (sort == "modified")
            merged.Sort((a, b) => (b.DateModified ?? DateTimeOffset.MinValue).CompareTo(a.DateModified ?? DateTimeOffset.MinValue));

        var total = (mPage?.TotalHits ?? 0) + (cPage?.TotalHits ?? 0);
        return new ModrinthSearchPage(merged, total);
    }

    private static async Task<ModrinthSearchPage> SearchCurseForgeAsPageAsync(
        int classId,
        string projectType,
        string query,
        int limit,
        int offset,
        string? gameVersion,
        string? loader,
        string sort)
    {
        var cf = new NegiCraftLauncher.Core.CurseForge.CurseForgeClient();
        var page = await cf.SearchAsync(classId, query, limit, offset, gameVersion, loader, sort, CancellationToken.None)
            .ConfigureAwait(false);
        var mapped = page.Projects.Select(p => new ModrinthProject(
                $"cf:{p.Id}",
                p.Name,
                p.Summary,
                (int)Math.Min(p.DownloadCount, int.MaxValue),
                projectType,
                p.Author,
                p.IconUrl,
                null,
                p.Categories,
                p.Categories.Take(3).ToList(),
                p.GameVersions,
                0,
                p.DateModified))
            .ToList();
        return new ModrinthSearchPage(mapped, page.TotalCount);
    }

    private async Task RemoveInFlightAsync(
        string flightKey,
        Task<ModrinthSearchPage> task,
        ResTabState tabState,
        string cacheKey,
        int targetPage)
    {
        try
        {
            var result = await task.ConfigureAwait(true);
            if (string.Equals(tabState.CacheKey, cacheKey, StringComparison.Ordinal))
            {
                if (tabState.PageCache.Count >= 24) tabState.PageCache.Clear();
                tabState.PageCache[targetPage] = result;
            }
        }
        catch
        {
            // 调用方会自行处理前台异常，后台预载静默放弃。
        }
        finally
        {
            _inFlightResPages.Remove(flightKey);
        }
    }

    private void ClearDisplayedResources()
    {
        if (FilteredResources.Count > 0) FilteredResources.Clear();
        if (ResourceCardRows.Count > 0) ResourceCardRows.Clear();
        if (ResListEntries.Count > 0) ResListEntries.Clear();
        if (ResGridEntries.Count > 0) ResGridEntries.Clear();
    }

    private void PublishResourceItems(ResTabState tabState, IReadOnlyList<ResourceModel> items)
    {
        var hasPagination = items.Count > 0 && Math.Max(1, (int)Math.Ceiling(tabState.TotalHits / (double)tabState.PageSize)) > 1;
        if (tabState.ViewMode == "grid")
        {
            if (FilteredResources.Count > 0) FilteredResources.Clear();
            if (ResListEntries.Count > 0) ResListEntries.Clear();
            var rows = new List<ResourceCardRow>((items.Count + ResGridColumns - 1) / ResGridColumns);
            var entries = new List<object>(rows.Capacity + 1);
            for (var i = 0; i < items.Count; i += ResGridColumns)
            {
                var a = items[i];
                var b = i + 1 < items.Count ? items[i + 1] : null;
                var c = i + 2 < items.Count ? items[i + 2] : null;
                var row = new ResourceCardRow(a, b, c);
                rows.Add(row);
                entries.Add(row);
            }
            if (hasPagination) entries.Add(PaginationFooterMarker);
            ResourceCardRows.ReplaceAll(rows);
            ResGridEntries.ReplaceAll(entries);
        }
        else
        {
            if (ResourceCardRows.Count > 0) ResourceCardRows.Clear();
            if (ResGridEntries.Count > 0) ResGridEntries.Clear();
            var entries = new List<object>(items.Count + 1);
            for (var i = 0; i < items.Count; i++) entries.Add(items[i]);
            if (hasPagination) entries.Add(PaginationFooterMarker);
            FilteredResources.ReplaceAll(items);
            ResListEntries.ReplaceAll(entries);
            RefreshDownloadInstallStates();
        }
    }

    private void ApplyBuiltResourcePage(ResTabState tabState, string query, string category, int totalHits, List<ResourceModel> items, bool notify = true)
    {
        tabState.TotalHits = totalHits;
        tabState.Loaded = true;
        tabState.LoadFailed = false;
        PublishResourceItems(tabState, items);
        ResourceEmptyText = query.Length == 0
            ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.empty")
            : $"没有和「{query}」匹配的{ResDisplayName(category)}";
        IsLoadingResources = false;
        if (notify) NotifyResListChanged();
    }

    private void ApplyModrinthPage(string category, ResTabState tabState, string query, ModrinthSearchPage page, bool notify = true)
    {
        var categoryIcon = category switch
        {
            "mod" => "dirt",
            "pack" => "grass",
            "shader" => "log",
            _ => "stone",
        };
        var fallbackIcon = BlockAssets.Load(categoryIcon, 64) ?? PixelArt.CreateBlockCube(categoryIcon);

        var items = new List<ResourceModel>(page.Hits.Count);
        foreach (var hit in page.Hits) items.Add(BuildResourceModel(category, hit, fallbackIcon));
        if (tabState.BuiltCache.Count >= 24) tabState.BuiltCache.Clear();
        tabState.BuiltCache[tabState.Page] = (page.TotalHits, items);

        ApplyBuiltResourcePage(tabState, query, category, page.TotalHits, items, notify);
    }

    private void NotifyResListChanged()
    {
        OnPropertyChanged(nameof(HasResources));
        OnPropertyChanged(nameof(IsResListView));
        OnPropertyChanged(nameof(IsResGridView));
        OnPropertyChanged(nameof(IsResListVisible));
        OnPropertyChanged(nameof(IsResEmptyVisible));
        OnPropertyChanged(nameof(IsResLoadFailed));
        OnPropertyChanged(nameof(ResTotalPages));
        OnPropertyChanged(nameof(HasResPagination));
        RebuildResPagination();
    }

    private void StartResPrefetch(string category, ResTabState tabState, string query, string cacheKey, int currentPage)
    {
        _resPrefetchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _resPrefetchCts = cts;
        var ct = cts.Token;

        var totalPages = Math.Max(1, (int)Math.Ceiling(tabState.TotalHits / (double)tabState.PageSize));
        _ = PrefetchLoopAsync(category, tabState, query, cacheKey, currentPage, totalPages, ct);
    }

    private async Task PrefetchLoopAsync(
        string category,
        ResTabState tabState,
        string query,
        string cacheKey,
        int currentPage,
        int totalPages,
        CancellationToken ct)
    {
        try
        {
            for (var step = 1; step <= ResPrefetchAheadPages; step++)
            {
                var nextPage = currentPage + step;
                if (nextPage > totalPages) break;
                if (ct.IsCancellationRequested || !string.Equals(tabState.CacheKey, cacheKey, StringComparison.Ordinal))
                    return;
                if (tabState.PageCache.ContainsKey(nextPage)) continue;

                await FetchResPageSharedAsync(category, tabState, query, nextPage, cacheKey, ct)
                    .ConfigureAwait(true);
            }
        }
        catch
        {
            // 预载仅用于加速换页，失败或取消时静默跳过。
        }
    }

    private static string? LookupLoaderSlug(string category, string loaderLabel)
    {
        if (string.IsNullOrWhiteSpace(loaderLabel) || loaderLabel == "全部") return null;
        if (!ResLoaderChoices.TryGetValue(category, out var list)) return null;
        foreach (var (label, slug) in list)
        {
            if (label == loaderLabel) return string.IsNullOrEmpty(slug) ? null : slug;
        }
        return null;
    }

    private static string? LookupCategorySlug(string category, string typeLabel)
    {
        if (string.IsNullOrWhiteSpace(typeLabel) || typeLabel == "全部") return null;
        if (!ResTypeChoices.TryGetValue(category, out var list)) return null;
        foreach (var (label, slug) in list)
        {
            if (label == typeLabel) return string.IsNullOrEmpty(slug) ? null : slug;
        }
        return null;
    }

    private static ResourceModel BuildResourceModel(string category, ModrinthProject hit, PixelBuffer fallbackIcon)
    {
        var allCats = hit.Categories ?? Array.Empty<string>();
        var dispCats = hit.DisplayCategories is { Count: > 0 } ? hit.DisplayCategories : allCats;
        var loaders = ExtractLoaders(allCats);
        var hash = Math.Abs(StringComparer.Ordinal.GetHashCode(hit.Id));
        var (startHex, endHex) = category == "shader"
            ? ShaderCoverPalettes[hash % ShaderCoverPalettes.Length]
            : PackCoverPalettes[hash % PackCoverPalettes.Length];

        var tags = new List<ResourceTagModel>();
        if (category is "mod" or "pack")
        {
            foreach (var t in dispCats.Select(TranslateCategory).Where(t => !string.IsNullOrEmpty(t)).Distinct(StringComparer.Ordinal).Take(3))
                tags.Add(new ResourceTagModel(t, ""));
        }
        else if (category == "datapack")
        {
            tags.Add(new ResourceTagModel(NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.tab.datapack"), ""));
            foreach (var t in dispCats.Select(TranslateCategory).Where(t => !string.IsNullOrEmpty(t)).Distinct(StringComparer.Ordinal).Take(2))
                tags.Add(new ResourceTagModel(t, ""));
        }
        else if (category == "rp")
        {
            var rpRes = allCats.FirstOrDefault(c => c is "8x-" or "16x" or "32x" or "48x" or "64x" or "128x" or "256x" or "512x+");
            if (!string.IsNullOrEmpty(rpRes))
                tags.Add(new ResourceTagModel(rpRes == "8x-" ? "8x" : rpRes, ""));
            foreach (var t in dispCats.Select(TranslateCategory).Where(t => !string.IsNullOrEmpty(t)).Distinct(StringComparer.Ordinal).Take(2))
                tags.Add(new ResourceTagModel(t, ""));
        }
        else if (category == "shader")
        {
            foreach (var t in dispCats.Select(TranslateCategory).Where(t => !string.IsNullOrEmpty(t)).Distinct(StringComparer.Ordinal).Take(3))
                tags.Add(new ResourceTagModel(t, ""));
        }

        var mcVer = hit.Versions?.LastOrDefault(v => v.StartsWith("1.", StringComparison.Ordinal) || v.StartsWith("26.", StringComparison.Ordinal))
                    ?? hit.Versions?.LastOrDefault()
                    ?? "";

        var resolution = allCats.FirstOrDefault(c => c is "8x-" or "16x" or "32x" or "48x" or "64x" or "128x" or "256x" or "512x+")
                         ?? "";
        if (resolution == "8x-") resolution = "8x";

        var shaderCompat = new List<string>();
        if (allCats.Any(c => c.Equals("iris", StringComparison.OrdinalIgnoreCase))) shaderCompat.Add("Iris");
        if (allCats.Any(c => c.Equals("optifine", StringComparison.OrdinalIgnoreCase))) shaderCompat.Add("OptiFine");
        var compatBadge = shaderCompat.Count > 0 ? string.Join(" · ", shaderCompat) : "Iris · OptiFine";

        var (loadLevel, loadLabel) = allCats switch
        {
            _ when allCats.Contains("high") || allCats.Contains("screenshot") => (3, NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.shader.high")),
            _ when allCats.Contains("potato") || allCats.Contains("low") => (1, NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.shader.low")),
            _ => (2, NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.shader.medium")),
        };

        var cleanTitle = hit.Title.Trim();
        var initial = cleanTitle.Length > 0 ? char.ToUpperInvariant(cleanTitle[0]).ToString() : "?";

        return new ResourceModel
        {
            Name = hit.Title,
            Desc = hit.Description,
            Stat = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.downloadsFmt"), FormatCount(hit.Downloads)),
            DownloadsShortText = FormatShortDownloads(hit.Downloads),
            ModifiedDateText = hit.DateModified?.ToLocalTime().ToString("yyyy-MM-dd") ?? "",
            Category = category,
            Source = hit.Id.StartsWith("cf:", StringComparison.Ordinal) ? "CurseForge" : "Modrinth",
            ProjectId = hit.Id,
            Author = string.IsNullOrWhiteSpace(hit.Author) ? "Modrinth" : hit.Author,
            IconUrl = hit.IconUrl,
            CoverUrl = hit.CoverUrl ?? hit.IconUrl,
            CoverStartHex = startHex,
            CoverEndHex = endHex,
            PrimaryLoader = loaders.FirstOrDefault() ?? "",
            McVersionBadge = mcVer,
            ResolutionBadge = resolution,
            CompatBadge = compatBadge,
            LoadLevel = loadLevel,
            LoadLabel = loadLabel,
            Initial = initial,
            Tags = tags,
            IconBitmap = fallbackIcon,
        };
    }

    private static List<string> ExtractLoaders(IReadOnlyList<string> categories)
    {
        var list = new List<string>();
        foreach (var c in categories)
        {
            var label = c.ToLowerInvariant() switch
            {
                "fabric" => "Fabric",
                "neoforge" => "NeoForge",
                "forge" => "Forge",
                "quilt" => "Quilt",
                _ => null,
            };
            if (label is not null && !list.Contains(label)) list.Add(label);
        }
        return list;
    }

    private static string TranslateCategory(string slug)
    {
        var raw = slug.Trim().ToLowerInvariant();
        var mapped = raw switch
        {
            "api and library" or "library" or "libraries" => "library",
            "utility & qol" or "server utility" or "map and information" or "player transport"
                or "storage" or "twitch integration" or "performance" or "bug fixes" =>
                raw == "performance" ? "optimization" : "utility",
            "cosmetic" or "decoration" or "miscellaneous" => "decoration",
            "world gen" or "biomes" or "structures" or "dimensions" or "ores and resources" => "worldgen",
            "adventure and rpg" or "combat / pvp" or "exploration" or "quests" or "hardcore" => "adventure",
            "armor, weapons, and tools" or "equipment" => "equipment",
            "vanilla+" or "vanilla-like" => "vanilla-like",
            "photo realistic" or "realistic" => "realistic",
            "magic" => "magic",
            "food" => "food",
            "technology" or "applied energistics 2" or "create" or "energy" or "automation" => "technology",
            "sci-fi" or "fantasy" => "fantasy",
            "lightweight" => "lightweight",
            "multiplayer" or "challenging" => "challenging",
            "gui" or "hud" or "fonts" => "gui",
            "simplistic" => "simplistic",
            "traditional" => "vanilla-like",
            "cartoon" or "themed" => "cartoon",
            "tweaks" => "tweaks",
            "game mechanics" or "game-mechanics" or "redstone" => "game-mechanics",
            "mobs" or "entities" => "entities",
            _ => raw,
        };
        var key = $"download.type.{mapped}";
        var localized = NegiCraftLauncher.Core.Localization.Loc.Current.Get(key);
        return localized == key ? "" : localized;
    }

    private static string FormatShortDownloads(int downloads) => downloads switch
    {
        >= 1_000_000 => $"{downloads / 1_000_000.0:0.#}M",
        >= 1_000 => $"{downloads / 1_000.0:0}K",
        _ => downloads.ToString(),
    };

    /// <summary>Only mods care which loader the instance uses; packs and shaders do not.</summary>
    private static string? LoaderFacet(string? loader)
    {
        if (string.IsNullOrWhiteSpace(loader)) return null;
        var lower = loader.ToLowerInvariant();
        if (lower.Contains("neoforge", StringComparison.Ordinal)) return "neoforge";
        if (lower.Contains("fabric", StringComparison.Ordinal)) return "fabric";
        if (lower.Contains("quilt", StringComparison.Ordinal)) return "quilt";
        if (lower.Contains("forge", StringComparison.Ordinal)) return "forge";
        return null;
    }

    private static string FormatCount(int downloads) =>
        string.Equals(NegiCraftLauncher.Core.Localization.Loc.Current.CurrentCulture, NegiCraftLauncher.Core.Localization.Loc.EnUs, StringComparison.Ordinal)
            ? FormatShortDownloads(downloads)
            : downloads switch
            {
                >= 100_000_000 => $"{downloads / 100_000_000.0:0.#}亿",
                >= 10_000 => $"{downloads / 10_000.0:0.#}万",
                _ => downloads.ToString(),
            };

    [RelayCommand]
    private async Task InstallResourceAsync(ResourceModel resource)
    {
        if (resource.Category == "game")
        {
            await InstallVersionAsync(resource);
        }
        else
        {
            await InstallModrinthAsync(resource);
        }
    }

    private async Task InstallVersionAsync(ResourceModel resource)
    {
        var versionId = resource.VersionId!;

        var name = await ShowDialogAsync("新建实例", $"将安装 Minecraft {versionId}。", "实例名称", versionId, "安装");
        if (name is null) return;

        var task = BeginTask($"安装 {versionId}");
        task.RetryPayloadJson = SerializeRetrySpec(new DownloadRetrySpec
        {
            Kind = "version",
            VersionId = versionId,
            InstanceName = name,
        });
        task.Retry = ct => RunVersionInstallAsync(resource, name, task, ct);
        await RunVersionInstallAsync(resource, name, task, task.Cts!.Token);
    }

    private async Task RunVersionInstallAsync(ResourceModel resource, string name, DownloadTaskModel task, CancellationToken ct)
    {
        var versionId = resource.VersionId!;

        resource.IsActionEnabled = false;
        resource.ActionText = "安装中";

        try
        {
            var instance = await _launcher.CreateInstanceAsync(versionId, name, Track(task), ct);

            FinishTask(task, NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done"));
            resource.ActionText = "已安装";
            _launcher.SelectInstance(instance);
            RefreshInstances();
            ShowBanner($"「{instance.DisplayName}」已经可以启动了。");
        }
        catch (Exception ex)
        {
            EndTask(task, ex);
            resource.ActionText = "重试";
            resource.IsActionEnabled = true;
            if (task.TaskState != "paused") ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.installVersionFailed"), versionId, ex.Message));
        }
    }

    private async Task InstallModrinthAsync(ResourceModel resource)
    {
        if (CurrentInstance is null)
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.pickInstanceFirst"));
            return;
        }

        var task = BeginTask($"下载 {resource.Name}");
        task.RetryPayloadJson = SerializeRetrySpec(new DownloadRetrySpec
        {
            Kind = "quick_modrinth",
            ProjectId = resource.ProjectId,
            Title = resource.Name,
            Category = resource.Category,
        });
        task.Retry = ct => RunModrinthInstallAsync(resource, task, ct);
        await RunModrinthInstallAsync(resource, task, task.Cts!.Token);
    }

    private async Task RunModrinthInstallAsync(ResourceModel resource, DownloadTaskModel task, CancellationToken ct)
    {
        if (resource.ProjectId is not { } projectId) return;

        if (CurrentInstance is not { } instance)
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.pickInstanceFirst"));
            return;
        }

        resource.IsActionEnabled = false;
        resource.ActionText = "下载中";

        try
        {
            var source = await ResolveSourceWithHintAsync(ct);
            var loader = resource.Category == "mod" ? LoaderFacet(instance.Source.Loader) : null;
            var version = await _modrinth.FindVersionAsync(projectId, instance.Source.VersionId, loader, ct);

            if (version is null)
            {
                throw new InvalidOperationException($"没有适配 {instance.Source.VersionId} 的文件");
            }

            var gameDirectory = _launcher.Instances.GameDirectoryFor(instance.Source);
            await _modrinthInstaller.InstallAsync(version, gameDirectory, resource.Category, source,
                new CallbackProgress<DownloadProgress>(p => AppDispatcher.Current.Post(() =>
                {
                    if (task.IsFinished) return;
                    task.Status = "下载中";
                    task.Progress = Math.Clamp(p.Percent * 100, 0, 100);
                    task.PercentText = $"{(int)task.Progress}%";
                    task.SpeedText = FormatSpeed(p.BytesPerSecond);
                    task.EtaText = FormatEta(p.EstimatedSecondsRemaining);
                    task.Detail = p.CurrentItem ?? "";
                    task.RecordStep("下载中", p.CurrentItem, p.Percent);
                })), ct);

            if (resource.Category == "shader")
                RecordShaderPackMeta(Path.GetFileName(version.SafeFileName), resource.IconUrl, projectId);

            FinishTask(task, NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done"));
            resource.ActionText = "已安装";
            ShowBanner($"「{resource.Name}」已放进 {instance.Name} 的{CategoryName(resource.Category)}。");

            if (resource.Category == "mod" && instance.Source.Loader == "原版")
            {
                ShowBanner("这个实例没有安装 Mod 加载器，Mod 不会生效。");
            }
        }
        catch (Exception ex)
        {
            EndTask(task, ex);
            resource.ActionText = "重试";
            resource.IsActionEnabled = true;
            if (task.TaskState != "paused")
            {
                AppendInstallLog($"下载资源 {resource.Name}", ex);
                ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.downloadFailed"), ex.Message));
            }
        }
    }

    private static string ResDisplayName(string category) => category switch
    {
        "mod" => "模组",
        "pack" => "整合包",
        "rp" => "资源包",
        "shader" => "光影",
        "datapack" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.tab.datapack"),
        _ => "资源",
    };

    private static string CategoryName(string category) => category switch
    {
        "mod" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.category.modsFolder"),
        "rp" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.category.rpFolder"),
        "shader" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.category.shaderFolder"),
        "datapack" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.category.datapackFolder"),
        _ => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.category.gameDir"),
    };

}
