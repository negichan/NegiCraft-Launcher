using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NegiCraftLauncher.Core.Auth;
using NegiCraftLauncher.Core.Modrinth;
using NegiCraftLauncher.Core.Net;
using NegiCraftLauncher.Raster;

namespace NegiCraftLauncher.ViewModels;

public partial class MainWindowViewModel
{
    // ==========================================================
    // 网络代理、启动器更新检查、模组更新检查、外置登录与皮肤管理
    // ==========================================================

    [ObservableProperty]
    private bool _proxyEnabled;

    [ObservableProperty]
    private string _proxyUrl = "";

    [ObservableProperty]
    private string _proxyErrorText = "";

    public bool HasProxyError => !string.IsNullOrWhiteSpace(ProxyErrorText);

    partial void OnProxyEnabledChanged(bool value)
    {
        ValidateProxy();
        PersistSettings();
    }

    partial void OnProxyUrlChanged(string value)
    {
        ValidateProxy();
        PersistSettings();
    }

    private void ValidateProxy()
    {
        if (!ProxyEnabled)
        {
            ProxyErrorText = "";
        }
        else if (string.IsNullOrWhiteSpace(ProxyUrl))
        {
            ProxyErrorText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("proxy.err.empty");
        }
        else if (!NclHttp.TryValidateProxyUrl(ProxyUrl, out var error))
        {
            ProxyErrorText = error;
        }
        else
        {
            ProxyErrorText = "";
        }

        OnPropertyChanged(nameof(HasProxyError));
    }

    [ObservableProperty]
    private bool _isCheckingUpdate;

    [ObservableProperty]
    private string _updateStatusText = "";

    public bool CanCheckUpdate => !IsCheckingUpdate && !IsUpdatingLauncher;

    public string CheckUpdateButtonText => IsCheckingUpdate
        ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("about.checkingUpdate")
        : NegiCraftLauncher.Core.Localization.Loc.Current.Get("about.checkUpdate");

    [ObservableProperty]
    private bool _isUpdatingLauncher;

    partial void OnIsCheckingUpdateChanged(bool value)
    {
        OnPropertyChanged(nameof(CanCheckUpdate));
        OnPropertyChanged(nameof(CheckUpdateButtonText));
    }

    partial void OnIsUpdatingLauncherChanged(bool value) =>
        OnPropertyChanged(nameof(CanCheckUpdate));

    private bool _startupUpdateChecked;

    /// <summary>启动后延迟静默检查更新：仅在发现新版本时弹窗，无更新或网络失败不打扰用户。</summary>
    public async Task CheckLauncherUpdateOnStartupAsync()
    {
        if (_startupUpdateChecked) return;
        _startupUpdateChecked = true;

        await Task.Delay(1200);
        await CheckLauncherUpdateCoreAsync(silent: true);
    }

    [RelayCommand]
    private Task CheckLauncherUpdateAsync() => CheckLauncherUpdateCoreAsync(silent: false);

    private async Task CheckLauncherUpdateCoreAsync(bool silent)
    {
        if (IsCheckingUpdate || IsUpdatingLauncher) return;
        IsCheckingUpdate = true;
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        if (!silent)
            UpdateStatusText = l.Get("update.checking");

        try
        {
            var checker = new UpdateChecker();
            var info = await checker.CheckAsync(_launcher.Version);
            if (info.HasUpdate)
            {
                UpdateStatusText = string.Format(l.Get("update.foundShort"), info.LatestVersion);

                // 启动时如果用户正在操作其它对话框，仅更新状态文本，不强行顶掉当前弹窗
                if (silent && _dialogTcs is not null) return;

                var canAuto = LauncherUpdater.CanSelfUpdate() &&
                              !string.IsNullOrWhiteSpace(info.DownloadUrl) &&
                              info.DownloadUrl.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

                var message = string.Format(
                    l.Get(canAuto ? "update.foundMessageAuto" : "update.foundMessage"),
                    _launcher.Version, info.LatestVersion);
                var highlights = UpdateChecker.ExtractReleaseHighlights(info.ReleaseNotes);
                if (!string.IsNullOrWhiteSpace(highlights))
                {
                    message = $"{message}\n\n{highlights}";
                }

                var go = await ShowDialogAsync(
                    l.Get("update.foundTitle"),
                    message,
                    null, null,
                    l.Get(canAuto ? "update.installNowBtn" : "update.foundBtn"));
                if (go is null) return;

                if (canAuto)
                    await StartLauncherUpdateTaskAsync(info);
                else if (!string.IsNullOrWhiteSpace(info.ReleaseUrl))
                    OpenResDetailLink(info.ReleaseUrl);
            }
            else
            {
                UpdateStatusText = l.Get("update.latestShort");
                if (!silent)
                    ShowBanner(string.Format(l.Get("update.latestBanner"), _launcher.Version));
            }
        }
        catch (Exception ex)
        {
            if (!silent)
            {
                UpdateStatusText = l.Get("update.checkFailedShort");
                ShowBanner(string.Format(l.Get("update.checkFailedBanner"), ex.Message));
            }
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    private async Task StartLauncherUpdateTaskAsync(LauncherUpdateInfo info)
    {
        if (IsUpdatingLauncher) return;
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;

        var task = BeginTask(string.Format(l.Get("update.taskName"), info.LatestVersion));
        task.Retry = ct => RunLauncherUpdateTaskAsync(info, task, ct);

        AppDispatcher.Current.Post(() => IsDlPopOpen = true);
        ShowBanner(string.Format(l.Get("update.queuedBanner"), info.LatestVersion));

        await RunLauncherUpdateTaskAsync(info, task, task.Cts!.Token);
    }

    private async Task RunLauncherUpdateTaskAsync(LauncherUpdateInfo info, DownloadTaskModel task, CancellationToken ct)
    {
        if (IsUpdatingLauncher) return;
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;

        IsUpdatingLauncher = true;
        task.Outcome = null;
        task.Progress = 0;
        task.PercentText = "0%";
        task.Status = string.Format(l.Get("update.downloading"), "0");
        UpdateStatusText = string.Format(l.Get("update.downloading"), "0");

        try
        {
            var targetPath = LauncherUpdater.GetDownloadTargetPath(info.AssetName);
            var checker = new UpdateChecker();
            var progress = new Progress<double>(percent => AppDispatcher.Current.Post(() =>
            {
                if (ct.IsCancellationRequested || task.IsFinished) return;
                task.Progress = percent;
                task.PercentText = $"{percent:0}%";
                var status = percent >= 100
                    ? l.Get("update.verifying")
                    : string.Format(l.Get("update.downloading"), $"{percent:0}");
                task.Status = status;
                UpdateStatusText = status;
            }));

            await checker.DownloadAsync(info, targetPath, progress, ct);
            if (ct.IsCancellationRequested)
                throw new OperationCanceledException(ct);

            var restarting = l.Get("update.restarting");
            FinishTask(task, restarting);
            UpdateStatusText = restarting;

            if (!LauncherUpdater.TryScheduleReplaceAndRestart(targetPath, out var error))
                throw new InvalidOperationException(error);

            ExitApplicationRequested?.Invoke();
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            EndTask(task, ex);
            UpdateStatusText = l.Get("update.canceled");
        }
        catch (Exception ex)
        {
            FailTask(task, ex);
            UpdateStatusText = l.Get("update.checkFailedShort");
            ShowBanner(string.Format(l.Get("update.failedBanner"), ex.Message));
            if (!string.IsNullOrWhiteSpace(info.ReleaseUrl))
                OpenResDetailLink(info.ReleaseUrl);
        }
        finally
        {
            IsUpdatingLauncher = false;
        }
    }

    [RelayCommand]
    private async Task CheckCurrentInstanceModUpdatesAsync()
    {
        if (CurrentInstance is not { } instance)
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("modUpdate.noInstance"));
            return;
        }

        var modsDir = Path.Combine(_launcher.Instances.GameDirectoryFor(instance.Source), "mods");
        if (!Directory.Exists(modsDir))
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("modUpdate.noModsDir"));
            return;
        }

        var jars = Directory.EnumerateFiles(modsDir, "*.jar").ToList();
        if (jars.Count == 0)
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("modUpdate.noMods"));
            return;
        }

        var loader = instance.Source.Loader?.Trim().ToLowerInvariant() switch
        {
            "fabric" => "fabric",
            "quilt" => "quilt",
            "forge" => "forge",
            "neoforge" => "neoforge",
            _ => null,
        };

        try
        {
            var checker = new ModrinthUpdateChecker();
            var updates = await checker.CheckUpdatesAsync(
                jars,
                instance.Source.VersionId,
                loader is null ? null : new[] { loader });

            if (updates.Count == 0)
            {
                ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("modUpdate.allLatest"));
            }
            else
            {
                var names = string.Join(", ", updates.Take(5).Select(u => u.LatestFileName));
                ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("modUpdate.found"), updates.Count, names));
            }
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("modUpdate.failed"), ex.Message));
        }
    }

    // ---- 外置登录（Yggdrasil / authlib-injector）弹窗 ----

    public sealed record ExternalAuthServerOption(string Name, string ApiRoot, string HostHint, bool IsCustom);

    public IReadOnlyList<ExternalAuthPreset> ExternalAuthPresets => AuthlibInjectorManager.Presets;

    private IReadOnlyList<ExternalAuthServerOption>? _externalAuthServerOptions;

    public IReadOnlyList<ExternalAuthServerOption> ExternalAuthServerOptions =>
        _externalAuthServerOptions ??= BuildExternalAuthServerOptions();

    private static IReadOnlyList<ExternalAuthServerOption> BuildExternalAuthServerOptions()
    {
        var list = new List<ExternalAuthServerOption>();
        foreach (var preset in AuthlibInjectorManager.Presets)
        {
            var host = Uri.TryCreate(preset.ApiRoot, UriKind.Absolute, out var uri) ? uri.Host : "";
            list.Add(new ExternalAuthServerOption(preset.Name, preset.ApiRoot, host, IsCustom: false));
        }
        list.Add(new ExternalAuthServerOption(
            NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ext.customServer"),
            "",
            "",
            IsCustom: true));
        return list;
    }

    private void RefreshExternalAuthServerOptions()
    {
        _externalAuthServerOptions = BuildExternalAuthServerOptions();
        OnPropertyChanged(nameof(ExternalAuthServerOptions));
        SelectedExternalAuthServer = MatchExternalAuthServerOption(ExternalAuthServerInput);
    }

    private ExternalAuthServerOption MatchExternalAuthServerOption(string? apiRoot)
    {
        var normalized = (apiRoot ?? "").Trim().TrimEnd('/');
        foreach (var opt in ExternalAuthServerOptions)
        {
            if (!opt.IsCustom && string.Equals(opt.ApiRoot.Trim().TrimEnd('/'), normalized, StringComparison.OrdinalIgnoreCase))
            {
                return opt;
            }
        }
        return ExternalAuthServerOptions[^1];
    }

    [ObservableProperty]
    private ExternalAuthServerOption? _selectedExternalAuthServer;

    public bool IsCustomExternalAuthServer => SelectedExternalAuthServer?.IsCustom == true;

    private bool _syncingExternalAuthServer;

    partial void OnSelectedExternalAuthServerChanged(ExternalAuthServerOption? value)
    {
        OnPropertyChanged(nameof(IsCustomExternalAuthServer));
        if (_syncingExternalAuthServer || value is null) return;
        _syncingExternalAuthServer = true;
        try
        {
            if (!value.IsCustom)
            {
                ExternalAuthServerInput = value.ApiRoot;
                return;
            }
            // 从预设切到自定义时清空预设 URL，方便直接输入
            var current = (ExternalAuthServerInput ?? "").Trim().TrimEnd('/');
            if (ExternalAuthPresets.Any(p => string.Equals(p.ApiRoot.Trim().TrimEnd('/'), current, StringComparison.OrdinalIgnoreCase)))
            {
                ExternalAuthServerInput = "";
            }
        }
        finally
        {
            _syncingExternalAuthServer = false;
        }
    }

    partial void OnExternalAuthServerInputChanged(string value)
    {
        if (_syncingExternalAuthServer) return;
        _syncingExternalAuthServer = true;
        try
        {
            var matched = MatchExternalAuthServerOption(value);
            if (!Equals(SelectedExternalAuthServer, matched))
            {
                SelectedExternalAuthServer = matched;
            }
        }
        finally
        {
            _syncingExternalAuthServer = false;
        }
    }

    [RelayCommand]
    private void ApplyExternalAuthPreset(string? apiRoot)
    {
        if (!string.IsNullOrWhiteSpace(apiRoot))
        {
            ExternalAuthServerInput = apiRoot;
            SelectedExternalAuthServer = MatchExternalAuthServerOption(apiRoot);
        }
    }

    [ObservableProperty]
    private bool _isExternalAuthDialogOpen;

    [ObservableProperty]
    private string _externalAuthServerInput = "https://littleskin.cn/api/yggdrasil";

    [ObservableProperty]
    private string _externalAuthUserInput = "";

    [ObservableProperty]
    private string _externalAuthPasswordInput = "";

    [ObservableProperty]
    private string _externalAuthErrorText = "";

    [ObservableProperty]
    private bool _isExternalAuthBusy;

    public bool HasExternalAuthError => !string.IsNullOrWhiteSpace(ExternalAuthErrorText);
    public bool CanSubmitExternalAuth => !IsExternalAuthBusy;
    public string ExternalAuthConfirmText =>
        NegiCraftLauncher.Core.Localization.Loc.Current.Get(IsExternalAuthBusy ? "acc.ext.loggingIn" : "acc.ext.login");

    partial void OnExternalAuthErrorTextChanged(string value) =>
        OnPropertyChanged(nameof(HasExternalAuthError));

    partial void OnIsExternalAuthBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanSubmitExternalAuth));
        OnPropertyChanged(nameof(ExternalAuthConfirmText));
    }

    [RelayCommand]
    private void OpenExternalAuthDialog()
    {
        IsAccPopOpen = false;
        IsAccountInfoOpen = false;
        ExternalAuthErrorText = "";
        ExternalAuthPasswordInput = "";
        RefreshExternalAuthServerOptions();
        IsExternalAuthDialogOpen = true;
    }

    [RelayCommand]
    private void CancelExternalAuth()
    {
        ExternalAuthPasswordInput = "";
        IsExternalAuthDialogOpen = false;
    }

    [RelayCommand]
    private async Task ConfirmExternalAuthAsync()
    {
        if (IsExternalAuthBusy) return;
        if (string.IsNullOrWhiteSpace(ExternalAuthServerInput) ||
            string.IsNullOrWhiteSpace(ExternalAuthUserInput) ||
            string.IsNullOrEmpty(ExternalAuthPasswordInput))
        {
            ExternalAuthErrorText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ext.err.required");
            return;
        }

        IsExternalAuthBusy = true;
        ExternalAuthErrorText = "";
        try
        {
            var client = new YggdrasilAuthClient();
            var profiles = await client.AuthenticateAsync(
                ExternalAuthServerInput,
                ExternalAuthUserInput,
                ExternalAuthPasswordInput);

            foreach (var profile in profiles)
            {
                _launcher.Accounts.Add(profile);
            }

            ExternalAuthPasswordInput = "";
            IsExternalAuthDialogOpen = false;
            RefreshAccounts();
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ext.loggedIn"), profiles[0].Name));
        }
        catch (Exception ex)
        {
            ExternalAuthErrorText = ex.Message;
        }
        finally
        {
            IsExternalAuthBusy = false;
        }
    }

    // ---- 皮肤导入 / 正版换肤 ----

    public async Task ImportSkinFileForCurrentAccountAsync(string pngPath)
    {
        if (CurrentAccount is not { } account)
        {
            ShowBanner("请先选择一个账户。");
            return;
        }

        try
        {
            var data = await SkinRepository.ImportLocalSkinAsync(account.Name, pngPath);
            if (account.IsMicrosoft)
            {
                await new SkinUploader().UploadMicrosoftSkinAsync(account.Source, pngPath, data.IsSlim);
            }

            var pixels = SkinTexture.Decode(data.Bytes)?.ToRenderPixels() ?? DefaultSkins.Pixels(data.IsSlim);
            var avatar = AvatarComposer.Create(pixels);
            account.AvatarBitmap = avatar;
            AvatarBitmap = avatar;
            ShowBanner(account.IsMicrosoft ? "已上传正版皮肤并更新预览。" : "已导入本地皮肤并更新预览。");
        }
        catch (Exception ex)
        {
            ShowBanner($"更换皮肤失败：{ex.Message}");
        }
    }
}
