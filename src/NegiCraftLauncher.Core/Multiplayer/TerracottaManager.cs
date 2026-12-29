using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.Core.Multiplayer;

/// <summary>
/// Locates or downloads an unmodified official release binary of Terracotta (陶瓦联机) on demand
/// into <c>{NclPaths.ToolsDirectory}\terracotta\{version}\</c> (<c>%APPDATA%\NCL\tools\terracotta\0.4.2\</c>).
///
/// <para>Terracotta is licensed under AGPL-3.0 with an explicit exception allowing third-party
/// launchers to interact with an unmodified Terracotta executable via inter-process communication
/// (HTTP API), provided attribution is shown prominently in the launcher UI.</para>
/// </summary>
public static class TerracottaManager
{
    public const string PinnedVersion = "0.4.2";
    public const string ProjectUrl = "https://github.com/burningtnt/Terracotta";

    private const string Sha512X64 =
        "6a98f524d4f00373696517306af8aa50d01d55ce4eadb27e9e4bc2f882707a0b5f20d5d4c33371d1459dcf5bf144ffed9beb414202d9ccf32b11dbbfcf19d650";
    private const string Sha512Arm64 =
        "fc1077247014ac0c712469498bde2ef7f6d881d5fcb7bdd5e11ebe20218fed365be19afdb8d453a79d77b729f866058522b910741767f4df947faa891434b463";

    private static readonly SemaphoreSlim DownloadGate = new(1, 1);
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan IdleReadTimeout = TimeSpan.FromSeconds(25);

    public static string ManagedDirectory =>
        Path.Combine(NclPaths.ToolsDirectory, "terracotta", PinnedVersion);

    private static bool IsArm64 => RuntimeInformation.OSArchitecture == Architecture.Arm64;

    private static string PlatformArchToken => IsArm64 ? "arm64" : "x86_64";

    private static string PlatformOsToken
    {
        get
        {
            if (OperatingSystem.IsWindows()) return "windows";
            if (OperatingSystem.IsMacOS()) return "macos";
            return "linux";
        }
    }

    public static string ArchiveFileName =>
        $"terracotta-{PinnedVersion}-{PlatformOsToken}-{PlatformArchToken}-pkg.tar.gz";

    public static string ExecutableFileName => OperatingSystem.IsWindows()
        ? $"terracotta-{PinnedVersion}-{PlatformOsToken}-{PlatformArchToken}.exe"
        : $"terracotta-{PinnedVersion}-{PlatformOsToken}-{PlatformArchToken}";

    public static string ManagedExecutablePath =>
        Path.Combine(ManagedDirectory, ExecutableFileName);

    public static string[] DownloadCandidates() =>
    [
        // Official Gitee mirror (fast in mainland China)
        $"https://gitee.com/burningtnt/Terracotta/releases/download/v{PinnedVersion}/{ArchiveFileName}",
        // Official HMCL-Terracotta CNB mirror
        $"https://cnb.cool/HMCL-Terracotta/Terracotta/-/releases/download/v{PinnedVersion}/{ArchiveFileName}",
        // Official GitHub Releases fallback
        $"https://github.com/burningtnt/Terracotta/releases/download/v{PinnedVersion}/{ArchiveFileName}",
    ];

    public static string? FindExecutable()
    {
        try
        {
            if (File.Exists(ManagedExecutablePath) && new FileInfo(ManagedExecutablePath).Length > 0)
                return Path.GetFullPath(ManagedExecutablePath);
        }
        catch { }

        return null;
    }

    public static bool IsInstalled => FindExecutable() is not null;

    public static void RemoveInstalled()
    {
        try
        {
            if (Directory.Exists(ManagedDirectory))
                Directory.Delete(ManagedDirectory, recursive: true);
        }
        catch { }
    }

    /// <summary>
    /// Downloads, verifies SHA-512 (on Windows), and extracts the unmodified official Terracotta archive.
    /// Reports progress 0–90 during download and 90–100 during verify/extraction.
    /// </summary>
    public static async Task<string> DownloadAsync(
        IProgress<(double Percent, bool Extracting)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var existing = FindExecutable();
        if (existing is not null) return existing;

        await DownloadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? tempArchive = null;
        string? tempExtractDir = null;
        try
        {
            existing = FindExecutable();
            if (existing is not null) return existing;

            var parentDir = Path.GetDirectoryName(ManagedDirectory)!;
            Directory.CreateDirectory(parentDir);

            Exception? lastError = null;
            foreach (var url in DownloadCandidates())
            {
                cancellationToken.ThrowIfCancellationRequested();
                tempArchive = Path.Combine(parentDir, $"{Guid.NewGuid():N}.partial.tar.gz");
                try
                {
                    await DownloadFileAsync(url, tempArchive, progress, cancellationToken)
                        .ConfigureAwait(false);
                    lastError = null;
                    break;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    TryDeleteFile(tempArchive);
                    tempArchive = null;
                }
            }

            if (tempArchive is null)
                throw lastError ?? new InvalidOperationException("All Terracotta download sources failed.");

            progress?.Report((90, true));
            if (OperatingSystem.IsWindows())
            {
                var expectedHash = IsArm64 ? Sha512Arm64 : Sha512X64;
                await Task.Run(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var fs = File.OpenRead(tempArchive);
                    var actualHash = Convert.ToHexString(SHA512.HashData(fs)).ToLowerInvariant();
                    if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Terracotta archive SHA-512 verification failed.");
                }, cancellationToken).ConfigureAwait(false);
            }

            progress?.Report((94, true));
            tempExtractDir = Path.Combine(parentDir, $"{Guid.NewGuid():N}.extract");
            Directory.CreateDirectory(tempExtractDir);

            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                ExtractTarGz(tempArchive, tempExtractDir, cancellationToken);
            }, cancellationToken).ConfigureAwait(false);

            var extractedExe = Path.Combine(tempExtractDir, ExecutableFileName);
            if (!File.Exists(extractedExe) || new FileInfo(extractedExe).Length == 0)
                throw new InvalidDataException($"Archive does not contain {ExecutableFileName}.");

            Directory.CreateDirectory(ManagedDirectory);
            foreach (var file in Directory.EnumerateFiles(tempExtractDir))
            {
                var dest = Path.Combine(ManagedDirectory, Path.GetFileName(file));
                File.Move(file, dest, overwrite: true);
            }

            if (!OperatingSystem.IsWindows())
            {
                try
                {
                    File.SetUnixFileMode(ManagedExecutablePath,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                        UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
                catch { }
            }

            progress?.Report((100, true));
            return Path.GetFullPath(ManagedExecutablePath);
        }
        finally
        {
            if (tempArchive is not null) TryDeleteFile(tempArchive);
            if (tempExtractDir is not null) TryDeleteDir(tempExtractDir);
            DownloadGate.Release();
        }
    }

    private static void ExtractTarGz(string archivePath, string targetDir, CancellationToken ct)
    {
        var targetFull = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                         + Path.DirectorySeparatorChar;

        using var fs = File.OpenRead(archivePath);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var reader = new TarReader(gz);

        while (reader.GetNextEntry() is { } entry)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.EntryType is not TarEntryType.RegularFile and not TarEntryType.V7RegularFile)
                continue;

            var name = Path.GetFileName(entry.Name);
            if (string.IsNullOrWhiteSpace(name)) continue;

            var destPath = Path.GetFullPath(Path.Combine(targetDir, name));
            if (!destPath.StartsWith(targetFull, StringComparison.OrdinalIgnoreCase))
                continue;

            entry.ExtractToFile(destPath, overwrite: true);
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
                var percent = Math.Clamp(received / (double)totalBytes * 90.0, 0, 90.0);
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

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}
