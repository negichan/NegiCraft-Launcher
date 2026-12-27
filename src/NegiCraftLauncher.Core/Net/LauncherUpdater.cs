using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using NegiCraftLauncher.Core.Localization;

namespace NegiCraftLauncher.Core.Net;

/// <summary>
/// Stages a verified standalone Windows executable and spawns a tiny detached helper script
/// to swap the locked running binary once the current process exits, then relaunch it.
/// </summary>
public static class LauncherUpdater
{
    public static string StagingDirectory => Path.Combine(NclPaths.CacheDirectory, "update");

    public static bool CanSelfUpdate()
    {
        if (!OperatingSystem.IsWindows()) return false;
        var currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe)) return false;
        if (string.Equals(Path.GetFileNameWithoutExtension(currentExe), "dotnet", StringComparison.OrdinalIgnoreCase))
            return false;
        return currentExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    public static string GetDownloadTargetPath(string? assetName)
    {
        var safeName = string.IsNullOrWhiteSpace(assetName) ? "NegiCraftLauncher-update.exe" : Path.GetFileName(assetName);
        return Path.Combine(StagingDirectory, safeName);
    }

    /// <summary>
    /// Launches a detached updater script that waits for the current process to exit,
    /// replaces the executable, restarts the launcher, and removes itself.
    /// </summary>
    public static bool TryScheduleReplaceAndRestart(string downloadedExePath, out string error)
    {
        error = "";
        if (!CanSelfUpdate())
        {
            error = Loc.Current.Get("update.unsupportedEnv");
            return false;
        }
        if (!File.Exists(downloadedExePath) || new FileInfo(downloadedExePath).Length == 0)
        {
            error = Loc.Current.Get("update.missingFile");
            return false;
        }

        var currentExe = Path.GetFullPath(Environment.ProcessPath!);
        var newExe = Path.GetFullPath(downloadedExePath);
        var pid = Environment.ProcessId;
        var workDir = Path.GetDirectoryName(currentExe) ?? AppContext.BaseDirectory;

        // Forward non-debug arguments across restart.
        var args = string.Join(" ", Environment.GetCommandLineArgs()
            .Skip(1)
            .Where(a => !a.Equals("--performance", StringComparison.OrdinalIgnoreCase))
            .Select(QuoteCmdArg));

        var scriptPath = Path.Combine(StagingDirectory, $"apply-update-{Guid.NewGuid():N}.cmd");
        try
        {
            Directory.CreateDirectory(StagingDirectory);
            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("chcp 65001 >nul");
            sb.AppendLine("setlocal enabledelayedexpansion");
            sb.AppendLine($"set \"PID={pid}\"");
            sb.AppendLine($"set \"SRC={newExe}\"");
            sb.AppendLine($"set \"DST={currentExe}\"");
            sb.AppendLine($"set \"DIR={workDir}\"");
            sb.AppendLine("set /a TRIES=0");
            sb.AppendLine(":wait_exit");
            sb.AppendLine("tasklist /FI \"PID eq %PID%\" 2>nul | find \"%PID%\" >nul");
            sb.AppendLine("if %errorlevel%==0 (");
            sb.AppendLine("  set /a TRIES+=1");
            sb.AppendLine("  if !TRIES! GEQ 60 goto end");
            sb.AppendLine("  ping -n 2 127.0.0.1 >nul");
            sb.AppendLine("  goto wait_exit");
            sb.AppendLine(")");
            sb.AppendLine("set /a MOVES=0");
            sb.AppendLine(":try_move");
            sb.AppendLine("copy /Y \"%SRC%\" \"%DST%\" >nul 2>nul");
            sb.AppendLine("if not %errorlevel%==0 (");
            sb.AppendLine("  set /a MOVES+=1");
            sb.AppendLine("  if !MOVES! GEQ 20 goto end");
            sb.AppendLine("  ping -n 2 127.0.0.1 >nul");
            sb.AppendLine("  goto try_move");
            sb.AppendLine(")");
            sb.AppendLine("del /Q \"%SRC%\" >nul 2>nul");
            sb.AppendLine(string.IsNullOrEmpty(args)
                ? "start \"\" /D \"%DIR%\" \"%DST%\""
                : $"start \"\" /D \"%DIR%\" \"%DST%\" {args}");
            sb.AppendLine(":end");
            sb.AppendLine("del \"%~f0\" >nul 2>nul");

            File.WriteAllText(scriptPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{scriptPath}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            return true;
        }
        catch (Exception ex)
        {
            error = string.Format(Loc.Current.Get("update.scriptFailed"), ex.Message);
            try { if (File.Exists(scriptPath)) File.Delete(scriptPath); } catch { }
            return false;
        }
    }

    private static string QuoteCmdArg(string arg) =>
        arg.Contains(' ') || arg.Contains('"') ? $"\"{arg.Replace("\"", "\\\"")}\"" : arg;
}
