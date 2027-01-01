using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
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
        if (line.Contains("/FATAL]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("/ERROR]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("level=\"FATAL\"", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("level=\"ERROR\"", StringComparison.OrdinalIgnoreCase))
        {
            return GameLogLevel.Error;
        }

        if (line.Contains("/WARN]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("[WARNING]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("level=\"WARN\"", StringComparison.OrdinalIgnoreCase))
        {
            return GameLogLevel.Warn;
        }

        if (line.Contains("/INFO]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("/DEBUG]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("/TRACE]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("level=\"INFO\"", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("level=\"DEBUG\"", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("level=\"TRACE\"", StringComparison.OrdinalIgnoreCase))
        {
            return GameLogLevel.Info;
        }

        if (isErrorStream ||
            line.Contains("Exception", StringComparison.Ordinal) ||
            line.Contains("Error:", StringComparison.Ordinal) ||
            line.Contains("Caused by:", StringComparison.Ordinal))
        {
            return GameLogLevel.Error;
        }

        return GameLogLevel.Info;
    }

    /// <summary>Parses a sequence of log lines (including raw log4j2 XML events) into clean entries.</summary>
    public static List<GameLogEntry> ParseLines(IEnumerable<string> lines, DateTime? fallbackTimestamp = null)
    {
        var result = new List<GameLogEntry>();
        var parser = new Log4jStreamParser(isErrorStream: false);
        var fallback = fallbackTimestamp ?? DateTime.Now;
        foreach (var line in lines)
        {
            var before = result.Count;
            parser.Feed(line, result);
            if (fallbackTimestamp is not null)
            {
                for (var i = before; i < result.Count; i++)
                {
                    // Plain lines without an embedded log4j timestamp inherit the file's write time.
                    if (Math.Abs((result[i].Timestamp - DateTime.Now).TotalSeconds) < 2)
                    {
                        result[i] = result[i] with { Timestamp = fallback };
                    }
                }
            }
        }
        return result;
    }
}

/// <summary>
/// Parses Minecraft's log4j2 XML console output (&lt;log4j:Event&gt; ... &lt;/log4j:Event&gt;)
/// into clean readable entries while passing normal text lines straight through.
/// </summary>
internal sealed class Log4jStreamParser
{
    private static readonly Regex AttrRegex = new(
        @"\b(?<name>logger|timestamp|level|thread)=""(?<value>[^""]*)""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly bool _isErrorStream;
    private bool _inEvent;
    private bool _inMessage;
    private bool _inThrowable;
    private bool _eventEmittedMessage;
    private DateTime _eventTimestamp;
    private GameLogLevel _eventLevel;
    private string _eventPrefix = "";

    public Log4jStreamParser(bool isErrorStream)
    {
        _isErrorStream = isErrorStream;
    }

    public void Feed(string line, List<GameLogEntry> output)
    {
        var remaining = line;

        while (true)
        {
            if (!_inEvent)
            {
                var eventIdx = remaining.IndexOf("<log4j:Event", StringComparison.OrdinalIgnoreCase);
                if (eventIdx < 0)
                {
                    if (!string.IsNullOrEmpty(remaining))
                    {
                        output.Add(new GameLogEntry(DateTime.Now, GameLogEntry.ParseLevel(remaining, _isErrorStream), remaining));
                    }
                    return;
                }

                if (eventIdx > 0)
                {
                    var before = remaining[..eventIdx].TrimEnd();
                    if (before.Length > 0)
                    {
                        output.Add(new GameLogEntry(DateTime.Now, GameLogEntry.ParseLevel(before, _isErrorStream), before));
                    }
                }

                var tagEnd = remaining.IndexOf('>', eventIdx);
                if (tagEnd < 0)
                {
                    // Rare malformed/partial opening tag: emit as-is.
                    output.Add(new GameLogEntry(DateTime.Now, GameLogEntry.ParseLevel(remaining, _isErrorStream), remaining));
                    return;
                }

                BeginEvent(remaining[eventIdx..(tagEnd + 1)]);
                remaining = remaining[(tagEnd + 1)..];
                if (remaining.Length == 0) return;
                continue;
            }

            if (_inMessage)
            {
                var endMsgIdx = remaining.IndexOf("</log4j:Message>", StringComparison.OrdinalIgnoreCase);
                if (endMsgIdx >= 0)
                {
                    EmitSectionChunk(remaining[..endMsgIdx], isMessage: true, output);
                    _inMessage = false;
                    remaining = remaining[(endMsgIdx + "</log4j:Message>".Length)..];
                    if (remaining.Length == 0) return;
                    continue;
                }

                EmitSectionChunk(remaining, isMessage: true, output);
                return;
            }

            if (_inThrowable)
            {
                var endThrIdx = remaining.IndexOf("</log4j:Throwable>", StringComparison.OrdinalIgnoreCase);
                if (endThrIdx >= 0)
                {
                    EmitSectionChunk(remaining[..endThrIdx], isMessage: false, output);
                    _inThrowable = false;
                    remaining = remaining[(endThrIdx + "</log4j:Throwable>".Length)..];
                    if (remaining.Length == 0) return;
                    continue;
                }

                EmitSectionChunk(remaining, isMessage: false, output);
                return;
            }

            // Inside <log4j:Event>, waiting for <log4j:Message>, <log4j:Throwable>, or </log4j:Event>.
            var msgIdx = remaining.IndexOf("<log4j:Message>", StringComparison.OrdinalIgnoreCase);
            var thrIdx = remaining.IndexOf("<log4j:Throwable>", StringComparison.OrdinalIgnoreCase);
            var endIdx = remaining.IndexOf("</log4j:Event>", StringComparison.OrdinalIgnoreCase);

            var next = int.MaxValue;
            var kind = 0;
            if (msgIdx >= 0 && msgIdx < next) { next = msgIdx; kind = 1; }
            if (thrIdx >= 0 && thrIdx < next) { next = thrIdx; kind = 2; }
            if (endIdx >= 0 && endIdx < next) { next = endIdx; kind = 3; }

            if (kind == 0) return;

            if (kind == 1)
            {
                _inMessage = true;
                remaining = remaining[(next + "<log4j:Message>".Length)..];
            }
            else if (kind == 2)
            {
                _inThrowable = true;
                remaining = remaining[(next + "<log4j:Throwable>".Length)..];
            }
            else
            {
                _inEvent = false;
                _inMessage = false;
                _inThrowable = false;
                _eventEmittedMessage = false;
                remaining = remaining[(next + "</log4j:Event>".Length)..];
                if (remaining.Length == 0) return;
            }
        }
    }

    private void BeginEvent(string openTag)
    {
        var logger = "";
        var thread = "";
        var levelRaw = "INFO";
        long timestampMs = 0;

        foreach (Match match in AttrRegex.Matches(openTag))
        {
            var value = match.Groups["value"].Value;
            switch (match.Groups["name"].Value.ToLowerInvariant())
            {
                case "logger": logger = value; break;
                case "thread": thread = value; break;
                case "level": levelRaw = value.ToUpperInvariant(); break;
                case "timestamp": long.TryParse(value, out timestampMs); break;
            }
        }

        _eventTimestamp = timestampMs > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(timestampMs).LocalDateTime
            : DateTime.Now;
        _eventLevel = levelRaw switch
        {
            "FATAL" or "ERROR" => GameLogLevel.Error,
            "WARN" or "WARNING" => GameLogLevel.Warn,
            _ => GameLogLevel.Info,
        };

        var shortLogger = ShortenLogger(logger);
        var headerParts = new StringBuilder();
        if (thread.Length > 0) headerParts.Append('[').Append(thread).Append('/').Append(levelRaw).Append("] ");
        else headerParts.Append('[').Append(levelRaw).Append("] ");
        if (shortLogger.Length > 0) headerParts.Append('[').Append(shortLogger).Append("]: ");

        _eventPrefix = headerParts.ToString();
        _eventEmittedMessage = false;
        _inEvent = true;
        _inMessage = false;
        _inThrowable = false;
    }

    private void EmitSectionChunk(string raw, bool isMessage, List<GameLogEntry> output)
    {
        var cleaned = StripCdataMarkers(raw);
        if (!raw.Contains("<![CDATA[", StringComparison.Ordinal) && !raw.Contains("]]>", StringComparison.Ordinal))
        {
            cleaned = WebUtility.HtmlDecode(cleaned);
        }

        // Suppress wrapper-only lines that contain nothing besides whitespace or CDATA closing markers.
        if (cleaned.Trim().Length == 0) return;

        var text = isMessage && !_eventEmittedMessage
            ? _eventPrefix + cleaned.TrimStart()
            : cleaned;
        if (isMessage) _eventEmittedMessage = true;

        output.Add(new GameLogEntry(_eventTimestamp, _eventLevel, text));
    }

    private static string StripCdataMarkers(string text)
    {
        if (!text.Contains("CDATA", StringComparison.Ordinal) && !text.Contains("]]>", StringComparison.Ordinal))
            return text;
        return text
            .Replace("<![CDATA[", "", StringComparison.Ordinal)
            .Replace("]]>", "", StringComparison.Ordinal);
    }

    private static string ShortenLogger(string logger)
    {
        if (string.IsNullOrWhiteSpace(logger)) return "";
        var dot = logger.LastIndexOf('.');
        return dot >= 0 && dot + 1 < logger.Length ? logger[(dot + 1)..] : logger;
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
    private readonly Log4jStreamParser _stdoutParser = new(isErrorStream: false);
    private readonly Log4jStreamParser _stderrParser = new(isErrorStream: true);
    private readonly object _sync = new();
    private readonly TaskCompletionSource<int> _exitSource = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string InstanceId { get; }
    public string LogFilePath { get; }
    public string PlayerName { get; }
    public int ProcessId => _process.Id;
    public bool HasExited => _process.HasExited;
    public int? ExitCode
    {
        get
        {
            try
            {
                return _process.HasExited ? _process.ExitCode : null;
            }
            catch
            {
                return null;
            }
        }
    }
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

        var parsed = new List<GameLogEntry>(1);
        lock (_sync)
        {
            var parser = isErrorStream ? _stderrParser : _stdoutParser;
            parser.Feed(line, parsed);
            foreach (var entry in parsed)
            {
                _entries.Enqueue(entry);
                while (_entries.Count > TailLength) _entries.Dequeue();
            }
        }

        foreach (var entry in parsed)
        {
            try
            {
                _logWriter?.WriteLine(entry.Text);
                _logWriter?.Flush();
            }
            catch (Exception)
            {
            }

            OutputReceived?.Invoke(entry.Text);
            LogEntryReceived?.Invoke(entry);
        }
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
