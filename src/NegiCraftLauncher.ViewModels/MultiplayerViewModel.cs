using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NegiCraftLauncher.Core.Localization;
using NegiCraftLauncher.Core.Multiplayer;

namespace NegiCraftLauncher.ViewModels;

public sealed record MultiplayerProfileItem(string Name, string Vendor, string KindLabel, bool IsHost);

/// <summary>
/// ViewModel for the built-in LAN multiplayer page powered by an unmodified official Terracotta
/// executable downloaded on demand (IPC over loopback HTTP API).
/// </summary>
public partial class MultiplayerViewModel : ObservableObject, IDisposable
{
    private readonly Func<string?> _getPlayerName;
    private readonly Action<string> _copyText;
    private readonly Action<string> _showBanner;
    private readonly Action<string> _openFolder;
    private readonly TerracottaClient _client = new();
    private readonly SynchronizationContext? _uiContext;

    private CancellationTokenSource? _downloadCts;
    private CancellationTokenSource? _pollCts;
    private bool _disposed;

    public MultiplayerViewModel(
        Func<string?> getPlayerName,
        Action<string> copyText,
        Action<string> showBanner,
        Action<string> openFolder)
    {
        _getPlayerName = getPlayerName;
        _copyText = copyText;
        _showBanner = showBanner;
        _openFolder = openFolder;
        _uiContext = SynchronizationContext.Current;

        RefreshInstallState();
    }

    public string PinnedVersion => TerracottaManager.PinnedVersion;
    public string ProjectUrl => TerracottaManager.ProjectUrl;
    public string InstalledDirectory => TerracottaManager.ManagedDirectory;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSetupView))]
    [NotifyPropertyChangedFor(nameof(ShowActivePanel))]
    private bool _isInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DownloadPercentText))]
    private bool _isDownloading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DownloadPercentText))]
    private double _downloadPercent;

    [ObservableProperty]
    private string _downloadStatusText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDownloadError))]
    private string _downloadError = "";

    public bool HasDownloadError => !string.IsNullOrEmpty(DownloadError);
    public string DownloadPercentText => $"{Math.Clamp(DownloadPercent, 0, 100):0}%";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWaiting))]
    [NotifyPropertyChangedFor(nameof(IsHosting))]
    [NotifyPropertyChangedFor(nameof(IsGuesting))]
    [NotifyPropertyChangedFor(nameof(IsHostScanning))]
    [NotifyPropertyChangedFor(nameof(IsHostStarting))]
    [NotifyPropertyChangedFor(nameof(IsHostOk))]
    [NotifyPropertyChangedFor(nameof(IsGuestConnecting))]
    [NotifyPropertyChangedFor(nameof(IsGuestStarting))]
    [NotifyPropertyChangedFor(nameof(IsGuestOk))]
    [NotifyPropertyChangedFor(nameof(IsException))]
    [NotifyPropertyChangedFor(nameof(CanStartHost))]
    [NotifyPropertyChangedFor(nameof(CanJoinRoom))]
    [NotifyPropertyChangedFor(nameof(CanLeaveRoom))]
    [NotifyPropertyChangedFor(nameof(ShowIdleCards))]
    [NotifyPropertyChangedFor(nameof(ShowSessionCard))]
    private TerracottaStateKind _stateKind = TerracottaStateKind.Waiting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartHost))]
    [NotifyPropertyChangedFor(nameof(CanJoinRoom))]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isServiceRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRoomCode))]
    private string _roomCode = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGuestUrl))]
    private string _guestUrl = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDifficultyText))]
    private string _difficultyText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorText = "";

    [ObservableProperty]
    private string _joinRoomCode = "";

    [ObservableProperty]
    private string _customNodesText = "";

    [ObservableProperty]
    private bool _isSettingsOpen;

    public ObservableCollection<MultiplayerProfileItem> Profiles { get; } = [];

    public bool HasProfiles => Profiles.Count > 0;
    public bool HasRoomCode => !string.IsNullOrEmpty(RoomCode);
    public bool HasGuestUrl => !string.IsNullOrEmpty(GuestUrl);
    public bool HasDifficultyText => !string.IsNullOrEmpty(DifficultyText);
    public bool HasError => !string.IsNullOrEmpty(ErrorText);

    public bool ShowSetupView => !IsInstalled;
    public bool ShowActivePanel => IsInstalled;

    public bool IsWaiting => StateKind == TerracottaStateKind.Waiting;
    public bool IsHostScanning => StateKind == TerracottaStateKind.HostScanning;
    public bool IsHostStarting => StateKind == TerracottaStateKind.HostStarting;
    public bool IsHostOk => StateKind == TerracottaStateKind.HostOk;
    public bool IsGuestConnecting => StateKind == TerracottaStateKind.GuestConnecting;
    public bool IsGuestStarting => StateKind == TerracottaStateKind.GuestStarting;
    public bool IsGuestOk => StateKind == TerracottaStateKind.GuestOk;
    public bool IsException => StateKind == TerracottaStateKind.Exception;

    public bool IsHosting => StateKind is TerracottaStateKind.HostScanning
        or TerracottaStateKind.HostStarting or TerracottaStateKind.HostOk;
    public bool IsGuesting => StateKind is TerracottaStateKind.GuestConnecting
        or TerracottaStateKind.GuestStarting or TerracottaStateKind.GuestOk;

    public bool ShowIdleCards => IsWaiting;
    public bool ShowSessionCard => !IsWaiting;

    public bool CanStartHost => IsInstalled && IsWaiting && !IsBusy;
    public bool CanJoinRoom => IsInstalled && IsWaiting && !IsBusy;
    public bool CanLeaveRoom => !IsWaiting;

    public string StatusTitle => StateKind switch
    {
        TerracottaStateKind.HostScanning => Loc.Current.Get("mp.state.hostScanning"),
        TerracottaStateKind.HostStarting => Loc.Current.Get("mp.state.hostStarting"),
        TerracottaStateKind.HostOk => Loc.Current.Get("mp.state.hostOk"),
        TerracottaStateKind.GuestConnecting => Loc.Current.Get("mp.state.guestConnecting"),
        TerracottaStateKind.GuestStarting => Loc.Current.Get("mp.state.guestStarting"),
        TerracottaStateKind.GuestOk => Loc.Current.Get("mp.state.guestOk"),
        TerracottaStateKind.Exception => Loc.Current.Get("mp.state.exception"),
        _ => Loc.Current.Get("mp.state.waiting"),
    };

    public string StatusDescription => StateKind switch
    {
        TerracottaStateKind.HostScanning => Loc.Current.Get("mp.state.hostScanningDesc"),
        TerracottaStateKind.HostStarting => Loc.Current.Get("mp.state.hostStartingDesc"),
        TerracottaStateKind.HostOk => Loc.Current.Get("mp.state.hostOkDesc"),
        TerracottaStateKind.GuestConnecting => Loc.Current.Get("mp.state.guestConnectingDesc"),
        TerracottaStateKind.GuestStarting => Loc.Current.Get("mp.state.guestStartingDesc"),
        TerracottaStateKind.GuestOk => Loc.Current.Get("mp.state.guestOkDesc"),
        TerracottaStateKind.Exception => ErrorText,
        _ => "",
    };

    partial void OnStateKindChanged(TerracottaStateKind value)
    {
        OnPropertyChanged(nameof(StatusTitle));
        OnPropertyChanged(nameof(StatusDescription));
    }

    partial void OnErrorTextChanged(string value)
    {
        OnPropertyChanged(nameof(StatusDescription));
    }

    public void RefreshLocalizedTexts()
    {
        OnPropertyChanged(nameof(StatusTitle));
        OnPropertyChanged(nameof(StatusDescription));
    }

    public void RefreshInstallState()
    {
        IsInstalled = TerracottaManager.IsInstalled;
        OnPropertyChanged(nameof(ShowSetupView));
        OnPropertyChanged(nameof(ShowActivePanel));
    }

    [RelayCommand]
    private void OpenSettings() => IsSettingsOpen = true;

    [RelayCommand]
    private void CloseSettings() => IsSettingsOpen = false;

    [RelayCommand]
    private async Task DownloadAsync()
    {
        if (IsDownloading || IsInstalled) return;

        DownloadError = "";
        DownloadPercent = 0;
        DownloadStatusText = Loc.Current.Get("mp.download.downloading");
        IsDownloading = true;

        var cts = new CancellationTokenSource();
        _downloadCts = cts;

        try
        {
            var progress = new Progress<(double Percent, bool Extracting)>(p =>
            {
                DownloadPercent = p.Percent;
                DownloadStatusText = p.Extracting
                    ? Loc.Current.Get("mp.download.extracting")
                    : string.Format(Loc.Current.Get("mp.download.progress"), $"{p.Percent:0}%");
            });

            await TerracottaManager.DownloadAsync(progress, cts.Token).ConfigureAwait(true);
            DownloadPercent = 100;
            DownloadStatusText = "";
            RefreshInstallState();
            _showBanner(Loc.Current.Get("mp.download.done"));
        }
        catch (OperationCanceledException)
        {
            DownloadStatusText = "";
            DownloadPercent = 0;
        }
        catch (Exception ex)
        {
            DownloadError = string.Format(Loc.Current.Get("mp.download.failed"), ex.Message);
            DownloadStatusText = "";
        }
        finally
        {
            if (ReferenceEquals(_downloadCts, cts)) _downloadCts = null;
            cts.Dispose();
            IsDownloading = false;
        }
    }

    [RelayCommand]
    private void CancelDownload() => _downloadCts?.Cancel();

    [RelayCommand]
    private async Task ReinstallAsync()
    {
        if (IsDownloading) return;

        StopPolling();
        IsSettingsOpen = false;
        await _client.StopAsync().ConfigureAwait(true);
        IsServiceRunning = false;
        ApplyState(TerracottaState.Waiting);

        TerracottaManager.RemoveInstalled();
        RefreshInstallState();
        await DownloadAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task StartHostAsync()
    {
        if (!CanStartHost) return;

        ErrorText = "";
        IsBusy = true;
        try
        {
            var player = SafePlayerName();
            var nodes = ParseCustomNodes();
            await _client.StartHostingAsync(null, player, nodes).ConfigureAwait(true);
            IsServiceRunning = true;
            StateKind = TerracottaStateKind.HostScanning;
            StartPolling();
        }
        catch (Exception ex)
        {
            ErrorText = string.Format(Loc.Current.Get("mp.err.startFailed"), ex.Message);
            StateKind = TerracottaStateKind.Exception;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task JoinRoomAsync()
    {
        if (!CanJoinRoom) return;

        var code = JoinRoomCode?.Trim() ?? "";
        if (string.IsNullOrEmpty(code))
        {
            _showBanner(Loc.Current.Get("mp.err.emptyRoomCode"));
            return;
        }

        ErrorText = "";
        IsBusy = true;
        try
        {
            var player = SafePlayerName();
            var nodes = ParseCustomNodes();
            await _client.StartGuestingAsync(code, player, nodes).ConfigureAwait(true);
            IsServiceRunning = true;
            RoomCode = code;
            StateKind = TerracottaStateKind.GuestConnecting;
            StartPolling();
        }
        catch (InvalidOperationException ex) when (ex.Message == "INVALID_ROOM_CODE")
        {
            ErrorText = Loc.Current.Get("mp.err.invalidRoomCode");
            _showBanner(ErrorText);
        }
        catch (Exception ex)
        {
            ErrorText = string.Format(Loc.Current.Get("mp.err.startFailed"), ex.Message);
            StateKind = TerracottaStateKind.Exception;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task LeaveRoomAsync()
    {
        StopPolling();
        ErrorText = "";
        try
        {
            if (_client.IsRunning)
                await _client.SetWaitingAsync().ConfigureAwait(true);
        }
        catch { }

        ApplyState(TerracottaState.Waiting);
    }

    [RelayCommand]
    private void CopyRoomCode()
    {
        if (string.IsNullOrEmpty(RoomCode)) return;
        _copyText(RoomCode);
        _showBanner(Loc.Current.Get("mp.copied.roomCode"));
    }

    [RelayCommand]
    private void CopyGuestUrl()
    {
        if (string.IsNullOrEmpty(GuestUrl)) return;
        _copyText(GuestUrl);
        _showBanner(Loc.Current.Get("mp.copied.address"));
    }

    [RelayCommand]
    private void OpenToolsFolder()
    {
        try
        {
            Directory.CreateDirectory(TerracottaManager.ManagedDirectory);
            _openFolder(TerracottaManager.ManagedDirectory);
        }
        catch { }
    }

    [RelayCommand]
    private void OpenProjectPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo(TerracottaManager.ProjectUrl) { UseShellExecute = true });
        }
        catch { }
    }

    public void StopService()
    {
        _downloadCts?.Cancel();
        StopPolling();
        _client.StopSynchronously();
        IsServiceRunning = false;
    }

    private void StartPolling()
    {
        StopPolling();
        var cts = new CancellationTokenSource();
        _pollCts = cts;

        _ = Task.Run(async () =>
        {
            while (!cts.Token.IsCancellationRequested)
            {
                try
                {
                    var state = await _client.GetStateAsync(cts.Token).ConfigureAwait(false);
                    PostToUi(() => ApplyState(state));

                    if (state.Kind == TerracottaStateKind.Waiting)
                        break;
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    PostToUi(() =>
                    {
                        IsServiceRunning = false;
                        ErrorText = string.Format(Loc.Current.Get("mp.err.lostConnection"), ex.Message);
                        StateKind = TerracottaStateKind.Exception;
                    });
                    break;
                }

                try
                {
                    await Task.Delay(600, cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, cts.Token);
    }

    private void StopPolling()
    {
        var cts = Interlocked.Exchange(ref _pollCts, null);
        if (cts is null) return;
        try { cts.Cancel(); } catch { }
        cts.Dispose();
    }

    private void ApplyState(TerracottaState state)
    {
        if (state.Kind == TerracottaStateKind.Waiting)
        {
            RoomCode = "";
            GuestUrl = "";
            DifficultyText = "";
            ErrorText = "";
            Profiles.Clear();
            OnPropertyChanged(nameof(HasProfiles));
            StateKind = TerracottaStateKind.Waiting;
            return;
        }

        if (!string.IsNullOrEmpty(state.RoomCode))
            RoomCode = state.RoomCode;

        if (!string.IsNullOrEmpty(state.Url))
            GuestUrl = state.Url;
        else if (state.Kind != TerracottaStateKind.GuestOk)
            GuestUrl = "";

        DifficultyText = state.Kind == TerracottaStateKind.GuestStarting
            ? state.Difficulty switch
            {
                TerracottaDifficulty.Easiest => Loc.Current.Get("mp.difficulty.easiest"),
                TerracottaDifficulty.Simple => Loc.Current.Get("mp.difficulty.simple"),
                TerracottaDifficulty.Medium => Loc.Current.Get("mp.difficulty.medium"),
                TerracottaDifficulty.Tough => Loc.Current.Get("mp.difficulty.tough"),
                _ => "",
            }
            : "";

        if (state.Kind == TerracottaStateKind.Exception)
        {
            ErrorText = state.ExceptionKind switch
            {
                TerracottaExceptionKind.PingHostFail => Loc.Current.Get("mp.exc.pingHostFail"),
                TerracottaExceptionKind.PingHostRst => Loc.Current.Get("mp.exc.pingHostRst"),
                TerracottaExceptionKind.GuestEasytierCrash => Loc.Current.Get("mp.exc.guestCrash"),
                TerracottaExceptionKind.HostEasytierCrash => Loc.Current.Get("mp.exc.hostCrash"),
                TerracottaExceptionKind.PingServerRst => Loc.Current.Get("mp.exc.pingServerRst"),
                TerracottaExceptionKind.ScaffoldingInvalidResponse => Loc.Current.Get("mp.exc.invalidResp"),
                _ => Loc.Current.Get("mp.exc.unknown"),
            };
        }

        var expected = state.Profiles
            .Select(p => new MultiplayerProfileItem(
                string.IsNullOrWhiteSpace(p.Name) ? "?" : p.Name,
                p.Vendor,
                p.Kind == "HOST" ? Loc.Current.Get("mp.role.host") : Loc.Current.Get("mp.role.guest"),
                p.Kind == "HOST"))
            .ToList();

        if (!ProfilesEqual(Profiles, expected))
        {
            Profiles.Clear();
            foreach (var item in expected) Profiles.Add(item);
            OnPropertyChanged(nameof(HasProfiles));
        }

        StateKind = state.Kind;
    }

    private static bool ProfilesEqual(IReadOnlyList<MultiplayerProfileItem> current, IReadOnlyList<MultiplayerProfileItem> next)
    {
        if (current.Count != next.Count) return false;
        for (var i = 0; i < current.Count; i++)
        {
            if (current[i] != next[i]) return false;
        }
        return true;
    }

    private string? SafePlayerName()
    {
        try
        {
            var name = _getPlayerName();
            return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        }
        catch
        {
            return null;
        }
    }

    private List<string> ParseCustomNodes()
    {
        if (string.IsNullOrWhiteSpace(CustomNodesText)) return [];
        return CustomNodesText
            .Split(['\r', '\n', ',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
    }

    private void PostToUi(Action action)
    {
        if (_uiContext is not null && SynchronizationContext.Current != _uiContext)
            _uiContext.Post(_ => action(), null);
        else
            action();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopPolling();
        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        _client.Dispose();
    }
}
