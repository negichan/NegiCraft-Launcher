using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NegiCraftLauncher.Core;

namespace NegiCraftLauncher.App.Media;

public sealed record VideoStreamInfo(uint Width, uint Height, double FrameRate, bool HasAudio, double DurationSeconds);

/// <summary>
/// Builds bounded playback copies with ffmpeg (when present); originals are never modified.
/// 不打包 ffmpeg：只探测本机 PATH / 程序目录里已有的 ffmpeg.exe。
/// 没有 ffmpeg 时省资源 / 清晰档回退为直放原视频（与 original 档一致）。
/// </summary>
public sealed class BackgroundVideoCache
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly string _directory;

    public BackgroundVideoCache(string? directory = null) =>
        _directory = directory ?? Path.Combine(NclPaths.CacheDirectory, "background-video");

    public static string? FindFfmpeg()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        var directories = (pathEnv ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in directories.Append(AppContext.BaseDirectory))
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

    /// <summary>Reads stream metadata via ffmpeg's input banner (no ffprobe dependency).</summary>
    public static async Task<VideoStreamInfo> ProbeAsync(string source, CancellationToken cancellationToken = default)
    {
        var ffmpeg = FindFfmpeg() ?? throw new InvalidOperationException("未检测到 ffmpeg。");
        var psi = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(Path.GetFullPath(source));

        using var process = new Process { StartInfo = psi };
        process.Start();
        using var registration = cancellationToken.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });
        // 无输出参数时 ffmpeg 打印完输入信息即退出；stdout 同时消费避免管道缓冲问题。
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        return ParseProbe(stderrTask.Result);
    }

    private static VideoStreamInfo ParseProbe(string banner)
    {
        string? videoLine = null;
        var hasAudio = false;
        foreach (var line in banner.Split('\n'))
        {
            if (!line.Contains("Stream", StringComparison.Ordinal)) continue;
            if (videoLine is null && line.Contains("Video:", StringComparison.Ordinal)) videoLine = line;
            if (line.Contains("Audio:", StringComparison.Ordinal)) hasAudio = true;
        }
        if (videoLine is null)
            throw new InvalidDataException("文件中没有可用的视频画面。");

        var sizeMatch = Regex.Match(videoLine, @"\b(\d{2,5})x(\d{2,5})\b");
        if (!sizeMatch.Success)
            throw new InvalidDataException("无法读取视频分辨率。");
        var width = uint.Parse(sizeMatch.Groups[1].Value, CultureInfo.InvariantCulture);
        var height = uint.Parse(sizeMatch.Groups[2].Value, CultureInfo.InvariantCulture);

        double fps = 0;
        var fpsMatch = Regex.Match(videoLine, @"([\d.]+)\s*fps");
        if (!fpsMatch.Success) fpsMatch = Regex.Match(videoLine, @"([\d.]+)\s*tbr");
        if (fpsMatch.Success) double.TryParse(fpsMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out fps);

        // 手机竖拍常带 90° 旋转元数据，ffmpeg 解码时会先旋转再缩放，宽高要按旋转后算。
        var rotateMatch = Regex.Match(banner, @"rotate\s*:\s*(-?\d+)");
        double rotation = 0;
        if (rotateMatch.Success)
            double.TryParse(rotateMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out rotation);
        else
        {
            var matrixMatch = Regex.Match(banner, @"rotation of\s+(-?[\d.]+)\s+degrees");
            if (matrixMatch.Success)
                double.TryParse(matrixMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out rotation);
        }
        if (Math.Abs(Math.Abs(rotation % 180) - 90) < 1) (width, height) = (height, width);

        double duration = 0;
        var durationMatch = Regex.Match(banner, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
        if (durationMatch.Success)
        {
            var hours = double.Parse(durationMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            var minutes = double.Parse(durationMatch.Groups[2].Value, CultureInfo.InvariantCulture);
            var seconds = double.Parse(durationMatch.Groups[3].Value, CultureInfo.InvariantCulture);
            duration = hours * 3600 + minutes * 60 + seconds;
        }

        return new VideoStreamInfo(width, height, fps > 0 ? fps : 30, hasAudio, duration);
    }

    public string CachePath(string source, string quality)
    {
        var file = new FileInfo(source);
        var identity = $"{file.Length}:{file.LastWriteTimeUtc.Ticks}:{quality}:v1";
        return Path.Combine(_directory, $"{SourceKey(source)}-{Hash(identity)}.mp4");
    }

    public Task<string> PrepareAsync(string source, string quality, IProgress<double>? progress,
        CancellationToken cancellationToken) => Task.Run(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (quality == "original") return source;

        var ffmpeg = FindFfmpeg();
        if (ffmpeg is null) return source; // 本机无 ffmpeg：回退直放原视频，不伪报压缩档位。

        var destination = CachePath(source, quality);
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? temporary = null;
        try
        {
            if (File.Exists(destination) && new FileInfo(destination).Length > 0)
            {
                File.SetLastWriteTimeUtc(destination, DateTime.UtcNow);
                return destination;
            }

            var info = await ProbeAsync(source, cancellationToken).ConfigureAwait(false);
            var limit = quality == "clear" ? 1920.0 : 1280.0;
            var scale = Math.Min(1, limit / Math.Max(info.Width, info.Height));
            var width = Math.Max(2, (uint)(info.Width * scale) / 2 * 2);
            var height = Math.Max(2, (uint)(info.Height * scale) / 2 * 2);
            var bitrate = quality == "clear" ? "5000k" : "2500k";
            var fps = info.FrameRate > 0 && info.FrameRate <= 30
                ? info.FrameRate.ToString("0.###", CultureInfo.InvariantCulture) : "30";

            Directory.CreateDirectory(_directory);
            temporary = Path.Combine(_directory, $"{Guid.NewGuid():N}.partial.mp4");
            var psi = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            };
            foreach (var arg in new[]
            {
                "-y", "-hide_banner", "-i", Path.GetFullPath(source),
                "-map", "0:v:0", "-map", "0:a:0?",
                "-vf", $"scale={width}:{height}", "-r", fps,
                "-c:v", "libx264", "-preset", "veryfast", "-pix_fmt", "yuv420p", "-b:v", bitrate,
            })
                psi.ArgumentList.Add(arg);
            foreach (var arg in info.HasAudio
                         ? new[] { "-c:a", "aac", "-b:a", "128k" }
                         : new[] { "-an" })
                psi.ArgumentList.Add(arg);
            psi.ArgumentList.Add("-movflags");
            psi.ArgumentList.Add("+faststart");
            psi.ArgumentList.Add("-progress");
            psi.ArgumentList.Add("pipe:1");
            psi.ArgumentList.Add("-nostats");
            psi.ArgumentList.Add(temporary);

            using (var process = new Process { StartInfo = psi })
            {
                process.Start();
                using var registration = cancellationToken.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                });
                var stderrTask = process.StandardError.ReadToEndAsync();
                try
                {
                    string? line;
                    var lastReported = -1.0;
                    while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) is not null)
                    {
                        if (!line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                            !line.StartsWith("out_time_ms=", StringComparison.Ordinal)) continue;
                        var sep = line.IndexOf('=');
                        if (sep < 0 || !long.TryParse(line[(sep + 1)..], out var microseconds) || info.DurationSeconds <= 0)
                            continue;
                        var percent = Math.Clamp(microseconds / 1_000_000.0 / info.DurationSeconds * 100.0, 0, 99.5);
                        if (percent - lastReported >= 0.5)
                        {
                            lastReported = percent;
                            progress?.Report(percent);
                        }
                    }
                    await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                    var stderr = await stderrTask.ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (process.ExitCode != 0)
                        throw new InvalidOperationException($"ffmpeg 优化失败：{Tail(stderr)}");
                    progress?.Report(100);
                }
                catch
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                    try { process.WaitForExit(5000); } catch { }
                    throw;
                }
            }

            File.Move(temporary, destination, overwrite: true);
            temporary = null;
            Trim(destination);
            return destination;
        }
        finally
        {
            if (temporary is not null)
            {
                for (var attempt = 0; attempt < 20 && File.Exists(temporary); attempt++)
                {
                    TryDelete(temporary);
                    if (File.Exists(temporary)) await Task.Delay(100).ConfigureAwait(false);
                }
            }
            Gate.Release();
        }
    }, cancellationToken);

    private static string Tail(string stderr)
    {
        var lines = stderr.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(3).ToArray();
        return string.Join(" | ", lines);
    }

    public async Task RemoveAsync(string source)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!Directory.Exists(_directory)) return;
            foreach (var path in Directory.EnumerateFiles(_directory, $"{SourceKey(source)}-*.mp4"))
                TryDelete(path);
        }
        finally { Gate.Release(); }
    }

    private void Trim(string keep)
    {
        const long budget = 256L * 1024 * 1024;
        var files = new DirectoryInfo(_directory).GetFiles("*.mp4")
            .Where(f => !f.Name.EndsWith(".partial.mp4", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTimeUtc).ToArray();
        long bytes = 0;
        foreach (var file in files)
        {
            bytes += file.Length;
            if (bytes > budget && !file.FullName.Equals(keep, StringComparison.OrdinalIgnoreCase))
                TryDelete(file.FullName);
        }
    }

    private static string SourceKey(string source) => Hash(Path.GetFullPath(source).ToUpperInvariant());
    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..24];

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
