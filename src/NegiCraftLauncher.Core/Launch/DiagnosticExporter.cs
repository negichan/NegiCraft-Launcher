using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Instances;

namespace NegiCraftLauncher.Core.Launch;

public sealed record DiagnosticExportResult(string ZipPath, int EntryCount, long SizeBytes);

/// <summary>
/// Exports a privacy-safe diagnostic archive (.zip) for bug reports and troubleshooting.
/// Automatically redacts tokens, passwords, bearer credentials, emails, and user home folder names.
/// </summary>
public static partial class DiagnosticExporter
{
    private const int MaxLauncherLogBytes = 256 * 1024;
    private const int MaxCrashReportBytes = 512 * 1024;

    public static Task<DiagnosticExportResult> ExportAsync(
        string targetZipPath,
        Instance? instance = null,
        string? gameDirectory = null,
        GameSession? session = null,
        IReadOnlyList<string>? logLines = null,
        CrashDiagnosis? diagnosis = null,
        string? launcherVersion = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(targetZipPath))
            throw new ArgumentException("导出路径不能为空。", nameof(targetZipPath));

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var fullTarget = Path.GetFullPath(targetZipPath);
            var tempPath = fullTarget + ".part";
            Directory.CreateDirectory(Path.GetDirectoryName(fullTarget)!);

            var entryCount = 0;
            try
            {
                using (var zip = ZipFile.Open(tempPath, ZipArchiveMode.Create))
                {
                    var summary = BuildSummary(instance, gameDirectory, session, diagnosis, launcherVersion);
                    WriteEntry(zip, "summary.txt", Redact(summary));
                    entryCount++;

                    var lines = logLines ?? session?.Tail;
                    if (lines is { Count: > 0 })
                    {
                        WriteEntry(zip, "game-session.log", Redact(string.Join(Environment.NewLine, lines)));
                        entryCount++;
                    }
                    else if (session is not null && File.Exists(session.LogFilePath))
                    {
                        var tail = ReadTailText(session.LogFilePath, MaxCrashReportBytes);
                        if (!string.IsNullOrEmpty(tail))
                        {
                            WriteEntry(zip, "game-session.log", Redact(tail));
                            entryCount++;
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(gameDirectory))
                    {
                        var crashDir = Path.Combine(gameDirectory, "crash-reports");
                        if (Directory.Exists(crashDir))
                        {
                            var latestCrash = Directory.EnumerateFiles(crashDir, "crash-*.txt")
                                .Select(p => new FileInfo(p))
                                .OrderByDescending(f => f.LastWriteTimeUtc)
                                .FirstOrDefault();
                            if (latestCrash is not null)
                            {
                                var content = ReadTailText(latestCrash.FullName, MaxCrashReportBytes);
                                WriteEntry(zip, latestCrash.Name, Redact(content));
                                entryCount++;
                            }
                        }

                        var modsDir = Path.Combine(gameDirectory, "mods");
                        if (Directory.Exists(modsDir))
                        {
                            var mods = Directory.EnumerateFiles(modsDir)
                                .Select(Path.GetFileName)
                                .Where(n => n is not null && (n.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                                                              n.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase)))
                                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                                .ToList();
                            if (mods.Count > 0)
                            {
                                WriteEntry(zip, "mods.txt", Redact(string.Join(Environment.NewLine, mods)));
                                entryCount++;
                            }
                        }
                    }

                    var launcherCrashLog = Path.Combine(NclPaths.AppDataRoot, "crash.log");
                    if (File.Exists(launcherCrashLog))
                    {
                        var tail = ReadTailText(launcherCrashLog, MaxLauncherLogBytes);
                        if (!string.IsNullOrWhiteSpace(tail))
                        {
                            WriteEntry(zip, "launcher-crash.log", Redact(tail));
                            entryCount++;
                        }
                    }
                }

                File.Move(tempPath, fullTarget, overwrite: true);
                var size = new FileInfo(fullTarget).Length;
                return new DiagnosticExportResult(fullTarget, entryCount, size);
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }
        }, ct);
    }

    public static string Redact(string? input)
    {
        if (string.IsNullOrEmpty(input)) return "";

        var text = input;

        // CLI secrets: --accessToken <val>, --clientId <val>, --xuid <val>
        text = CliSecretPattern().Replace(text, "$1[REDACTED]");

        // JSON / key=value secrets
        text = JsonSecretPattern().Replace(text, "$1[REDACTED]$3");
        text = QuerySecretPattern().Replace(text, "$1[REDACTED]");

        // Bearer tokens & JWTs
        text = BearerPattern().Replace(text, "Bearer [REDACTED]");
        text = JwtPattern().Replace(text, "[REDACTED_JWT]");

        // Emails
        text = EmailPattern().Replace(text, "[REDACTED_EMAIL]");

        // Windows / Unix home folder usernames
        text = WindowsUserPathPattern().Replace(text, @"$1[USER]");
        text = UnixUserPathPattern().Replace(text, "$1[USER]");

        return text;
    }

    private static string BuildSummary(
        Instance? instance,
        string? gameDirectory,
        GameSession? session,
        CrashDiagnosis? diagnosis,
        string? launcherVersion)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== NegiCraft Launcher Diagnostic Report ===");
        sb.AppendLine($"Generated (UTC): {DateTime.UtcNow:O}");
        sb.AppendLine($"Launcher Version: {launcherVersion ?? "unknown"}");
        sb.AppendLine($"OS: {RuntimeInformation.OSDescription}");
        sb.AppendLine($"Architecture: {RuntimeInformation.OSArchitecture} / Process: {RuntimeInformation.ProcessArchitecture}");
        sb.AppendLine($".NET Runtime: {RuntimeInformation.FrameworkDescription}");

        try
        {
            var mem = Java.SystemMemory.Read();
            sb.AppendLine($"System Memory: {mem.TotalMb} MB total, {mem.AvailableMb} MB available");
        }
        catch { }

        if (instance is not null)
        {
            sb.AppendLine();
            sb.AppendLine("--- Instance ---");
            sb.AppendLine($"Name: {instance.DisplayName}");
            sb.AppendLine($"Id: {instance.Id}");
            sb.AppendLine($"Minecraft Version: {instance.VersionId}");
            sb.AppendLine($"Loader: {instance.Loader}");
            sb.AppendLine($"Isolated: {instance.Isolated}");
            sb.AppendLine($"MaxMemoryMb: {instance.MaxMemoryMb?.ToString() ?? "global"}");
            sb.AppendLine($"GcStrategy: {instance.GcStrategy}");
        }

        if (!string.IsNullOrWhiteSpace(gameDirectory))
        {
            sb.AppendLine($"Game Directory: {gameDirectory}");
        }

        if (session is not null)
        {
            sb.AppendLine();
            sb.AppendLine("--- Session ---");
            sb.AppendLine($"Started At: {session.StartedAt:O}");
            sb.AppendLine($"Exited: {session.HasExited}");
        }

        if (diagnosis is not null)
        {
            sb.AppendLine();
            sb.AppendLine("--- Crash Diagnosis ---");
            sb.AppendLine($"Rule: {diagnosis.RuleId}");
            sb.AppendLine($"Category: {diagnosis.Category}");
            sb.AppendLine($"Summary: {diagnosis.Summary}");
            sb.AppendLine($"Suggestion: {diagnosis.Suggestion}");
            if (!string.IsNullOrWhiteSpace(diagnosis.MissingDependency))
                sb.AppendLine($"Missing Dependency: {diagnosis.MissingDependency}");
            if (diagnosis.SuspectMods.Count > 0)
                sb.AppendLine($"Suspect Mods: {string.Join(", ", diagnosis.SuspectMods)}");
            if (diagnosis.KeyLines.Count > 0)
            {
                sb.AppendLine("Key Lines:");
                foreach (var line in diagnosis.KeyLines)
                    sb.AppendLine("  " + line);
            }
        }

        return sb.ToString();
    }

    private static void WriteEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private static string ReadTailText(string path, int maxBytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stream.Length > maxBytes)
        {
            stream.Seek(-maxBytes, SeekOrigin.End);
        }

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    [GeneratedRegex(@"(--(?:accessToken|clientId|xuid|auth_access_token|session)\s+)([^\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex CliSecretPattern();

    [GeneratedRegex(@"([""']?(?:accessToken|refreshToken|clientToken|access_token|refresh_token|id_token|password|apiKey|api_key)[""']?\s*[:=]\s*[""']?)([^""'\s,&}\]]+)([""']?)", RegexOptions.IgnoreCase)]
    private static partial Regex JsonSecretPattern();

    [GeneratedRegex(@"([?&](?:access_token|token|key|code|sig)=)([^&\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex QuerySecretPattern();

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase)]
    private static partial Regex BearerPattern();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\b")]
    private static partial Regex JwtPattern();

    [GeneratedRegex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b")]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"([A-Za-z]:\\Users\\)([^\\/\r\n""' ]+)", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsUserPathPattern();

    [GeneratedRegex(@"(/(?:home|Users)/)([^/\r\n""' ]+)")]
    private static partial Regex UnixUserPathPattern();
}
