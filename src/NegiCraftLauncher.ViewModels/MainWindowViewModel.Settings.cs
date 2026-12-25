using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NegiCraftLauncher.Core.Java;

namespace NegiCraftLauncher.ViewModels;

public partial class MainWindowViewModel
{
    // ==========================================================
    // 游戏设置（内存条 / 进程优先级 / GC / 全局参数）、下载限速与 Java 管理
    // ==========================================================

    [ObservableProperty]
    private bool _autoMemory;

    public bool IsManualMemory => !AutoMemory;

    [ObservableProperty]
    private double _systemMemoryTotalGb = 16;

    [ObservableProperty]
    private double _systemMemoryUsedGb = 8;

    [ObservableProperty]
    private int _recommendedMemoryMb = 4096;

    [ObservableProperty]
    private bool _isAdvancedGameSettingsOpen;

    public string AdvancedGameChevronKind => IsAdvancedGameSettingsOpen ? "ChevronUp" : "ChevronDown";

    partial void OnIsAdvancedGameSettingsOpenChanged(bool value) =>
        OnPropertyChanged(nameof(AdvancedGameChevronKind));

    [RelayCommand]
    private void ToggleAdvancedGameSettings() =>
        IsAdvancedGameSettingsOpen = !IsAdvancedGameSettingsOpen;

    /// <summary>自定义内存上限严格不超过当前剩余物理内存（至少 1 GB）。</summary>
    public int SystemMemoryMaxSliderGb =>
        Math.Max(1, (int)Math.Floor(Math.Max(1.0, SystemMemoryTotalGb - SystemMemoryUsedGb)));

    public int EffectiveMemoryMb
    {
        get
        {
            var raw = AutoMemory ? RecommendedMemoryMb : MaxMemoryGb * 1024;
            var maxAvailMb = Math.Max(512, (int)Math.Floor(Math.Max(0.5, SystemMemoryTotalGb - SystemMemoryUsedGb) * 1024.0));
            return Math.Min(raw, maxAvailMb);
        }
    }

    public string MemoryUsedLabel => $"{SystemMemoryUsedGb:F1} GB / {SystemMemoryTotalGb:F1} GB";

    public string MemoryAllocatedLabel => $"{EffectiveMemoryMb / 1024.0:F1} GB（剩余 {Math.Max(0, SystemMemoryTotalGb - SystemMemoryUsedGb):F1} GB）";

    public double MemoryUsedBarWidthRatio => SystemMemoryTotalGb > 0
        ? Math.Clamp(SystemMemoryUsedGb / SystemMemoryTotalGb, 0.0, 1.0)
        : 0;

    public double MemoryAllocBarWidthRatio => SystemMemoryTotalGb > 0
        ? Math.Clamp(EffectiveMemoryMb / 1024.0 / SystemMemoryTotalGb, 0.0, Math.Max(0.0, 1.0 - MemoryUsedBarWidthRatio))
        : 0;

    public double MemoryBarUsedPercent => MemoryUsedBarWidthRatio * 100.0;
    public double MemoryBarAllocPercent => MemoryAllocBarWidthRatio * 100.0;
    public double MemoryBarTotalUsedAndAllocPercent => Math.Clamp((MemoryUsedBarWidthRatio + MemoryAllocBarWidthRatio) * 100.0, 0.0, 100.0);

    public void RefreshSystemMemory()
    {
        var snap = SystemMemory.Read();
        SystemMemoryTotalGb = Math.Max(1.0, snap.TotalGb);
        SystemMemoryUsedGb = Math.Clamp(snap.UsedGb, 0.0, SystemMemoryTotalGb);
        RecommendedMemoryMb = SystemMemory.ComputeRecommendedMb(snap);
        var maxGb = SystemMemoryMaxSliderGb;
        if (MaxMemoryGb > maxGb) MaxMemoryGb = maxGb;
        NotifyMemoryVisuals();
    }

    private void NotifyMemoryVisuals()
    {
        OnPropertyChanged(nameof(IsManualMemory));
        OnPropertyChanged(nameof(SystemMemoryMaxSliderGb));
        OnPropertyChanged(nameof(EffectiveMemoryMb));
        OnPropertyChanged(nameof(MemoryUsedLabel));
        OnPropertyChanged(nameof(MemoryAllocatedLabel));
        OnPropertyChanged(nameof(MemoryUsedBarWidthRatio));
        OnPropertyChanged(nameof(MemoryAllocBarWidthRatio));
        OnPropertyChanged(nameof(MemoryBarUsedPercent));
        OnPropertyChanged(nameof(MemoryBarAllocPercent));
        OnPropertyChanged(nameof(MemoryBarTotalUsedAndAllocPercent));
        OnPropertyChanged(nameof(IsInstFollowGlobalMemory));
        OnPropertyChanged(nameof(InstEffectiveMemoryMb));
        OnPropertyChanged(nameof(InstMemoryAllocatedLabel));
        OnPropertyChanged(nameof(InstMemoryAllocBarWidthRatio));
        OnPropertyChanged(nameof(InstMemoryBarTotalUsedAndAllocPercent));
    }

    public bool IsInstFollowGlobalMemory => !ConfigInstCustomMemory;

    public int InstEffectiveMemoryMb
    {
        get
        {
            if (!ConfigInstCustomMemory) return EffectiveMemoryMb;
            var maxAvailMb = Math.Max(512, (int)Math.Floor(Math.Max(0.5, SystemMemoryTotalGb - SystemMemoryUsedGb) * 1024.0));
            return Math.Min(Math.Max(1, ConfigInstMemoryGb) * 1024, maxAvailMb);
        }
    }

    public string InstMemoryAllocatedLabel =>
        $"{InstEffectiveMemoryMb / 1024.0:F1} GB（剩余 {Math.Max(0, SystemMemoryTotalGb - SystemMemoryUsedGb):F1} GB）";

    public double InstMemoryAllocBarWidthRatio => SystemMemoryTotalGb > 0
        ? Math.Clamp(InstEffectiveMemoryMb / 1024.0 / SystemMemoryTotalGb, 0.0, Math.Max(0.0, 1.0 - MemoryUsedBarWidthRatio))
        : 0;

    public double InstMemoryBarTotalUsedAndAllocPercent =>
        Math.Clamp((MemoryUsedBarWidthRatio + InstMemoryAllocBarWidthRatio) * 100.0, 0.0, 100.0);

    [RelayCommand]
    private void SetInstMemoryMode(string? mode) =>
        ConfigInstCustomMemory = string.Equals(mode, "custom", StringComparison.OrdinalIgnoreCase);

    partial void OnAutoMemoryChanged(bool value)
    {
        NotifyMemoryVisuals();
        PersistSettings();
    }

    [RelayCommand]
    private void SetAutoMemory(string? mode) =>
        AutoMemory = string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase);

    [ObservableProperty]
    private string _processPriority = "normal";

    partial void OnProcessPriorityChanged(string value) => PersistSettings();

    [RelayCommand]
    private void SetProcessPriority(string? priority)
    {
        if (priority is "high" or "aboveNormal" or "normal" or "belowNormal" or "low")
            ProcessPriority = priority;
    }

    [ObservableProperty]
    private string _gcStrategy = "default";

    partial void OnGcStrategyChanged(string value) => PersistSettings();

    [RelayCommand]
    private void SetGcStrategy(string? strategy)
    {
        if (strategy is "default" or "g1gc" or "zgc")
            GcStrategy = strategy;
    }

    [ObservableProperty]
    private string _globalJvmArguments = "";

    partial void OnGlobalJvmArgumentsChanged(string value) => PersistSettings();

    [ObservableProperty]
    private string _globalGameArguments = "";

    partial void OnGlobalGameArgumentsChanged(string value) => PersistSettings();

    [ObservableProperty]
    private string _globalPreLaunchCommand = "";

    partial void OnGlobalPreLaunchCommandChanged(string value) => PersistSettings();

    [ObservableProperty]
    private int _downloadSpeedLimitMb;

    public string DownloadSpeedLimitText => DownloadSpeedLimitMb <= 0 ? "不限速" : $"{DownloadSpeedLimitMb} MB/s";

    partial void OnDownloadSpeedLimitMbChanged(int value)
    {
        OnPropertyChanged(nameof(DownloadSpeedLimitText));
        PersistSettings();
    }

    [ObservableProperty]
    private string _javaCountText = "共 0 个 Java";

    /// <summary>纯展示用的已检测 Java 列表（不含「自动」占位项）。</summary>
    public System.Collections.ObjectModel.ObservableCollection<JavaOptionModel> DetectedJavaList { get; } = new();

    [ObservableProperty]
    private JavaOptionModel? _selectedJavaOption;

    partial void OnSelectedJavaOptionChanged(JavaOptionModel? value)
    {
        if (_refreshingJavaOptions || value is null) return;
        SelectJava(value);
    }

    private bool _refreshingJavaOptions;

    [ObservableProperty]
    private JavaOptionModel? _selectedInstJavaOption;

    partial void OnSelectedInstJavaOptionChanged(JavaOptionModel? value)
    {
        if (_refreshingInstJavaOptions || value is null) return;
        SelectInstJava(value);
    }

    private bool _refreshingInstJavaOptions;

    // ==========================================================
    // 实例设置：PCL 风格模式下拉（Java / 窗口大小 / 折叠高级选项）
    // ==========================================================

    public sealed record ChoiceOption(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    public static IReadOnlyList<ChoiceOption> InstJavaModeChoices { get; } =
    [
        new("global", "跟随全局设置"),
        new("auto", "自动选择"),
        new("specific", "使用指定的 Java"),
    ];

    public static IReadOnlyList<ChoiceOption> InstWindowModeChoices { get; } =
    [
        new("default", "默认"),
        new("fullscreen", "全屏"),
        new("maximized", "最大化"),
        new("custom", "自定义尺寸"),
    ];

    public static IReadOnlyList<ChoiceOption> InstGcChoices { get; } =
    [
        new("global", "跟随全局设置"),
        new("default", "默认"),
        new("g1gc", "调优 G1GC"),
        new("zgc", "ZGC"),
    ];

    [ObservableProperty]
    private ChoiceOption _selectedInstJavaMode = InstJavaModeChoices[0];

    public bool IsInstSpecificJava => string.Equals(SelectedInstJavaMode.Value, "specific", StringComparison.Ordinal);

    partial void OnSelectedInstJavaModeChanged(ChoiceOption value)
    {
        OnPropertyChanged(nameof(IsInstSpecificJava));
        if (_suppressInstAutosave) return;
        ConfigInstCustomJava = IsInstSpecificJava;
        AutosaveInstance();
    }

    [ObservableProperty]
    private ChoiceOption _selectedInstWindowMode = InstWindowModeChoices[0];

    public bool IsInstCustomWindowSize => string.Equals(SelectedInstWindowMode.Value, "custom", StringComparison.Ordinal);

    partial void OnSelectedInstWindowModeChanged(ChoiceOption value)
    {
        OnPropertyChanged(nameof(IsInstCustomWindowSize));
        if (_suppressInstAutosave) return;
        ConfigInstCustomResolution = IsInstCustomWindowSize;
        AutosaveInstance();
    }

    [ObservableProperty]
    private ChoiceOption _selectedInstGcOption = InstGcChoices[0];

    partial void OnSelectedInstGcOptionChanged(ChoiceOption value) => AutosaveInstance();

    [ObservableProperty]
    private string _configInstExtraGameArgs = "";

    partial void OnConfigInstExtraGameArgsChanged(string value) => AutosaveInstance();

    [ObservableProperty]
    private string _configInstPreLaunchCmd = "";

    partial void OnConfigInstPreLaunchCmdChanged(string value) => AutosaveInstance();

    [ObservableProperty]
    private string _configInstPostExitCmd = "";

    partial void OnConfigInstPostExitCmdChanged(string value) => AutosaveInstance();

    [ObservableProperty]
    private bool _isAdvancedInstSettingsOpen;

    public string AdvancedInstChevronKind => IsAdvancedInstSettingsOpen ? "ChevronUp" : "ChevronDown";

    partial void OnIsAdvancedInstSettingsOpenChanged(bool value) =>
        OnPropertyChanged(nameof(AdvancedInstChevronKind));

    [RelayCommand]
    private void ToggleAdvancedInstSettings() =>
        IsAdvancedInstSettingsOpen = !IsAdvancedInstSettingsOpen;

    public string OfficialJavaRootPath => JavaRuntimeLocator.OfficialRuntimeRoot;

    [RelayCommand]
    private void RefreshJavaList()
    {
        JavaCountText = "正在扫描 Java…";
        StartJavaScan(refresh: true, updateGlobal: true, updateInst: true, bannerOnComplete: true);
    }

    [RelayCommand]
    private void RemoveCustomJava(JavaOptionModel? option)
    {
        if (option is null || string.IsNullOrWhiteSpace(option.Path)) return;
        _launcher.Settings.CustomJavaPaths.RemoveAll(p =>
            string.Equals(p, option.Path, StringComparison.OrdinalIgnoreCase));
        if (string.Equals(_launcher.Settings.JavaPath, option.Path, StringComparison.OrdinalIgnoreCase))
        {
            _launcher.Settings.JavaPath = null;
        }

        StartJavaScan(refresh: true, updateGlobal: true, updateInst: true, bannerOnComplete: false);
        PersistSettings();
    }

    [RelayCommand]
    private async Task InstallOfficialJavaAsync(string? majorText)
    {
        if (!int.TryParse(majorText, out var major) || major <= 0) return;
        ShowBanner($"正在后台下载官方 Java {major}…");
        await DownloadJavaCoreAsync(major, preferredComponent: null, showBannerOnSuccess: true, mirrorToLaunch: false);
    }

    [RelayCommand]
    private void OpenOfficialJavaDir()
    {
        try
        {
            Directory.CreateDirectory(OfficialJavaRootPath);
            Process.Start(new ProcessStartInfo(OfficialJavaRootPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowBanner($"无法打开 Java 目录：{ex.Message}");
        }
    }
}
