using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NegiCraftLauncher.Core;
using NegiCraftLauncher.Core.Instances;
using NegiCraftLauncher.Core.Launch;
using NegiCraftLauncher.Core.Localization;
using NegiCraftLauncher.Core.Modpacks;
using NegiCraftLauncher.Core.Modrinth;
using NegiCraftLauncher.Core.Multiplayer;
using NegiCraftLauncher.Core.Net;
using NegiCraftLauncher.Core.Versions;
using NegiCraftLauncher.Raster;

namespace NegiCraftLauncher.ViewModels;

public partial class MainWindowViewModel
{
    // ---- 自动存档备份设置 ----

    [ObservableProperty]
    private bool _autoBackupWorldsOnLaunch;

    [ObservableProperty]
    private bool _autoBackupWorldsOnExit;

    [ObservableProperty]
    private int _autoBackupMaxCount = 5;

    [ObservableProperty]
    private int _autoBackupMaxSizeMb = 1024;

    partial void OnAutoBackupWorldsOnLaunchChanged(bool value) => PersistSettings();
    partial void OnAutoBackupWorldsOnExitChanged(bool value) => PersistSettings();
    partial void OnAutoBackupMaxCountChanged(int value) => PersistSettings();
    partial void OnAutoBackupMaxSizeMbChanged(int value) => PersistSettings();

    // ---- 桌面快捷方式 & CLI --launch <instanceId> ----

    public event Action<InstanceModel>? CreateShortcutRequested;

    private string? _pendingQuickPlayServer;

    [RelayCommand]
    private void CreateInstanceShortcut(InstanceModel? instance)
    {
        var target = instance ?? EditingInstance ?? CurrentInstance;
        if (target is null) return;
        CreateShortcutRequested?.Invoke(target);
    }

    [RelayCommand]
    private async Task CloneInstanceAsync(InstanceModel? instance)
    {
        var target = instance ?? EditingInstance ?? CurrentInstance;
        if (target is null) return;

        var l = Loc.Current;
        var gameDir = _launcher.Instances.GameDirectoryFor(target.Source);
        var savesDir = Path.Combine(gameDir, "saves");
        var hasSaves = target.Source.Isolated && Directory.Exists(savesDir) && Directory.EnumerateFileSystemEntries(savesDir).Any();

        var defaultName = $"{target.Name} - {l.Get("instances.clone.defaultSuffix")}";
        var entered = await ShowDialogAsync(
            l.Get("instances.clone.title"),
            hasSaves ? l.Get("instances.clone.msgWithSaves") : l.Get("instances.clone.msg"),
            l.Get("instances.clone.placeholder"),
            defaultName,
            hasSaves ? l.Get("instances.clone.confirm") : l.Get("instances.menu.clone"));
        if (entered is null) return;

        var newName = string.IsNullOrWhiteSpace(entered) ? defaultName : entered.Trim();
        var includeSaves = false;
        if (hasSaves)
        {
            var copyChoice = await ShowDialogAsync(
                l.Get("instances.clone.includeSavesTitle"),
                string.Format(l.Get("instances.clone.includeSavesMsg"), target.Name),
                null,
                null,
                l.Get("instances.clone.copyAll"),
                l.Get("instances.clone.skipSaves"));
            includeSaves = copyChoice is not null;
        }

        try
        {
            var cloned = await Task.Run(() => _launcher.Instances.Clone(target.Source, newName, includeSaves));
            RefreshInstances();
            ShowBanner(string.Format(l.Get("instances.clone.done"), cloned.DisplayName));
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(l.Get("instances.clone.failed"), ex.Message));
        }
    }

    public async Task LaunchInstanceByIdAsync(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return;
        var target = Instances.FirstOrDefault(i =>
                         string.Equals(i.Source.Id, instanceId, StringComparison.OrdinalIgnoreCase))
                     ?? Instances.FirstOrDefault(i =>
                         string.Equals(i.Name, instanceId, StringComparison.OrdinalIgnoreCase));

        if (target is null)
        {
            ShowBanner(string.Format(Loc.Current.Get("cli.launch.notFound"), instanceId));
            return;
        }

        CurrentInstance = target;
        await LaunchInstanceAsync(target);
    }

    // ---- 模组自动分类与二分法排错 ----

    [ObservableProperty]
    private string _modCategoryFilter = "all";

    partial void OnModCategoryFilterChanged(string value) => ApplyModFilter();

    [RelayCommand]
    private void SetModCategoryFilter(string? key)
    {
        ModCategoryFilter = string.IsNullOrWhiteSpace(key) ? "all" : key;
    }

    private readonly BinarySearchTroubleshooter _binarySearch = new();

    [ObservableProperty]
    private bool _isModBinarySearchActive;

    [ObservableProperty]
    private bool _modBinarySearchHasCulprit;

    [ObservableProperty]
    private string _modBinarySearchStatusText = "";

    [ObservableProperty]
    private string _modBinarySearchCulpritText = "";

    [RelayCommand]
    private void StartModBinarySearch()
    {
        if (EditingInstance is null) return;
        var modsDir = EditingModsDirectory;
        var disabled = _binarySearch.Start(modsDir);
        SyncBinarySearchState();

        if (_binarySearch.Status == BinarySearchStatus.NoSuspects)
        {
            ShowBanner(Loc.Current.Get("bs.noSuspects"));
            return;
        }

        if (_binarySearch.Status == BinarySearchStatus.Found)
        {
            ShowBanner(string.Format(Loc.Current.Get("bs.found"), _binarySearch.CulpritBaseName ?? "?"));
        }
        else
        {
            ShowBanner(string.Format(Loc.Current.Get("bs.started"), _binarySearch.Round, disabled, _binarySearch.SuspectCount));
        }

        RefreshEditingMods();
    }

    [RelayCommand]
    private void BinarySearchMarkCrashed()
    {
        if (EditingInstance is null) return;
        _binarySearch.MarkCrashed(EditingModsDirectory);
        SyncBinarySearchState();
        RefreshEditingMods();
    }

    [RelayCommand]
    private void BinarySearchMarkSucceeded()
    {
        if (EditingInstance is null) return;
        _binarySearch.MarkSucceeded(EditingModsDirectory);
        SyncBinarySearchState();
        RefreshEditingMods();
    }

    [RelayCommand]
    private void RestoreModBinarySearch()
    {
        if (EditingInstance is null) return;
        var restored = _binarySearch.RestoreAll(EditingModsDirectory, keepCulpritDisabled: false);
        SyncBinarySearchState();
        RefreshEditingMods();
        ShowBanner(string.Format(Loc.Current.Get("bs.restored"), restored));
    }

    [RelayCommand]
    private void RestoreExceptCulprit()
    {
        if (EditingInstance is null) return;
        var culprit = _binarySearch.CulpritBaseName ?? "?";
        _binarySearch.RestoreAll(EditingModsDirectory, keepCulpritDisabled: true);
        IsModBinarySearchActive = false;
        ModBinarySearchHasCulprit = false;
        ModBinarySearchCulpritText = "";
        ModBinarySearchStatusText = "";
        RefreshEditingMods();
        ShowBanner(string.Format(Loc.Current.Get("bs.keptDisabled"), culprit));
    }

    private void SyncBinarySearchState()
    {
        IsModBinarySearchActive = _binarySearch.Status is BinarySearchStatus.Testing or BinarySearchStatus.Found;
        ModBinarySearchHasCulprit = _binarySearch.Status == BinarySearchStatus.Found && !string.IsNullOrEmpty(_binarySearch.CulpritBaseName);
        ModBinarySearchCulpritText = ModBinarySearchHasCulprit
            ? string.Format(Loc.Current.Get("bs.found"), _binarySearch.CulpritBaseName!)
            : "";

        ModBinarySearchStatusText = _binarySearch.Status switch
        {
            BinarySearchStatus.Testing => string.Format(
                Loc.Current.Get("bs.roundFmt"),
                _binarySearch.Round,
                _binarySearch.ActiveInCurrentRound.Count,
                _binarySearch.DisabledInCurrentRound.Count,
                _binarySearch.EstimatedStepsLeft),
            BinarySearchStatus.Found => ModBinarySearchCulpritText,
            _ => "",
        };
    }

    // ---- 存档备份与种子复制 ----

    [RelayCommand]
    private async Task BackupWorldAsync(WorldItemModel? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.FolderPath)) return;
        try
        {
            var backupDir = WorldBackupManager.BackupsDirectory(EditingGameDirectory);
            var archive = await WorldManager.BackupWorldAsync(item.FolderPath, backupDir);
            var maxBytes = AutoBackupMaxSizeMb > 0 ? AutoBackupMaxSizeMb * 1024L * 1024L : 0;
            WorldBackupManager.PruneBackups(backupDir, AutoBackupMaxCount, maxBytes);
            ShowBanner(string.Format(Loc.Current.Get("world.backup.done"), Path.GetFileName(archive)));
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(Loc.Current.Get("world.backup.failed"), ex.Message));
        }
    }

    [ObservableProperty]
    private bool _isWorldDetailOpen;

    [ObservableProperty]
    private WorldItemModel? _selectedWorldDetail;

    [RelayCommand]
    private void OpenWorldDetail(WorldItemModel? item)
    {
        if (item is null) return;
        SelectedWorldDetail = item;
        IsWorldDetailOpen = true;
    }

    [RelayCommand]
    private void CloseWorldDetail() => IsWorldDetailOpen = false;

    // ---- 命令面板（Ctrl+K） ----

    public sealed record CommandPaletteItem(
        string Title,
        string Subtitle,
        string Badge,
        string IconKind,
        PixelBuffer? IconBitmap,
        Action Execute)
    {
        public bool HasIconBitmap => IconBitmap is not null;
    }

    public ObservableCollection<CommandPaletteItem> CommandPaletteItems { get; } = new();

    [ObservableProperty]
    private bool _isCommandPaletteOpen;

    [ObservableProperty]
    private string _commandPaletteQuery = "";

    [ObservableProperty]
    private CommandPaletteItem? _selectedCommandPaletteItem;

    public bool HasCommandPaletteItems => CommandPaletteItems.Count > 0;

    partial void OnCommandPaletteQueryChanged(string value) => RebuildCommandPalette();

    [RelayCommand]
    private void OpenCommandPalette()
    {
        CommandPaletteQuery = "";
        RebuildCommandPalette();
        IsCommandPaletteOpen = true;
    }

    [RelayCommand]
    private void CloseCommandPalette() => IsCommandPaletteOpen = false;

    [RelayCommand]
    private void ExecuteCommandPaletteItem(CommandPaletteItem? item)
    {
        var target = item ?? SelectedCommandPaletteItem ?? CommandPaletteItems.FirstOrDefault();
        if (target is null) return;
        IsCommandPaletteOpen = false;
        target.Execute();
    }

    [RelayCommand]
    private void MoveCommandPaletteSelection(int delta)
    {
        if (CommandPaletteItems.Count == 0) return;
        var idx = SelectedCommandPaletteItem is null ? -1 : CommandPaletteItems.IndexOf(SelectedCommandPaletteItem);
        var next = idx < 0 ? 0 : Math.Clamp(idx + delta, 0, CommandPaletteItems.Count - 1);
        SelectedCommandPaletteItem = CommandPaletteItems[next];
    }

    private void RebuildCommandPalette()
    {
        var q = CommandPaletteQuery.Trim();
        var l = Loc.Current;
        var all = new List<CommandPaletteItem>();

        foreach (var inst in Instances)
        {
            var captured = inst;
            var subtitle = string.IsNullOrEmpty(inst.GroupTag) ? inst.MetaText : $"{inst.GroupTag} · {inst.MetaText}";
            all.Add(new CommandPaletteItem(
                inst.Name,
                subtitle,
                l.Get("cmdPalette.badge.launch"),
                "CubeOutline",
                inst.IconBitmap,
                () => _ = LaunchInstanceAsync(captured)));
        }

        if (Folders.Count > 1)
        {
            foreach (var folder in Folders)
            {
                var path = folder.Path;
                all.Add(new CommandPaletteItem(
                    folder.Name,
                    path,
                    l.Get("cmdPalette.badge.folder"),
                    "FolderOutline",
                    null,
                    () => SetDefaultFolder(path)));
            }
        }

        var pages = new (string Id, string Label, string Icon)[]
        {
            ("home", l.Get("nav.home"), "HomeOutline"),
            ("instances", l.Get("instances.title"), "ViewGridOutline"),
            ("download", l.Get("nav.download"), "DownloadOutline"),
            ("multiplayer", l.Get("nav.multiplayer"), "AccountGroupOutline"),
            ("settings", l.Get("nav.settings"), "CogOutline"),
        };
        foreach (var (id, label, icon) in pages)
        {
            var pageId = id;
            all.Add(new CommandPaletteItem(label, "", l.Get("cmdPalette.badge.page"), icon, null, () => Go(pageId)));
        }

        var tabs = new[] { "常规", "游戏", "Java", "下载", "外观", "桌宠", "日志", "关于" };
        foreach (var tab in tabs)
        {
            var tabName = tab;
            all.Add(new CommandPaletteItem(
                $"{l.Get("nav.settings")} · {tabName}",
                "",
                l.Get("cmdPalette.badge.setting"),
                "Tune",
                null,
                () => { CurrentSettingsTab = tabName; Go("settings"); }));
        }

        var filtered = q.Length == 0
            ? all.Take(16).ToList()
            : all.Where(i =>
                    i.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || i.Subtitle.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || i.Badge.Contains(q, StringComparison.OrdinalIgnoreCase))
                .Take(20)
                .ToList();

        if (q.Length > 0)
        {
            var searchText = q;
            filtered.Add(new CommandPaletteItem(
                string.Format(l.Get("cmdPalette.searchDownload"), searchText),
                l.Get("nav.download"),
                l.Get("cmdPalette.badge.search"),
                "Magnify",
                null,
                () => { ResourceSearch = searchText; Go("download"); SearchResources(); }));
        }

        CommandPaletteItems.Clear();
        foreach (var item in filtered) CommandPaletteItems.Add(item);
        SelectedCommandPaletteItem = CommandPaletteItems.FirstOrDefault();
        OnPropertyChanged(nameof(HasCommandPaletteItems));
    }

    // ---- 跨实例导入常用配置 ----

    public ObservableCollection<InstanceModel> ImportConfigSources { get; } = new();

    [ObservableProperty]
    private bool _isImportConfigModalOpen;

    [ObservableProperty]
    private InstanceModel? _selectedImportConfigSource;

    [ObservableProperty]
    private bool _importOptOptionsTxt = true;

    [ObservableProperty]
    private bool _importOptKeybindsOnly = true;

    [ObservableProperty]
    private bool _importOptServersDat = true;

    [ObservableProperty]
    private bool _importOptOverwrite;

    public bool HasImportConfigSources => ImportConfigSources.Count > 0;

    [RelayCommand]
    private void OpenImportConfig()
    {
        if (EditingInstance is null) return;
        ImportConfigSources.Clear();
        foreach (var inst in Instances)
        {
            if (string.Equals(inst.Source.Id, EditingInstance.Source.Id, StringComparison.OrdinalIgnoreCase))
                continue;
            ImportConfigSources.Add(inst);
        }
        SelectedImportConfigSource = ImportConfigSources.FirstOrDefault();
        OnPropertyChanged(nameof(HasImportConfigSources));
        IsImportConfigModalOpen = true;
    }

    [RelayCommand]
    private void CloseImportConfig() => IsImportConfigModalOpen = false;

    [RelayCommand]
    private void ApplyImportConfig()
    {
        if (EditingInstance is null || SelectedImportConfigSource is null) return;
        var l = Loc.Current;
        if (!ImportOptOptionsTxt && !ImportOptServersDat)
        {
            ShowBanner(l.Get("importConfig.nothingSelected"));
            return;
        }
        try
        {
            var srcDir = _launcher.Instances.GameDirectoryFor(SelectedImportConfigSource.Source);
            var dstDir = EditingGameDirectory;
            var res = InstanceConfigImporter.Import(
                srcDir,
                dstDir,
                new ImportConfigOptions(ImportOptOptionsTxt, ImportOptKeybindsOnly, ImportOptServersDat, ImportOptOverwrite));
            IsImportConfigModalOpen = false;
            ShowBanner(string.Format(
                l.Get("importConfig.done"),
                res.CopiedOptions ? 1 : 0,
                res.KeybindsMerged,
                res.CopiedServers ? 1 : 0,
                res.SkippedCount));
            if (res.CopiedServers) RefreshEditingServers();
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(l.Get("importConfig.failed"), ex.Message));
        }
    }

    // ---- 一键打包备份整个实例 ----

    [RelayCommand]
    private async Task BackupInstanceAsync(InstanceModel? target)
    {
        var inst = target ?? EditingInstance;
        if (inst is null) return;
        var l = Loc.Current;
        var answer = await ShowDialogAsync(
            l.Get("instBackup.title"),
            string.Format(l.Get("instBackup.msg"), inst.Name),
            null, null,
            l.Get("instBackup.withSaves"),
            l.Get("common.cancel"));
        if (answer is null) return;
        var includeSaves = true;
        await RunInstanceBackupCoreAsync(inst, includeSaves);
    }

    [RelayCommand]
    private async Task BackupInstanceWithoutSavesAsync(InstanceModel? target)
    {
        var inst = target ?? EditingInstance;
        if (inst is null) return;
        await RunInstanceBackupCoreAsync(inst, includeSaves: false);
    }

    private async Task RunInstanceBackupCoreAsync(InstanceModel inst, bool includeSaves)
    {
        var l = Loc.Current;
        ShowBanner(string.Format(l.Get("instBackup.running"), inst.Name));
        try
        {
            var gameDir = _launcher.Instances.GameDirectoryFor(inst.Source);
            var archive = await InstanceBackupManager.BackupInstanceAsync(
                gameDir,
                inst.Name,
                InstanceBackupManager.BackupsDirectory,
                includeSaves);
            ShowBanner(string.Format(l.Get("instBackup.done"), Path.GetFileName(archive)));
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(l.Get("instBackup.failed"), ex.Message));
        }
    }

    [RelayCommand]
    private void CopyWorldPath(WorldItemModel? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.FolderPath)) return;
        CopyTextRequested?.Invoke(item.FolderPath);
        ShowBanner(string.Format(Loc.Current.Get("worldDetail.pathCopied"), item.FolderPath));
    }

    [RelayCommand]
    private void CopyWorldSeed(WorldItemModel? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.SeedText)) return;
        CopyTextRequested?.Invoke(item.SeedText);
        ShowBanner(string.Format(Loc.Current.Get("world.seedCopied"), item.SeedText));
    }

    [RelayCommand]
    private void DuplicateWorld(WorldItemModel? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.FolderPath)) return;
        var l = Loc.Current;
        try
        {
            var dest = WorldManager.DuplicateWorld(item.FolderPath, l.Get("world.copySuffix"));
            RefreshEditingWorlds();
            ShowBanner(string.Format(l.Get("world.duplicated"), Path.GetFileName(dest)));
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(l.Get("world.duplicateFailed"), ex.Message));
        }
    }

    [RelayCommand]
    private Task ResetWorldNetherAsync(WorldItemModel? item) => ResetWorldDimensionAsync(item, "DIM-1", "world.nether");

    [RelayCommand]
    private Task ResetWorldEndAsync(WorldItemModel? item) => ResetWorldDimensionAsync(item, "DIM1", "world.end");

    private async Task ResetWorldDimensionAsync(WorldItemModel? item, string dimFolder, string labelKey)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.FolderPath)) return;
        var l = Loc.Current;
        var label = l.Get(labelKey);
        var target = Path.Combine(item.FolderPath, dimFolder);
        if (!Directory.Exists(target))
        {
            ShowBanner(string.Format(l.Get("world.dimMissing"), label));
            return;
        }
        var ok = await ShowDialogAsync(
            string.Format(l.Get("world.resetDim.title"), label),
            string.Format(l.Get("world.resetDim.msg"), item.Name, label, dimFolder),
            null, null,
            l.Get("world.resetDim.confirm"),
            l.Get("common.cancel"),
            isDanger: true);
        if (ok is null) return;
        try
        {
            if (WorldManager.ResetDimension(item.FolderPath, dimFolder))
                ShowBanner(string.Format(l.Get("world.resetDim.done"), label));
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(l.Get("world.resetDim.failed"), ex.Message));
        }
    }

    [RelayCommand]
    private void OpenModOnModrinth(ModItemModel? item)
    {
        var query = item?.DisplayName;
        if (string.IsNullOrWhiteSpace(query)) return;
        var url = $"https://modrinth.com/mods?q={Uri.EscapeDataString(query.Trim())}";
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowBanner(ex.Message);
        }
    }

    [RelayCommand]
    private void OpenWorldBackups()
    {
        if (EditingInstance is null) return;
        var dir = WorldBackupManager.BackupsDirectory(EditingGameDirectory);
        try
        {
            Directory.CreateDirectory(dir);
            OpenFolder(dir);
        }
        catch { }
    }

    // ---- 世界数据包管理 ----

    public event Action<string>? RequestImportDatapack;
    public event Action<InstanceModel>? RequestUpgradeModpack;

    public ObservableCollection<WorldDatapackItemModel> EditingWorldDatapacks { get; } = new();

    [ObservableProperty]
    private bool _isDatapacksModalOpen;

    [ObservableProperty]
    private string _selectedDatapackWorldName = "";

    [ObservableProperty]
    private string _selectedDatapackWorldFolder = "";

    public bool HasEditingWorldDatapacks => EditingWorldDatapacks.Count > 0;

    [RelayCommand]
    private void OpenWorldDatapacks(WorldItemModel? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.FolderPath)) return;
        SelectedDatapackWorldName = item.Name;
        SelectedDatapackWorldFolder = item.FolderPath;
        RefreshWorldDatapacks();
        IsDatapacksModalOpen = true;
    }

    [RelayCommand]
    private void CloseWorldDatapacks() => IsDatapacksModalOpen = false;

    [RelayCommand]
    private void TriggerImportDatapack()
    {
        if (string.IsNullOrWhiteSpace(SelectedDatapackWorldFolder)) return;
        RequestImportDatapack?.Invoke(SelectedDatapackWorldFolder);
    }

    public void ImportWorldDatapackFile(string worldFolder, string zipPath)
    {
        try
        {
            var dest = WorldDatapackManager.ImportZip(worldFolder, zipPath);
            RefreshWorldDatapacks();
            ShowBanner(string.Format(Loc.Current.Get("world.datapacks.imported"), Path.GetFileName(dest)));
        }
        catch (Exception ex)
        {
            ShowBanner(ex.Message);
        }
    }

    [RelayCommand]
    private void OpenWorldDatapacksFolder()
    {
        if (string.IsNullOrWhiteSpace(SelectedDatapackWorldFolder)) return;
        var dir = WorldDatapackManager.DatapacksDirectory(SelectedDatapackWorldFolder);
        try
        {
            Directory.CreateDirectory(dir);
            OpenFolder(dir);
        }
        catch { }
    }

    [RelayCommand]
    private void ToggleWorldDatapack(WorldDatapackItemModel? item)
    {
        if (item is null) return;
        var targetEnabled = !item.IsEnabled;
        if (WorldDatapackManager.SetEnabled(item.Entry, targetEnabled, out var updatedPath))
        {
            item.UpdateLocation(updatedPath, targetEnabled);
            return;
        }
        ShowBanner(Loc.Current.Get("world.datapacks.toggleFailed"));
    }

    [RelayCommand]
    private async Task DeleteWorldDatapackAsync(WorldDatapackItemModel? item)
    {
        if (item is null) return;
        var l = Loc.Current;
        var ok = await ShowDialogAsync(
            l.Get("dialog.deleteDatapack"),
            string.Format(l.Get("dialog.deleteDatapackMsg"), item.FileName),
            null, null,
            l.Get("common.delete"));
        if (ok is null) return;
        if (!WorldDatapackManager.Delete(item.Entry)) return;
        EditingWorldDatapacks.Remove(item);
        OnPropertyChanged(nameof(HasEditingWorldDatapacks));
        ShowBanner(string.Format(l.Get("world.datapacks.deleted"), item.FileName));
    }

    private void RefreshWorldDatapacks()
    {
        EditingWorldDatapacks.Clear();
        if (!string.IsNullOrWhiteSpace(SelectedDatapackWorldFolder))
        {
            foreach (var dp in WorldDatapackManager.ListDatapacks(SelectedDatapackWorldFolder))
            {
                EditingWorldDatapacks.Add(new WorldDatapackItemModel(dp));
            }
        }
        OnPropertyChanged(nameof(HasEditingWorldDatapacks));
    }

    // ---- 整合包安全升级（保留存档、配置与自装模组） ----

    private static readonly string[] UpgradeProtectedTopEntries =
    {
        "saves",
        "options.txt",
        "servers.dat",
        "screenshots",
        "resourcepacks",
        "shaderpacks",
        "backups",
    };

    [ObservableProperty]
    private bool _isUpgradePackMenuOpen;

    public bool IsEditingInstanceFromDownloadPack =>
        EditingInstance is { } inst &&
        !string.IsNullOrWhiteSpace(inst.Source.ModpackProjectId) &&
        (string.Equals(inst.Source.ModpackSource, "modrinth", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(inst.Source.ModpackSource, "curseforge", StringComparison.OrdinalIgnoreCase));

    public string EditingInstanceModpackSourceLabel =>
        EditingInstance?.Source.ModpackSource?.Trim().ToLowerInvariant() switch
        {
            "curseforge" => "CurseForge",
            "modrinth" => "Modrinth",
            _ => "",
        };

    public string UpgradePackOnlineDesc =>
        string.Format(Loc.Current.Get("instManage.upgradePack.fromOnlineDesc"), EditingInstanceModpackSourceLabel);

    [RelayCommand]
    private void UpgradeEditingInstanceModpack()
    {
        if (EditingInstance is not { } instance) return;

        if (IsEditingInstanceFromDownloadPack)
        {
            OnPropertyChanged(nameof(EditingInstanceModpackSourceLabel));
            OnPropertyChanged(nameof(UpgradePackOnlineDesc));
            IsUpgradePackMenuOpen = !IsUpgradePackMenuOpen;
            return;
        }

        RequestUpgradeModpack?.Invoke(instance);
    }

    [RelayCommand]
    private async Task UpgradeEditingInstanceFromOnlineAsync()
    {
        IsUpgradePackMenuOpen = false;
        if (EditingInstance is not { } instance) return;

        if (string.Equals(instance.Source.ModpackSource, "modrinth", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(instance.Source.ModpackProjectId))
        {
            await TryUpgradeModrinthInstanceAsync(instance);
            return;
        }

        if (string.Equals(instance.Source.ModpackSource, "curseforge", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(instance.Source.ModpackProjectId))
        {
            await TryUpgradeCurseForgeInstanceAsync(instance);
            return;
        }

        RequestUpgradeModpack?.Invoke(instance);
    }

    [RelayCommand]
    private void UpgradeEditingInstanceFromLocal()
    {
        IsUpgradePackMenuOpen = false;
        if (EditingInstance is not { } instance) return;
        RequestUpgradeModpack?.Invoke(instance);
    }

    private async Task TryUpgradeCurseForgeInstanceAsync(InstanceModel instance)
    {
        var l = Loc.Current;
        if (!NegiCraftLauncher.Core.CurseForge.CurseForgeConfig.IsConfigured)
        {
            RequestUpgradeModpack?.Invoke(instance);
            return;
        }

        var rawProjectId = instance.Source.ModpackProjectId!.Trim();
        var numericText = rawProjectId.StartsWith("cf:", StringComparison.OrdinalIgnoreCase)
            ? rawProjectId[3..]
            : rawProjectId;
        if (!int.TryParse(numericText, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var modId))
        {
            RequestUpgradeModpack?.Invoke(instance);
            return;
        }

        try
        {
            ShowBanner(l.Get("instManage.upgradePack.checking"));
            var cf = new NegiCraftLauncher.Core.CurseForge.CurseForgeClient();
            var files = await cf.GetFilesAsync(modId);
            var candidates = files.Where(f => !string.IsNullOrWhiteSpace(f.DownloadUrl)).ToList();
            if (candidates.Count == 0)
            {
                RequestUpgradeModpack?.Invoke(instance);
                return;
            }

            var currentMc = instance.Source.VersionId;
            var latest = candidates
                .Where(f => f.ReleaseType == 1 && f.GameVersions.Contains(currentMc, StringComparer.OrdinalIgnoreCase))
                .OrderByDescending(f => f.FileDate ?? DateTimeOffset.MinValue)
                .FirstOrDefault()
                ?? candidates.Where(f => f.ReleaseType == 1)
                    .OrderByDescending(f => f.FileDate ?? DateTimeOffset.MinValue)
                    .FirstOrDefault()
                ?? candidates.OrderByDescending(f => f.FileDate ?? DateTimeOffset.MinValue).First();

            var latestId = latest.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (string.Equals(latestId, instance.Source.ModpackVersionId, StringComparison.OrdinalIgnoreCase))
            {
                ShowBanner(string.Format(l.Get("instManage.upgradePack.upToDate"), latest.DisplayName));
                return;
            }

            var latestMcVersions = latest.GameVersions
                .Where(v => v.Length > 0 && char.IsDigit(v[0]))
                .ToList();
            var mcMismatch = !string.IsNullOrWhiteSpace(currentMc) &&
                             latestMcVersions.Count > 0 &&
                             !latestMcVersions.Contains(currentMc, StringComparer.OrdinalIgnoreCase);

            var prompt = string.Format(
                l.Get("instManage.upgradePack.onlineFound"),
                instance.Source.ModpackVersionName ?? instance.VersionId,
                latest.DisplayName);
            if (mcMismatch)
            {
                prompt += "\n" + string.Format(
                    l.Get("instManage.upgradePack.mcMismatchWarn"),
                    currentMc,
                    string.Join(", ", latestMcVersions.Take(3)));
            }

            var go = await ShowDialogAsync(
                l.Get("instManage.upgradePack.dialogTitle"),
                prompt,
                null,
                null,
                l.Get("instManage.upgradePack.downloadAndUpgradeBtn"));
            if (go is null) return;

            var version = new ModrinthVersion(
                Id: latestId,
                Name: latest.DisplayName,
                Url: latest.DownloadUrl!,
                FileName: latest.FileName,
                Sha1: null,
                Size: latest.FileLength,
                ProjectId: rawProjectId,
                VersionNumber: latest.FileName,
                VersionType: latest.ReleaseType switch { 2 => "beta", 3 => "alpha", _ => "release" },
                Changelog: null,
                DatePublished: latest.FileDate,
                Downloads: 0,
                GameVersions: latestMcVersions,
                Loaders: null,
                Files: new[] { new ModrinthVersionFile(latest.DownloadUrl!, latest.FileName, true, latest.FileLength, null, null) },
                Dependencies: Array.Empty<ModrinthDependency>());

            var task = BeginTask($"下载整合包 {instance.Name}");
            try
            {
                var source = await ResolveSourceWithHintAsync(task.Cts!.Token);
                var archivePath = await _modrinthInstaller.DownloadModpackAsync(
                    version,
                    source,
                    new CallbackProgress<DownloadProgress>(p => AppDispatcher.Current.Post(() =>
                    {
                        if (task.IsFinished) return;
                        task.Status = "正在下载整合包";
                        task.Progress = Math.Clamp(p.Percent * 100.0, 0, 100);
                        task.PercentText = $"{(int)task.Progress}%";
                        task.SpeedText = FormatSpeed(p.BytesPerSecond);
                        task.EtaText = FormatEta(p.EstimatedSecondsRemaining);
                        task.Detail = p.CurrentItem ?? version.SafeFileName;
                    })),
                    task.Cts.Token);
                FinishTask(task, l.Get("task.state.done"));
                await UpgradeInstanceModpackAsync(instance, archivePath, "curseforge", rawProjectId, latestId, latest.FileName);
            }
            catch (Exception ex)
            {
                EndTask(task, ex);
                throw;
            }
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(l.Get("instManage.upgradePack.failed"), ex.Message));
        }
    }

    private async Task TryUpgradeModrinthInstanceAsync(InstanceModel instance)
    {
        var l = Loc.Current;
        var projectId = instance.Source.ModpackProjectId!;
        try
        {
            ShowBanner(l.Get("instManage.upgradePack.checking"));
            var versions = await _modrinth.ListVersionsAsync(projectId);
            if (versions.Count == 0)
            {
                RequestUpgradeModpack?.Invoke(instance);
                return;
            }

            var currentMc = instance.Source.VersionId;
            var latest = versions
                .FirstOrDefault(v => string.Equals(v.VersionType, "release", StringComparison.OrdinalIgnoreCase) &&
                                     v.GameVersions is { } gvs &&
                                     gvs.Contains(currentMc, StringComparer.OrdinalIgnoreCase))
                ?? versions.FirstOrDefault(v => string.Equals(v.VersionType, "release", StringComparison.OrdinalIgnoreCase))
                ?? versions[0];

            if (string.Equals(latest.Id, instance.Source.ModpackVersionId, StringComparison.OrdinalIgnoreCase))
            {
                ShowBanner(string.Format(l.Get("instManage.upgradePack.upToDate"), latest.VersionNumber));
                return;
            }

            var latestGameVersions = latest.GameVersions ?? Array.Empty<string>();
            var mcMismatch = !string.IsNullOrWhiteSpace(currentMc) &&
                             latestGameVersions.Count > 0 &&
                             !latestGameVersions.Contains(currentMc, StringComparer.OrdinalIgnoreCase);

            var prompt = string.Format(
                l.Get("instManage.upgradePack.onlineFound"),
                instance.Source.ModpackVersionName ?? instance.VersionId,
                latest.VersionNumber);
            if (mcMismatch)
            {
                prompt += "\n" + string.Format(
                    l.Get("instManage.upgradePack.mcMismatchWarn"),
                    currentMc,
                    string.Join(", ", latestGameVersions.Take(3)));
            }

            var go = await ShowDialogAsync(
                l.Get("instManage.upgradePack.dialogTitle"),
                prompt,
                null,
                null,
                l.Get("instManage.upgradePack.downloadAndUpgradeBtn"));
            if (go is null) return;

            var task = BeginTask($"下载整合包 {instance.Name}");
            try
            {
                var source = await ResolveSourceWithHintAsync(task.Cts!.Token);
                var mrpackPath = await _modrinthInstaller.DownloadModpackAsync(
                    latest,
                    source,
                    new CallbackProgress<DownloadProgress>(p => AppDispatcher.Current.Post(() =>
                    {
                        if (task.IsFinished) return;
                        task.Status = "正在下载整合包";
                        task.Progress = Math.Clamp(p.Percent * 100.0, 0, 100);
                        task.PercentText = $"{(int)task.Progress}%";
                        task.SpeedText = FormatSpeed(p.BytesPerSecond);
                        task.EtaText = FormatEta(p.EstimatedSecondsRemaining);
                        task.Detail = p.CurrentItem ?? latest.SafeFileName;
                    })),
                    task.Cts.Token);
                FinishTask(task, l.Get("task.state.done"));
                await UpgradeInstanceModpackAsync(instance, mrpackPath, "modrinth", projectId, latest.Id, latest.VersionNumber);
            }
            catch (Exception ex)
            {
                EndTask(task, ex);
                throw;
            }
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(l.Get("instManage.upgradePack.failed"), ex.Message));
        }
    }

    public async Task UpgradeInstanceModpackAsync(
        InstanceModel instance,
        string archivePath,
        string? source = null,
        string? projectId = null,
        string? versionId = null,
        string? versionName = null)
    {
        var l = Loc.Current;
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath)) return;

        var gameDir = _launcher.Instances.GameDirectoryFor(instance.Source);
        try
        {
            using var arc = ModpackArchive.Open(archivePath);
            var fallbackName = Path.GetFileNameWithoutExtension(archivePath);
            var manifest = ModpackParser.Parse(arc, fallbackName);

            List<string> previousManagedMods;
            if (instance.Source.ModpackManagedModFiles.Count > 0)
            {
                // 有受管记录时精确只比对整合包自带模组，绝不误删用户自装模组。
                previousManagedMods = instance.Source.ModpackManagedModFiles.ToList();
            }
            else
            {
                previousManagedMods = new List<string>();
                var modsDir = Path.Combine(gameDir, "mods");
                if (Directory.Exists(modsDir))
                {
                    previousManagedMods.AddRange(Directory.EnumerateFiles(modsDir, "*", SearchOption.TopDirectoryOnly)
                        .Select(Path.GetFileName)
                        .Where(n => !string.IsNullOrWhiteSpace(n))!);
                }
            }

            // 优先走 MCIM 免密钥批量接口解析 CurseForge 清单条目（比逐项目拉 cfwidget 快一个数量级）。
            var resolvedFiles = new List<(string RelativePath, IReadOnlyList<string> Urls, long Size, string? Sha1)>();
            var cfEntries = manifest.Files
                .Where(f => f.Urls.Count == 0 && !string.IsNullOrWhiteSpace(f.ProjectId) && !string.IsNullOrWhiteSpace(f.FileId))
                .Select(f => (f.ProjectId!, f.FileId!))
                .Distinct()
                .ToList();

            CurseForgeFiles? cfResolver = null;
            if (cfEntries.Count > 0)
            {
                cfResolver = new CurseForgeFiles(NclHttp.Shared);
                ShowBanner(string.Format(l.Get("instManage.upgradePack.resolvingCf"), 0, cfEntries.Count));
                await cfResolver.PrepareBatchAsync(cfEntries, CancellationToken.None);
            }

            foreach (var entry in manifest.Files)
            {
                if (entry.Urls.Count > 0 && !string.IsNullOrWhiteSpace(entry.RelativePath))
                {
                    resolvedFiles.Add((entry.RelativePath, entry.Urls, entry.Size, entry.Sha1));
                    continue;
                }

                if (cfResolver is not null &&
                    !string.IsNullOrWhiteSpace(entry.ProjectId) &&
                    !string.IsNullOrWhiteSpace(entry.FileId) &&
                    cfResolver.TryResolve(entry.ProjectId, entry.FileId, out var cfUrl, out var cfFileName, out var cfSize, out var cfSha1))
                {
                    var safeName = Path.GetFileName(cfFileName);
                    if (string.IsNullOrWhiteSpace(safeName)) continue;
                    var rel = string.IsNullOrWhiteSpace(entry.RelativePath)
                        ? $"mods/{safeName}"
                        : entry.RelativePath;
                    resolvedFiles.Add((rel, new[] { cfUrl }, cfSize > 0 ? cfSize : entry.Size, cfSha1 ?? entry.Sha1));
                }
            }

            var nextMods = resolvedFiles
                .Where(f => f.RelativePath.StartsWith("mods/", StringComparison.OrdinalIgnoreCase))
                .Select(f => Path.GetFileName(f.RelativePath))
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var plan = ModpackUpgrader.BuildPlan(gameDir, previousManagedMods, nextMods);
            var ok = await ShowDialogAsync(
                l.Get("instManage.upgradePack.dialogTitle"),
                string.Format(
                    l.Get("instManage.upgradePack.confirmMsg"),
                    manifest.Name,
                    plan.ModsToAdd.Count,
                    plan.ModsToRemove.Count,
                    plan.PreservedUserPaths.Count),
                null,
                null,
                l.Get("instManage.upgradePack.confirmBtn"));
            if (ok is null) return;

            var removed = ModpackUpgrader.ApplyRemovals(gameDir, plan);
            var written = 0;

            var dlTask = BeginTask($"升级整合包 {instance.Name}");
            try
            {
                var dlSource = await ResolveSourceWithHintAsync(dlTask.Cts!.Token);

                // 1. 构建并行下载项（走镜像回退 + SHA-1 去重校验，未变更模组秒跳过）。
                var downloadItems = new List<DownloadItem>();
                var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in resolvedFiles)
                {
                    if (entry.Urls.Count == 0) continue;
                    var top = entry.RelativePath.Split('/', '\\')[0];
                    if (UpgradeProtectedTopEntries.Contains(top, StringComparer.OrdinalIgnoreCase))
                        continue;
                    if (!ModpackArchive.IsSafeRelativePath(entry.RelativePath)) continue;
                    if (!seenPaths.Add(entry.RelativePath)) continue;

                    var candidateUrls = new List<string>();
                    foreach (var rawUrl in entry.Urls)
                    {
                        foreach (var c in dlSource.Candidates(rawUrl))
                        {
                            if (!string.IsNullOrWhiteSpace(c) && !candidateUrls.Contains(c, StringComparer.OrdinalIgnoreCase))
                                candidateUrls.Add(c);
                        }
                    }
                    if (candidateUrls.Count == 0) continue;

                    var dest = Path.Combine(gameDir, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                    downloadItems.Add(new DownloadItem(
                        candidateUrls,
                        dest,
                        entry.Size > 0 ? entry.Size : null,
                        entry.Sha1,
                        Path.GetFileName(entry.RelativePath))
                    {
                        CheckExistingHash = entry.Sha1 is not null,
                    });
                }

                if (downloadItems.Count > 0)
                {
                    var downloader = new Downloader(NclHttp.Shared, _launcher.Settings.DownloadThreads);
                    var report = await downloader.RunAsync(
                        "升级整合包组件",
                        downloadItems,
                        new CallbackProgress<DownloadProgress>(p => AppDispatcher.Current.Post(() =>
                        {
                            if (dlTask.IsFinished) return;
                            dlTask.Status = "正在下载升级组件";
                            dlTask.Progress = Math.Clamp(p.Percent * 90.0, 0, 90);
                            dlTask.PercentText = $"{(int)dlTask.Progress}%";
                            dlTask.SpeedText = FormatSpeed(p.BytesPerSecond);
                            dlTask.EtaText = FormatEta(p.EstimatedSecondsRemaining);
                            dlTask.Detail = p.CurrentItem ?? $"{p.CompletedItems}/{p.TotalItems}";
                        })),
                        dlTask.Cts.Token);
                    written += report.Fetched;
                }

                // 2. 解压覆盖层到临时目录，跳过用户存档/配置等受保护项。
                if (manifest.OverrideFolders.Count > 0)
                {
                    await Task.Run(() =>
                    {
                        var stage = Path.Combine(NclPaths.CacheDirectory, "upgrade-stage-" + Guid.NewGuid().ToString("N"));
                        try
                        {
                            foreach (var folder in manifest.OverrideFolders)
                            {
                                arc.ExtractFolder(folder, stage);
                            }

                            foreach (var srcFile in Directory.EnumerateFiles(stage, "*", SearchOption.AllDirectories))
                            {
                                var rel = Path.GetRelativePath(stage, srcFile);
                                var top = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
                                if (UpgradeProtectedTopEntries.Contains(top, StringComparer.OrdinalIgnoreCase))
                                    continue;

                                var dest = Path.Combine(gameDir, rel);
                                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                                File.Copy(srcFile, dest, overwrite: true);
                                written++;
                            }
                        }
                        finally
                        {
                            try { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); } catch { }
                        }
                    });
                }

                FinishTask(dlTask, l.Get("task.state.done"));
            }
            catch (Exception ex)
            {
                EndTask(dlTask, ex);
                throw;
            }

            if (!string.IsNullOrWhiteSpace(source)) instance.Source.ModpackSource = source;
            else if (manifest.Format == ModpackFormat.CurseForge && string.IsNullOrWhiteSpace(instance.Source.ModpackSource))
                instance.Source.ModpackSource = "curseforge";
            else if (manifest.Format == ModpackFormat.Modrinth && string.IsNullOrWhiteSpace(instance.Source.ModpackSource))
                instance.Source.ModpackSource = "modrinth";
            if (!string.IsNullOrWhiteSpace(projectId)) instance.Source.ModpackProjectId = projectId;
            if (!string.IsNullOrWhiteSpace(versionId)) instance.Source.ModpackVersionId = versionId;
            if (!string.IsNullOrWhiteSpace(versionName)) instance.Source.ModpackVersionName = versionName;
            instance.Source.ModpackManagedModFiles = nextMods;
            _launcher.Instances.Save();

            RefreshInstanceManageData();
            ShowBanner(string.Format(l.Get("instManage.upgradePack.done"), written, removed));
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(l.Get("instManage.upgradePack.failed"), ex.Message));
        }
    }

    // ---- 截图相册 ----

    public ObservableCollection<ScreenshotItemModel> EditingScreenshots { get; } = new();

    public bool HasEditingScreenshots => EditingScreenshots.Count > 0;

    public string EditingScreenshotCountText =>
        string.Format(Loc.Current.Get("instManage.ss.countFmt"), EditingScreenshots.Count);

    public string EditingScreenshotsDirectory =>
        EditingInstance is null ? "" : ScreenshotManager.ScreenshotsDirectory(EditingGameDirectory);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsScreenshotPreviewOpen))]
    private ScreenshotItemModel? _selectedScreenshotPreview;

    public bool IsScreenshotPreviewOpen => SelectedScreenshotPreview is not null;

    private CancellationTokenSource? _screenshotLoadCts;

    private void RefreshEditingScreenshots()
    {
        _screenshotLoadCts?.Cancel();
        EditingScreenshots.Clear();

        if (EditingInstance is null)
        {
            OnPropertyChanged(nameof(HasEditingScreenshots));
            OnPropertyChanged(nameof(EditingScreenshotCountText));
            return;
        }

        var list = ScreenshotManager.ListScreenshots(EditingGameDirectory);
        foreach (var info in list)
        {
            EditingScreenshots.Add(new ScreenshotItemModel
            {
                FilePath = info.FilePath,
                FileName = info.FileName,
                SizeText = FormatFileSize(info.SizeBytes),
                TakenAt = info.TakenAt,
                TakenAtText = info.TakenAt.ToString("yyyy-MM-dd HH:mm"),
            });
        }

        OnPropertyChanged(nameof(HasEditingScreenshots));
        OnPropertyChanged(nameof(EditingScreenshotCountText));

        if (EditingScreenshots.Count == 0) return;

        var cts = new CancellationTokenSource();
        _screenshotLoadCts = cts;
        var snapshot = EditingScreenshots.ToList();
        _ = Task.Run(() =>
        {
            foreach (var item in snapshot)
            {
                if (cts.IsCancellationRequested) return;
                try
                {
                    var bytes = File.ReadAllBytes(item.FilePath);
                    var raw = PngCodec.Decode(bytes).ToPixelBuffer();
                    var thumb = PixelBuffer.Downsample(raw, 480);
                    var topRightLight = IsRegionLight(thumb, 0.84, 0.0, 1.0, 0.16);
                    var bottomLeftLight = IsRegionLight(thumb, 0.0, 0.84, 0.58, 1.0);
                    var bottomRightLight = IsRegionLight(thumb, 0.70, 0.84, 1.0, 1.0);
                    AppDispatcher.Current.Post(() =>
                    {
                        if (cts.IsCancellationRequested) return;
                        item.IsTopRightLight = topRightLight;
                        item.IsBottomLeftLight = bottomLeftLight;
                        item.IsBottomRightLight = bottomRightLight;
                        item.ThumbnailBitmap = thumb;
                    });
                }
                catch { }
            }
        }, cts.Token);
    }

    private static bool IsRegionLight(PixelBuffer buffer, double x0, double y0, double x1, double y1)
    {
        var w = buffer.Width;
        var h = buffer.Height;
        if (w <= 0 || h <= 0) return false;

        var startX = Math.Clamp((int)(w * x0), 0, w - 1);
        var endX = Math.Clamp((int)Math.Ceiling(w * x1), startX + 1, w);
        var startY = Math.Clamp((int)(h * y0), 0, h - 1);
        var endY = Math.Clamp((int)Math.Ceiling(h * y1), startY + 1, h);

        // 适度跳步采样即可准确反映文字周围平均亮度。
        var stepX = Math.Max(1, (endX - startX) / 32);
        var stepY = Math.Max(1, (endY - startY) / 16);

        var pixels = buffer.Pixels;
        double total = 0;
        var count = 0;

        for (var y = startY; y < endY; y += stepY)
        {
            var row = y * w;
            for (var x = startX; x < endX; x += stepX)
            {
                var p = pixels[row + x];
                var a = ((p >> 24) & 0xFF) / 255.0;
                // PixelBuffer 是预乘 alpha，透明区域按深色预览底 #0E0E12 合成。
                var r = ((p >> 16) & 0xFF) / 255.0 + (0x0E / 255.0) * (1.0 - a);
                var g = ((p >> 8) & 0xFF) / 255.0 + (0x0E / 255.0) * (1.0 - a);
                var b = (p & 0xFF) / 255.0 + (0x0E / 255.0) * (1.0 - a);
                total += 0.2126 * r + 0.7152 * g + 0.0722 * b;
                count++;
            }
        }

        return count > 0 && (total / count) >= 0.56;
    }

    [RelayCommand]
    private void OpenEditingScreenshots()
    {
        if (EditingInstance is null) return;
        var dir = EditingScreenshotsDirectory;
        try
        {
            Directory.CreateDirectory(dir);
            OpenFolder(dir);
        }
        catch { }
    }

    [RelayCommand]
    private void OpenScreenshotPreview(ScreenshotItemModel? item)
    {
        if (item is null) return;
        SelectedScreenshotPreview = item;
    }

    [RelayCommand]
    private void CloseScreenshotPreview() => SelectedScreenshotPreview = null;

    [RelayCommand]
    private void OpenScreenshotFile(ScreenshotItemModel? item)
    {
        if (item is null || !File.Exists(item.FilePath)) return;
        try { OpenFolder(Path.GetDirectoryName(item.FilePath)!); } catch { }
    }

    [RelayCommand]
    private void SetScreenshotAsWallpaper(ScreenshotItemModel? item)
    {
        if (item is null || !File.Exists(item.FilePath)) return;
        CustomBackgroundPath = item.FilePath;
        SelectedScreenshotPreview = null;
        ShowBanner(Loc.Current.Get("instManage.ss.setWallpaperDone"));
    }

    [RelayCommand]
    private async Task DeleteScreenshotAsync(ScreenshotItemModel? item)
    {
        if (item is null || !File.Exists(item.FilePath)) return;
        var ok = await ShowDialogAsync(
            Loc.Current.Get("dialog.deleteScreenshot"),
            string.Format(Loc.Current.Get("dialog.deleteScreenshotMsg"), item.FileName),
            null,
            null,
            Loc.Current.Get("common.delete"));
        if (ok is null) return;

        DeleteScreenshotWithoutPrompt(item);
    }

    public bool DeleteScreenshotWithoutPrompt(ScreenshotItemModel? item)
    {
        if (item is null || !File.Exists(item.FilePath)) return false;

        try
        {
            if (!ScreenshotManager.DeleteScreenshot(item.FilePath))
                return false;
        }
        catch (Exception ex)
        {
            ShowBanner(ex.Message);
            return false;
        }

        if (ReferenceEquals(SelectedScreenshotPreview, item)) SelectedScreenshotPreview = null;
        EditingScreenshots.Remove(item);
        OnPropertyChanged(nameof(HasEditingScreenshots));
        OnPropertyChanged(nameof(EditingScreenshotCountText));
        return true;
    }

    // ---- 多人服务器快捷管理与直连 ----

    public ObservableCollection<SavedServerItemModel> EditingServers { get; } = new();

    public bool HasEditingServers => EditingServers.Count > 0;

    public string EditingServerCountText =>
        string.Format(Loc.Current.Get("instManage.srv.countFmt"), EditingServers.Count);

    [ObservableProperty]
    private bool _isPingingServers;

    [ObservableProperty]
    private bool _isServerDialogOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServerDialogTitle))]
    [NotifyPropertyChangedFor(nameof(ServerDialogConfirmText))]
    private bool _isEditingServerEntry;

    private string? _editingServerOriginalAddress;

    [ObservableProperty]
    private string _newServerName = "";

    [ObservableProperty]
    private string _newServerAddress = "";

    [ObservableProperty]
    private string _newServerError = "";

    public bool HasNewServerError => !string.IsNullOrWhiteSpace(NewServerError);

    public string ServerDialogTitle => Loc.Current.Get(
        IsEditingServerEntry ? "instManage.srv.editTitle" : "instManage.srv.addTitle");

    public string ServerDialogConfirmText => Loc.Current.Get(
        IsEditingServerEntry ? "instManage.srv.save" : "instManage.srv.confirmAdd");

    [ObservableProperty]
    private bool _isServerDetailOpen;

    [ObservableProperty]
    private SavedServerItemModel? _selectedServerDetail;

    public event Action? ServerDetailMotdChanged;

    partial void OnNewServerErrorChanged(string value) => OnPropertyChanged(nameof(HasNewServerError));

    partial void OnNewServerAddressChanged(string value)
    {
        if (!string.IsNullOrEmpty(NewServerError)) NewServerError = "";
    }

    [RelayCommand]
    private void OpenAddServerForm()
    {
        IsEditingServerEntry = false;
        _editingServerOriginalAddress = null;
        NewServerName = "";
        NewServerAddress = "";
        NewServerError = "";
        IsServerDialogOpen = true;
    }

    [RelayCommand]
    private void OpenEditServerForm(SavedServerItemModel? server)
    {
        if (server is null) return;
        IsEditingServerEntry = true;
        _editingServerOriginalAddress = server.Address;
        NewServerName = server.Name;
        NewServerAddress = server.Address;
        NewServerError = "";
        IsServerDialogOpen = true;
    }

    [RelayCommand]
    private void CancelAddServer()
    {
        IsServerDialogOpen = false;
        NewServerError = "";
        _editingServerOriginalAddress = null;
        IsEditingServerEntry = false;
    }

    [RelayCommand]
    private async Task ConfirmAddServerAsync()
    {
        if (EditingInstance is null) return;
        var address = (NewServerAddress ?? "").Trim();
        if (string.IsNullOrWhiteSpace(address))
        {
            NewServerError = Loc.Current.Get("instManage.srv.errEmptyAddress");
            return;
        }
        if (address.Any(char.IsWhiteSpace))
        {
            NewServerError = Loc.Current.Get("instManage.srv.errInvalidAddress");
            return;
        }

        var name = string.IsNullOrWhiteSpace(NewServerName) ? address : NewServerName.Trim();
        var wasEdit = IsEditingServerEntry && !string.IsNullOrWhiteSpace(_editingServerOriginalAddress);
        try
        {
            var ok = wasEdit
                ? ServerListReader.Update(EditingGameDirectory, _editingServerOriginalAddress!, name, address)
                : ServerListReader.Add(EditingGameDirectory, new SavedServerEntry(name, address));
            if (!ok)
            {
                NewServerError = Loc.Current.Get("instManage.srv.errDuplicate");
                return;
            }
        }
        catch (Exception ex)
        {
            NewServerError = string.Format(Loc.Current.Get("instManage.srv.errWriteFailed"), ex.Message);
            return;
        }

        IsServerDialogOpen = false;
        _editingServerOriginalAddress = null;
        IsEditingServerEntry = false;
        NewServerName = "";
        NewServerAddress = "";
        NewServerError = "";

        RefreshEditingServers();
        ShowBanner(Loc.Current.Get(wasEdit ? "instManage.srv.updated" : "instManage.srv.added"));

        var targetModel = EditingServers.FirstOrDefault(s =>
            string.Equals(s.Address, address, StringComparison.OrdinalIgnoreCase));
        if (targetModel is not null)
        {
            if (IsServerDetailOpen && wasEdit) SelectedServerDetail = targetModel;
            await PingSingleServerAsync(targetModel);
        }
    }

    [RelayCommand]
    private async Task OpenServerDetailAsync(SavedServerItemModel? server)
    {
        if (server is null) return;
        SelectedServerDetail = server;
        IsServerDetailOpen = true;
        ServerDetailMotdChanged?.Invoke();
        if (!server.HasPinged && !server.IsPinging)
        {
            await PingSingleServerAsync(server);
        }
    }

    [RelayCommand]
    private void CloseServerDetail() => IsServerDetailOpen = false;

    [RelayCommand]
    private void EditSelectedServer()
    {
        if (SelectedServerDetail is not { } server) return;
        IsServerDetailOpen = false;
        OpenEditServerForm(server);
    }

    [RelayCommand]
    private async Task RefreshSelectedServerAsync()
    {
        if (SelectedServerDetail is not { } server) return;
        await PingSingleServerAsync(server);
    }

    [RelayCommand]
    private async Task ConnectSelectedServerAsync()
    {
        if (SelectedServerDetail is not { } server) return;
        IsServerDetailOpen = false;
        await ConnectToServerAsync(server);
    }

    private CancellationTokenSource? _serverPingCts;

    private void RefreshEditingServers()
    {
        _serverPingCts?.Cancel();
        EditingServers.Clear();

        if (EditingInstance is null)
        {
            OnPropertyChanged(nameof(HasEditingServers));
            OnPropertyChanged(nameof(EditingServerCountText));
            return;
        }

        var entries = ServerListReader.Read(EditingGameDirectory);
        foreach (var entry in entries)
        {
            PixelBuffer? icon = null;
            if (entry.IconPngBytes is { Length: > 0 })
            {
                try { icon = PngCodec.Decode(entry.IconPngBytes).ToPixelBuffer(); } catch { }
            }

            EditingServers.Add(new SavedServerItemModel
            {
                Name = entry.Name,
                Address = entry.Address,
                IconBitmap = icon,
            });
        }

        OnPropertyChanged(nameof(HasEditingServers));
        OnPropertyChanged(nameof(EditingServerCountText));
    }

    private async Task PingSingleServerAsync(SavedServerItemModel srv, CancellationToken ct = default)
    {
        srv.IsPinging = true;
        srv.LatencyText = Loc.Current.Get("instManage.srv.pinging");
        srv.LatencyTone = "pinging";

        var status = await ServerStatusPinger.PingAsync(srv.Address, timeoutMs: 5000, ct);
        AppDispatcher.Current.Post(() =>
        {
            if (ct.IsCancellationRequested) return;
            ApplyServerStatus(srv, status);
        });
    }

    private void ApplyServerStatus(SavedServerItemModel srv, ServerStatusResult status)
    {
        srv.IsPinging = false;
        srv.HasPinged = true;
        srv.IsOnline = status.Online;

        if (status.Online)
        {
            srv.Motd = status.Motd ?? "";
            srv.MotdSpans = status.MotdSpans ?? Array.Empty<MotdSpan>();
            srv.PlayersText = status.PlayersMax > 0
                ? $"{status.PlayersOnline:N0} / {status.PlayersMax:N0}"
                : $"{status.PlayersOnline:N0}";
            if (status.PlayersMax > 0)
            {
                var pct = Math.Clamp(status.PlayersOnline * 100.0 / status.PlayersMax, 0, 100);
                srv.PlayersPercent = pct;
                srv.PlayersRatioText = status.PlayersOnline >= status.PlayersMax
                    ? Loc.Current.Get("instManage.srv.playersFull")
                    : string.Format(Loc.Current.Get("instManage.srv.playersRatioFmt"), $"{pct:0.#}");
            }
            else
            {
                srv.PlayersPercent = 0;
                srv.PlayersRatioText = "";
            }
            srv.LatencyText = $"{status.LatencyMs} ms";
            srv.LatencyTone = status.LatencyMs < 80 ? "good" : status.LatencyMs <= 180 ? "warn" : "bad";
            srv.VersionName = status.VersionName ?? "";
            srv.ProtocolText = status.ProtocolVersion > 0 ? $"Protocol {status.ProtocolVersion}" : "";
            srv.PlayerSamples = status.PlayerSamples ?? Array.Empty<string>();
            if (srv.IconBitmap is null && status.FaviconPngBytes is { Length: > 0 })
            {
                try { srv.IconBitmap = PngCodec.Decode(status.FaviconPngBytes).ToPixelBuffer(); } catch { }
            }
        }
        else
        {
            srv.Motd = Loc.Current.Get("instManage.srv.offline");
            srv.MotdSpans = Array.Empty<MotdSpan>();
            srv.PlayersText = "";
            srv.PlayersPercent = 0;
            srv.PlayersRatioText = "";
            srv.LatencyText = Loc.Current.Get("instManage.srv.offlineTag");
            srv.LatencyTone = "offline";
            srv.VersionName = "";
            srv.ProtocolText = "";
            srv.PlayerSamples = Array.Empty<string>();
        }

        if (ReferenceEquals(SelectedServerDetail, srv))
            ServerDetailMotdChanged?.Invoke();
    }

    [RelayCommand]
    private async Task PingAllServersAsync()
    {
        if (IsPingingServers) return;
        RefreshEditingServers();
        if (EditingServers.Count == 0) return;

        _serverPingCts?.Cancel();
        var cts = new CancellationTokenSource();
        _serverPingCts = cts;
        IsPingingServers = true;

        var snapshot = EditingServers.ToList();
        try
        {
            await Task.WhenAll(snapshot.Select(srv => PingSingleServerAsync(srv, cts.Token)));
        }
        finally
        {
            if (ReferenceEquals(_serverPingCts, cts))
                IsPingingServers = false;
        }
    }

    [RelayCommand]
    private async Task PingServerAsync(SavedServerItemModel? server)
    {
        if (server is null || server.IsPinging) return;
        await PingSingleServerAsync(server);
    }

    [RelayCommand]
    private void CopyServerAddress(SavedServerItemModel? server)
    {
        if (server is null || string.IsNullOrWhiteSpace(server.Address)) return;
        CopyTextRequested?.Invoke(server.Address);
        ShowBanner(Loc.Current.Get("instManage.srv.addressCopied"));
    }

    [RelayCommand]
    private void DeleteServer(SavedServerItemModel? server)
    {
        if (server is null || EditingInstance is null) return;
        try
        {
            if (ServerListReader.Remove(EditingGameDirectory, server.Address))
            {
                if (ReferenceEquals(SelectedServerDetail, server)) IsServerDetailOpen = false;
                RefreshEditingServers();
                ShowBanner(Loc.Current.Get("instManage.srv.deleted"));
            }
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(Loc.Current.Get("instManage.srv.deleteFailed"), ex.Message));
        }
    }

    [RelayCommand]
    private void OpenEditingServersFolder()
    {
        if (EditingInstance is null) return;
        var dir = EditingGameDirectory;
        try { Directory.CreateDirectory(dir); } catch { }
        OpenFolder(dir);
    }

    [RelayCommand]
    private async Task ConnectToServerAsync(SavedServerItemModel? server)
    {
        if (server is null || EditingInstance is null) return;
        var target = EditingInstance;
        CurrentInstance = target;
        CurrentPage = "home";
        _pendingQuickPlayServer = server.Address;
        try
        {
            await LaunchInstanceAsync(target);
        }
        finally
        {
            _pendingQuickPlayServer = null;
        }
    }

    // ---- 智能识别模组与光影支持 + 光影包管理 ----

    [ObservableProperty]
    private bool _smartDetectModAndShaderSupport = true;

    partial void OnSmartDetectModAndShaderSupportChanged(bool value)
    {
        NotifyInstanceCapabilityTabs();
        EnsureValidConfigTab();
        PersistSettings();
    }

    private static bool SupportsModsForLoader(string? loader)
    {
        var kind = (loader ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return kind.Equals("Fabric", StringComparison.OrdinalIgnoreCase)
            || kind.Equals("Quilt", StringComparison.OrdinalIgnoreCase)
            || kind.Equals("Forge", StringComparison.OrdinalIgnoreCase)
            || kind.Equals("NeoForge", StringComparison.OrdinalIgnoreCase);
    }

    private static bool SupportsShadersForLoader(string? loader)
    {
        var kind = (loader ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return SupportsModsForLoader(loader)
            || kind.Equals("OptiFine", StringComparison.OrdinalIgnoreCase);
    }

    public bool ShowEditingModsTab =>
        !SmartDetectModAndShaderSupport
        || EditingInstance is null
        || SupportsModsForLoader(EditingInstance.Loader);

    public bool ShowEditingShadersTab =>
        !SmartDetectModAndShaderSupport
        || EditingInstance is null
        || SupportsShadersForLoader(EditingInstance.Loader);

    private void NotifyInstanceCapabilityTabs()
    {
        OnPropertyChanged(nameof(ShowEditingModsTab));
        OnPropertyChanged(nameof(ShowEditingShadersTab));
    }

    private void EnsureValidConfigTab()
    {
        if ((ConfigTab == "模组" && !ShowEditingModsTab)
            || (ConfigTab == "光影" && !ShowEditingShadersTab))
        {
            ConfigTab = "概览";
        }
    }

    public ObservableCollection<ShaderPackItemModel> EditingShaderPacks { get; } = new();
    public BatchObservableCollection<ShaderPackItemModel> FilteredEditingShaderPacks { get; } = new();

    [ObservableProperty]
    private string _shaderPackSearch = "";

    [ObservableProperty]
    private string _editingShaderPackCountText = string.Format(Loc.Current.Get("instManage.sp.countFmt"), 0);

    public bool HasEditingShaderPacks => EditingShaderPacks.Count > 0;
    public bool HasFilteredEditingShaderPacks => FilteredEditingShaderPacks.Count > 0;

    public string EditingShaderPacksDirectory =>
        EditingInstance is null ? "" : Path.Combine(EditingGameDirectory, "shaderpacks");

    public event Action? RequestAddShaderPackFile;

    partial void OnShaderPackSearchChanged(string value) => ApplyShaderPackFilter();

    private CancellationTokenSource? _shaderIconCts;
    private static readonly object ShaderMetaLock = new();
    private static string ShaderMetaFile => Path.Combine(NclPaths.CacheDirectory, "shader-meta.json");

    private sealed class ShaderMetaEntry
    {
        public string? IconUrl { get; set; }
        public string? ProjectId { get; set; }
    }

    private static Dictionary<string, ShaderMetaEntry> LoadShaderMetaMap()
    {
        lock (ShaderMetaLock)
        {
            try
            {
                if (!File.Exists(ShaderMetaFile))
                    return new Dictionary<string, ShaderMetaEntry>(StringComparer.OrdinalIgnoreCase);
                var json = File.ReadAllText(ShaderMetaFile);
                var parsed = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, ShaderMetaEntry>>(json);
                return parsed is null
                    ? new Dictionary<string, ShaderMetaEntry>(StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, ShaderMetaEntry>(parsed, StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                return new Dictionary<string, ShaderMetaEntry>(StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    private static void RecordShaderPackMeta(string fileName, string? iconUrl, string? projectId)
    {
        if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(iconUrl)) return;
        lock (ShaderMetaLock)
        {
            try
            {
                var map = File.Exists(ShaderMetaFile)
                    ? (System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, ShaderMetaEntry>>(File.ReadAllText(ShaderMetaFile))
                       ?? new Dictionary<string, ShaderMetaEntry>())
                    : new Dictionary<string, ShaderMetaEntry>();
                var ci = new Dictionary<string, ShaderMetaEntry>(map, StringComparer.OrdinalIgnoreCase)
                {
                    [fileName] = new ShaderMetaEntry { IconUrl = iconUrl.Trim(), ProjectId = projectId },
                };
                Directory.CreateDirectory(NclPaths.CacheDirectory);
                File.WriteAllText(ShaderMetaFile, System.Text.Json.JsonSerializer.Serialize(ci));
            }
            catch { }
        }
    }

    private static PixelBuffer? TryReadLocalShaderIcon(ShaderPackItemModel item)
    {
        string[] candidateNames = { "pack.png", "icon.png", "logo.png" };
        try
        {
            byte[]? bytes = null;
            if (item.IsDirectory)
            {
                foreach (var name in candidateNames)
                {
                    var path = Path.Combine(item.FilePath, name);
                    if (File.Exists(path))
                    {
                        bytes = File.ReadAllBytes(path);
                        break;
                    }
                }
            }
            else if (File.Exists(item.FilePath))
            {
                using var archive = System.IO.Compression.ZipFile.OpenRead(item.FilePath);
                var entry = archive.Entries.FirstOrDefault(e =>
                    !e.FullName.Contains('/') &&
                    !e.FullName.Contains('\\') &&
                    candidateNames.Any(n => e.Name.Equals(n, StringComparison.OrdinalIgnoreCase)));
                if (entry is not null)
                {
                    using var stream = entry.Open();
                    using var ms = new MemoryStream();
                    stream.CopyTo(ms);
                    bytes = ms.ToArray();
                }
            }

            if (bytes is null || bytes.Length == 0) return null;
            var raw = PngCodec.Decode(bytes).ToPixelBuffer();
            return PixelBuffer.Downsample(raw, 96);
        }
        catch
        {
            return null;
        }
    }

    private void QueueShaderPackIconsLoad(List<ShaderPackItemModel> snapshot)
    {
        _shaderIconCts?.Cancel();
        if (snapshot.Count == 0) return;

        var cts = new CancellationTokenSource();
        _shaderIconCts = cts;
        _ = Task.Run(() =>
        {
            var metaMap = LoadShaderMetaMap();
            foreach (var item in snapshot)
            {
                if (cts.IsCancellationRequested) return;

                // 优先读取本地包自带的 pack.png / icon.png / logo.png，没有再回退到下载时记录的图标 URL。
                var localIcon = TryReadLocalShaderIcon(item);
                if (localIcon is not null)
                {
                    AppDispatcher.Current.Post(() =>
                    {
                        if (!cts.IsCancellationRequested) item.IconBitmap = localIcon;
                    });
                    continue;
                }

                if (metaMap.TryGetValue(item.Name, out var meta) && !string.IsNullOrWhiteSpace(meta.IconUrl))
                {
                    var url = meta.IconUrl!;
                    AppDispatcher.Current.Post(() =>
                    {
                        if (!cts.IsCancellationRequested) item.IconUrl = url;
                    });
                }
            }
        }, cts.Token);
    }

    private void RefreshEditingShaderPacks()
    {
        _shaderIconCts?.Cancel();
        EditingShaderPacks.Clear();
        if (EditingInstance is null)
        {
            FilteredEditingShaderPacks.Clear();
            EditingShaderPackCountText = string.Format(Loc.Current.Get("instManage.sp.countFmt"), 0);
            OnPropertyChanged(nameof(HasEditingShaderPacks));
            OnPropertyChanged(nameof(HasFilteredEditingShaderPacks));
            return;
        }

        var dir = EditingShaderPacksDirectory;
        if (Directory.Exists(dir))
        {
            try
            {
                foreach (var sub in Directory.GetDirectories(dir).OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
                {
                    var di = new DirectoryInfo(sub);
                    EditingShaderPacks.Add(new ShaderPackItemModel
                    {
                        FilePath = sub,
                        Name = di.Name,
                        IsDirectory = true,
                        SizeText = "",
                        ModifiedTimeText = di.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                    });
                }

                foreach (var file in Directory.GetFiles(dir, "*.zip").OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
                {
                    var fi = new FileInfo(file);
                    EditingShaderPacks.Add(new ShaderPackItemModel
                    {
                        FilePath = file,
                        Name = fi.Name,
                        IsDirectory = false,
                        SizeText = FormatFileSize(fi.Length),
                        ModifiedTimeText = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                    });
                }
            }
            catch { }
        }

        EditingShaderPackCountText = string.Format(Loc.Current.Get("instManage.sp.countFmt"), EditingShaderPacks.Count);
        OnPropertyChanged(nameof(HasEditingShaderPacks));
        ApplyShaderPackFilter();
        QueueShaderPackIconsLoad(EditingShaderPacks.ToList());
    }

    private void ApplyShaderPackFilter()
    {
        var q = ShaderPackSearch.Trim();
        var matches = string.IsNullOrEmpty(q)
            ? EditingShaderPacks
            : EditingShaderPacks.Where(p =>
                p.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.Name.Contains(q, StringComparison.OrdinalIgnoreCase));

        FilteredEditingShaderPacks.ReplaceAll(matches);
        OnPropertyChanged(nameof(HasFilteredEditingShaderPacks));
    }

    [RelayCommand]
    private void AddShaderPackFile() => RequestAddShaderPackFile?.Invoke();

    [RelayCommand]
    private void OpenEditingShaderPacks()
    {
        if (EditingInstance is null) return;
        var dir = EditingShaderPacksDirectory;
        try { Directory.CreateDirectory(dir); } catch { }
        OpenFolder(dir);
    }

    [RelayCommand]
    private void OpenShaderPackLocation(ShaderPackItemModel? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.FilePath)) return;
        try
        {
            if (item.IsDirectory)
            {
                OpenFolder(item.FilePath);
                return;
            }
            if (OperatingSystem.IsWindows() && File.Exists(item.FilePath))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{item.FilePath}\"") { UseShellExecute = true });
                return;
            }
            var dir = Path.GetDirectoryName(item.FilePath);
            if (!string.IsNullOrWhiteSpace(dir)) OpenFolder(dir);
        }
        catch { }
    }

    [RelayCommand]
    private async Task DeleteShaderPackAsync(ShaderPackItemModel? item)
    {
        if (item is null) return;
        var l = Loc.Current;
        var ok = await ShowDialogAsync(
            l.Get("dialog.deleteSp"),
            string.Format(l.Get("dialog.deleteSpMsg"), item.Name),
            null,
            null,
            l.Get("common.delete"));
        if (ok is null) return;

        try
        {
            RecycleBin.Delete(item.FilePath);
            EditingShaderPacks.Remove(item);
            EditingShaderPackCountText = string.Format(l.Get("instManage.sp.countFmt"), EditingShaderPacks.Count);
            OnPropertyChanged(nameof(HasEditingShaderPacks));
            ApplyShaderPackFilter();
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(l.Get("banner.deleteSpFailed"), ex.Message));
        }
    }
}
