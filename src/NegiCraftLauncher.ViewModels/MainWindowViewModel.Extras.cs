using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NegiCraftLauncher.Core.Modrinth;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.ViewModels;

public partial class MainWindowViewModel
{
    // ==========================================================
    // 网络代理、启动器更新检查与模组更新检查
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
            ProxyErrorText = "请输入代理地址（如 http://127.0.0.1:7890）";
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

    public string CheckUpdateButtonText => IsCheckingUpdate ? "检查中…" : "检查更新";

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
        UpdateStatusText = "正在检查最新版本…";

        try
        {
            var checker = new UpdateChecker();
            var info = await checker.CheckAsync(_launcher.Version);
            if (info.HasUpdate)
            {
                UpdateStatusText = $"发现新版本 v{info.LatestVersion}";
                var go = await ShowDialogAsync(
                    "发现新版本",
                    $"当前版本 {_launcher.Version}，最新版本 {info.LatestVersion}。\n是否前往 GitHub Releases 查看更新？",
                    null, null, "前往下载");
                if (go is not null && !string.IsNullOrWhiteSpace(info.ReleaseUrl))
                {
                    OpenResDetailLink(info.ReleaseUrl);
                }
            }
            else
            {
                UpdateStatusText = $"已是最新版本（{_launcher.Version}）";
                ShowBanner($"当前已是最新版本（{_launcher.Version}）。");
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText = "检查失败";
            ShowBanner($"检查更新失败：{ex.Message}");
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
            ShowBanner("请先选择一个实例。");
            return;
        }

        var modsDir = Path.Combine(_launcher.Instances.GameDirectoryFor(instance.Source), "mods");
        if (!Directory.Exists(modsDir))
        {
            ShowBanner("当前实例没有 mods 目录。");
            return;
        }

        var jars = Directory.EnumerateFiles(modsDir, "*.jar").ToList();
        if (jars.Count == 0)
        {
            ShowBanner("当前实例没有已安装的模组。");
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
                ShowBanner("所有可识别的 Modrinth 模组均已是最新版本。");
            }
            else
            {
                var names = string.Join("、", updates.Take(5).Select(u => u.LatestFileName));
                var suffix = updates.Count > 5 ? $" 等 {updates.Count} 个" : $"（共 {updates.Count} 个）";
                ShowBanner($"发现模组更新{suffix}：{names}");
            }
        }
        catch (Exception ex)
        {
            ShowBanner($"检查模组更新失败：{ex.Message}");
        }
    }
}
