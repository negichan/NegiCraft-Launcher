using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NegiCraftLauncher.Core.Launch;

public enum GameLogLevel
{
    Info,
    Warn,
    Error,
}

public sealed record GameLogEntry(DateTime Timestamp, GameLogLevel Level, string Text)
{
    public static GameLogLevel ParseLevel(string line, bool isErrorStream = false)
    {
        if (isErrorStream &&
            !line.Contains("/INFO]", StringComparison.OrdinalIgnoreCase) &&
            !line.Contains("/WARN]", StringComparison.OrdinalIgnoreCase))
        {
            return GameLogLevel.Error;
        }

        if (line.Contains("/FATAL]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("/ERROR]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("Exception", StringComparison.Ordinal) ||
            line.Contains("Error:", StringComparison.Ordinal) ||
            line.Contains("Caused by:", StringComparison.Ordinal))
        {
            return GameLogLevel.Error;
        }

        if (line.Contains("/WARN]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("[WARNING]", StringComparison.OrdinalIgnoreCase))
        {
            return GameLogLevel.Warn;
        }

        return GameLogLevel.Info;
    }
}

/// <summary>
/// A running game process: streams its output to a log file, keeps a ring buffer for live log
/// viewing and crash diagnosis, and reports the exit code.
/// </summary>
public sealed class GameSession : IDisposable
{
    private const int TailLength = 2000;

    private readonly Process _process;
    private readonly StreamWriter? _logWriter;
    private readonly Queue<GameLogEntry> _entries = new();
    private readonly object _sync = new();
    private readonly TaskCompletionSource<int> _exitSource = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string InstanceId { get; }
    public string LogFilePath { get; }
    public string PlayerName { get; }
    public int ProcessId => _process.Id;
    public bool HasExited => _process.HasExited;
    public DateTime StartedAt { get; } = DateTime.Now;

    public event Action<string>? OutputReceived;
    public event Action<GameLogEntry>? LogEntryReceived;
    public event Action<int>? Exited;

    internal GameSession(Process process, string instanceId, string logFilePath, string playerName = "")
    {
        _process = process;
        InstanceId = instanceId;
        LogFilePath = logFilePath;
        PlayerName = playerName;

        try
        {
            NclPaths.EnsureDirectory(Path.GetDirectoryName(logFilePath)!);
            _logWriter = new StreamWriter(new FileStream(logFilePath, FileMode.Create, FileAccess.Write, FileShare.Read),
                new UTF8Encoding(false));
        }
        catch (Exception)
        {
            // A read-only log directory must not stop the game from starting.
            _logWriter = null;
        }

        _process.OutputDataReceived += OnOutputData;
        _process.ErrorDataReceived += OnErrorData;
        _process.EnableRaisingEvents = true;
        _process.Exited += OnProcessExited;
    }

    internal void BeginReading()
    {
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    private void OnOutputData(object sender, DataReceivedEventArgs e) => HandleLine(e.Data, isErrorStream: false);
    private void OnErrorData(object sender, DataReceivedEventArgs e) => HandleLine(e.Data, isErrorStream: true);

    private void HandleLine(string? line, bool isErrorStream)
    {
        if (line is null) return;

        var entry = new GameLogEntry(DateTime.Now, GameLogEntry.ParseLevel(line, isErrorStream), line);
        lock (_sync)
        {
            _entries.Enqueue(entry);
            while (_entries.Count > TailLength) _entries.Dequeue();
        }

        try
        {
            _logWriter?.WriteLine(line);
            _logWriter?.Flush();
        }
        catch (Exception)
        {
        }

        OutputReceived?.Invoke(line);
        LogEntryReceived?.Invoke(entry);
    }

    private void OnProcessExited(object? sender, EventArgs e)
    {
        int code;
        try
        {
            code = _process.ExitCode;
        }
        catch (Exception)
        {
            code = -1;
        }

        try
        {
            _logWriter?.Flush();
            _logWriter?.Dispose();
        }
        catch (Exception)
        {
        }

        _exitSource.TrySetResult(code);
        Exited?.Invoke(code);
    }

    public IReadOnlyList<string> Tail
    {
        get
        {
            lock (_sync) return _entries.Select(e => e.Text).ToArray();
        }
    }

    public IReadOnlyList<GameLogEntry> SnapshotEntries()
    {
        lock (_sync) return _entries.ToArray();
    }

    public void ClearBuffer()
    {
        lock (_sync) _entries.Clear();
    }

    public CrashDiagnosis? AnalyzeCrash()
    {
        var text = string.Join('\n', Tail);
        return text.Length == 0 ? null : CrashAnalyzer.Analyze(text);
    }

    /// <summary>A short, actionable hint derived from the captured output; null when nothing looks wrong.</summary>
    public string? Diagnose()
    {
        var lines = Tail;
        if (lines.Count == 0) return null;

        if (CrashAnalyzer.Analyze(string.Join('\n', lines)) is { } diagnosis)
        {
            return $"{diagnosis.GetLocalizedCategory()}：{diagnosis.GetLocalizedSummary()} {diagnosis.GetLocalizedSuggestion()}";
        }

        var exceptionLine = lines.LastOrDefault(l => l.Contains("Exception in thread"));
        return exceptionLine is null ? null : exceptionLine.Trim();
    }

    /// <summary>
    /// 等待游戏主窗口出现。
    /// 返回 <c>true</c> 表示已检测到窗口（或非 Windows / 超时但进程仍在运行）；
    /// 返回 <c>false</c> 表示进程在窗口出现前已退出。
    /// </summary>
    public async Task<bool> WaitForWindowAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return !_process.HasExited;
        }

        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            try
            {
                if (_process.HasExited) return false;
                _process.Refresh();
                if (_process.HasExited) return false;
                if (_process.MainWindowHandle != IntPtr.Zero) return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }

            if (DateTime.UtcNow >= deadline) return true;
            await Task.Delay(250, ct).ConfigureAwait(false);
        }
    }

    public Task<int> WaitForExitAsync(CancellationToken ct = default)
    {
        if (ct.CanBeCanceled)
        {
            ct.Register(() => _exitSource.TrySetCanceled(ct));
        }

        return _exitSource.Task;
    }

    public void Kill()
    {
        try
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
        }
    }

    public void Dispose()
    {
        _process.OutputDataReceived -= OnOutputData;
        _process.ErrorDataReceived -= OnErrorData;
        _process.Exited -= OnProcessExited;
        _process.Dispose();
        _logWriter?.Dispose();
    }
}
