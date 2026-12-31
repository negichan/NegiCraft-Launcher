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
using NegiCraftLauncher.Core.Multiplayer;
using NegiCraftLauncher.Raster;

namespace NegiCraftLauncher.ViewModels;

public partial class MainWindowViewModel
{
    // ---- 自动存档备份设置 ----

    [ObservableProperty]
    private bool _autoBackupWorldsOnLaunch;

    [ObservableProperty]
    private int _autoBackupMaxCount = 5;

    [ObservableProperty]
    private int _autoBackupMaxSizeMb = 1024;

    partial void OnAutoBackupWorldsOnLaunchChanged(bool value) => PersistSettings();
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

    [RelayCommand]
    private void CopyWorldSeed(WorldItemModel? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.SeedText)) return;
        CopyTextRequested?.Invoke(item.SeedText);
        ShowBanner(string.Format(Loc.Current.Get("world.seedCopied"), item.SeedText));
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
                    var thumb = PixelBuffer.Downsample(raw, 320);
                    AppDispatcher.Current.Post(() =>
                    {
                        if (!cts.IsCancellationRequested) item.ThumbnailBitmap = thumb;
                    });
                }
                catch { }
            }
        }, cts.Token);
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

        if (ScreenshotManager.DeleteScreenshot(item.FilePath))
        {
            if (ReferenceEquals(SelectedScreenshotPreview, item)) SelectedScreenshotPreview = null;
            EditingScreenshots.Remove(item);
            OnPropertyChanged(nameof(HasEditingScreenshots));
            OnPropertyChanged(nameof(EditingScreenshotCountText));
        }
    }

    // ---- 多人服务器快捷管理与直连 ----

    public ObservableCollection<SavedServerItemModel> EditingServers { get; } = new();

    public bool HasEditingServers => EditingServers.Count > 0;

    public string EditingServerCountText =>
        string.Format(Loc.Current.Get("instManage.srv.countFmt"), EditingServers.Count);

    [ObservableProperty]
    private bool _isPingingServers;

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

    [RelayCommand]
    private async Task PingAllServersAsync()
    {
        if (EditingServers.Count == 0 || IsPingingServers) return;
        _serverPingCts?.Cancel();
        var cts = new CancellationTokenSource();
        _serverPingCts = cts;
        IsPingingServers = true;

        var snapshot = EditingServers.ToList();
        foreach (var srv in snapshot) srv.IsPinging = true;

        try
        {
            await Task.WhenAll(snapshot.Select(async srv =>
            {
                var status = await ServerStatusPinger.PingAsync(srv.Address, timeoutMs: 3000, cts.Token);
                AppDispatcher.Current.Post(() =>
                {
                    if (cts.IsCancellationRequested) return;
                    srv.IsPinging = false;
                    srv.IsOnline = status.Online;
                    if (status.Online)
                    {
                        srv.Motd = status.Motd ?? "";
                        srv.PlayersText = $"{status.PlayersOnline}/{status.PlayersMax}";
                        srv.LatencyText = $"{status.LatencyMs} ms";
                        if (srv.IconBitmap is null && status.FaviconPngBytes is { Length: > 0 })
                        {
                            try { srv.IconBitmap = PngCodec.Decode(status.FaviconPngBytes).ToPixelBuffer(); } catch { }
                        }
                    }
                    else
                    {
                        srv.Motd = Loc.Current.Get("instManage.srv.offline");
                        srv.PlayersText = "";
                        srv.LatencyText = "";
                    }
                });
            }));
        }
        finally
        {
            IsPingingServers = false;
        }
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
}
