using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NegiCraftLauncher.App.Media;

/// <summary>
/// Media Foundation (<c>IMFSourceReader</c>) software-mapped video decoder feeding a
/// <see cref="WriteableBitmap"/> (+ optional <see cref="WaveOutPlayer"/> PCM audio).
/// Works on Windows 10/11 even when legacy Windows Media Player (<c>wmp.dll</c>) is uninstalled,
/// with zero extra binary size and no WinRT dependency.
/// </summary>
internal sealed unsafe class MediaFoundationVideoPlayer : IDisposable
{
    private const uint MfVersion = 0x0002_0070;
    private const uint MfStartupFull = 0;
    private const uint MfSourceReaderFirstAudioStream = 0xFFFF_FFFD;
    private const uint MfSourceReaderFirstVideoStream = 0xFFFF_FFFC;
    private const uint MfSourceReaderfError = 0x1;
    private const uint MfSourceReaderfEndOfStream = 0x2;
    private const uint MfSourceReaderfCurrentMediaTypeChanged = 0x20;
    private const uint MfSourceReaderMediaSource = 0xFFFF_FFFF;
    private const int MfEMediaTypeChangedError = unchecked((int)0xC00D36B3);
    private const int MfEInvalidStreamNumber = unchecked((int)0xC00D36B5);
    private const int MfENotFound = unchecked((int)0xC00D36E6);

    // Verified directly against Windows SDK 10.0.26100.0 mfapi.h / mfreadwrite.h.
    private static readonly Guid MfMtMajorType = new(0x48eba18e, 0xf8c9, 0x4687, 0xbf, 0x11, 0x0a, 0x74, 0xc9, 0xf9, 0x6a, 0x8f);
    private static readonly Guid MfMtSubtype = new(0xf7e34c9a, 0x42e8, 0x4714, 0xb7, 0x4b, 0xcb, 0x29, 0xd7, 0x2c, 0x35, 0xe5);
    private static readonly Guid MfMediaTypeVideo = new(0x73646976, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71);
    private static readonly Guid MfMediaTypeAudio = new(0x73647561, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71);
    private static readonly Guid MfVideoFormatRgb32 = new(0x00000016, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71);
    private static readonly Guid MfAudioFormatPcm = new(0x00000001, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71);
    private static readonly Guid MfMtFrameSize = new(0x1652c33d, 0xd6b2, 0x4012, 0xb8, 0x34, 0x72, 0x03, 0x08, 0x49, 0xa3, 0x7d);
    private static readonly Guid MfMtFrameRate = new(0xc459a2e8, 0x3d2c, 0x4e44, 0xb1, 0x32, 0xfe, 0xe5, 0x15, 0x6c, 0x7b, 0xb0);
    private static readonly Guid MfMtDefaultStride = new(0x644b4e48, 0x1e02, 0x4516, 0xb0, 0xeb, 0xc0, 0x1c, 0xa9, 0xd4, 0x9a, 0xc6);
    private static readonly Guid MfMtAudioNumChannels = new(0x37e48bf5, 0x645e, 0x4c5b, 0x89, 0xde, 0xad, 0xa9, 0xe2, 0x9b, 0x69, 0x6a);
    private static readonly Guid MfMtAudioSamplesPerSecond = new(0x5faeeae7, 0x0290, 0x4c31, 0x9e, 0x8a, 0xc5, 0x34, 0xf6, 0x8d, 0x9d, 0xba);
    private static readonly Guid MfMtAudioAvgBytesPerSecond = new(0x1aab75c8, 0xcfef, 0x451c, 0xab, 0x95, 0xac, 0x03, 0x4b, 0x8e, 0x17, 0x31);
    private static readonly Guid MfMtAudioBlockAlignment = new(0x322de230, 0x9eeb, 0x43bd, 0xab, 0x7a, 0xff, 0x41, 0x22, 0x51, 0x54, 0x1d);
    private static readonly Guid MfMtAudioBitsPerSample = new(0xf2deb57f, 0x40fa, 0x4764, 0xaa, 0x33, 0xed, 0x4f, 0x2d, 0x1f, 0xf6, 0x69);
    private static readonly Guid MfSourceReaderEnableVideoProcessing = new(0xfb394f3d, 0xccf1, 0x42ee, 0xbb, 0xb3, 0xf9, 0xb8, 0x45, 0xd5, 0x68, 0x1d);
    // MF_PD_DURATION from Windows SDK 10.0.19041.0 mfidl.h.
    private static readonly Guid MfPdDuration = new(0x6c990d33, 0xbb8e, 0x477a, 0x85, 0x98, 0x0d, 0x5d, 0x96, 0xfc, 0xd8, 0x8a);

    private readonly string _path;
    private readonly Dispatcher _dispatcher;
    private readonly CancellationTokenSource _cts = new();
    private readonly ManualResetEventSlim _resumeSignal = new(true);
    private readonly AutoResetEvent _seekWake = new(false);
    private readonly object _frameSync = new();

    private Thread? _videoThread;
    private Thread? _audioThread;
    private WriteableBitmap? _bitmap;
    private byte[]? _staging;
    private int _width;
    private int _height;
    private int _framePending;
    private volatile bool _hasAudio;
    private volatile int _volume;
    private volatile bool _active = true;
    private long _positionTicks; // 100-ns Media Foundation units
    private long _durationTicks;
    private long _pendingSeekTicks = -1; // <0 = no pending seek
    private int _seekVersion;
    private volatile bool _disposed;

    public WriteableBitmap? Bitmap => _bitmap;
    public int NaturalWidth => _width;
    public int NaturalHeight => _height;
    public bool HasAudio => _hasAudio;
    public TimeSpan Position => TimeSpan.FromTicks(Interlocked.Read(ref _positionTicks));
    public TimeSpan Duration => TimeSpan.FromTicks(Interlocked.Read(ref _durationTicks));

    public int Volume
    {
        get => _volume;
        set => _volume = Math.Clamp(value, 0, 100);
    }

    public event Action<WriteableBitmap, int, int>? Opened;
    public event Action<string>? Failed;

    public MediaFoundationVideoPlayer(string path, Dispatcher dispatcher, int volume)
    {
        _path = path;
        _dispatcher = dispatcher;
        _volume = Math.Clamp(volume, 0, 100);
    }

    /// <summary>Quickly checks whether Media Foundation runtime DLLs can initialize on this machine.</summary>
    public static bool IsAvailable()
    {
        try
        {
            var hr = MFStartup(MfVersion, MfStartupFull);
            if (hr < 0) return false;
            MFShutdown();
            return true;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
        catch (Exception) { return false; }
    }

    public void Start()
    {
        if (_disposed || _videoThread is not null) return;
        _videoThread = new Thread(VideoLoop)
        {
            IsBackground = true,
            Name = "NCL-MF-Video",
        };
        _videoThread.Start();
    }

    public void SetActive(bool active)
    {
        _active = active;
        if (active) _resumeSignal.Set();
        else _resumeSignal.Reset();
    }

    /// <summary>Thread-safe seek: the video thread applies it to its own reader before the next ReadSample,
    /// and wakes it immediately even when paused so a single frame at the target is rendered.</summary>
    public void Seek(TimeSpan position)
    {
        if (_disposed) return;
        var ticks = Math.Max(0, position.Ticks);
        Interlocked.Exchange(ref _positionTicks, ticks);
        Interlocked.Exchange(ref _pendingSeekTicks, ticks);
        Interlocked.Increment(ref _seekVersion);
        _seekWake.Set();
    }

    private void VideoLoop()
    {
        var mfStarted = false;
        IntPtr attributes = IntPtr.Zero;
        IntPtr reader = IntPtr.Zero;
        try
        {
            var hr = MFStartup(MfVersion, MfStartupFull);
            if (hr < 0)
            {
                RaiseFailed($"Media Foundation unavailable (0x{hr:X8})");
                return;
            }
            mfStarted = true;

            hr = MFCreateAttributes(out attributes, 1);
            if (hr < 0 || attributes == IntPtr.Zero)
            {
                RaiseFailed($"MFCreateAttributes failed (0x{hr:X8})");
                return;
            }
            AttrSetUINT32(attributes, MfSourceReaderEnableVideoProcessing, 1);

            hr = MFCreateSourceReaderFromURL(_path, attributes, out reader);
            if (hr < 0 || reader == IntPtr.Zero)
            {
                RaiseFailed($"MFCreateSourceReaderFromURL failed (0x{hr:X8})");
                return;
            }

            // Select only the video stream on this reader; audio runs on its own reader when unmuted.
            ReaderSetStreamSelection(reader, MfSourceReaderFirstAudioStream, 0);
            _hasAudio = ProbeAudioStream(reader);
            hr = ReaderSetStreamSelection(reader, MfSourceReaderFirstVideoStream, 1);
            if (hr < 0)
            {
                RaiseFailed($"No video stream found (0x{hr:X8})");
                return;
            }
            Interlocked.Exchange(ref _durationTicks, ReadDurationTicks(reader));

            if (!ConfigureRgb32(reader, out var width, out var height, out var stride, out var fps))
            {
                RaiseFailed("Failed to configure RGB32 video output.");
                return;
            }

            _width = width;
            _height = height;
            var stagingSize = width * height * 4;
            _staging = new byte[stagingSize];

            // Create WriteableBitmap on the UI thread before starting frame delivery.
            var created = false;
            _dispatcher.Invoke(() =>
            {
                if (_disposed || _cts.IsCancellationRequested) return;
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
                    Name = "NCL-MF-Audio",
                };
                _audioThread.Start();
            }

            var ct = _cts.Token;
            var watch = Stopwatch.StartNew();
            var baseTimeTicks = 0L; // MF sample time anchor
            var baseWatchMs = 0.0;
            var hasAnchor = false;
            var frameIntervalMs = fps > 0.1 ? 1000.0 / fps : 33.33;
            var firstFrameShown = false;
            var forceFrame = false;

            while (!ct.IsCancellationRequested)
            {
                if (!_active && firstFrameShown && !forceFrame)
                {
                    var wake = WaitHandle.WaitAny(new WaitHandle[] { _resumeSignal.WaitHandle, _seekWake });
                    if (ct.IsCancellationRequested) break;
                    if (wake == 0)
                    {
                        hasAnchor = false;
                        continue;
                    }
                    // wake == 1: seek while paused → fall through to apply seek and draw one frame.
                }

                var requestedTicks = Interlocked.Read(ref _pendingSeekTicks);
                if (requestedTicks >= 0 &&
                    Interlocked.CompareExchange(ref _pendingSeekTicks, -1, requestedTicks) == requestedTicks)
                {
                    SeekTo(reader, requestedTicks);
                    Interlocked.Exchange(ref _positionTicks, requestedTicks);
                    hasAnchor = false;
                    forceFrame = true;
                }

                hr = ReaderReadSample(reader, MfSourceReaderFirstVideoStream, 0,
                    out _, out var flags, out var sampleTime, out var sample);
                if (hr < 0)
                {
                    if (hr == MfEMediaTypeChangedError)
                    {
                        ConfigureRgb32(reader, out width, out height, out stride, out fps);
                        frameIntervalMs = fps > 0.1 ? 1000.0 / fps : 33.33;
                        continue;
                    }
                    if (!firstFrameShown)
                        RaiseFailed($"ReadSample failed (0x{hr:X8})");
                    break;
                }

                try
                {
                    if ((flags & MfSourceReaderfError) != 0)
                    {
                        if (!firstFrameShown)
                            RaiseFailed("Media Foundation reported a stream error.");
                        break;
                    }

                    if ((flags & MfSourceReaderfCurrentMediaTypeChanged) != 0)
                    {
                        if (ReadCurrentVideoFormat(reader, out var nw, out var nh, out var nstride, out var nfps))
                        {
                            stride = nstride;
                            fps = nfps;
                            frameIntervalMs = fps > 0.1 ? 1000.0 / fps : 33.33;
                            if (nw != _width || nh != _height)
                            {
                                _width = nw;
                                _height = nh;
                                width = nw;
                                height = nh;
                                lock (_frameSync) _staging = new byte[width * height * 4];
                                _dispatcher.Invoke(() =>
                                {
                                    if (_disposed) return;
                                    _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
                                    Opened?.Invoke(_bitmap, width, height);
                                });
                            }
                        }
                    }

                    if ((flags & MfSourceReaderfEndOfStream) != 0)
                    {
                        SeekToZero(reader);
                        hasAnchor = false;
                        Interlocked.Exchange(ref _positionTicks, 0);
                        continue;
                    }

                    if (sample == IntPtr.Zero) continue;

                    Interlocked.Exchange(ref _positionTicks, sampleTime);

                    if (!hasAnchor)
                    {
                        hasAnchor = true;
                        baseTimeTicks = sampleTime;
                        baseWatchMs = watch.Elapsed.TotalMilliseconds;
                    }
                    else
                    {
                        var targetMs = baseWatchMs + (sampleTime - baseTimeTicks) / 10_000.0;
                        var waitMs = targetMs - watch.Elapsed.TotalMilliseconds;
                        if (waitMs > 1.5 && waitMs < 5000)
                        {
                            // Sleep in small slices so pause/seek/dispose reacts immediately.
                            while (waitMs > 1.5 && !ct.IsCancellationRequested && _active &&
                                   Interlocked.Read(ref _pendingSeekTicks) < 0)
                            {
                                var slice = (int)Math.Min(waitMs, 15);
                                if (slice > 0) ct.WaitHandle.WaitOne(slice);
                                waitMs = targetMs - watch.Elapsed.TotalMilliseconds;
                            }
                            if (ct.IsCancellationRequested) break;
                            if (Interlocked.Read(ref _pendingSeekTicks) >= 0)
                            {
                                hasAnchor = false;
                                continue;
                            }
                            if (!_active)
                            {
                                hasAnchor = false;
                                continue;
                            }
                        }
                        else if (waitMs < -frameIntervalMs * 4)
                        {
                            // Re-anchor if stalled (e.g., sleep/wake or heavy CPU load).
                            baseTimeTicks = sampleTime;
                            baseWatchMs = watch.Elapsed.TotalMilliseconds;
                        }
                    }

                    if (CopySampleToStaging(sample, width, height, stride))
                    {
                        firstFrameShown = true;
                        forceFrame = false;
                        ScheduleBitmapUpload(width, height);
                    }
                }
                finally
                {
                    ComRelease(sample);
                }
            }
        }
        catch (Exception ex)
        {
            if (!_disposed && !_cts.IsCancellationRequested)
                RaiseFailed(ex.Message);
        }
        finally
        {
            ComRelease(reader);
            ComRelease(attributes);
            if (mfStarted)
            {
                try { MFShutdown(); } catch { }
            }
        }
    }

    private void AudioLoop()
    {
        var mfStarted = false;
        IntPtr reader = IntPtr.Zero;
        WaveOutPlayer? waveOut = null;
        var ct = _cts.Token;
        try
        {
            if (MFStartup(MfVersion, MfStartupFull) < 0) return;
            mfStarted = true;

            if (MFCreateSourceReaderFromURL(_path, IntPtr.Zero, out reader) < 0 || reader == IntPtr.Zero)
                return;

            ReaderSetStreamSelection(reader, MfSourceReaderFirstVideoStream, 0);
            if (ReaderSetStreamSelection(reader, MfSourceReaderFirstAudioStream, 1) < 0)
                return;

            if (!ConfigurePcmAudio(reader, out var sampleRate, out var channels))
                return;

            var pcmAccum = new byte[16384];
            var accumLen = 0;
            var wasPlaying = false;
            var lastSeekVersion = Volatile.Read(ref _seekVersion);

            while (!ct.IsCancellationRequested)
            {
                var seekVersion = Volatile.Read(ref _seekVersion);
                var shouldPlay = _active && _volume > 0;
                if (!shouldPlay)
                {
                    lastSeekVersion = seekVersion;
                    if (wasPlaying)
                    {
                        wasPlaying = false;
                        waveOut?.Reset();
                        waveOut?.SetPaused(true);
                        accumLen = 0;
                    }
                    ct.WaitHandle.WaitOne(40);
                    continue;
                }

                if (!wasPlaying || seekVersion != lastSeekVersion)
                {
                    lastSeekVersion = seekVersion;
                    wasPlaying = true;
                    if (waveOut is null)
                    {
                        try { waveOut = new WaveOutPlayer(sampleRate, channels); }
                        catch { return; }
                    }
                    waveOut.Reset();
                    accumLen = 0;
                    SeekTo(reader, Interlocked.Read(ref _positionTicks));
                    waveOut.SetPaused(false);
                }

                waveOut!.Volume = _volume;

                var hr = ReaderReadSample(reader, MfSourceReaderFirstAudioStream, 0,
                    out _, out var flags, out _, out var sample);
                if (hr < 0)
                {
                    ct.WaitHandle.WaitOne(50);
                    continue;
                }

                try
                {
                    if ((flags & MfSourceReaderfError) != 0) return;
                    if ((flags & MfSourceReaderfEndOfStream) != 0)
                    {
                        if (accumLen > 0)
                        {
                            waveOut.Write(pcmAccum.AsSpan(0, accumLen), ct);
                            accumLen = 0;
                        }
                        SeekToZero(reader);
                        continue;
                    }
                    if (sample == IntPtr.Zero) continue;

                    IntPtr buffer = IntPtr.Zero;
                    if (SampleConvertToContiguousBuffer(sample, out buffer) < 0 || buffer == IntPtr.Zero)
                        continue;
                    try
                    {
                        if (BufferLock(buffer, out var ptr, out _, out var currentLength) < 0 || ptr == IntPtr.Zero)
                            continue;
                        try
                        {
                            var span = new ReadOnlySpan<byte>((void*)ptr, (int)currentLength);
                            var offset = 0;
                            while (offset < span.Length && !ct.IsCancellationRequested)
                            {
                                var copy = Math.Min(span.Length - offset, pcmAccum.Length - accumLen);
                                span.Slice(offset, copy).CopyTo(pcmAccum.AsSpan(accumLen));
                                accumLen += copy;
                                offset += copy;
                                if (accumLen == pcmAccum.Length)
                                {
                                    waveOut.Volume = _volume;
                                    waveOut.Write(pcmAccum, ct);
                                    accumLen = 0;
                                }
                            }
                        }
                        finally { BufferUnlock(buffer); }
                    }
                    finally { ComRelease(buffer); }
                }
                finally { ComRelease(sample); }
            }
        }
        catch { }
        finally
        {
            waveOut?.Dispose();
            ComRelease(reader);
            if (mfStarted)
            {
                try { MFShutdown(); } catch { }
            }
        }
    }

    private bool CopySampleToStaging(IntPtr sample, int width, int height, int stride)
    {
        IntPtr buffer = IntPtr.Zero;
        if (SampleConvertToContiguousBuffer(sample, out buffer) < 0 || buffer == IntPtr.Zero)
            return false;
        try
        {
            if (BufferLock(buffer, out var srcPtr, out _, out var length) < 0 || srcPtr == IntPtr.Zero)
                return false;
            try
            {
                var rowBytes = width * 4;
                var absStride = stride != 0 ? Math.Abs(stride) : rowBytes;
                if ((long)absStride * height > length) return false;

                lock (_frameSync)
                {
                    if (_staging is null || _staging.Length < rowBytes * height) return false;
                    fixed (byte* dstBase = _staging)
                    {
                        var srcBase = (byte*)srcPtr;
                        if (stride >= 0)
                        {
                            for (var y = 0; y < height; y++)
                                Buffer.MemoryCopy(srcBase + y * absStride, dstBase + y * rowBytes, rowBytes, rowBytes);
                        }
                        else
                        {
                            // Bottom-up DIB layout.
                            for (var y = 0; y < height; y++)
                                Buffer.MemoryCopy(srcBase + (height - 1 - y) * absStride, dstBase + y * rowBytes, rowBytes, rowBytes);
                        }
                    }
                }
                return true;
            }
            finally { BufferUnlock(buffer); }
        }
        finally { ComRelease(buffer); }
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

    private static bool ProbeAudioStream(IntPtr reader)
    {
        IntPtr type = IntPtr.Zero;
        try
        {
            var hr = ReaderGetNativeMediaType(reader, MfSourceReaderFirstAudioStream, 0, out type);
            return hr >= 0 && type != IntPtr.Zero;
        }
        catch { return false; }
        finally { ComRelease(type); }
    }

    private static bool ConfigureRgb32(IntPtr reader, out int width, out int height, out int stride, out double fps)
    {
        width = 0;
        height = 0;
        stride = 0;
        fps = 30;
        IntPtr desired = IntPtr.Zero;
        try
        {
            if (MFCreateMediaType(out desired) < 0 || desired == IntPtr.Zero) return false;
            AttrSetGUID(desired, MfMtMajorType, MfMediaTypeVideo);
            AttrSetGUID(desired, MfMtSubtype, MfVideoFormatRgb32);
            if (ReaderSetCurrentMediaType(reader, MfSourceReaderFirstVideoStream, IntPtr.Zero, desired) < 0)
                return false;
            return ReadCurrentVideoFormat(reader, out width, out height, out stride, out fps);
        }
        finally { ComRelease(desired); }
    }

    private static bool ReadCurrentVideoFormat(IntPtr reader, out int width, out int height, out int stride, out double fps)
    {
        width = 0;
        height = 0;
        stride = 0;
        fps = 30;
        IntPtr current = IntPtr.Zero;
        try
        {
            if (ReaderGetCurrentMediaType(reader, MfSourceReaderFirstVideoStream, out current) < 0 || current == IntPtr.Zero)
                return false;
            if (AttrGetUINT64(current, MfMtFrameSize, out var size) < 0) return false;
            width = (int)(size >> 32);
            height = (int)(size & 0xFFFF_FFFF);
            if (width <= 0 || height <= 0) return false;
            if (AttrGetUINT32(current, MfMtDefaultStride, out var rawStride) >= 0)
                stride = unchecked((int)rawStride);
            else
                stride = width * 4;
            if (AttrGetUINT64(current, MfMtFrameRate, out var rate) >= 0)
            {
                var num = (uint)(rate >> 32);
                var den = (uint)(rate & 0xFFFF_FFFF);
                if (num > 0 && den > 0) fps = (double)num / den;
            }
            return true;
        }
        finally { ComRelease(current); }
    }

    private static bool ConfigurePcmAudio(IntPtr reader, out int sampleRate, out int channels)
    {
        sampleRate = 48000;
        channels = 2;
        IntPtr desired = IntPtr.Zero;
        IntPtr current = IntPtr.Zero;
        try
        {
            if (MFCreateMediaType(out desired) < 0 || desired == IntPtr.Zero) return false;
            AttrSetGUID(desired, MfMtMajorType, MfMediaTypeAudio);
            AttrSetGUID(desired, MfMtSubtype, MfAudioFormatPcm);
            AttrSetUINT32(desired, MfMtAudioNumChannels, 2);
            AttrSetUINT32(desired, MfMtAudioSamplesPerSecond, 48000);
            AttrSetUINT32(desired, MfMtAudioBitsPerSample, 16);
            AttrSetUINT32(desired, MfMtAudioBlockAlignment, 4);
            AttrSetUINT32(desired, MfMtAudioAvgBytesPerSecond, 48000 * 4);
            if (ReaderSetCurrentMediaType(reader, MfSourceReaderFirstAudioStream, IntPtr.Zero, desired) < 0)
            {
                // Fallback: let MF pick its preferred PCM layout (channels/sample rate).
                ComRelease(desired);
                desired = IntPtr.Zero;
                if (MFCreateMediaType(out desired) < 0 || desired == IntPtr.Zero) return false;
                AttrSetGUID(desired, MfMtMajorType, MfMediaTypeAudio);
                AttrSetGUID(desired, MfMtSubtype, MfAudioFormatPcm);
                AttrSetUINT32(desired, MfMtAudioBitsPerSample, 16);
                if (ReaderSetCurrentMediaType(reader, MfSourceReaderFirstAudioStream, IntPtr.Zero, desired) < 0)
                    return false;
            }

            if (ReaderGetCurrentMediaType(reader, MfSourceReaderFirstAudioStream, out current) < 0 || current == IntPtr.Zero)
                return false;
            if (AttrGetUINT32(current, MfMtAudioSamplesPerSecond, out var sr) >= 0 && sr > 0)
                sampleRate = (int)sr;
            if (AttrGetUINT32(current, MfMtAudioNumChannels, out var ch) >= 0 && ch > 0)
                channels = (int)ch;
            return true;
        }
        finally
        {
            ComRelease(current);
            ComRelease(desired);
        }
    }

    private static long ReadDurationTicks(IntPtr reader)
    {
        var pv = new PropVariant();
        try
        {
            if (ReaderGetPresentationAttribute(reader, MfSourceReaderMediaSource, in MfPdDuration, out pv) >= 0 &&
                (pv.vt == 20 || pv.vt == 21) && pv.hVal > 0) // VT_I8 / VT_U8
                return pv.hVal;
        }
        catch { }
        return 0;
    }

    private static void SeekToZero(IntPtr reader) => SeekTo(reader, 0);

    private static void SeekTo(IntPtr reader, long positionTicks)
    {
        var guidNull = Guid.Empty;
        var pv = new PropVariant { vt = 20 /* VT_I8 */, hVal = Math.Max(0, positionTicks) };
        ReaderSetCurrentPosition(reader, in guidNull, in pv);
    }

    private void RaiseFailed(string message)
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (!_disposed) Failed?.Invoke(message);
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _resumeSignal.Set();
        try { _videoThread?.Join(1500); } catch { }
        try { _audioThread?.Join(1000); } catch { }
        _seekWake.Dispose();
        _resumeSignal.Dispose();
        _cts.Dispose();
    }

    // ---- Raw COM vtable calls (slots verified against Windows SDK 10.0.26100.0) ----

    private static void ComRelease(IntPtr obj)
    {
        if (obj == IntPtr.Zero) return;
        var vtbl = *(IntPtr**)obj;
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[2])(obj);
    }

    private static int AttrGetUINT32(IntPtr obj, in Guid key, out uint value)
    {
        var vtbl = *(IntPtr**)obj;
        fixed (Guid* pKey = &key)
        fixed (uint* pVal = &value)
            return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)vtbl[7])(obj, pKey, pVal);
    }

    private static int AttrGetUINT64(IntPtr obj, in Guid key, out ulong value)
    {
        var vtbl = *(IntPtr**)obj;
        fixed (Guid* pKey = &key)
        fixed (ulong* pVal = &value)
            return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong*, int>)vtbl[8])(obj, pKey, pVal);
    }

    private static int AttrSetUINT32(IntPtr obj, in Guid key, uint value)
    {
        var vtbl = *(IntPtr**)obj;
        fixed (Guid* pKey = &key)
            return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)vtbl[21])(obj, pKey, value);
    }

    private static int AttrSetGUID(IntPtr obj, in Guid key, in Guid value)
    {
        var vtbl = *(IntPtr**)obj;
        fixed (Guid* pKey = &key)
        fixed (Guid* pVal = &value)
            return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)vtbl[24])(obj, pKey, pVal);
    }

    private static int SampleConvertToContiguousBuffer(IntPtr sample, out IntPtr buffer)
    {
        var vtbl = *(IntPtr**)sample;
        fixed (IntPtr* pBuf = &buffer)
            return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)vtbl[41])(sample, pBuf);
    }

    private static int BufferLock(IntPtr buffer, out IntPtr data, out uint maxLength, out uint currentLength)
    {
        var vtbl = *(IntPtr**)buffer;
        fixed (IntPtr* pData = &data)
        fixed (uint* pMax = &maxLength)
        fixed (uint* pCur = &currentLength)
            return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, uint*, uint*, int>)vtbl[3])(buffer, pData, pMax, pCur);
    }

    private static int BufferUnlock(IntPtr buffer)
    {
        var vtbl = *(IntPtr**)buffer;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[4])(buffer);
    }

    private static int ReaderSetStreamSelection(IntPtr reader, uint streamIndex, int selected)
    {
        var vtbl = *(IntPtr**)reader;
        return ((delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)vtbl[4])(reader, streamIndex, selected);
    }

    private static int ReaderGetNativeMediaType(IntPtr reader, uint streamIndex, uint typeIndex, out IntPtr mediaType)
    {
        var vtbl = *(IntPtr**)reader;
        fixed (IntPtr* pType = &mediaType)
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int>)vtbl[5])(reader, streamIndex, typeIndex, pType);
    }

    private static int ReaderGetCurrentMediaType(IntPtr reader, uint streamIndex, out IntPtr mediaType)
    {
        var vtbl = *(IntPtr**)reader;
        fixed (IntPtr* pType = &mediaType)
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)vtbl[6])(reader, streamIndex, pType);
    }

    private static int ReaderSetCurrentMediaType(IntPtr reader, uint streamIndex, IntPtr reserved, IntPtr mediaType)
    {
        var vtbl = *(IntPtr**)reader;
        return ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)vtbl[7])(reader, streamIndex, reserved, mediaType);
    }

    private static int ReaderSetCurrentPosition(IntPtr reader, in Guid timeFormat, in PropVariant position)
    {
        var vtbl = *(IntPtr**)reader;
        fixed (Guid* pFmt = &timeFormat)
        fixed (PropVariant* pPos = &position)
            return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, PropVariant*, int>)vtbl[8])(reader, pFmt, pPos);
    }

    private static int ReaderGetPresentationAttribute(IntPtr reader, uint streamIndex, in Guid key, out PropVariant value)
    {
        value = default;
        var vtbl = *(IntPtr**)reader;
        fixed (Guid* pKey = &key)
        fixed (PropVariant* pVal = &value)
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, PropVariant*, int>)vtbl[12])(reader, streamIndex, pKey, pVal);
    }

    private static int ReaderReadSample(IntPtr reader, uint streamIndex, uint controlFlags,
        out uint actualStreamIndex, out uint streamFlags, out long timestamp, out IntPtr sample)
    {
        var vtbl = *(IntPtr**)reader;
        fixed (uint* pActual = &actualStreamIndex)
        fixed (uint* pFlags = &streamFlags)
        fixed (long* pTime = &timestamp)
        fixed (IntPtr* pSample = &sample)
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)vtbl[9])(
                reader, streamIndex, controlFlags, pActual, pFlags, pTime, pSample);
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public long hVal;
    }

    [DllImport("mfplat.dll", PreserveSig = true)]
    private static extern int MFStartup(uint version, uint flags);

    [DllImport("mfplat.dll", PreserveSig = true)]
    private static extern int MFShutdown();

    [DllImport("mfplat.dll", PreserveSig = true)]
    private static extern int MFCreateAttributes(out IntPtr attributes, uint initialSize);

    [DllImport("mfplat.dll", PreserveSig = true)]
    private static extern int MFCreateMediaType(out IntPtr mediaType);

    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int MFCreateSourceReaderFromURL(string url, IntPtr attributes, out IntPtr sourceReader);
}
