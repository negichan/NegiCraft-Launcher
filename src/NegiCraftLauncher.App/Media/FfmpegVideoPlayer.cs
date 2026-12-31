using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NegiCraftLauncher.App.Media;

/// <summary>
/// External <c>ffmpeg.exe</c> rawvideo pipe decoder feeding a <see cref="WriteableBitmap"/>
/// (+ lazy audio-only pipe into <see cref="WaveOutPlayer"/> when unmuted).
/// Works even on Windows N/KN or stripped builds that lack both WMP Legacy and Media Foundation.
/// </summary>
internal sealed unsafe class FfmpegVideoPlayer : IDisposable
{
    private readonly string _path;
    private readonly string _ffmpeg;
    private readonly Dispatcher _dispatcher;
    private readonly CancellationTokenSource _cts = new();
    private readonly ManualResetEventSlim _resumeSignal = new(true);
    private readonly AutoResetEvent _seekWake = new(false);
    private readonly object _frameSync = new();
    private readonly object _seekSync = new();

    private Thread? _videoThread;
    private Thread? _audioThread;
    private Process? _videoProcess;
    private Process? _audioProcess;
    private WriteableBitmap? _bitmap;
    private byte[]? _staging;
    private int _width;
    private int _height;
    private double _fps = 30;
    private double _duration;
    private int _framePending;
    private volatile bool _hasAudio;
    private volatile int _volume;
    private volatile bool _active = true;
    private double _positionSeconds;
    private bool _hasPendingSeek;
    private double _seekTargetSeconds;
    private int _seekVersion;
    private volatile bool _disposed;

    public WriteableBitmap? Bitmap => _bitmap;
    public int NaturalWidth => _width;
    public int NaturalHeight => _height;
    public bool HasAudio => _hasAudio;
    public TimeSpan Position => TimeSpan.FromSeconds(Volatile.Read(ref _positionSeconds));
    public TimeSpan Duration => TimeSpan.FromSeconds(Math.Max(0, Volatile.Read(ref _duration)));

    private bool HasPendingSeek
    {
        get { lock (_seekSync) return _hasPendingSeek; }
    }

    public int Volume
    {
        get => _volume;
        set => _volume = Math.Clamp(value, 0, 100);
    }

    public event Action<WriteableBitmap, int, int>? Opened;
    public event Action<string>? Failed;

    public FfmpegVideoPlayer(string path, string ffmpeg, Dispatcher dispatcher, int volume)
    {
        _path = path;
        _ffmpeg = ffmpeg;
        _dispatcher = dispatcher;
        _volume = Math.Clamp(volume, 0, 100);
    }

    public void Start()
    {
        if (_disposed || _videoThread is not null) return;
        _videoThread = new Thread(VideoLoop)
        {
            IsBackground = true,
            Name = "NCL-FFmpeg-Video",
        };
        _videoThread.Start();
    }

    public void SetActive(bool active)
    {
        _active = active;
        if (active) _resumeSignal.Set();
        else _resumeSignal.Reset();
    }

    /// <summary>Pipe decoding cannot rewind cheaply: restart both ffmpeg processes from the target offset.
    /// Killing the process handles breaks any blocking pipe read on the worker threads.</summary>
    public void Seek(TimeSpan position)
    {
        if (_disposed) return;
        var target = Math.Max(0, position.TotalSeconds);
        lock (_seekSync)
        {
            _hasPendingSeek = true;
            _seekTargetSeconds = target;
            _seekVersion++;
        }
        Volatile.Write(ref _positionSeconds, target);
        _seekWake.Set();
        KillProcess(ref _videoProcess);
        KillProcess(ref _audioProcess);
    }

    private void VideoLoop()
    {
        try
        {
            var ct = _cts.Token;
            var info = BackgroundVideoCache.ProbeAsync(_path, ct).GetAwaiter().GetResult();
            // Cap pipe decode resolution to 1920px longest edge and 30fps so memory bandwidth stays modest.
            var scale = Math.Min(1.0, 1920.0 / Math.Max(info.Width, info.Height));
            var width = (int)Math.Max(2, (uint)(info.Width * scale) / 2 * 2);
            var height = (int)Math.Max(2, (uint)(info.Height * scale) / 2 * 2);
            var fps = info.FrameRate > 0.1 && info.FrameRate <= 30 ? info.FrameRate : 30.0;

            _width = width;
            _height = height;
            _fps = fps;
            _hasAudio = info.HasAudio;
            _duration = info.DurationSeconds;

            var frameBytes = width * height * 4;
            var readBuf = new byte[frameBytes];
            _staging = new byte[frameBytes];

            var created = false;
            _dispatcher.Invoke(() =>
            {
                if (_disposed || ct.IsCancellationRequested) return;
                _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
                created = true;
                Opened?.Invoke(_bitmap, width, height);
            });
            if (!created) return;

            if (_hasAudio)
            {
                _audioThread = new Thread(AudioLoop)
                {
                    IsBackground = true,
                    Name = "NCL-FFmpeg-Audio",
                };
                _audioThread.Start();
            }

            var watch = Stopwatch.StartNew();
            var frameIntervalMs = 1000.0 / fps;
            var firstFrameShown = false;

            // Outer loop runs once per spawned ffmpeg process; a seek request respawns it with -ss.
            while (!ct.IsCancellationRequested)
            {
                double startSeconds;
                lock (_seekSync)
                {
                    startSeconds = _hasPendingSeek ? _seekTargetSeconds : 0;
                    _hasPendingSeek = false;
                }

                var psi = new ProcessStartInfo(_ffmpeg)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                psi.ArgumentList.Add("-hide_banner");
                psi.ArgumentList.Add("-loglevel");
                psi.ArgumentList.Add("error");
                psi.ArgumentList.Add("-stream_loop");
                psi.ArgumentList.Add("-1");
                if (startSeconds > 0.01)
                {
                    psi.ArgumentList.Add("-ss");
                    psi.ArgumentList.Add(startSeconds.ToString("0.###", CultureInfo.InvariantCulture));
                }
                foreach (var arg in new[]
                {
                    "-i", Path.GetFullPath(_path),
                    "-map", "0:v:0",
                    "-vf", $"scale={width}:{height}",
                    "-r", fps.ToString("0.###", CultureInfo.InvariantCulture),
                    "-f", "rawvideo", "-pix_fmt", "bgr0",
                    "pipe:1",
                })
                    psi.ArgumentList.Add(arg);

                var process = new Process { StartInfo = psi };
                var restartForSeek = false;
                try
                {
                    _videoProcess = process;
                    process.Start();
                    var stderrTask = process.StandardError.ReadToEndAsync();
                    var stdout = process.StandardOutput.BaseStream;
                    var frameIndex = 0L;
                    var totalFrames = 0L;
                    var baseWatchMs = 0.0;
                    var hasAnchor = false;
                    var framesShownInRun = 0;

                    while (!ct.IsCancellationRequested)
                    {
                        if (HasPendingSeek)
                        {
                            restartForSeek = true;
                            break;
                        }

                        if (!_active && firstFrameShown && framesShownInRun > 0)
                        {
                            var wake = WaitHandle.WaitAny(new WaitHandle[] { _resumeSignal.WaitHandle, _seekWake });
                            if (ct.IsCancellationRequested) break;
                            if (wake == 0)
                            {
                                hasAnchor = false;
                                continue;
                            }
                            // Seek while paused: drop this process and restart at the target to draw one frame.
                            restartForSeek = true;
                            break;
                        }

                        if (!ReadExact(stdout, readBuf, ct))
                        {
                            if (HasPendingSeek)
                            {
                                restartForSeek = true;
                                break;
                            }
                            if (!firstFrameShown && !ct.IsCancellationRequested)
                            {
                                var err = stderrTask.IsCompleted ? stderrTask.Result.Trim() : "";
                                RaiseFailed(string.IsNullOrEmpty(err) ? "ffmpeg exited without output." : err);
                            }
                            break;
                        }

                        frameIndex++;
                        totalFrames++;
                        var pos = startSeconds + totalFrames / fps;
                        if (_duration > 0) pos %= _duration;
                        Volatile.Write(ref _positionSeconds, pos);

                        if (!hasAnchor)
                        {
                            hasAnchor = true;
                            baseWatchMs = watch.Elapsed.TotalMilliseconds;
                            frameIndex = 0;
                        }
                        else
                        {
                            var targetMs = baseWatchMs + frameIndex * frameIntervalMs;
                            var waitMs = targetMs - watch.Elapsed.TotalMilliseconds;
                            if (waitMs > 1.5 && waitMs < 5000)
                            {
                                while (waitMs > 1.5 && !ct.IsCancellationRequested && _active && !HasPendingSeek)
                                {
                                    var slice = (int)Math.Min(waitMs, 15);
                                    if (slice > 0) ct.WaitHandle.WaitOne(slice);
                                    waitMs = targetMs - watch.Elapsed.TotalMilliseconds;
                                }
                                if (ct.IsCancellationRequested) break;
                                if (HasPendingSeek)
                                {
                                    restartForSeek = true;
                                    break;
                                }
                                if (!_active)
                                {
                                    hasAnchor = false;
                                    continue;
                                }
                            }
                            else if (waitMs < -frameIntervalMs * 4)
                            {
                                baseWatchMs = watch.Elapsed.TotalMilliseconds;
                                frameIndex = 0;
                            }
                        }

                        lock (_frameSync)
                        {
                            Buffer.BlockCopy(readBuf, 0, _staging, 0, frameBytes);
                        }
                        firstFrameShown = true;
                        framesShownInRun++;
                        ScheduleBitmapUpload(width, height);
                    }
                }
                finally
                {
                    KillProcess(ref _videoProcess);
                }

                if (!restartForSeek) break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_disposed && !_cts.IsCancellationRequested)
                RaiseFailed(ex.Message);
        }
        finally
        {
            KillProcess(ref _videoProcess);
        }
    }

    private void AudioLoop()
    {
        var ct = _cts.Token;
        WaveOutPlayer? waveOut = null;
        var chunk = new byte[16384];
        try
        {
            var lastSeekVersion = Volatile.Read(ref _seekVersion);
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (!_active || _volume <= 0)
                    {
                        lastSeekVersion = Volatile.Read(ref _seekVersion);
                        KillProcess(ref _audioProcess);
                        waveOut?.Reset();
                        waveOut?.SetPaused(true);
                        ct.WaitHandle.WaitOne(40);
                        continue;
                    }

                    var seekVersion = Volatile.Read(ref _seekVersion);
                    if (seekVersion != lastSeekVersion)
                    {
                        lastSeekVersion = seekVersion;
                        KillProcess(ref _audioProcess);
                        waveOut?.Reset();
                    }

                    var proc = _audioProcess;
                    if (proc is null || proc.HasExited)
                    {
                        KillProcess(ref _audioProcess);
                        if (waveOut is null)
                        {
                            try { waveOut = new WaveOutPlayer(48000, 2); }
                            catch { return; }
                        }
                        waveOut.SetPaused(false);
                        var startSeconds = Math.Max(0, Volatile.Read(ref _positionSeconds));
                        var psi = new ProcessStartInfo(_ffmpeg)
                        {
                            UseShellExecute = false,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                            CreateNoWindow = true,
                        };
                        foreach (var arg in new[]
                        {
                            "-hide_banner", "-loglevel", "error",
                            "-stream_loop", "-1",
                            "-ss", startSeconds.ToString("0.###", CultureInfo.InvariantCulture),
                            "-i", Path.GetFullPath(_path),
                            "-map", "0:a:0", "-vn",
                            "-f", "s16le", "-ac", "2", "-ar", "48000",
                            "pipe:1",
                        })
                            psi.ArgumentList.Add(arg);

                        var newProc = new Process { StartInfo = psi };
                        newProc.Start();
                        _ = newProc.StandardError.ReadToEndAsync();
                        _audioProcess = newProc;
                        proc = newProc;
                    }

                    var stream = proc.StandardOutput.BaseStream;
                    var filled = 0;
                    while (filled < chunk.Length && !ct.IsCancellationRequested && _active && _volume > 0 &&
                           Volatile.Read(ref _seekVersion) == lastSeekVersion)
                    {
                        int n;
                        try { n = stream.Read(chunk, filled, chunk.Length - filled); }
                        catch { break; } // process killed for seek/dispose
                        if (n <= 0) break;
                        filled += n;
                    }
                    if (ct.IsCancellationRequested) break;
                    if (Volatile.Read(ref _seekVersion) != lastSeekVersion || !_active || _volume <= 0)
                        continue; // discard stale-position chunk; next pass restarts at the new position

                    if (filled > 0)
                    {
                        filled &= ~3; // Keep 16-bit stereo frame alignment.
                        if (filled > 0)
                        {
                            waveOut!.Volume = _volume;
                            waveOut.Write(chunk.AsSpan(0, filled), ct);
                        }
                    }
                    else
                    {
                        KillProcess(ref _audioProcess);
                        ct.WaitHandle.WaitOne(50);
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception)
                {
                    if (ct.IsCancellationRequested) break;
                    // Seek raced with process teardown: drop stale process and retry on next pass.
                    KillProcess(ref _audioProcess);
                    ct.WaitHandle.WaitOne(30);
                }
            }
        }
        catch { }
        finally
        {
            KillProcess(ref _audioProcess);
            waveOut?.Dispose();
        }
    }

    private static bool ReadExact(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            if (ct.IsCancellationRequested) return false;
            var read = stream.Read(buffer, offset, buffer.Length - offset);
            if (read <= 0) return false;
            offset += read;
        }
        return true;
    }

    private void ScheduleBitmapUpload(int width, int height)
    {
        if (Interlocked.Exchange(ref _framePending, 1) != 0) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            Interlocked.Exchange(ref _framePending, 0);
            if (_disposed || _bitmap is not { } bmp) return;
            if (bmp.PixelWidth != width || bmp.PixelHeight != height) return;

            lock (_frameSync)
            {
                if (_staging is null) return;
                bmp.Lock();
                try
                {
                    var stride = width * 4;
                    var backStride = bmp.BackBufferStride;
                    var dst = (byte*)bmp.BackBuffer;
                    fixed (byte* src = _staging)
                    {
                        if (backStride == stride)
                            Buffer.MemoryCopy(src, dst, (long)backStride * height, (long)stride * height);
                        else
                        {
                            for (var y = 0; y < height; y++)
                                Buffer.MemoryCopy(src + y * stride, dst + y * backStride, stride, stride);
                        }
                    }
                    bmp.AddDirtyRect(new Int32Rect(0, 0, width, height));
                }
                finally { bmp.Unlock(); }
            }
        });
    }

    private void RaiseFailed(string message)
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (!_disposed) Failed?.Invoke(message);
        });
    }

    private static void KillProcess(ref Process? process)
    {
        var p = Interlocked.Exchange(ref process, null);
        if (p is null) return;
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
        try { p.Dispose(); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _resumeSignal.Set();
        KillProcess(ref _videoProcess);
        KillProcess(ref _audioProcess);
        try { _videoThread?.Join(1000); } catch { }
        try { _audioThread?.Join(1000); } catch { }
        _seekWake.Dispose();
        _resumeSignal.Dispose();
        _cts.Dispose();
    }
}
