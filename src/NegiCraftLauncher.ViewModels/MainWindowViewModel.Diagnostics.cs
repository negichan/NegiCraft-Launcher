using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NegiCraftLauncher.Core;
using NegiCraftLauncher.Core.Instances;
using NegiCraftLauncher.Core.Launch;
using NegiCraftLauncher.Core.Localization;

namespace NegiCraftLauncher.ViewModels;

public sealed class CrashHistoryEntry : ObservableObject
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string InstanceName { get; set; } = "";
    public int ExitCode { get; set; }
    public string RuleId { get; set; } = "unknown";
    public string? Detail { get; set; }
    public string? RequiredVersion { get; set; }
    public List<string> Mods { get; set; } = new();
    public List<string> KeyLines { get; set; } = new();

    public void NotifyLocalizationChanged()
    {
        OnPropertyChanged(nameof(HeadlinePrefix));
        OnPropertyChanged(nameof(HeadlineAccent));
        OnPropertyChanged(nameof(DisplayHeadline));
        OnPropertyChanged(nameof(DisplaySummary));
        OnPropertyChanged(nameof(DisplaySuggestion));
        OnPropertyChanged(nameof(DisplayModsLabel));
        OnPropertyChanged(nameof(FriendlyTimeText));
        OnPropertyChanged(nameof(MetaText));
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string HeadlinePrefix =>
        RuleId == "missingDep" && !string.IsNullOrWhiteSpace(Detail)
            ? Loc.Current.Get("crash.missingDep.prefix")
            : "";

    [System.Text.Json.Serialization.JsonIgnore]
    public string HeadlineAccent
    {
        get
        {
            var l = Loc.Current;
            if (RuleId == "missingDep" && !string.IsNullOrWhiteSpace(Detail))
                return CrashDiagnosis.FormatModDisplayName(Detail);
            if (RuleId == "unknown")
                return l.Get("crash.unknown.category");
            var key = $"crash.{RuleId}.category";
            var val = l.Get(key);
            return val == key ? l.Get("crash.unknown.category") : val;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayHeadline => HeadlinePrefix + HeadlineAccent;

    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplaySummary
    {
        get
        {
            var l = Loc.Current;
            if (RuleId == "missingDep")
            {
                return !string.IsNullOrWhiteSpace(RequiredVersion)
                    ? string.Format(l.Get("crash.missingDep.versionReqFmt"), RequiredVersion)
                    : l.Get("crash.missingDep.versionAny");
            }
            if (RuleId == "unknown") return l.Get("crash.unknown.summary");
            var key = $"crash.{RuleId}.summary";
            var tpl = l.Get(key);
            if (tpl == key) return l.Get("crash.unknown.summary");
            return tpl.Contains("{0}", StringComparison.Ordinal)
                ? string.Format(tpl, Detail ?? "")
                : tpl;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplaySuggestion
    {
        get
        {
            var l = Loc.Current;
            if (RuleId == "missingDep") return "";
            if (RuleId == "unknown") return l.Get("crash.unknown.suggestion");
            var key = $"crash.{RuleId}.suggestion";
            var val = l.Get(key);
            return val == key ? "" : val;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayModsLabel =>
        Loc.Current.Get(RuleId == "missingDep" ? "crash.requiredByLabel" : "crash.suspectModsLabel");

    [System.Text.Json.Serialization.JsonIgnore]
    public string IconKindName => RuleId switch
    {
        "missingDep" or "duplicateMod" or "modConflict" or "mixin" => "PuzzleOutline",
        "oom" => "LayersOutline",
        "javaVersion" or "bootLayer" => "CubeOutline",
        "opengl" or "shader" or "nativeCrash" or "natives" => "MonitorSmall",
        _ => "AlertCircleOutline",
    };

    [System.Text.Json.Serialization.JsonIgnore]
    public string FriendlyTimeText
    {
        get
        {
            var l = Loc.Current;
            var local = Timestamp.Kind == DateTimeKind.Utc ? Timestamp.ToLocalTime() : Timestamp;
            var today = DateTime.Now.Date;
            var time = local.ToString("HH:mm");
            if (local.Date == today)
                return string.Format(l.Get("settings.logs.time.todayFmt"), time);
            if (local.Date == today.AddDays(-1))
                return string.Format(l.Get("settings.logs.time.yesterdayFmt"), time);
            return l.CurrentCulture == Loc.EnUs
                ? local.ToString("MMM d HH:mm", System.Globalization.CultureInfo.InvariantCulture)
                : local.ToString("MM-dd HH:mm");
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string MetaText => $"{FriendlyTimeText} · {InstanceName}";
}

public sealed class GameLogLineModel
{
    public GameLogLineModel(GameLogEntry entry)
    {
        Entry = entry;
        TimeText = entry.Timestamp.ToString("HH:mm:ss");
        Level = entry.Level switch
        {
            GameLogLevel.Error => "ERROR",
            GameLogLevel.Warn => "WARN",
            _ => "INFO",
        };
        Text = entry.Text;
    }

    public GameLogEntry Entry { get; }
    public string TimeText { get; }
    public string Level { get; }
    public string Text { get; }
    public bool IsError => Entry.Level == GameLogLevel.Error;
    public bool IsWarn => Entry.Level == GameLogLevel.Warn;
    public string FormattedLine => $"[{TimeText}] [{Level}] {Text}";
}

public sealed class LaunchLogFileEntry
{
    public string FullPath { get; init; } = "";
    public string FileName { get; init; } = "";
    public string DisplayTitle { get; init; } = "";
    public string KindKey { get; init; } = "settings.logs.launch.kindOther";
    public string IconKindName { get; init; } = "FileDocumentOutline";
    public DateTime LastWriteTime { get; init; }
    public long SizeBytes { get; init; }

    public string KindLabel => Loc.Current.Get(KindKey);

    public string FriendlyTimeText
    {
        get
        {
            var l = Loc.Current;
            var today = DateTime.Today;
            if (LastWriteTime.Date == today)
                return string.Format(l.Get("settings.logs.time.todayFmt"), LastWriteTime.ToString("HH:mm"));
            if (LastWriteTime.Date == today.AddDays(-1))
                return string.Format(l.Get("settings.logs.time.yesterdayFmt"), LastWriteTime.ToString("HH:mm"));
            return LastWriteTime.ToString("MM-dd HH:mm");
        }
    }

    public string SizeText
    {
        get
        {
            if (SizeBytes < 1024) return $"{SizeBytes} B";
            if (SizeBytes < 1024 * 1024) return $"{SizeBytes / 1024.0:0.#} KB";
            return $"{SizeBytes / (1024.0 * 1024.0):0.##} MB";
        }
    }

    public string MetaText => $"{FriendlyTimeText} · {SizeText} · {KindLabel}";
}

public partial class MainWindowViewModel
{
    // ==========================================================
    // 游戏实时日志 & 崩溃诊断弹窗 & 脱敏诊断包导出
    // ==========================================================

    private const int MaxLiveLogRows = 2000;
    private const int MaxCrashHistoryItems = 50;
    private static string CrashHistoryFile => Path.Combine(NclPaths.LogDirectory, "crash-history.json");

    public ObservableCollection<CrashHistoryEntry> CrashHistory { get; } = new();
    private bool _crashHistoryLoaded;

    public bool HasCrashHistory => CrashHistory.Count > 0;

    public ObservableCollection<LaunchLogFileEntry> LaunchLogs { get; } = new();

    public bool HasLaunchLogs => LaunchLogs.Count > 0;

    [ObservableProperty]
    private bool _isCrashHistoryExpanded;

    [ObservableProperty]
    private bool _isLaunchLogsExpanded;

    private GameSession? _lastGameSession;
    private Instance? _lastGameInstance;
    private string? _lastGameDirectory;
    private readonly List<GameLogLineModel> _allGameLogLines = new();
    private readonly object _gameLogBufferLock = new();
    private bool _gameLogFlushScheduled;
    private readonly Queue<GameLogLineModel> _pendingGameLogLines = new();

    public ObservableCollection<GameLogLineModel> FilteredGameLogLines { get; } = new();

    /// <summary>请求视图打开/前置独立的非模态游戏实时日志窗口。</summary>
    public event Action? RequestOpenGameLogWindow;

    /// <summary>请求视图将主窗口恢复显示并前置（例如从独立崩溃诊断窗跳转至设置/下载页时）。</summary>
    public event Action? RequestBringMainWindowToFront;

    /// <summary>请求视图弹出保存框以导出脱敏诊断包 (.zip)。</summary>
    public event Action<string>? RequestExportDiagnostics;

    [ObservableProperty]
    private bool _hasGameSession;

    [ObservableProperty]
    private bool _logWindowUseWallpaper;

    public string? LogWindowWallpaperPath =>
        !string.IsNullOrWhiteSpace(_launcher.Settings.CustomBackgroundPath) &&
        File.Exists(_launcher.Settings.CustomBackgroundPath)
            ? _launcher.Settings.CustomBackgroundPath
            : null;

    partial void OnLogWindowUseWallpaperChanged(bool value) => PersistSettings();

    [ObservableProperty]
    private string _gameLogInstanceName = "";

    [ObservableProperty]
    private string _gameLogStatusText = "";

    [ObservableProperty]
    private string _gameLogFilterLevel = "all";

    [ObservableProperty]
    private string _gameLogSearchQuery = "";

    [ObservableProperty]
    private bool _isCrashDialogOpen;

    [ObservableProperty]
    private string _crashDialogCategory = "";

    [ObservableProperty]
    private string _crashDialogCategoryAccent = "";

    [ObservableProperty]
    private string _crashDialogSummary = "";

    [ObservableProperty]
    private string _crashDialogSuggestion = "";

    [ObservableProperty]
    private string _crashDialogExitCodeText = "";

    [ObservableProperty]
    private string _crashDialogModsLabel = "";

    [ObservableProperty]
    private string _crashDialogSuspectModsText = "";

    [ObservableProperty]
    private string _crashDialogKeyLinesText = "";

    [ObservableProperty]
    private string _crashDialogPrimaryActionText = "";

    [ObservableProperty]
    private bool _isCrashDetailsExpanded;

    private CrashDiagnosis? _currentCrashDiagnosis;
    private Instance? _crashInstance;
    private string? _crashGameDirectory;

    public ObservableCollection<string> CrashDialogModChips { get; } = new();

    public bool HasCrashSummary => !string.IsNullOrWhiteSpace(CrashDialogSummary);
    public bool HasCrashSuggestion => !string.IsNullOrWhiteSpace(CrashDialogSuggestion);
    public bool HasCrashSuspectMods => CrashDialogModChips.Count > 0;
    public bool HasCrashKeyLines => !string.IsNullOrWhiteSpace(CrashDialogKeyLinesText);
    public string CrashDetailsToggleText => string.Format(
        Loc.Current.Get("crash.detailsToggleFmt"),
        CrashDialogExitCodeText);
    public bool HasCrashPrimaryAction =>
        _currentCrashDiagnosis is { PrimaryAction: not CrashActionKind.None } &&
        !string.IsNullOrWhiteSpace(CrashDialogPrimaryActionText);

    partial void OnCrashDialogSummaryChanged(string value) =>
        OnPropertyChanged(nameof(HasCrashSummary));

    partial void OnCrashDialogSuggestionChanged(string value) =>
        OnPropertyChanged(nameof(HasCrashSuggestion));

    partial void OnCrashDialogExitCodeTextChanged(string value) =>
        OnPropertyChanged(nameof(CrashDetailsToggleText));

    partial void OnIsCrashDetailsExpandedChanged(bool value) =>
        OnPropertyChanged(nameof(CrashDetailsToggleText));

    partial void OnCrashDialogSuspectModsTextChanged(string value) =>
        OnPropertyChanged(nameof(HasCrashSuspectMods));

    partial void OnCrashDialogKeyLinesTextChanged(string value) =>
        OnPropertyChanged(nameof(HasCrashKeyLines));

    partial void OnCrashDialogPrimaryActionTextChanged(string value) =>
        OnPropertyChanged(nameof(HasCrashPrimaryAction));

    [RelayCommand]
    private void ToggleCrashDetails() => IsCrashDetailsExpanded = !IsCrashDetailsExpanded;

    [RelayCommand]
    private void CopyCrashDetails()
    {
        var parts = new List<string>();
        var headline = CrashDialogCategory + CrashDialogCategoryAccent;
        if (!string.IsNullOrWhiteSpace(headline)) parts.Add(headline);
        if (!string.IsNullOrWhiteSpace(CrashDialogSummary)) parts.Add(CrashDialogSummary);
        if (CrashDialogModChips.Count > 0) parts.Add($"{CrashDialogModsLabel}{string.Join(", ", CrashDialogModChips)}");
        if (!string.IsNullOrWhiteSpace(CrashDialogExitCodeText)) parts.Add(CrashDialogExitCodeText);
        if (!string.IsNullOrWhiteSpace(CrashDialogKeyLinesText))
        {
            parts.Add("");
            parts.Add(CrashDialogKeyLinesText);
        }

        var text = string.Join(Environment.NewLine, parts);
        if (string.IsNullOrWhiteSpace(text)) return;
        CopyTextRequested?.Invoke(text);
        ShowBanner(Loc.Current.Get("crash.copied"));
    }

    private void ApplyCrashDiagnosisToView(CrashDiagnosis? diagnosis, int exitCode, IReadOnlyList<string>? fallbackKeyLines = null)
    {
        var l = Loc.Current;
        _currentCrashDiagnosis = diagnosis;
        IsCrashDetailsExpanded = false;
        CrashDialogExitCodeText = string.Format(l.Get("crash.exitCodeFmt"), exitCode);
        CrashDialogModChips.Clear();

        if (diagnosis is not null)
        {
            if (diagnosis.RuleId == "missingDep" && !string.IsNullOrWhiteSpace(diagnosis.MissingDependency))
            {
                var displayMod = CrashDiagnosis.FormatModDisplayName(diagnosis.MissingDependency);
                CrashDialogCategory = l.Get("crash.missingDep.prefix");
                CrashDialogCategoryAccent = displayMod;
                CrashDialogSummary = !string.IsNullOrWhiteSpace(diagnosis.RequiredVersion)
                    ? string.Format(l.Get("crash.missingDep.versionReqFmt"), diagnosis.RequiredVersion)
                    : l.Get("crash.missingDep.versionAny");
                CrashDialogSuggestion = "";
                CrashDialogModsLabel = l.Get("crash.requiredByLabel");
                CrashDialogPrimaryActionText = string.Format(l.Get("crash.action.searchModFmt"), displayMod);
            }
            else
            {
                CrashDialogCategory = "";
                CrashDialogCategoryAccent = diagnosis.GetLocalizedCategory(l);
                CrashDialogSummary = diagnosis.GetLocalizedSummary(l);
                CrashDialogSuggestion = diagnosis.GetLocalizedSuggestion(l);
                CrashDialogModsLabel = l.Get("crash.suspectModsLabel");
                CrashDialogPrimaryActionText = diagnosis.PrimaryAction switch
                {
                    CrashActionKind.AdjustMemory => l.Get("crash.action.adjustMemory"),
                    CrashActionKind.OpenJavaSettings => l.Get("crash.action.openJava"),
                    CrashActionKind.OpenModsFolder => l.Get("crash.action.openMods"),
                    CrashActionKind.SearchModrinth => l.Get("crash.action.searchModrinth"),
                    CrashActionKind.RepairInstance => l.Get("crash.action.repairInstance"),
                    CrashActionKind.DisableSuspectMods => l.Get("crash.action.openMods"),
                    CrashActionKind.CheckDrivers => l.Get("crash.action.checkDrivers"),
                    _ => "",
                };
            }

            foreach (var mod in diagnosis.SuspectMods)
            {
                CrashDialogModChips.Add(mod);
            }
            CrashDialogSuspectModsText = string.Join(", ", diagnosis.SuspectMods);
            CrashDialogKeyLinesText = diagnosis.KeyLines.Count > 0
                ? string.Join(Environment.NewLine, diagnosis.KeyLines)
                : "";
        }
        else
        {
            CrashDialogCategory = "";
            CrashDialogCategoryAccent = l.Get("crash.unknown.category");
            CrashDialogSummary = l.Get("crash.unknown.summary");
            CrashDialogSuggestion = l.Get("crash.unknown.suggestion");
            CrashDialogModsLabel = l.Get("crash.suspectModsLabel");
            CrashDialogSuspectModsText = "";
            CrashDialogKeyLinesText = fallbackKeyLines is { Count: > 0 }
                ? string.Join(Environment.NewLine, fallbackKeyLines)
                : "";
            CrashDialogPrimaryActionText = "";
        }

        OnPropertyChanged(nameof(HasCrashSuspectMods));
        OnPropertyChanged(nameof(HasCrashPrimaryAction));
        OnPropertyChanged(nameof(CrashDetailsToggleText));
        IsCrashDialogOpen = true;
    }

    [RelayCommand]
    private void PreviewCrashDialog(string? preset)
    {
        CrashDiagnosis? diagnosis;
        var exitCode = 1;
        IReadOnlyList<string>? fallback = null;

        switch (preset)
        {
            case "oom":
                exitCode = -1;
                diagnosis = new CrashDiagnosis(
                    "内存不足",
                    "JVM 堆内存耗尽（OutOfMemoryError）。",
                    "请在设置中适当调高最大内存分配，或减少大型模组/高分辨率材质包。")
                {
                    RuleId = "oom",
                    PrimaryAction = CrashActionKind.AdjustMemory,
                    KeyLines = [
                        "java.lang.OutOfMemoryError: Java heap space",
                        "at java.base/java.util.Arrays.copyOf(Arrays.java:3512)",
                    ],
                };
                break;

            case "unknown":
                diagnosis = null;
                fallback = [
                    "[10:00:12] [Render thread/FATAL]: Reported exception thrown!",
                    "java.lang.IllegalStateException: Sample unexpected crash preview",
                ];
                break;

            default:
                diagnosis = new CrashDiagnosis(
                    "缺少前置模组",
                    "模组加载器报告依赖缺失：Sodium",
                    "")
                {
                    RuleId = "missingDep",
                    Detail = "Sodium",
                    MissingDependency = "sodium",
                    RequiredVersion = "0.5.8",
                    SuspectMods = ["Iris 1.7.0", "Indium 1.0.34"],
                    PrimaryAction = CrashActionKind.SearchModrinth,
                    KeyLines = [
                        "Mod 'Iris' (iris) 1.7.0 requires version 0.5.8 or later of mod 'sodium' (sodium), which is missing!",
                        "Mod 'Indium' (indium) 1.0.34 requires version 0.5.8 or later of mod 'sodium' (sodium), which is missing!",
                    ],
                };
                break;
        }

        _crashInstance = CurrentInstance?.Source;
        _crashGameDirectory = _crashInstance is null ? null : _launcher.Instances.GameDirectoryFor(_crashInstance);
        ApplyCrashDiagnosisToView(diagnosis, exitCode, fallback);
    }

    [RelayCommand]
    private void PreviewGameLogWindow()
    {
        var now = DateTime.Now;
        lock (_gameLogBufferLock)
        {
            _pendingGameLogLines.Clear();
            _allGameLogLines.Clear();
            var samples = new[]
            {
                new GameLogEntry(now.AddSeconds(-8), GameLogLevel.Info, "[main/INFO]: Loading Minecraft 1.21.1 with Fabric Loader 0.16.9"),
                new GameLogEntry(now.AddSeconds(-7), GameLogLevel.Info, "[main/INFO]: Loading 42 mods: fabric-api, iris, sodium, lithium"),
                new GameLogEntry(now.AddSeconds(-5), GameLogLevel.Warn, "[main/WARN]: Reference map 'example.refmap.json' could not be read"),
                new GameLogEntry(now.AddSeconds(-4), GameLogLevel.Info, "[Render thread/INFO]: Environment: Environment[sessionHost=https://sessionserver.mojang.com]"),
                new GameLogEntry(now.AddSeconds(-2), GameLogLevel.Warn, "[Sound engine/WARN]: Missing sound for event: minecraft:item.example"),
                new GameLogEntry(now.AddSeconds(-1), GameLogLevel.Error, "[main/ERROR]: Mod 'Iris' requires version 0.5.8 or later of mod 'sodium'"),
                new GameLogEntry(now, GameLogLevel.Info, "[Render thread/INFO]: Sample live log preview ready."),
            };
            foreach (var entry in samples)
            {
                _allGameLogLines.Add(new GameLogLineModel(entry));
            }
        }

        HasGameSession = true;
        GameLogInstanceName = CurrentInstance?.Name ?? "Fabric 1.21.1 (Preview)";
        GameLogStatusText = string.Format(Loc.Current.Get("log.status.running"), 12345);
        RebuildFilteredGameLogs();
        RequestOpenGameLogWindow?.Invoke();
    }

    [RelayCommand]
    private void ToggleDebugGameSession()
    {
        HasGameSession = !HasGameSession;
        if (HasGameSession && string.IsNullOrWhiteSpace(GameLogInstanceName))
        {
            GameLogInstanceName = CurrentInstance?.Name ?? "Preview Instance";
            GameLogStatusText = string.Format(Loc.Current.Get("log.status.running"), 12345);
        }
    }

    partial void OnGameLogFilterLevelChanged(string value) => RebuildFilteredGameLogs();
    partial void OnGameLogSearchQueryChanged(string value) => RebuildFilteredGameLogs();

    private readonly Dictionary<string, (GameSession Session, Instance Instance)> _activeSessions = new(StringComparer.OrdinalIgnoreCase);

    private void SwitchLogSession(GameSession session, Instance instance)
    {
        if (_lastGameSession is not null)
        {
            _lastGameSession.LogEntryReceived -= OnGameLogEntryReceived;
        }

        _lastGameSession = session;
        _lastGameInstance = instance;
        _lastGameDirectory = _launcher.Instances.GameDirectoryFor(instance);

        lock (_gameLogBufferLock)
        {
            _pendingGameLogLines.Clear();
            _allGameLogLines.Clear();
            foreach (var entry in session.SnapshotEntries())
            {
                _allGameLogLines.Add(new GameLogLineModel(entry));
            }
        }

        HasGameSession = !session.HasExited || _activeSessions.Count > 0;
        GameLogInstanceName = string.IsNullOrWhiteSpace(instance.DisplayName) ? instance.Id : instance.DisplayName;
        GameLogStatusText = session.HasExited
            ? string.Format(Loc.Current.Get("log.status.exited"), session.ExitCode ?? 0)
            : string.Format(Loc.Current.Get("log.status.running"), session.ProcessId);

        RebuildFilteredGameLogs();
        if (!session.HasExited)
        {
            session.LogEntryReceived += OnGameLogEntryReceived;
        }
    }

    private void AttachGameSession(GameSession session, Instance instance)
    {
        _activeSessions[instance.Id] = (session, instance);
        var exitBackupGameDir = _launcher.Instances.GameDirectoryFor(instance);
        var sessionStartedUtc = DateTime.UtcNow;
        if (EditingInstance is { } editing && string.Equals(editing.Id, instance.Id, StringComparison.OrdinalIgnoreCase))
        {
            editing.Refresh();
        }

        SwitchLogSession(session, instance);
        session.Exited += code =>
        {
            var elapsed = DateTime.UtcNow - sessionStartedUtc;
            if (AutoBackupWorldsOnExit && !string.IsNullOrWhiteSpace(exitBackupGameDir))
            {
                var maxCount = AutoBackupMaxCount;
                var maxBytes = AutoBackupMaxSizeMb > 0 ? AutoBackupMaxSizeMb * 1024L * 1024L : 0;
                _ = Task.Run(() => WorldBackupManager.BackupAllWorldsAsync(exitBackupGameDir, maxCount, maxBytes));
            }

            AppDispatcher.Current.InvokeAsync(() =>
            {
                if (_activeSessions.TryGetValue(instance.Id, out var current) && ReferenceEquals(current.Session, session))
                {
                    _activeSessions.Remove(instance.Id);
                }

                try
                {
                    _launcher.Instances.RecordPlaytime(instance, elapsed);
                }
                catch { }

                if (EditingInstance is { } editing && string.Equals(editing.Id, instance.Id, StringComparison.OrdinalIgnoreCase))
                {
                    editing.Refresh();
                }

                if (ReferenceEquals(_lastGameSession, session))
                {
                    if (_activeSessions.Values.LastOrDefault(v => !v.Session.HasExited) is { Session: { } nextSession, Instance: { } nextInstance })
                    {
                        SwitchLogSession(nextSession, nextInstance);
                    }
                    else
                    {
                        HasGameSession = false;
                        GameLogStatusText = string.Format(Loc.Current.Get("log.status.exited"), code);
                    }
                }
                else
                {
                    HasGameSession = _activeSessions.Count > 0
#if DEBUG
                                     || _debugFakeRunningIds.Count > 0
#endif
                        ;
                }
            });
        };
    }

    private void OnGameLogEntryReceived(GameLogEntry entry)
    {
        var row = new GameLogLineModel(entry);
        var needSchedule = false;
        lock (_gameLogBufferLock)
        {
            _pendingGameLogLines.Enqueue(row);
            if (!_gameLogFlushScheduled)
            {
                _gameLogFlushScheduled = true;
                needSchedule = true;
            }
        }

        if (needSchedule)
        {
            _ = AppDispatcher.Current.InvokeAsync(FlushPendingGameLogs);
        }
    }

    private void FlushPendingGameLogs()
    {
        List<GameLogLineModel> batch;
        lock (_gameLogBufferLock)
        {
            _gameLogFlushScheduled = false;
            if (_pendingGameLogLines.Count == 0) return;
            batch = new List<GameLogLineModel>(_pendingGameLogLines.Count);
            while (_pendingGameLogLines.Count > 0)
            {
                batch.Add(_pendingGameLogLines.Dequeue());
            }
        }

        var trimmed = false;
        foreach (var row in batch)
        {
            _allGameLogLines.Add(row);
            if (MatchesLogFilter(row))
            {
                FilteredGameLogLines.Add(row);
            }
        }

        if (_allGameLogLines.Count > MaxLiveLogRows)
        {
            var overflow = _allGameLogLines.Count - MaxLiveLogRows;
            _allGameLogLines.RemoveRange(0, overflow);
            trimmed = true;
        }

        if (trimmed || FilteredGameLogLines.Count > MaxLiveLogRows)
        {
            RebuildFilteredGameLogs();
        }
    }

    private bool MatchesLogFilter(GameLogLineModel row)
    {
        var levelOk = GameLogFilterLevel switch
        {
            "error" => row.Entry.Level == GameLogLevel.Error,
            "warn" => row.Entry.Level == GameLogLevel.Warn,
            "info" => row.Entry.Level == GameLogLevel.Info,
            _ => true,
        };
        if (!levelOk) return false;

        if (string.IsNullOrWhiteSpace(GameLogSearchQuery)) return true;
        return row.Text.Contains(GameLogSearchQuery.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private void RebuildFilteredGameLogs()
    {
        FilteredGameLogLines.Clear();
        foreach (var row in _allGameLogLines)
        {
            if (MatchesLogFilter(row))
            {
                FilteredGameLogLines.Add(row);
            }
        }
    }

    private void PresentCrashDialog(GameSession session, Instance instance, int exitCode)
    {
        var diagnosis = session.AnalyzeCrash();
        _crashInstance = instance;
        _crashGameDirectory = _launcher.Instances.GameDirectoryFor(instance);

        var fallbackLines = diagnosis is null
            ? session.Tail
                .Where(line => line.Contains("Exception", StringComparison.OrdinalIgnoreCase) ||
                               line.Contains("FATAL", StringComparison.OrdinalIgnoreCase) ||
                               line.Contains("ERROR", StringComparison.OrdinalIgnoreCase))
                .TakeLast(6)
                .ToArray()
            : null;
        ApplyCrashDiagnosisToView(diagnosis, exitCode, fallbackLines);
        RecordCrashHistory(instance, exitCode, diagnosis);
    }

    private void EnsureCrashHistoryLoaded()
    {
        if (_crashHistoryLoaded) return;
        _crashHistoryLoaded = true;
        Loc.Current.LanguageChanged += OnLanguageChangedForCrashHistory;
        LoadCrashHistory();
    }

    private void OnLanguageChangedForCrashHistory(object? sender, string culture)
    {
        foreach (var item in CrashHistory)
        {
            item.NotifyLocalizationChanged();
        }
    }

    private void LoadCrashHistory()
    {
        if (!_crashHistoryLoaded)
        {
            _crashHistoryLoaded = true;
            Loc.Current.LanguageChanged += OnLanguageChangedForCrashHistory;
        }
        CrashHistory.Clear();
        try
        {
            if (File.Exists(CrashHistoryFile))
            {
                var json = File.ReadAllText(CrashHistoryFile);
                var items = JsonSerializer.Deserialize<List<CrashHistoryEntry>>(json);
                if (items is not null)
                {
                    foreach (var item in items.Take(MaxCrashHistoryItems))
                    {
                        CrashHistory.Add(item);
                    }
                }
            }
        }
        catch
        {
        }
        OnPropertyChanged(nameof(HasCrashHistory));
    }

    private void RecordCrashHistory(Instance instance, int exitCode, CrashDiagnosis? diagnosis)
    {
        EnsureCrashHistoryLoaded();
        var entry = new CrashHistoryEntry
        {
            Timestamp = DateTime.Now,
            InstanceName = string.IsNullOrWhiteSpace(instance.DisplayName) ? instance.Id : instance.DisplayName,
            ExitCode = exitCode,
            RuleId = diagnosis?.RuleId ?? "unknown",
            Detail = diagnosis?.RuleId == "missingDep"
                ? diagnosis.MissingDependency
                : diagnosis?.Detail,
            RequiredVersion = diagnosis?.RequiredVersion,
            Mods = CrashDialogModChips.ToList(),
            KeyLines = string.IsNullOrWhiteSpace(CrashDialogKeyLinesText)
                ? new List<string>()
                : CrashDialogKeyLinesText
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(DiagnosticExporter.Redact)
                    .ToList(),
        };

        CrashHistory.Insert(0, entry);
        while (CrashHistory.Count > MaxCrashHistoryItems)
        {
            CrashHistory.RemoveAt(CrashHistory.Count - 1);
        }

        SaveCrashHistory();
        OnPropertyChanged(nameof(HasCrashHistory));
    }

    private void SaveCrashHistory()
    {
        try
        {
            Directory.CreateDirectory(NclPaths.LogDirectory);
            var json = JsonSerializer.Serialize(CrashHistory.ToList(), new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(CrashHistoryFile, json);
        }
        catch
        {
        }
    }

    [RelayCommand]
    private void OpenCrashHistoryItem(CrashHistoryEntry? entry)
    {
        if (entry is null) return;
        _currentCrashDiagnosis = null;
        IsCrashDetailsExpanded = false;
        CrashDialogExitCodeText = string.Format(Loc.Current.Get("crash.exitCodeFmt"), entry.ExitCode);
        CrashDialogCategory = entry.HeadlinePrefix;
        CrashDialogCategoryAccent = entry.HeadlineAccent;
        CrashDialogSummary = entry.DisplaySummary;
        CrashDialogSuggestion = entry.DisplaySuggestion;
        CrashDialogModsLabel = entry.DisplayModsLabel;
        CrashDialogModChips.Clear();
        foreach (var mod in entry.Mods) CrashDialogModChips.Add(mod);
        CrashDialogSuspectModsText = string.Join(", ", entry.Mods);
        CrashDialogKeyLinesText = string.Join(Environment.NewLine, entry.KeyLines);
        CrashDialogPrimaryActionText = "";
        OnPropertyChanged(nameof(HasCrashSuspectMods));
        OnPropertyChanged(nameof(HasCrashPrimaryAction));
        OnPropertyChanged(nameof(CrashDetailsToggleText));
        IsCrashDialogOpen = true;
    }

    [RelayCommand]
    private void CopyCrashHistoryItem(CrashHistoryEntry? entry)
    {
        if (entry is null) return;
        var parts = new List<string> { entry.DisplayHeadline, entry.MetaText };
        if (!string.IsNullOrWhiteSpace(entry.DisplaySummary)) parts.Add(entry.DisplaySummary);
        if (entry.Mods.Count > 0) parts.Add($"{entry.DisplayModsLabel}{string.Join(", ", entry.Mods)}");
        if (entry.KeyLines.Count > 0)
        {
            parts.Add("");
            parts.AddRange(entry.KeyLines);
        }
        CopyTextRequested?.Invoke(string.Join(Environment.NewLine, parts));
        ShowBanner(Loc.Current.Get("crash.copied"));
    }

    [RelayCommand]
    private void DeleteCrashHistoryItem(CrashHistoryEntry? entry)
    {
        if (entry is null) return;
        if (CrashHistory.Remove(entry))
        {
            SaveCrashHistory();
            OnPropertyChanged(nameof(HasCrashHistory));
        }
    }

    [RelayCommand]
    private async Task ClearCrashHistoryAsync()
    {
        var l = Loc.Current;
        var ok = await ShowDialogAsync(
            l.Get("settings.logs.history.clearConfirmTitle"),
            l.Get("settings.logs.history.clearConfirmMsg"),
            null,
            null,
            l.Get("settings.logs.history.clear"));
        if (ok is null) return;

        CrashHistory.Clear();
        try
        {
            if (File.Exists(CrashHistoryFile)) File.Delete(CrashHistoryFile);
        }
        catch
        {
        }
        OnPropertyChanged(nameof(HasCrashHistory));
    }

    [RelayCommand]
    private void ToggleCrashHistoryExpanded() => IsCrashHistoryExpanded = !IsCrashHistoryExpanded;

    [RelayCommand]
    private void ToggleLaunchLogsExpanded() => IsLaunchLogsExpanded = !IsLaunchLogsExpanded;

    [RelayCommand]
    private void RefreshLaunchLogs() => LoadLaunchLogs();

    private void LoadLaunchLogs()
    {
        var entries = new List<LaunchLogFileEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddFile(string path, string kindKey, string iconKindName)
        {
            try
            {
                var full = Path.GetFullPath(path);
                if (!seen.Add(full) || !File.Exists(full)) return;
                var info = new FileInfo(full);
                var name = info.Name;
                var displayTitle = FormatLogFileTitle(name, kindKey);
                entries.Add(new LaunchLogFileEntry
                {
                    FullPath = full,
                    FileName = name,
                    DisplayTitle = displayTitle,
                    KindKey = kindKey,
                    IconKindName = iconKindName,
                    LastWriteTime = info.LastWriteTime,
                    SizeBytes = info.Length,
                });
            }
            catch
            {
            }
        }

        try
        {
            var gameLogDir = Path.Combine(NclPaths.LogDirectory, "game");
            if (Directory.Exists(gameLogDir))
            {
                foreach (var file in Directory.EnumerateFiles(gameLogDir, "*", SearchOption.TopDirectoryOnly))
                {
                    var ext = Path.GetExtension(file);
                    if (ext.Equals(".log", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".txt", StringComparison.OrdinalIgnoreCase))
                    {
                        AddFile(file, "settings.logs.launch.kindGame", "Console");
                    }
                }
            }

            if (Directory.Exists(NclPaths.LogDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(NclPaths.LogDirectory, "*", SearchOption.AllDirectories))
                {
                    var ext = Path.GetExtension(file);
                    if (!ext.Equals(".log", StringComparison.OrdinalIgnoreCase) &&
                        !ext.Equals(".txt", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    var isCrash = Path.GetFileName(file).Contains("crash", StringComparison.OrdinalIgnoreCase);
                    AddFile(
                        file,
                        isCrash ? "settings.logs.launch.kindCrash" : "settings.logs.launch.kindOther",
                        isCrash ? "AlertCircleOutline" : "FileDocumentOutline");
                }
            }

            var appDataCrash = Path.Combine(NclPaths.AppDataRoot, "crash.log");
            AddFile(appDataCrash, "settings.logs.launch.kindCrash", "AlertCircleOutline");
        }
        catch
        {
        }

        entries.Sort((a, b) => b.LastWriteTime.CompareTo(a.LastWriteTime));
        LaunchLogs.Clear();
        foreach (var entry in entries)
        {
            LaunchLogs.Add(entry);
        }
        OnPropertyChanged(nameof(HasLaunchLogs));
    }

    private string FormatLogFileTitle(string fileName, string kindKey)
    {
        if (kindKey != "settings.logs.launch.kindGame") return fileName;

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var sep = stem.LastIndexOf('_');
        if (sep > 0)
        {
            var idPart = stem[..sep];
            var inst = _launcher.Instances.Find(idPart);
            if (inst is not null)
            {
                var label = string.IsNullOrWhiteSpace(inst.DisplayName) ? inst.Id : inst.DisplayName;
                return $"{label} · {stem[(sep + 1)..]}";
            }
        }
        return fileName;
    }

    [RelayCommand]
    private async Task OpenLaunchLogItemAsync(LaunchLogFileEntry? entry)
    {
        if (entry is null) return;
        try
        {
            var parsed = await Task.Run(() =>
            {
                using var fs = new FileStream(entry.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                var ring = new Queue<string>(MaxLiveLogRows);
                while (sr.ReadLine() is { } line)
                {
                    if (ring.Count >= MaxLiveLogRows) ring.Dequeue();
                    ring.Enqueue(line);
                }
                return GameLogEntry.ParseLines(ring, entry.LastWriteTime);
            });

            lock (_gameLogBufferLock)
            {
                _pendingGameLogLines.Clear();
                _allGameLogLines.Clear();
                foreach (var item in parsed)
                {
                    _allGameLogLines.Add(new GameLogLineModel(item));
                }
            }

            GameLogInstanceName = entry.DisplayTitle;
            GameLogStatusText = $"{entry.FriendlyTimeText} · {entry.SizeText}";
            RebuildFilteredGameLogs();
            RequestOpenGameLogWindow?.Invoke();
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(Loc.Current.Get("settings.logs.launch.openFailed"), ex.Message));
        }
    }

    [RelayCommand]
    private void CopyLaunchLogPath(LaunchLogFileEntry? entry)
    {
        if (entry is null) return;
        CopyTextRequested?.Invoke(entry.FullPath);
        ShowBanner(Loc.Current.Get("settings.logs.launch.pathCopied"));
    }

    [RelayCommand]
    private void OpenLaunchLogFolder(LaunchLogFileEntry? entry)
    {
        var dir = entry is not null ? Path.GetDirectoryName(entry.FullPath) : null;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            dir = NclPaths.LogDirectory;
        OpenFolder(dir);
    }

    [RelayCommand]
    private void DeleteLaunchLogItem(LaunchLogFileEntry? entry)
    {
        if (entry is null) return;
        try
        {
            if (File.Exists(entry.FullPath)) File.Delete(entry.FullPath);
            LaunchLogs.Remove(entry);
            OnPropertyChanged(nameof(HasLaunchLogs));
            ShowBanner(Loc.Current.Get("settings.logs.launch.deleted"));
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(Loc.Current.Get("settings.logs.launch.openFailed"), ex.Message));
        }
    }

    [RelayCommand]
    private void OpenGameLog(InstanceModel? target = null)
    {
        if (target is not null &&
            _activeSessions.TryGetValue(target.Source.Id, out var pair))
        {
            SwitchLogSession(pair.Session, pair.Instance);
        }
        RequestOpenGameLogWindow?.Invoke();
    }

    [RelayCommand]
    private void SetGameLogFilter(string level)
    {
        if (!string.IsNullOrWhiteSpace(level))
        {
            GameLogFilterLevel = level;
        }
    }

    [RelayCommand]
    private void ClearGameLog()
    {
        _lastGameSession?.ClearBuffer();
        lock (_gameLogBufferLock)
        {
            _pendingGameLogLines.Clear();
            _allGameLogLines.Clear();
        }
        FilteredGameLogLines.Clear();
    }

    [RelayCommand]
    private void CopyGameLog()
    {
        if (FilteredGameLogLines.Count == 0) return;
        var text = string.Join(Environment.NewLine, FilteredGameLogLines.Select(l => l.FormattedLine));
        CopyTextRequested?.Invoke(text);
        ShowBanner(Loc.Current.Get("log.copied"));
    }

    [RelayCommand]
    private void OpenGameLogFolder()
    {
        var dir = _lastGameSession is not null
            ? Path.GetDirectoryName(_lastGameSession.LogFilePath)
            : null;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            dir = NclPaths.LogDirectory;
        }
        OpenFolder(dir);
    }

    [RelayCommand]
    private void KillRunningGame(InstanceModel? target = null)
    {
        if (target is not null)
        {
            if (_activeSessions.TryGetValue(target.Source.Id, out var pair) && !pair.Session.HasExited)
            {
                pair.Session.Kill();
                ShowBanner(Loc.Current.Get("log.killed"));
                return;
            }
#if DEBUG
            if (_debugFakeRunningIds.Remove(target.Source.Id))
            {
                InstanceModel? nextRunning = null;
                if (!_launcher.IsInstanceRunning(target.Source.Id))
                {
                    nextRunning = MarkInstanceStoppedAndGetNext(target.Source.Id);
                }
                IsGameRunning = _launcher.IsGameRunning || _runningInstanceIds.Count > 0;
                HasGameSession = _activeSessions.Count > 0 || _debugFakeRunningIds.Count > 0;
                SyncRunningInstanceFlags();
                ApplyStoppedNextSelection(nextRunning);
                ShowBanner($"已结束模拟运行「{target.Name}」");
                return;
            }
#endif
            return;
        }

        if (_lastGameSession is { HasExited: false } session)
        {
            session.Kill();
            ShowBanner(Loc.Current.Get("log.killed"));
        }
#if DEBUG
        else if (_debugFakeRunningIds.Count > 0)
        {
            var fakeId = CurrentInstance is { } cur && _debugFakeRunningIds.Contains(cur.Source.Id)
                ? cur.Source.Id
                : _runningLaunchOrder.FirstOrDefault(id => _debugFakeRunningIds.Contains(id)) ?? _debugFakeRunningIds.Last();
            _debugFakeRunningIds.Remove(fakeId);
            InstanceModel? nextRunning = null;
            if (!_launcher.IsInstanceRunning(fakeId))
            {
                nextRunning = MarkInstanceStoppedAndGetNext(fakeId);
            }
            IsGameRunning = _launcher.IsGameRunning || _runningInstanceIds.Count > 0;
            HasGameSession = _activeSessions.Count > 0 || _debugFakeRunningIds.Count > 0;
            SyncRunningInstanceFlags();
            ApplyStoppedNextSelection(nextRunning);
            ShowBanner("已结束模拟运行");
        }
#endif
    }

    [RelayCommand]
    private void CloseCrashDialog() => IsCrashDialogOpen = false;

    [RelayCommand]
    private void OpenCrashLogWindow()
    {
        RequestOpenGameLogWindow?.Invoke();
    }

    [RelayCommand]
    private void OpenCrashReportsFolder()
    {
        var inst = _crashInstance ?? _lastGameInstance ?? EditingInstance?.Source ?? CurrentInstance?.Source;
        if (inst is null) return;
        var dir = Path.Combine(_launcher.Instances.GameDirectoryFor(inst), "crash-reports");
        try
        {
            Directory.CreateDirectory(dir);
            OpenFolder(dir);
        }
        catch { }
    }

    [RelayCommand]
    private void OpenGameLogsFolder()
    {
        var inst = _crashInstance ?? _lastGameInstance ?? EditingInstance?.Source ?? CurrentInstance?.Source;
        if (inst is null) return;
        var dir = Path.Combine(_launcher.Instances.GameDirectoryFor(inst), "logs");
        try
        {
            Directory.CreateDirectory(dir);
            OpenFolder(dir);
        }
        catch { }
    }

    [RelayCommand]
    private void CopyRedactedCrashSummary()
    {
        var l = Loc.Current;
        var lines = new List<string>();
        var inst = _crashInstance ?? _lastGameInstance ?? CurrentInstance?.Source;
        if (inst is not null)
            lines.Add($"Instance: {inst.DisplayName} ({inst.VersionId})");
        if (!string.IsNullOrWhiteSpace(CrashDialogCategory))
            lines.Add($"Category: {CrashDialogCategory}");
        if (!string.IsNullOrWhiteSpace(CrashDialogExitCodeText))
            lines.Add($"Exit: {CrashDialogExitCodeText}");
        if (!string.IsNullOrWhiteSpace(CrashDialogSummary))
            lines.Add($"Summary: {CrashDialogSummary}");
        if (!string.IsNullOrWhiteSpace(CrashDialogKeyLinesText))
        {
            lines.Add("---");
            lines.Add(CrashDialogKeyLinesText);
        }
        else if (FilteredGameLogLines.Count > 0)
        {
            lines.Add("---");
            var errLines = FilteredGameLogLines
                .Where(x => x.Entry.Level == GameLogLevel.Error)
                .TakeLast(20)
                .Select(x => x.FormattedLine)
                .ToList();
            if (errLines.Count > 0) lines.AddRange(errLines);
            else lines.AddRange(FilteredGameLogLines.TakeLast(25).Select(x => x.FormattedLine));
        }

        var redacted = DiagnosticExporter.Redact(string.Join(Environment.NewLine, lines));
        CopyTextRequested?.Invoke(redacted);
        ShowBanner(l.Get("crash.redactedCopied"));
    }

    [RelayCommand]
    private void RunCrashPrimaryAction()
    {
        if (_currentCrashDiagnosis is not { } diagnosis) return;
        IsCrashDialogOpen = false;

        switch (diagnosis.PrimaryAction)
        {
            case CrashActionKind.AdjustMemory:
                CurrentSettingsTab = "游戏";
                CurrentPage = "settings";
                RequestBringMainWindowToFront?.Invoke();
                break;
            case CrashActionKind.OpenJavaSettings:
                CurrentSettingsTab = "Java";
                CurrentPage = "settings";
                RequestBringMainWindowToFront?.Invoke();
                break;
            case CrashActionKind.OpenModsFolder:
            case CrashActionKind.DisableSuspectMods:
                if (!string.IsNullOrWhiteSpace(_crashGameDirectory))
                {
                    var modsDir = Path.Combine(_crashGameDirectory, "mods");
                    try { Directory.CreateDirectory(modsDir); } catch { }
                    OpenFolder(modsDir);
                }
                break;
            case CrashActionKind.SearchModrinth:
                CurrentPage = "download";
                CurrentResCategory = "mod";
                if (!string.IsNullOrWhiteSpace(diagnosis.MissingDependency))
                {
                    ResourceSearch = diagnosis.MissingDependency;
                }
                RequestBringMainWindowToFront?.Invoke();
                break;
            case CrashActionKind.RepairInstance:
                if (_crashInstance is not null)
                {
                    _crashInstance.VerifyIntegrity = true;
                    _launcher.Instances.Save();
                    ShowBanner(Loc.Current.Get("crash.action.repairQueued"));
                }
                RequestBringMainWindowToFront?.Invoke();
                break;
            case CrashActionKind.CheckDrivers:
                OpenResDetailLink("https://www.minecraft.net/en-us/article/how-to-update-graphics-drivers");
                break;
        }
    }

    [RelayCommand]
    private void RequestDiagnosticExport()
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        RequestExportDiagnostics?.Invoke($"ncl-diagnostics-{stamp}.zip");
    }

    public async Task ExportDiagnosticBundleAsync(string targetZipPath)
    {
        if (string.IsNullOrWhiteSpace(targetZipPath)) return;
        try
        {
            IReadOnlyList<string>? lines = _allGameLogLines.Count > 0
                ? _allGameLogLines.Select(l => l.Text).ToArray()
                : _lastGameSession?.Tail;
            var result = await DiagnosticExporter.ExportAsync(
                targetZipPath,
                instance: _crashInstance ?? _lastGameInstance ?? CurrentInstance?.Source,
                gameDirectory: _crashGameDirectory ?? _lastGameDirectory,
                session: _lastGameSession,
                logLines: lines,
                diagnosis: _currentCrashDiagnosis ?? _lastGameSession?.AnalyzeCrash(),
                launcherVersion: _launcher.Version);

            ShowBanner(string.Format(
                Loc.Current.Get("diag.exportDone"),
                Path.GetFileName(result.ZipPath),
                result.EntryCount));
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(Loc.Current.Get("diag.exportFailed"), ex.Message));
        }
    }

#if DEBUG
    public bool IsDebugBuild => true;

    private readonly HashSet<string> _debugFakeRunningIds = new(StringComparer.OrdinalIgnoreCase);
    private bool _isDebugFakeLaunchMode;

    public bool IsDebugFakeLaunchMode
    {
        get => _isDebugFakeLaunchMode;
        set
        {
            if (_isDebugFakeLaunchMode == value) return;
            _isDebugFakeLaunchMode = value;
            if (value)
            {
                ShowBanner("已开启假启动模式：之后点击启动仅模拟运行。");
            }
            else if (_debugFakeRunningIds.Count > 0)
            {
                InstanceModel? nextRunning = null;
                foreach (var fakeId in _debugFakeRunningIds.ToArray())
                {
                    if (!_launcher.IsInstanceRunning(fakeId))
                    {
                        nextRunning ??= MarkInstanceStoppedAndGetNext(fakeId);
                    }
                }
                _debugFakeRunningIds.Clear();
                IsGameRunning = _launcher.IsGameRunning || _runningInstanceIds.Count > 0;
                HasGameSession = _activeSessions.Count > 0;
                SyncRunningInstanceFlags();
                ApplyStoppedNextSelection(nextRunning);
            }
            OnPropertyChanged();
        }
    }

    private async Task RunFakeLaunchAsync(InstanceModel instance, CancellationToken ct)
    {
        _activeLaunchCount++;
        IsLaunching = true;
        CurrentPage = "home";
        LaunchProgress = 25;
        LaunchPctText = "25%";
        LaunchStepText = "模拟启动中…";
        LaunchBtnText = Loc.Current.Get("home.launch.launching");

        try
        {
            await Task.Delay(300, ct);
            LaunchProgress = 75;
            LaunchPctText = "75%";
            await Task.Delay(250, ct);
            LaunchProgress = 100;
            LaunchPctText = "100%";

            _debugFakeRunningIds.Add(instance.Source.Id);
            MarkInstanceRunning(instance.Source.Id);
            IsGameRunning = true;
            HasGameSession = true;
            GameLogInstanceName = instance.Name;
            GameLogStatusText = string.Format(Loc.Current.Get("log.status.running"), 12345);
            ShowBanner($"已模拟启动「{instance.Name}」");
        }
        catch (OperationCanceledException)
        {
            ShowBanner("已取消模拟启动");
        }
        finally
        {
            if (_activeLaunchCount > 0) _activeLaunchCount--;
            IsLaunching = _activeLaunchCount > 0;
            SyncRunningInstanceFlags();
        }
    }

    public sealed record LauncherLogFinding(
        string Severity,
        string Source,
        string Title,
        string Detail,
        string Suggestion);

    public ObservableCollection<LauncherLogFinding> LauncherLogFindings { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLauncherLogAnalysis))]
    private string _launcherLogAnalysisSummary = "";

    public bool HasLauncherLogAnalysis => !string.IsNullOrWhiteSpace(LauncherLogAnalysisSummary);
    public bool HasLauncherLogFindings => LauncherLogFindings.Count > 0;

    [RelayCommand]
    private void OpenLauncherLogsFolder()
    {
        try
        {
            Directory.CreateDirectory(NclPaths.LogDirectory);
            OpenFolder(NclPaths.LogDirectory);
        }
        catch { }
    }

    [RelayCommand]
    private void AnalyzeLauncherLogs()
    {
        LauncherLogFindings.Clear();
        var logDir = NclPaths.LogDirectory;
        if (!Directory.Exists(logDir))
        {
            LauncherLogAnalysisSummary = "未找到启动器日志目录（NCL/logs）。";
            OnPropertyChanged(nameof(HasLauncherLogFindings));
            return;
        }

        var files = Directory.GetFiles(logDir, "*.log", SearchOption.TopDirectoryOnly)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ToArray();
        if (files.Length == 0)
        {
            LauncherLogAnalysisSummary = "NCL/logs 下暂无 .log 文件。";
            OnPropertyChanged(nameof(HasLauncherLogFindings));
            return;
        }

        var sizeMismatch = 0;
        var hashMismatch = 0;
        var fileLocked = 0;
        var networkErr = 0;
        var otherErr = 0;

        foreach (var file in files)
        {
            var fileName = Path.GetFileName(file);
            string text;
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                text = reader.ReadToEnd();
            }
            catch (Exception ex)
            {
                LauncherLogFindings.Add(new LauncherLogFinding("warn", fileName, "无法读取日志文件", ex.Message, "请确认文件未被独占占用。"));
                continue;
            }

            foreach (var rawLine in text.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length == 0) continue;
                // 跳过纯堆栈行，只分析事件首行与异常摘要。
                if (line.StartsWith("at ", StringComparison.Ordinal)) continue;

                var isCandidate = line.Contains("失败", StringComparison.Ordinal)
                    || line.Contains("Exception", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("ERROR", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("大小不符", StringComparison.Ordinal)
                    || line.Contains("校验和不符", StringComparison.Ordinal)
                    || line.Contains("being used by another process", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("HTTP 4", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("HTTP 5", StringComparison.OrdinalIgnoreCase);
                if (!isCandidate) continue;

                if (line.Contains("大小不符", StringComparison.Ordinal))
                {
                    sizeMismatch++;
                    LauncherLogFindings.Add(new LauncherLogFinding(
                        "warn", fileName, "下载文件大小不符", Truncate(line, 220),
                        "常见于整合包 manifest 的 fileSize 过期；现已改为有 SHA1 时优先校验哈希。"));
                }
                else if (line.Contains("校验和不符", StringComparison.Ordinal))
                {
                    hashMismatch++;
                    LauncherLogFindings.Add(new LauncherLogFinding(
                        "error", fileName, "文件校验和 (SHA1) 不符", Truncate(line, 220),
                        "文件可能下载不完整、被镜像节点污染，或上游重新打包了文件。"));
                }
                else if (line.Contains("being used by another process", StringComparison.OrdinalIgnoreCase))
                {
                    fileLocked++;
                    LauncherLogFindings.Add(new LauncherLogFinding(
                        "error", fileName, "文件被进程占用", Truncate(line, 220),
                        "检查是否有 WPF Image 句柄（未用 OnLoad）或外部软件正在打开该文件。"));
                }
                else if (line.Contains("HttpRequestException", StringComparison.OrdinalIgnoreCase)
                         || line.Contains("SocketException", StringComparison.OrdinalIgnoreCase)
                         || line.Contains("超时", StringComparison.Ordinal)
                         || line.Contains("HTTP 4", StringComparison.OrdinalIgnoreCase)
                         || line.Contains("HTTP 5", StringComparison.OrdinalIgnoreCase)
                         || line.Contains("RST", StringComparison.OrdinalIgnoreCase))
                {
                    networkErr++;
                    LauncherLogFindings.Add(new LauncherLogFinding(
                        "warn", fileName, "网络或镜像请求异常", Truncate(line, 220),
                        "可尝试切换官方源/镜像源、检查代理或降低并发连接数。"));
                }
                else
                {
                    otherErr++;
                    LauncherLogFindings.Add(new LauncherLogFinding(
                        "error", fileName, "异常或失败记录", Truncate(line, 220),
                        "点击打开日志目录查看完整堆栈上下文。"));
                }

                if (LauncherLogFindings.Count >= 40) break;
            }
            if (LauncherLogFindings.Count >= 40) break;
        }

        LauncherLogAnalysisSummary = LauncherLogFindings.Count == 0
            ? $"已扫描 {files.Length} 个日志文件，未发现异常记录。"
            : $"已扫描 {files.Length} 个日志 · 发现 {LauncherLogFindings.Count} 条问题（大小不符 {sizeMismatch} · 校验和 {hashMismatch} · 文件占用 {fileLocked} · 网络 {networkErr} · 其他 {otherErr}）";
        OnPropertyChanged(nameof(HasLauncherLogFindings));

        static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
    }
#else
    public bool IsDebugBuild => false;
#endif
}
