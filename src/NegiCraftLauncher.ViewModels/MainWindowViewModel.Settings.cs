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

    [ObservableProperty]
    private bool _isAdvancedGeneralSettingsOpen;

    public string AdvancedGeneralChevronKind => IsAdvancedGeneralSettingsOpen ? "ChevronUp" : "ChevronDown";

    partial void OnIsAdvancedGeneralSettingsOpenChanged(bool value) =>
        OnPropertyChanged(nameof(AdvancedGeneralChevronKind));

    [RelayCommand]
    private void ToggleAdvancedGeneralSettings() =>
        IsAdvancedGeneralSettingsOpen = !IsAdvancedGeneralSettingsOpen;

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

    public string MemoryAllocatedLabel => string.Format(
        NegiCraftLauncher.Core.Localization.Loc.Current.Get("memory.allocatedFmt"),
        $"{EffectiveMemoryMb / 1024.0:F1}",
        $"{Math.Max(0, SystemMemoryTotalGb - SystemMemoryUsedGb):F1}");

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

    public string InstMemoryAllocatedLabel => string.Format(
        NegiCraftLauncher.Core.Localization.Loc.Current.Get("memory.allocatedFmt"),
        $"{InstEffectiveMemoryMb / 1024.0:F1}",
        $"{Math.Max(0, SystemMemoryTotalGb - SystemMemoryUsedGb):F1}");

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

    partial void OnProcessPriorityChanged(string value)
    {
        OnPropertyChanged(nameof(SelectedProcessPriorityChoice));
        PersistSettings();
    }

    [RelayCommand]
    private void SetProcessPriority(string? priority)
    {
        if (priority is "high" or "aboveNormal" or "normal" or "belowNormal" or "low")
            ProcessPriority = priority;
    }

    [ObservableProperty]
    private string _gcStrategy = "default";

    partial void OnGcStrategyChanged(string value)
    {
        OnPropertyChanged(nameof(SelectedGcStrategyChoice));
        PersistSettings();
    }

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

    public string DownloadSpeedLimitText => DownloadSpeedLimitMb <= 0
        ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("dl.speedLimit.unlimited")
        : $"{DownloadSpeedLimitMb} MB/s";

    partial void OnDownloadSpeedLimitMbChanged(int value)
    {
        OnPropertyChanged(nameof(DownloadSpeedLimitText));
        PersistSettings();
    }

    // ==========================================================
    // 界面语言设置（system / zh-CN / en-US）
    // ==========================================================

    public System.Collections.ObjectModel.ObservableCollection<ChoiceOption> LanguageChoices { get; } = new(BuildLanguageChoices());

    private static ChoiceOption[] BuildLanguageChoices()
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        return
        [
            new(NegiCraftLauncher.Core.Localization.Loc.System, l.Get("general.language.system")),
            new(NegiCraftLauncher.Core.Localization.Loc.ZhCn, "简体中文"),
            new(NegiCraftLauncher.Core.Localization.Loc.EnUs, "English"),
        ];
    }

    [ObservableProperty]
    private string _language = NegiCraftLauncher.Core.Localization.Loc.System;

    public ChoiceOption SelectedLanguageChoice
    {
        get => LanguageChoices.FirstOrDefault(c => string.Equals(c.Value, Language, StringComparison.OrdinalIgnoreCase)) ?? LanguageChoices[0];
        set
        {
            if (value is not null && !string.Equals(Language, value.Value, StringComparison.Ordinal))
                Language = value.Value;
        }
    }

    partial void OnLanguageChanged(string value)
    {
        var normalized = NegiCraftLauncher.Core.Localization.Loc.NormalizePreference(value);
        if (!string.Equals(value, normalized, StringComparison.Ordinal))
        {
            Language = normalized;
            return;
        }
        NegiCraftLauncher.Core.Localization.Loc.Current.SetLanguage(normalized);
        OnPropertyChanged(nameof(SelectedLanguageChoice));
        RebuildLocalizedSettingChoices();
        RefreshLocalizedMainUi();
        PersistSettings();
        RefreshImageCacheStats();
    }

    // ---- 本地化下拉选项集合（切语言时实时重建） ----

    public System.Collections.ObjectModel.ObservableCollection<ChoiceOption> CloseBehaviorChoices { get; } = new(BuildCloseBehaviorChoices());
    public System.Collections.ObjectModel.ObservableCollection<ChoiceOption> ProcessPriorityChoices { get; } = new(BuildProcessPriorityChoices());
    public System.Collections.ObjectModel.ObservableCollection<ChoiceOption> GcStrategyChoices { get; } = new(BuildGcStrategyChoices());
    public System.Collections.ObjectModel.ObservableCollection<ChoiceOption> VersionListSourceChoices { get; } = new(BuildSourceChoices());
    public System.Collections.ObjectModel.ObservableCollection<ChoiceOption> DownloadSourceChoices { get; } = new(BuildSourceChoices());
    public System.Collections.ObjectModel.ObservableCollection<ChoiceOption> MotionPreferenceChoices { get; } = new(BuildMotionPreferenceChoices());
    public System.Collections.ObjectModel.ObservableCollection<ChoiceOption> VideoQualityChoices { get; } = new(BuildVideoQualityChoices());

    private static ChoiceOption[] BuildCloseBehaviorChoices()
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        return [new("ask", l.Get("general.closeBehavior.ask")), new("tray", l.Get("general.closeBehavior.tray")), new("exit", l.Get("general.closeBehavior.exit"))];
    }

    private static ChoiceOption[] BuildProcessPriorityChoices()
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        return
        [
            new("high", l.Get("game.priority.high")),
            new("aboveNormal", l.Get("game.priority.aboveNormal")),
            new("normal", l.Get("game.priority.normal")),
            new("belowNormal", l.Get("game.priority.belowNormal")),
            new("low", l.Get("game.priority.low")),
        ];
    }

    private static ChoiceOption[] BuildGcStrategyChoices()
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        return [new("default", l.Get("game.gc.default")), new("g1gc", l.Get("game.gc.g1gc")), new("zgc", l.Get("game.gc.zgc"))];
    }

    private static ChoiceOption[] BuildSourceChoices()
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        return [new("官方源", l.Get("dl.source.official")), new("镜像源", l.Get("dl.source.mirror"))];
    }

    private static ChoiceOption[] BuildMotionPreferenceChoices()
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        return [new("system", l.Get("appearance.motion.system")), new("alwaysOn", l.Get("appearance.motion.alwaysOn")), new("alwaysOff", l.Get("appearance.motion.alwaysOff"))];
    }

    private static ChoiceOption[] BuildVideoQualityChoices()
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        return [new("efficient", l.Get("appearance.bg.efficient")), new("clear", l.Get("appearance.bg.clear")), new("original", l.Get("appearance.bg.original"))];
    }

    public ChoiceOption? SelectedCloseBehaviorChoice
    {
        get => CloseBehaviorChoices.FirstOrDefault(c => c.Value == CloseWindowBehavior) ?? CloseBehaviorChoices.FirstOrDefault();
        set { if (value is not null && CloseWindowBehavior != value.Value) CloseWindowBehavior = value.Value; }
    }

    public ChoiceOption? SelectedProcessPriorityChoice
    {
        get => ProcessPriorityChoices.FirstOrDefault(c => c.Value == ProcessPriority) ?? ProcessPriorityChoices.FirstOrDefault();
        set { if (value is not null && ProcessPriority != value.Value) ProcessPriority = value.Value; }
    }

    public ChoiceOption? SelectedGcStrategyChoice
    {
        get => GcStrategyChoices.FirstOrDefault(c => c.Value == GcStrategy) ?? GcStrategyChoices.FirstOrDefault();
        set { if (value is not null && GcStrategy != value.Value) GcStrategy = value.Value; }
    }

    public ChoiceOption? SelectedVersionListSourceChoice
    {
        get => VersionListSourceChoices.FirstOrDefault(c => c.Value == VersionListSource) ?? VersionListSourceChoices.FirstOrDefault();
        set { if (value is not null && VersionListSource != value.Value) VersionListSource = value.Value; }
    }

    public ChoiceOption? SelectedDownloadSourceChoice
    {
        get => DownloadSourceChoices.FirstOrDefault(c => c.Value == DownloadSource) ?? DownloadSourceChoices.FirstOrDefault();
        set { if (value is not null && DownloadSource != value.Value) SetDownloadSourceCommand.Execute(value.Value); }
    }

    public ChoiceOption? SelectedMotionPreferenceChoice
    {
        get => MotionPreferenceChoices.FirstOrDefault(c => c.Value == MotionPreference.ToStorage()) ?? MotionPreferenceChoices.FirstOrDefault();
        set
        {
            if (value is null) return;
            var next = MotionPreferenceExtensions.Parse(value.Value);
            if (MotionPreference != next) MotionPreference = next;
        }
    }

    public ChoiceOption? SelectedVideoQualityChoice
    {
        get => VideoQualityChoices.FirstOrDefault(c => c.Value == BackgroundVideoQuality) ?? VideoQualityChoices.FirstOrDefault();
        set { if (value is not null && BackgroundVideoQuality != value.Value) BackgroundVideoQuality = value.Value; }
    }

    private void RebuildLocalizedSettingChoices()
    {
        static void Refill(System.Collections.ObjectModel.ObservableCollection<ChoiceOption> col, ChoiceOption[] items)
        {
            col.Clear();
            foreach (var item in items) col.Add(item);
        }
        Refill(LanguageChoices, BuildLanguageChoices());
        Refill(ImageCacheLimitChoices, BuildImageCacheLimitChoices());
        Refill(CloseBehaviorChoices, BuildCloseBehaviorChoices());
        Refill(ProcessPriorityChoices, BuildProcessPriorityChoices());
        Refill(GcStrategyChoices, BuildGcStrategyChoices());
        Refill(VersionListSourceChoices, BuildSourceChoices());
        Refill(DownloadSourceChoices, BuildSourceChoices());
        Refill(MotionPreferenceChoices, BuildMotionPreferenceChoices());
        Refill(VideoQualityChoices, BuildVideoQualityChoices());

        OnPropertyChanged(nameof(SelectedLanguageChoice));
        OnPropertyChanged(nameof(SelectedImageCacheLimitChoice));
        OnPropertyChanged(nameof(SelectedCloseBehaviorChoice));
        OnPropertyChanged(nameof(SelectedProcessPriorityChoice));
        OnPropertyChanged(nameof(SelectedGcStrategyChoice));
        OnPropertyChanged(nameof(SelectedVersionListSourceChoice));
        OnPropertyChanged(nameof(SelectedDownloadSourceChoice));
        OnPropertyChanged(nameof(SelectedMotionPreferenceChoice));
        OnPropertyChanged(nameof(SelectedVideoQualityChoice));
        OnPropertyChanged(nameof(ImageCacheLimitText));
        OnPropertyChanged(nameof(DownloadSpeedLimitText));
        OnPropertyChanged(nameof(ProbeDownloadSourceButtonText));
        OnPropertyChanged(nameof(SourceHint));
        OnPropertyChanged(nameof(CheckUpdateButtonText));
    }

    [RelayCommand]
    private void SetLanguage(string code) => Language = code;

    // ==========================================================
    // 图片磁盘缓存设置（0 = 无限制）
    // ==========================================================

    public Action<int>? OnImageCacheLimitChanged { get; set; }
    public Action? OnImageCacheCleared { get; set; }

    public System.Collections.ObjectModel.ObservableCollection<ChoiceOption> ImageCacheLimitChoices { get; } = new(BuildImageCacheLimitChoices());

    private static ChoiceOption[] BuildImageCacheLimitChoices() =>
    [
        new("128", "128 MB"),
        new("256", "256 MB"),
        new("512", "512 MB"),
        new("1024", "1 GB"),
        new("2048", "2 GB"),
        new("0", NegiCraftLauncher.Core.Localization.Loc.Current.Get("general.cache.limit.unlimited")),
    ];

    private void RebuildImageCacheLimitChoices()
    {
        var cur = ImageCacheMaxMb.ToString();
        ImageCacheLimitChoices.Clear();
        foreach (var opt in BuildImageCacheLimitChoices()) ImageCacheLimitChoices.Add(opt);
        OnPropertyChanged(nameof(SelectedImageCacheLimitChoice));
        _ = cur;
    }

    public ChoiceOption? SelectedImageCacheLimitChoice
    {
        get
        {
            var key = ImageCacheMaxMb.ToString();
            return ImageCacheLimitChoices.FirstOrDefault(c => c.Value == key)
                   ?? ImageCacheLimitChoices.FirstOrDefault(c => c.Value == "512");
        }
        set
        {
            if (value is not null && int.TryParse(value.Value, out var mb) && ImageCacheMaxMb != mb)
                ImageCacheMaxMb = Math.Clamp(mb, 0, 10240);
        }
    }

    [ObservableProperty]
    private int _imageCacheMaxMb = 512;

    [ObservableProperty]
    private string _imageCacheUsageText = "…";

    public string ImageCacheLimitText => ImageCacheMaxMb <= 0
        ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("general.cache.limit.unlimited")
        : ImageCacheMaxMb >= 1024
            ? $"{ImageCacheMaxMb / 1024.0:0.#} GB"
            : $"{ImageCacheMaxMb} MB";

    partial void OnImageCacheMaxMbChanged(int value)
    {
        OnPropertyChanged(nameof(ImageCacheLimitText));
        OnPropertyChanged(nameof(SelectedImageCacheLimitChoice));
        OnImageCacheLimitChanged?.Invoke(value);
        PersistSettings();
        if (value > 0 && !_applyingSettings)
        {
            _ = Task.Run(() =>
            {
                NegiCraftLauncher.Core.Net.ImageDiskCache.Prune(value);
                RefreshImageCacheStats();
            });
        }
    }

    [RelayCommand]
    private void SetImageCacheMaxMb(string mbText)
    {
        if (int.TryParse(mbText, out var mb))
        {
            ImageCacheMaxMb = Math.Clamp(mb, 0, 10240);
        }
    }

    [ObservableProperty]
    private string _storageUsageText = "";

    [RelayCommand]
    private void RefreshImageCacheStats()
    {
        _ = Task.Run(() =>
        {
            var l = NegiCraftLauncher.Core.Localization.Loc.Current;
            var (bytes, files) = NegiCraftLauncher.Core.Net.ImageDiskCache.GetStats();
            var label = files == 0
                ? l.Get("general.cache.empty")
                : string.Format(
                    l.Get("cache.usageFmt"),
                    NegiCraftLauncher.Core.Net.ImageDiskCache.FormatBytes(bytes),
                    files);

            var snap = NegiCraftLauncher.Core.Settings.CacheStorageManager.Scan();
            var storageLabel = snap.TotalBytes == 0 && snap.SkinCacheBytes == 0
                ? l.Get("general.storage.empty")
                : string.Format(
                    l.Get("general.storage.summary"),
                    NegiCraftLauncher.Core.Net.ImageDiskCache.FormatBytes(snap.TotalBytes),
                    NegiCraftLauncher.Core.Net.ImageDiskCache.FormatBytes(snap.ImageCacheBytes),
                    NegiCraftLauncher.Core.Net.ImageDiskCache.FormatBytes(snap.VideoCacheBytes),
                    NegiCraftLauncher.Core.Net.ImageDiskCache.FormatBytes(snap.TempDownloadBytes),
                    NegiCraftLauncher.Core.Net.ImageDiskCache.FormatBytes(snap.LogsBytes));
            var skinLabel = string.Format(
                l.Get("general.storage.includeSkins"),
                NegiCraftLauncher.Core.Net.ImageDiskCache.FormatBytes(snap.SkinCacheBytes));

            AppDispatcher.Current.Post(() =>
            {
                ImageCacheUsageText = label;
                StorageUsageText = storageLabel;
                SkinCacheCleanupText = skinLabel;
            });
        });
    }

    [ObservableProperty]
    private bool _includeSkinCacheInCleanup;

    [ObservableProperty]
    private string _skinCacheCleanupText = "";

    [RelayCommand]
    private void CleanAllCache()
    {
        var includeSkins = IncludeSkinCacheInCleanup;
        OnImageCacheCleared?.Invoke();
        _ = Task.Run(() =>
        {
            var freed = NegiCraftLauncher.Core.Settings.CacheStorageManager.CleanAll(includeSkins);
            RefreshImageCacheStats();
            AppDispatcher.Current.Post(() =>
                ShowBanner(string.Format(
                    NegiCraftLauncher.Core.Localization.Loc.Current.Get("general.storage.cleaned"),
                    NegiCraftLauncher.Core.Net.ImageDiskCache.FormatBytes(freed))));
        });
    }

    [RelayCommand]
    private void ClearImageCache()
    {
        OnImageCacheCleared?.Invoke();
        _ = Task.Run(() =>
        {
            NegiCraftLauncher.Core.Net.ImageDiskCache.Clear();
            RefreshImageCacheStats();
            AppDispatcher.Current.Post(() =>
                ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("general.cache.cleared")));
        });
    }

    [RelayCommand]
    private void OpenImageCacheFolder()
    {
        var dir = NegiCraftLauncher.Core.Net.ImageDiskCache.CacheRoot;
        Directory.CreateDirectory(dir);
        OpenFolder(dir);
    }

    [ObservableProperty]
    private string _javaCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("java.count"), 0);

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
    // 实例设置：模式下拉（Java / 窗口大小 / 折叠高级选项）
    // ==========================================================

    public sealed record ChoiceOption(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    public System.Collections.ObjectModel.ObservableCollection<ChoiceOption> InstJavaModeChoices { get; } = new(BuildInstJavaModeChoices());

    private static ChoiceOption[] BuildInstJavaModeChoices()
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        return
        [
            new("global", l.Get("instManage.javaMode.global")),
            new("auto", l.Get("instManage.javaMode.auto")),
            new("specific", l.Get("instManage.javaMode.specific")),
        ];
    }

    public System.Collections.ObjectModel.ObservableCollection<ChoiceOption> InstWindowModeChoices { get; } = new(BuildInstWindowModeChoices());

    private static ChoiceOption[] BuildInstWindowModeChoices()
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        return
        [
            new("default", l.Get("instManage.winMode.default")),
            new("fullscreen", l.Get("instManage.winMode.fullscreen")),
            new("maximized", l.Get("instManage.winMode.maximized")),
            new("custom", l.Get("instManage.winMode.custom")),
        ];
    }

    public System.Collections.ObjectModel.ObservableCollection<ChoiceOption> InstGcChoices { get; } = new(BuildInstGcChoices());

    private static ChoiceOption[] BuildInstGcChoices()
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        return
        [
            new("global", l.Get("instManage.gcMode.global")),
            new("default", l.Get("instManage.gcMode.default")),
            new("g1gc", l.Get("instManage.gcMode.g1gc")),
            new("zgc", l.Get("instManage.gcMode.zgc")),
        ];
    }

    private void RebuildInstSettingChoices()
    {
        var prev = _suppressInstAutosave;
        _suppressInstAutosave = true;
        try
        {
            var jKey = SelectedInstJavaMode.Value;
            var wKey = SelectedInstWindowMode.Value;
            var gKey = SelectedInstGcOption.Value;
            static void Refill(System.Collections.ObjectModel.ObservableCollection<ChoiceOption> col, ChoiceOption[] items)
            {
                col.Clear();
                foreach (var item in items) col.Add(item);
            }
            Refill(InstJavaModeChoices, BuildInstJavaModeChoices());
            Refill(InstWindowModeChoices, BuildInstWindowModeChoices());
            Refill(InstGcChoices, BuildInstGcChoices());
            SelectedInstJavaMode = InstJavaModeChoices.FirstOrDefault(c => c.Value == jKey) ?? InstJavaModeChoices[0];
            SelectedInstWindowMode = InstWindowModeChoices.FirstOrDefault(c => c.Value == wKey) ?? InstWindowModeChoices[0];
            SelectedInstGcOption = InstGcChoices.FirstOrDefault(c => c.Value == gKey) ?? InstGcChoices[0];
        }
        finally
        {
            _suppressInstAutosave = prev;
        }
    }

    [ObservableProperty]
    private ChoiceOption _selectedInstJavaMode = new("global", NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.javaMode.global"));

    public bool IsInstSpecificJava => string.Equals(SelectedInstJavaMode.Value, "specific", StringComparison.Ordinal);

    partial void OnSelectedInstJavaModeChanged(ChoiceOption value)
    {
        OnPropertyChanged(nameof(IsInstSpecificJava));
        if (_suppressInstAutosave) return;
        ConfigInstCustomJava = IsInstSpecificJava;
        AutosaveInstance();
    }

    [ObservableProperty]
    private ChoiceOption _selectedInstWindowMode = new("default", NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.winMode.default"));

    public bool IsInstCustomWindowSize => string.Equals(SelectedInstWindowMode.Value, "custom", StringComparison.Ordinal);

    partial void OnSelectedInstWindowModeChanged(ChoiceOption value)
    {
        OnPropertyChanged(nameof(IsInstCustomWindowSize));
        if (_suppressInstAutosave) return;
        ConfigInstCustomResolution = IsInstCustomWindowSize;
        AutosaveInstance();
    }

    [ObservableProperty]
    private ChoiceOption _selectedInstGcOption = new("global", NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.gcMode.global"));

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
        JavaCountText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("java.scanning");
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
        ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("java.downloadingBg"), major));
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
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("java.openDirFailed"), ex.Message));
        }
    }
}
