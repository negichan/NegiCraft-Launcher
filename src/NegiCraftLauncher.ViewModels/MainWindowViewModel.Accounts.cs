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
    // Accounts
    // ==========================================================

    [ObservableProperty]
    private PixelBuffer? _avatarBitmap;

    public ObservableCollection<AccountModel> Accounts { get; } = new();

    public bool HasAccounts => Accounts.Count > 0;

    [ObservableProperty]
    private AccountModel? _currentAccount;

    /// <summary>Drives the home 3D preview: with no account there is nobody to render.</summary>
    public bool HasAccount => CurrentAccount is not null;

    [ObservableProperty]
    private bool _isAccPopOpen;

    /// <summary>
    /// 悬停侧栏底部头像弹出的账户信息卡。与 <see cref="IsAccPopOpen"/>（点出来的账户列表）
    /// 互斥：列表开着时不显示这张卡，反过来点头像开列表时这张卡也让位。
    /// 开合由 view 侧的悬停轮询驱动，这里只存状态。
    /// </summary>
    [ObservableProperty]
    private bool _isAccountInfoOpen;

    /// <summary>信息卡上的账户名。没有账户时说清楚是"未登录"，别留一片空白。</summary>
    public string AccountInfoName => CurrentAccount?.Name ?? NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.notLoggedIn");

    /// <summary>信息卡上的登录方式；一个账户都没有时，这行改成引导去添加。</summary>
    public string AccountInfoType => CurrentAccount?.Type ?? NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.typeEmpty");

    public string AccountInfoTypeShort => CurrentAccount?.TypeShort ?? NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.notLoggedIn");

    public string AccountInfoHint => NegiCraftLauncher.Core.Localization.Loc.Current.Get(CurrentAccount is null ? "acc.hint.empty" : "acc.hint.manage");

    public bool HasCurrentAccount => CurrentAccount is not null;

    // ---- 添加离线账户弹窗（缓存优先 + 防抖节流预览皮肤头像） ----
    private const int OfflinePreviewDebounceMs = 260;
    private const int OfflinePreviewThrottleMs = 350;
    private static readonly TimeSpan OfflineMissCacheTtl = TimeSpan.FromMinutes(2);

    private CancellationTokenSource? _offlinePreviewCts;
    private int _offlinePreviewSeq;
    private string? _lastFetchedOfflineName;
    private bool _offlineFetchStarted;
    private long _lastOfflineOnlineFetchTick;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _offlineMissCache =
        new(StringComparer.OrdinalIgnoreCase);

    [ObservableProperty]
    private bool _isOfflineAccountDialogOpen;

    [ObservableProperty]
    private string _offlineAccountInput = "";

    [ObservableProperty]
    private PixelBuffer? _offlineAvatarBitmap;

    public string OfflineTrimmedName => OfflineAccountInput.Trim();

    public int OfflineInputLength => OfflineTrimmedName.Length;

    public string OfflineInputLengthText => $"{OfflineInputLength}/16";

    public bool IsOfflineInputEmpty => OfflineTrimmedName.Length == 0;

    public bool IsOfflineInputValid => OfflineAccountFactory.IsValidPlayerName(OfflineTrimmedName);

    public bool IsOfflineInputInvalid => !IsOfflineInputEmpty && !IsOfflineInputValid;

    public bool IsOfflineDuplicateName =>
        IsOfflineInputValid &&
        Accounts.Any(a => !a.IsMicrosoft &&
                          string.Equals(a.Name, OfflineTrimmedName, StringComparison.OrdinalIgnoreCase));

    public string OfflineConfirmButtonText =>
        NegiCraftLauncher.Core.Localization.Loc.Current.Get(IsOfflineDuplicateName ? "acc.offline.confirmSwitch" : "acc.offline.confirmAdd");

    public bool HasOfflineInlineHint => IsOfflineInputInvalid || IsOfflineDuplicateName;

    public string OfflineInlineHintText =>
        IsOfflineInputInvalid
            ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.offline.invalid")
            : IsOfflineDuplicateName
                ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.offline.duplicate")
                : "";

    partial void OnIsOfflineAccountDialogOpenChanged(bool value)
    {
        if (!value)
        {
            CancelOfflinePreview();
        }
    }

    partial void OnOfflineAccountInputChanged(string value)
    {
        NotifyOfflinePreviewMetadata();
        ScheduleOfflinePreview(immediate: false);
    }

    private void NotifyOfflinePreviewMetadata()
    {
        OnPropertyChanged(nameof(OfflineTrimmedName));
        OnPropertyChanged(nameof(OfflineInputLength));
        OnPropertyChanged(nameof(OfflineInputLengthText));
        OnPropertyChanged(nameof(IsOfflineInputEmpty));
        OnPropertyChanged(nameof(IsOfflineInputValid));
        OnPropertyChanged(nameof(IsOfflineInputInvalid));
        OnPropertyChanged(nameof(IsOfflineDuplicateName));
        OnPropertyChanged(nameof(OfflineConfirmButtonText));
        OnPropertyChanged(nameof(HasOfflineInlineHint));
        OnPropertyChanged(nameof(OfflineInlineHintText));
    }

    private void CancelOfflinePreview()
    {
        _offlinePreviewSeq++;
        _offlineFetchStarted = false;
        var cts = Interlocked.Exchange(ref _offlinePreviewCts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    private void ScheduleOfflinePreview(bool immediate)
    {
        var name = OfflineTrimmedName;
        if (string.Equals(_lastFetchedOfflineName, name, StringComparison.OrdinalIgnoreCase) &&
            OfflineAccountFactory.IsValidPlayerName(name))
        {
            return;
        }

        CancelOfflinePreview();

        if (!OfflineAccountFactory.IsValidPlayerName(name))
        {
            _lastFetchedOfflineName = null;
            OfflineAvatarBitmap = NoAccountAvatar;
            return;
        }

        // 1. 内存缓存瞬时命中（零等待、零 IO、零网络）
        if (SkinRepository.TryGetCached(name) is { } cached)
        {
            var cachedPixels = SkinTexture.Decode(cached.Bytes)?.ToRenderPixels()
                               ?? DefaultSkins.Pixels(cached.IsSlim);
            OfflineAvatarBitmap = AvatarComposer.Create(cachedPixels);
            _lastFetchedOfflineName = name;
            return;
        }

        var cts = new CancellationTokenSource();
        _offlinePreviewCts = cts;
        var seq = _offlinePreviewSeq;
        _lastFetchedOfflineName = null;
        _ = FetchOfflinePreviewAsync(name, seq, immediate, cts);
    }

    /// <summary>输入框失焦时立即结束防抖并拉取该名称的皮肤头像。</summary>
    public void FetchOfflinePreviewNow()
    {
        if (!IsOfflineAccountDialogOpen || !IsOfflineInputValid) return;
        if (string.Equals(_lastFetchedOfflineName, OfflineTrimmedName, StringComparison.OrdinalIgnoreCase)) return;
        if (_offlineFetchStarted) return;
        ScheduleOfflinePreview(immediate: true);
    }

    private async Task FetchOfflinePreviewAsync(
        string name,
        int seq,
        bool immediate,
        CancellationTokenSource cts)
    {
        var ct = cts.Token;
        try
        {
            // 2. 先查本地缓存（磁盘缓存 / 内置皮肤），命中即刻上屏，无需等待防抖或节流。
            var local = await SkinRepository.TryGetLocalAsync(name, ct);
            if (seq != _offlinePreviewSeq || ct.IsCancellationRequested) return;

            if (local is not null)
            {
                var localPixels = SkinTexture.Decode(local.Data.Bytes)?.ToRenderPixels()
                                  ?? DefaultSkins.Pixels(local.Data.IsSlim);
                var localAvatar = AvatarComposer.Create(localPixels);
                await AppDispatcher.Current.InvokeAsync(() =>
                {
                    if (seq != _offlinePreviewSeq || ct.IsCancellationRequested) return;
                    _lastFetchedOfflineName = name;
                    _offlineFetchStarted = false;
                    OfflineAvatarBitmap = localAvatar;
                });
                return;
            }

            // 3. 短时负缓存：近期已确认拉不到的名字不再重复请求网络
            if (_offlineMissCache.TryGetValue(name, out var missUntil) && missUntil > DateTime.UtcNow)
            {
                var missAvatar = SkinRepository.IsSlimForPlayerName(name) ? NoAccountAvatar : DefaultAvatar;
                await AppDispatcher.Current.InvokeAsync(() =>
                {
                    if (seq != _offlinePreviewSeq || ct.IsCancellationRequested) return;
                    _lastFetchedOfflineName = name;
                    _offlineFetchStarted = false;
                    OfflineAvatarBitmap = missAvatar;
                });
                return;
            }

            // 4. 在线拉取前执行防抖 + 节流，防止连续输入频繁打外部接口
            if (!immediate)
            {
                await Task.Delay(OfflinePreviewDebounceMs, ct);
            }

            var lastTick = Interlocked.Read(ref _lastOfflineOnlineFetchTick);
            if (lastTick > 0)
            {
                var elapsedMs = Environment.TickCount64 - lastTick;
                var waitMs = OfflinePreviewThrottleMs - elapsedMs;
                if (waitMs > 0)
                {
                    await Task.Delay((int)waitMs, ct);
                }
            }

            if (seq != _offlinePreviewSeq || ct.IsCancellationRequested) return;
            _offlineFetchStarted = true;
            Interlocked.Exchange(ref _lastOfflineOnlineFetchTick, Environment.TickCount64);

            var result = await SkinRepository.GetOrFetchWithSourceAsync(name, forceRefresh: false, ct);
            if (seq != _offlinePreviewSeq || ct.IsCancellationRequested) return;

            PixelBuffer avatar;
            if (result is not null)
            {
                _offlineMissCache.TryRemove(name, out _);
                var pixels = SkinTexture.Decode(result.Data.Bytes)?.ToRenderPixels()
                             ?? DefaultSkins.Pixels(result.Data.IsSlim);
                avatar = AvatarComposer.Create(pixels);
            }
            else
            {
                _offlineMissCache[name] = DateTime.UtcNow.Add(OfflineMissCacheTtl);
                var isSlim = SkinRepository.IsSlimForPlayerName(name);
                avatar = isSlim ? NoAccountAvatar : DefaultAvatar;
            }

            await AppDispatcher.Current.InvokeAsync(() =>
            {
                if (seq != _offlinePreviewSeq || ct.IsCancellationRequested) return;
                _lastFetchedOfflineName = name;
                _offlineFetchStarted = false;
                OfflineAvatarBitmap = avatar;
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 输入继续变化或弹窗关闭，静默忽略。
        }
        catch
        {
            await AppDispatcher.Current.InvokeAsync(() =>
            {
                if (seq != _offlinePreviewSeq || ct.IsCancellationRequested) return;
                var isSlim = SkinRepository.IsSlimForPlayerName(name);
                _lastFetchedOfflineName = name;
                _offlineFetchStarted = false;
                OfflineAvatarBitmap = isSlim ? NoAccountAvatar : DefaultAvatar;
            });
        }
        finally
        {
            Interlocked.CompareExchange(ref _offlinePreviewCts, null, cts);
            cts.Dispose();
        }
    }

    partial void OnCurrentAccountChanged(AccountModel? value)
    {
        foreach (var a in Accounts) a.IsCurrent = ReferenceEquals(a, value);
        AvatarBitmap = value?.AvatarBitmap ?? NoAccountAvatar;
        OnPropertyChanged(nameof(HasAccount));
        OnPropertyChanged(nameof(HasCurrentAccount));
        OnPropertyChanged(nameof(ShowHomeSkinModel));
        OnPropertyChanged(nameof(EffectivePetName));
        OnPropertyChanged(nameof(AccountInfoName));
        OnPropertyChanged(nameof(AccountInfoType));
        OnPropertyChanged(nameof(AccountInfoTypeShort));
        OnPropertyChanged(nameof(AccountInfoHint));
    }

    [RelayCommand]
    private void ToggleAccPop()
    {
        IsAccPopOpen = !IsAccPopOpen;
        // 悬停信息卡和点出来的列表不同时在场：头像正悬着的时候点头，这张卡先让位。
        IsAccountInfoOpen = false;
        IsInstPopOpen = false;
    }

    [RelayCommand]
    private void SelectAccount(AccountModel account)
    {
        CurrentAccount = account;
        _launcher.Accounts.SetCurrent(account.Source);
        IsAccPopOpen = false;
    }

    [RelayCommand]
    private void AddOfflineAccount()
    {
        IsAccPopOpen = false;
        IsAccountInfoOpen = false;
        CancelOfflinePreview();
        _lastFetchedOfflineName = null;
        OfflineAccountInput = "";
        OfflineAvatarBitmap = NoAccountAvatar;
        NotifyOfflinePreviewMetadata();
        IsOfflineAccountDialogOpen = true;
    }

    [RelayCommand]
    private void ConfirmOfflineAccount()
    {
        if (!IsOfflineInputValid) return;
        var name = OfflineTrimmedName;
        CancelOfflinePreview();
        IsOfflineAccountDialogOpen = false;
        _launcher.Accounts.AddOffline(name);
        RefreshAccounts();
    }

    [RelayCommand]
    private void CancelOfflineAccount()
    {
        CancelOfflinePreview();
        IsOfflineAccountDialogOpen = false;
    }

    [RelayCommand]
    private void OpenOfficialBuyPage() =>
        OpenResDetailLink("https://www.minecraft.net/get-minecraft");

    // ---- 添加微软账户弹窗（标准 OAuth 2.0 设备码流程，Client ID 由用户自行配置） ----
    private CancellationTokenSource? _msLoginCts;
    private SemaphoreSlim? _msPollSignal;
    private int _msLoginSeq;

    [ObservableProperty]
    private bool _isMicrosoftLoginDialogOpen;

    [ObservableProperty]
    private bool _isMsLoginBusy;

    [ObservableProperty]
    private bool _hasMsDeviceCode;

    [ObservableProperty]
    private string _msUserCode = "";

    [ObservableProperty]
    private string _msVerificationUri = "";

    [ObservableProperty]
    private string _msStatusText = "";

    [ObservableProperty]
    private string _msErrorText = "";

    [ObservableProperty]
    private string _msCountdownText = "";

    public bool HasMsStatusText => !string.IsNullOrWhiteSpace(MsStatusText);
    public bool HasMsErrorText => !string.IsNullOrWhiteSpace(MsErrorText);
    public bool HasMsCountdownText => !string.IsNullOrWhiteSpace(MsCountdownText);
    public bool CanRetryMsLogin => !IsMsLoginBusy && HasMsErrorText;

    partial void OnIsMicrosoftLoginDialogOpenChanged(bool value)
    {
        if (!value)
        {
            CancelMicrosoftLoginFlow();
        }
    }

    partial void OnIsMsLoginBusyChanged(bool value) =>
        OnPropertyChanged(nameof(CanRetryMsLogin));

    partial void OnMsStatusTextChanged(string value) =>
        OnPropertyChanged(nameof(HasMsStatusText));

    partial void OnMsErrorTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasMsErrorText));
        OnPropertyChanged(nameof(CanRetryMsLogin));
    }

    partial void OnMsCountdownTextChanged(string value) =>
        OnPropertyChanged(nameof(HasMsCountdownText));

    private void CancelMicrosoftLoginFlow()
    {
        _msLoginSeq++;
        var cts = Interlocked.Exchange(ref _msLoginCts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }
        // 不在此处 Dispose：后台异步流程可能仍在等待，交给 StartMicrosoftLoginAsync 的 finally 释放。
        _msPollSignal = null;
        IsMsLoginBusy = false;
    }

    /// <summary>用户切回启动器窗口时立即唤醒一次设备码轮询，避免多等一个轮询周期。</summary>
    public void NotifyMicrosoftLoginWindowActivated()
    {
        if (!IsMicrosoftLoginDialogOpen || !IsMsLoginBusy || !HasMsDeviceCode) return;
        if (_msPollSignal is { CurrentCount: 0 } signal)
        {
            try { signal.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private void ResetMicrosoftLoginState()
    {
        HasMsDeviceCode = false;
        MsUserCode = "";
        MsVerificationUri = "";
        MsStatusText = "";
        MsErrorText = "";
        MsCountdownText = "";
    }

    [RelayCommand]
    private async Task AddMicrosoftAccountAsync()
    {
        IsAccPopOpen = false;
        IsAccountInfoOpen = false;
        CancelMicrosoftLoginFlow();
        ResetMicrosoftLoginState();
        IsMicrosoftLoginDialogOpen = true;
        await StartMicrosoftLoginAsync();
    }

    [RelayCommand]
    private void CancelMicrosoftLogin()
    {
        CancelMicrosoftLoginFlow();
        IsMicrosoftLoginDialogOpen = false;
    }

    [RelayCommand]
    private void CopyMicrosoftCode()
    {
        if (string.IsNullOrWhiteSpace(MsUserCode)) return;
        CopyTextRequested?.Invoke(MsUserCode);
        ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.copied"));
    }

    [RelayCommand]
    private void OpenMicrosoftVerificationUrl()
    {
        if (!string.IsNullOrWhiteSpace(MsUserCode))
        {
            CopyTextRequested?.Invoke(MsUserCode);
            MsStatusText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.copiedHint");
        }
        OpenResDetailLink(MsVerificationUri);
    }

    [RelayCommand]
    private async Task StartMicrosoftLoginAsync()
    {
        if (IsMsLoginBusy) return;

        var clientId = MicrosoftAuthConfig.ResolveClientId();
        if (string.IsNullOrEmpty(clientId))
        {
#if DEBUG
            MsErrorText = string.Format(
                NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.err.noClientIdDebug"),
                MicrosoftAuthConfig.EnvVarName);
#else
            MsErrorText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.err.noClientIdRelease");
#endif
            return;
        }

        if (!MicrosoftAuthConfig.IsLikelyValidClientId(clientId))
        {
            MsErrorText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.err.invalidClientId");
            return;
        }

        CancelMicrosoftLoginFlow();
        ResetMicrosoftLoginState();

        var cts = new CancellationTokenSource();
        using var pollSignal = new SemaphoreSlim(0, 1);
        _msLoginCts = cts;
        _msPollSignal = pollSignal;
        var seq = _msLoginSeq;
        IsMsLoginBusy = true;
        MsStatusText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.fetching");

        CancellationTokenSource? countdownCts = null;
        try
        {
            var client = new MicrosoftAuthClient();
            var deviceCode = await client.RequestDeviceCodeAsync(clientId, cts.Token);
            if (seq != _msLoginSeq || cts.IsCancellationRequested) return;

            MsUserCode = deviceCode.UserCode;
            MsVerificationUri = deviceCode.VerificationUri;
            HasMsDeviceCode = true;
            MsStatusText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.openAndEnter");

            countdownCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Max(30, deviceCode.ExpiresInSeconds));
            _ = UpdateMicrosoftCountdownAsync(deadline, seq, countdownCts.Token);

            var statusProgress = new Progress<string>(msg =>
            {
                if (seq == _msLoginSeq && !cts.IsCancellationRequested)
                {
                    MsStatusText = msg;
                }
            });

            var oauth = await client.PollDeviceCodeTokenAsync(clientId, deviceCode, statusProgress, cts.Token, pollSignal);
            countdownCts.Cancel();
            MsCountdownText = "";

            if (seq != _msLoginSeq || cts.IsCancellationRequested) return;

            HasMsDeviceCode = false;
            MsStatusText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.completing");

            var account = await client.CompleteLoginFromOAuthAsync(clientId, oauth, statusProgress, cts.Token);
            if (seq != _msLoginSeq || cts.IsCancellationRequested) return;

            _launcher.Accounts.Add(account);
            IsMicrosoftLoginDialogOpen = false;
            RefreshAccounts();
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.loggedIn"), account.Name));
        }
        catch (MicrosoftAuthException ex) when (ex.Kind == MicrosoftAuthErrorKind.Cancelled)
        {
            // 用户主动取消或关闭弹窗，静默结束。
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // 用户主动取消或关闭弹窗，静默结束。
        }
        catch (MicrosoftAuthException ex)
        {
            if (seq != _msLoginSeq) return;
            HasMsDeviceCode = false;
            MsStatusText = "";
            MsCountdownText = "";
            MsErrorText = ex.Message;
        }
        catch (Exception ex)
        {
            if (seq != _msLoginSeq) return;
            HasMsDeviceCode = false;
            MsStatusText = "";
            MsCountdownText = "";
            MsErrorText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.failed"), ex.Message);
        }
        finally
        {
            countdownCts?.Cancel();
            countdownCts?.Dispose();
            Interlocked.CompareExchange(ref _msLoginCts, null, cts);
            cts.Dispose();
            if (seq == _msLoginSeq)
            {
                IsMsLoginBusy = false;
                _msPollSignal = null;
            }
        }
    }

    private async Task UpdateMicrosoftCountdownAsync(
        DateTimeOffset deadline,
        int seq,
        CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && seq == _msLoginSeq)
            {
                var remaining = deadline - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    await AppDispatcher.Current.InvokeAsync(() =>
                    {
                        if (seq == _msLoginSeq) MsCountdownText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.expiring");
                    });
                    return;
                }

                var text = string.Format(
                    NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.remaining"),
                    $"{(int)remaining.TotalMinutes:D2}",
                    $"{remaining.Seconds:D2}");
                await AppDispatcher.Current.InvokeAsync(() =>
                {
                    if (seq == _msLoginSeq) MsCountdownText = text;
                });
                await Task.Delay(1000, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // 授权完成或取消。
        }
    }

    [RelayCommand]
    private async Task RemoveAccountAsync(AccountModel account)
    {
        IsAccPopOpen = false;

        var ok = await ShowDialogAsync(
            NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.remove.title"),
            string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.remove.message"), account.Name, account.Type),
            null, null,
            NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.common.delete"),
            isDanger: true);
        if (ok is null) return;

        _launcher.Accounts.Remove(account.Source);
        RefreshAccounts();
    }

    private void RefreshAccounts()
    {
        var currentId = _launcher.Accounts.Current?.Id;

        Accounts.Clear();
        foreach (var account in _launcher.Accounts.Accounts)
        {
            var isSlim = SkinRepository.IsSlimForPlayerName(account.Name);
            var initialAvatar = isSlim ? NoAccountAvatar : DefaultAvatar;
            var model = new AccountModel(account) { AvatarBitmap = initialAvatar };
            Accounts.Add(model);
            _ = LoadAvatarAsync(model);
        }

        CurrentAccount = Accounts.FirstOrDefault(a => a.Id == currentId) ?? Accounts.FirstOrDefault();
        AvatarBitmap = CurrentAccount?.AvatarBitmap ?? NoAccountAvatar;
        OnPropertyChanged(nameof(HasAccounts));
    }

    private static PixelBuffer DefaultAvatar { get; } = AvatarComposer.Create(DefaultSkins.Pixels(slim: false));

    /// <summary>Shown in the sidebar while there is no account at all, or as the initial Alex placeholder.</summary>
    private static PixelBuffer NoAccountAvatar { get; } = AvatarComposer.Create(DefaultSkins.Pixels(slim: true));

    private async Task LoadAvatarAsync(AccountModel model)
    {
        var skinData = await SkinRepository.GetOrFetchFromUrlAsync(
            model.Name,
            model.Source.SkinUrl,
            model.Source.IsSlimSkin);

        var pixels = skinData is not null
            ? SkinTexture.Decode(skinData.Bytes)?.ToRenderPixels()
            : null;

        pixels ??= DefaultSkins.Pixels(skinData?.IsSlim ?? SkinRepository.IsSlimForPlayerName(model.Name));

        var avatar = AvatarComposer.Create(pixels);
        await AppDispatcher.Current.InvokeAsync(() =>
        {
            model.AvatarBitmap = avatar;
            if (ReferenceEquals(model, CurrentAccount))
            {
                AvatarBitmap = avatar;
            }
        });
    }

}
