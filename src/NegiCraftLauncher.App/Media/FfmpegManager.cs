using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using NegiCraftLauncher.Core;
using NegiCraftLauncher.Core.Localization;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.App.Media;

/// <summary>
/// Locates an existing <c>ffmpeg.exe</c> or downloads a standalone static build on demand
/// into <c>%APPDATA%\NCL\tools\ffmpeg\ffmpeg.exe</c> (keeping the launcher EXE small).
/// </summary>
public static class FfmpegManager
{
    private static readonly SemaphoreSlim DownloadGate = new(1, 1);
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan IdleReadTimeout = TimeSpan.FromSeconds(20);

    private readonly record struct DownloadSource(string Url, bool IsGzip);

    public static string ManagedDirectory => Path.Combine(NclPaths.ToolsDirectory, "ffmpeg");
    public static string ManagedExecutablePath => Path.Combine(ManagedDirectory, "ffmpeg.exe");

    public static string? FindFfmpeg()
    {
        try
        {
            if (File.Exists(ManagedExecutablePath) && new FileInfo(ManagedExecutablePath).Length > 0)
                return Path.GetFullPath(ManagedExecutablePath);
        }
        catch (Exception) { }

        try
        {
            var bundled = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
            if (File.Exists(bundled)) return Path.GetFullPath(bundled);
        }
        catch (Exception) { }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        var directories = (pathEnv ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in directories)
        {
            var dir = raw.Trim().Trim('"');
            if (dir.Length == 0) continue;
            try
            {
                var candidate = Path.Combine(dir, "ffmpeg.exe");
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            catch (Exception) { }
        }
        return null;
    }

    private static DownloadSource[] DownloadCandidates()
    {
        // Primary: npmmirror CDN single gzipped binary (~28 MB vs ~114 MB zip, fast worldwide and in China).
        const string npmMirrorX64 = "https://cdn.npmmirror.com/binaries/ffmpeg-static/b6.1.1/ffmpeg-win32-x64.gz";
        const string gyanEssentials = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";
        const string btbnWin64 = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip";
        const string btbnArm64 = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-winarm64-gpl.zip";

        if (RuntimeInformation.OSArchitecture == Architecture.Arm64)
        {
            return
            [
                new(btbnArm64, IsGzip: false),
                new(npmMirrorX64, IsGzip: true),
                new(gyanEssentials, IsGzip: false),
                new(btbnWin64, IsGzip: false),
            ];
        }
        return
        [
            new(npmMirrorX64, IsGzip: true),
            new(gyanEssentials, IsGzip: false),
            new(btbnWin64, IsGzip: false),
        ];
    }

    /// <summary>
    /// Downloads and extracts only <c>ffmpeg.exe</c> into <see cref="ManagedExecutablePath"/>.
    /// Reports progress 0–95 during download and 95–100 during extraction.
    /// </summary>
    public static async Task<string> DownloadAsync(
        IProgress<(double Percent, bool Extracting)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var existing = FindFfmpeg();
        if (existing is not null) return existing;

        await DownloadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? tempArchive = null;
        string? tempExe = null;
        try
        {
            existing = FindFfmpeg();
            if (existing is not null) return existing;

            Directory.CreateDirectory(ManagedDirectory);
            tempExe = Path.Combine(ManagedDirectory, $"{Guid.NewGuid():N}.partial.exe");

            Exception? lastError = null;
            DownloadSource? chosen = null;
            foreach (var source in DownloadCandidates())
            {
                cancellationToken.ThrowIfCancellationRequested();
                tempArchive = Path.Combine(ManagedDirectory,
                    $"{Guid.NewGuid():N}.partial.{(source.IsGzip ? "gz" : "zip")}");
                try
                {
                    await DownloadFileAsync(source.Url, tempArchive, progress, cancellationToken)
                        .ConfigureAwait(false);
                    chosen = source;
                    break;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    TryDelete(tempArchive);
                    tempArchive = null;
                }
            }

            if (chosen is null || tempArchive is null)
                throw lastError ?? new InvalidOperationException(Loc.Current.Get("video.ffmpegSourcesFailed"));

            progress?.Report((95, true));
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (chosen.Value.IsGzip)
                    ExtractGzip(tempArchive, tempExe, cancellationToken);
                else
                    ExtractFromZip(tempArchive, tempExe, cancellationToken);
            }, cancellationToken).ConfigureAwait(false);

            File.Move(tempExe, ManagedExecutablePath, overwrite: true);
            tempExe = null;
            progress?.Report((100, true));
            return Path.GetFullPath(ManagedExecutablePath);
        }
        finally
        {
            if (tempArchive is not null) TryDelete(tempArchive);
            if (tempExe is not null) TryDelete(tempExe);
            DownloadGate.Release();
        }
    }

    private static void ExtractGzip(string gzPath, string exePath, CancellationToken ct)
    {
        using var input = File.OpenRead(gzPath);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new FileStream(exePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, false);
        CopyWithCancel(gzip, output, ct);
    }

    private static void ExtractFromZip(string zipPath, string exePath, CancellationToken ct)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var entry = archive.Entries.FirstOrDefault(e =>
            e.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase) && e.Length > 0)
            ?? throw new InvalidDataException(Loc.Current.Get("video.ffmpegArchiveInvalid"));
        using var input = entry.Open();
        using var output = new FileStream(exePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, false);
        CopyWithCancel(input, output, ct);
    }

    private static void CopyWithCancel(Stream input, Stream output, CancellationToken ct)
    {
        var buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            output.Write(buffer, 0, read);
        }
    }

    private static async Task DownloadFileAsync(
        string url,
        string destination,
        IProgress<(double Percent, bool Extracting)>? progress,
        CancellationToken cancellationToken)
    {
        using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        headerCts.CancelAfter(HeaderTimeout);

        using var response = await NclHttp.Shared
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, headerCts.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? -1L;
        await using var input = await response.Content.ReadAsStreamAsync(headerCts.Token).ConfigureAwait(false);
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

        var buffer = new byte[81920];
        long received = 0;
        var lastPercent = -1.0;
        while (true)
        {
            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            readCts.CancelAfter(IdleReadTimeout);
            var read = await input.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
            if (read <= 0) break;

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            received += read;
            if (totalBytes > 0)
            {
                var percent = Math.Clamp(received / (double)totalBytes * 95.0, 0, 95.0);
                if (percent - lastPercent >= 0.5)
                {
                    lastPercent = percent;
                    progress?.Report((percent, false));
                }
            }
        }

        if (totalBytes > 0 && received < totalBytes)
            throw new IOException($"Incomplete download ({received}/{totalBytes} bytes).");
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
