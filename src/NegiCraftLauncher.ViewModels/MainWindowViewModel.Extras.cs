using System;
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

    public bool CanCheckUpdate => !IsCheckingUpdate;

    public string CheckUpdateButtonText => IsCheckingUpdate
        ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("about.checkingUpdate")
        : NegiCraftLauncher.Core.Localization.Loc.Current.Get("about.checkUpdate");

    partial void OnIsCheckingUpdateChanged(bool value)
    {
        OnPropertyChanged(nameof(CanCheckUpdate));
        OnPropertyChanged(nameof(CheckUpdateButtonText));
    }

    [RelayCommand]
    private async Task CheckLauncherUpdateAsync()
    {
        if (IsCheckingUpdate) return;
        IsCheckingUpdate = true;
        UpdateStatusText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("update.checking");

        try
        {
            var checker = new UpdateChecker();
            var info = await checker.CheckAsync(_launcher.Version);
            if (info.HasUpdate)
            {
                var l = NegiCraftLauncher.Core.Localization.Loc.Current;
                UpdateStatusText = string.Format(l.Get("update.foundShort"), info.LatestVersion);
                var go = await ShowDialogAsync(
                    l.Get("update.foundTitle"),
                    string.Format(l.Get("update.foundMessage"), _launcher.Version, info.LatestVersion),
                    null, null, l.Get("update.foundBtn"));
                if (go is not null && !string.IsNullOrWhiteSpace(info.ReleaseUrl))
                {
                    OpenResDetailLink(info.ReleaseUrl);
                }
            }
            else
            {
                var l = NegiCraftLauncher.Core.Localization.Loc.Current;
                UpdateStatusText = l.Get("update.latestShort");
                ShowBanner(string.Format(l.Get("update.latestBanner"), _launcher.Version));
            }
        }
        catch (Exception ex)
        {
            var l = NegiCraftLauncher.Core.Localization.Loc.Current;
            UpdateStatusText = l.Get("update.checkFailedShort");
            ShowBanner(string.Format(l.Get("update.checkFailedBanner"), ex.Message));
        }
        finally
        {
            IsCheckingUpdate = false;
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
