using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NegiCraftLauncher.Core;
using NegiCraftLauncher.Core.Instances;
using NegiCraftLauncher.Core.Launch;
using NegiCraftLauncher.Core.Localization;

namespace NegiCraftLauncher.ViewModels;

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

public partial class MainWindowViewModel
{
    // ==========================================================
    // 游戏实时日志 & 崩溃诊断弹窗 & 脱敏诊断包导出
    // ==========================================================

    private const int MaxLiveLogRows = 2000;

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

    /// <summary>请求视图弹出保存框以导出脱敏诊断包 (.zip)。</summary>
    public event Action<string>? RequestExportDiagnostics;

    [ObservableProperty]
    private bool _hasGameSession;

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
    private string _crashDialogSummary = "";

    [ObservableProperty]
    private string _crashDialogSuggestion = "";

    [ObservableProperty]
    private string _crashDialogExitCodeText = "";

    [ObservableProperty]
    private string _crashDialogSuspectModsText = "";

    [ObservableProperty]
    private string _crashDialogKeyLinesText = "";

    [ObservableProperty]
    private string _crashDialogPrimaryActionText = "";

    private CrashDiagnosis? _currentCrashDiagnosis;
    private Instance? _crashInstance;
    private string? _crashGameDirectory;

    public bool HasCrashSuspectMods => !string.IsNullOrWhiteSpace(CrashDialogSuspectModsText);
    public bool HasCrashKeyLines => !string.IsNullOrWhiteSpace(CrashDialogKeyLinesText);
    public bool HasCrashPrimaryAction =>
        _currentCrashDiagnosis is { PrimaryAction: not CrashActionKind.None } &&
        !string.IsNullOrWhiteSpace(CrashDialogPrimaryActionText);

    [RelayCommand]
    private void PreviewCrashDialog(string? preset)
    {
        var l = Loc.Current;
        switch (preset)
        {
            case "oom":
                _currentCrashDiagnosis = new CrashDiagnosis(
                    "内存不足",
                    "JVM 堆内存耗尽（OutOfMemoryError）。",
                    "请在设置或实例设置中适当调高最大内存分配，或减少大型模组/高分辨率材质包。")
                {
                    RuleId = "oom",
                    PrimaryAction = CrashActionKind.AdjustMemory,
                    KeyLines = ["java.lang.OutOfMemoryError: Java heap space", "at java.base/java.util.Arrays.copyOf(Arrays.java:3512)"],
                };
                CrashDialogExitCodeText = string.Format(l.Get("crash.exitCodeFmt"), -1);
                CrashDialogCategory = _currentCrashDiagnosis.GetLocalizedCategory(l);
                CrashDialogSummary = _currentCrashDiagnosis.GetLocalizedSummary(l);
                CrashDialogSuggestion = _currentCrashDiagnosis.GetLocalizedSuggestion(l);
                CrashDialogSuspectModsText = "";
                CrashDialogKeyLinesText = string.Join(Environment.NewLine, _currentCrashDiagnosis.KeyLines);
                CrashDialogPrimaryActionText = l.Get("crash.action.adjustMemory");
                break;

            case "unknown":
                _currentCrashDiagnosis = null;
                CrashDialogExitCodeText = string.Format(l.Get("crash.exitCodeFmt"), 1);
                CrashDialogCategory = l.Get("crash.unknown.category");
                CrashDialogSummary = l.Get("crash.unknown.summary");
                CrashDialogSuggestion = l.Get("crash.unknown.suggestion");
                CrashDialogSuspectModsText = "";
                CrashDialogKeyLinesText = string.Join(Environment.NewLine, [
                    "[10:00:12] [Render thread/FATAL]: Reported exception thrown!",
                    "java.lang.IllegalStateException: Sample unexpected crash preview",
                ]);
                CrashDialogPrimaryActionText = "";
                break;

            default:
                _currentCrashDiagnosis = new CrashDiagnosis(
                    "缺少前置模组",
                    "模组加载器报告依赖缺失：sodium",
                    "请点击下方按钮前往 Modrinth 搜索并安装对应的前置模组或匹配版本。")
                {
                    RuleId = "missingDep",
                    Detail = "sodium",
                    MissingDependency = "sodium",
                    SuspectMods = ["iris-1.7.0.jar", "indium-1.0.34.jar"],
                    PrimaryAction = CrashActionKind.SearchModrinth,
                    KeyLines = [
                        "net.fabricmc.loader.impl.FormattedException: Mod resolution encountered an incompatible mod set!",
                        "Mod 'Iris' (iris) 1.7.0 requires version 0.5.8 or later of mod 'sodium' (sodium), which is missing!",
                    ],
                };
                CrashDialogExitCodeText = string.Format(l.Get("crash.exitCodeFmt"), 1);
                CrashDialogCategory = _currentCrashDiagnosis.GetLocalizedCategory(l);
                CrashDialogSummary = _currentCrashDiagnosis.GetLocalizedSummary(l);
                CrashDialogSuggestion = _currentCrashDiagnosis.GetLocalizedSuggestion(l);
                CrashDialogSuspectModsText = string.Join(", ", _currentCrashDiagnosis.SuspectMods);
                CrashDialogKeyLinesText = string.Join(Environment.NewLine, _currentCrashDiagnosis.KeyLines);
                CrashDialogPrimaryActionText = l.Get("crash.action.searchModrinth");
                break;
        }

        _crashInstance = CurrentInstance?.Source;
        _crashGameDirectory = _crashInstance is null ? null : _launcher.Instances.GameDirectoryFor(_crashInstance);
        OnPropertyChanged(nameof(HasCrashPrimaryAction));
        IsCrashDialogOpen = true;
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

    partial void OnCrashDialogSuspectModsTextChanged(string value) =>
        OnPropertyChanged(nameof(HasCrashSuspectMods));

    partial void OnCrashDialogKeyLinesTextChanged(string value) =>
        OnPropertyChanged(nameof(HasCrashKeyLines));

    partial void OnCrashDialogPrimaryActionTextChanged(string value) =>
        OnPropertyChanged(nameof(HasCrashPrimaryAction));

    partial void OnGameLogFilterLevelChanged(string value) => RebuildFilteredGameLogs();
    partial void OnGameLogSearchQueryChanged(string value) => RebuildFilteredGameLogs();

    private void AttachGameSession(GameSession session, Instance instance)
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

        HasGameSession = true;
        GameLogInstanceName = string.IsNullOrWhiteSpace(instance.DisplayName) ? instance.Id : instance.DisplayName;
        GameLogStatusText = string.Format(Loc.Current.Get("log.status.running"), session.ProcessId);

        RebuildFilteredGameLogs();
        session.LogEntryReceived += OnGameLogEntryReceived;
        session.Exited += code =>
        {
            AppDispatcher.Current.InvokeAsync(() =>
            {
                if (ReferenceEquals(_lastGameSession, session))
                {
                    GameLogStatusText = string.Format(Loc.Current.Get("log.status.exited"), code);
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
            "warn" => row.Entry.Level is GameLogLevel.Warn or GameLogLevel.Error,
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
        var l = Loc.Current;
        var diagnosis = session.AnalyzeCrash();
        _currentCrashDiagnosis = diagnosis;
        _crashInstance = instance;
        _crashGameDirectory = _launcher.Instances.GameDirectoryFor(instance);

        CrashDialogExitCodeText = string.Format(l.Get("crash.exitCodeFmt"), exitCode);
        if (diagnosis is not null)
        {
            CrashDialogCategory = diagnosis.GetLocalizedCategory(l);
            CrashDialogSummary = diagnosis.GetLocalizedSummary(l);
            CrashDialogSuggestion = diagnosis.GetLocalizedSuggestion(l);
            CrashDialogSuspectModsText = diagnosis.SuspectMods.Count > 0
                ? string.Join(", ", diagnosis.SuspectMods)
                : "";
            CrashDialogKeyLinesText = diagnosis.KeyLines.Count > 0
                ? string.Join(Environment.NewLine, diagnosis.KeyLines)
                : "";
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
        else
        {
            CrashDialogCategory = l.Get("crash.unknown.category");
            CrashDialogSummary = l.Get("crash.unknown.summary");
            CrashDialogSuggestion = l.Get("crash.unknown.suggestion");
            CrashDialogSuspectModsText = "";
            var fallbackLines = session.Tail
                .Where(line => line.Contains("Exception", StringComparison.OrdinalIgnoreCase) ||
                               line.Contains("FATAL", StringComparison.OrdinalIgnoreCase) ||
                               line.Contains("ERROR", StringComparison.OrdinalIgnoreCase))
                .TakeLast(6)
                .ToArray();
            CrashDialogKeyLinesText = string.Join(Environment.NewLine, fallbackLines);
            CrashDialogPrimaryActionText = "";
        }

        OnPropertyChanged(nameof(HasCrashPrimaryAction));
        IsCrashDialogOpen = true;
    }

    [RelayCommand]
    private void OpenGameLog() => RequestOpenGameLogWindow?.Invoke();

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
    private void KillRunningGame()
    {
        if (_lastGameSession is { HasExited: false } session)
        {
            session.Kill();
            ShowBanner(Loc.Current.Get("log.killed"));
        }
    }

    [RelayCommand]
    private void CloseCrashDialog() => IsCrashDialogOpen = false;

    [RelayCommand]
    private void OpenCrashLogWindow()
    {
        IsCrashDialogOpen = false;
        RequestOpenGameLogWindow?.Invoke();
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
                break;
            case CrashActionKind.OpenJavaSettings:
                CurrentSettingsTab = "Java";
                CurrentPage = "settings";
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
                break;
            case CrashActionKind.RepairInstance:
                if (_crashInstance is not null)
                {
                    _crashInstance.VerifyIntegrity = true;
                    _launcher.Instances.Save();
                    ShowBanner(Loc.Current.Get("crash.action.repairQueued"));
                }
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
}
