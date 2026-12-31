using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using NegiCraftLauncher.Core.Localization;
using NegiCraftLauncher.Raster;

namespace NegiCraftLauncher.App.Media;

internal enum VideoBackend
{
    None,
    Wmp,
    MediaFoundation,
    Ffmpeg,
}

/// <summary>
/// 视频背景在 WPF 侧的实现，带自动后端回退链：
/// <list type="number">
///   <item>WPF <see cref="MediaPlayer"/>（依赖旧版 Windows Media Player / <c>wmp.dll</c>，性能最佳）。</item>
///   <item>Media Foundation（<c>IMFSourceReader</c> → <see cref="WriteableBitmap"/>，无 WMP 也能播，0 体积）。</item>
///   <item>外部 <c>ffmpeg.exe</c> 管道解码（Windows N / 精简版系统缺 MF 时的终极兜底）。</item>
/// </list>
///
/// One decoder and one shared brush family serve the main view, cropped sidebar and framing preview.
/// </summary>
internal sealed class VideoBackgroundController : IDisposable
{
    private const string WmpClsidPath = @"SOFTWARE\Classes\CLSID\{6BF52A52-394A-11d3-B153-00C04F79FAA6}\InprocServer32";

    private readonly MediaPlayer _player = new()
    {
        IsMuted = true,
        Volume = 0,
        ScrubbingEnabled = true,
    };

    private readonly VideoDrawing _drawing;
    private readonly DrawingBrush _wmpBrush;
    private readonly DrawingBrush _wmpSidebarBrush;
    private readonly DrawingBrush _wmpPipBrush;

    private readonly ImageBrush _bitmapBrush;
    private readonly ImageBrush _bitmapSidebarBrush;
    private readonly ImageBrush _bitmapPipBrush;

    private MediaFoundationVideoPlayer? _mfPlayer;
    private FfmpegVideoPlayer? _ffmpegPlayer;

    private VideoBackend _backend = VideoBackend.None;
    private bool _triedWmp;
    private bool _triedMf;
    private bool _triedFfmpeg;
    private string? _lastError;

    private string? _path;
    private int _volume;
    private bool _disposed;
    private bool _wanted = true;
    private bool _frozen;
    private bool _userPaused;
    private Size _naturalSize = new(16, 9);
    private double _frameWidth, _frameHeight, _panX, _panY, _zoom = 100;
    private double _sidebarWidth, _sidebarHeight;
    private Rect _pipViewport;

    public VideoBackgroundController()
    {
        _drawing = new VideoDrawing { Player = _player, Rect = new Rect(0, 0, 16, 9) };

        _wmpBrush = CreateDrawingBrush(_drawing);
        _wmpSidebarBrush = CreateDrawingBrush(_drawing);
        _wmpPipBrush = CreateDrawingBrush(_drawing);
        _wmpPipBrush.Viewbox = _drawing.Rect;

        _bitmapBrush = CreateImageBrush();
        _bitmapSidebarBrush = CreateImageBrush();
        _bitmapPipBrush = CreateImageBrush();

        _player.MediaOpened += OnMediaOpened;
        _player.MediaFailed += OnMediaFailed;
        _player.MediaEnded += OnMediaEnded;
    }

    private static DrawingBrush CreateDrawingBrush(Drawing drawing) => new(drawing)
    {
        Stretch = Stretch.Fill,
        ViewboxUnits = BrushMappingMode.Absolute,
        ViewportUnits = BrushMappingMode.Absolute,
    };

    private static ImageBrush CreateImageBrush()
    {
        var brush = new ImageBrush
        {
            Stretch = Stretch.Fill,
            ViewboxUnits = BrushMappingMode.Absolute,
            ViewportUnits = BrushMappingMode.Absolute,
            TileMode = TileMode.None,
        };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.Linear);
        return brush;
    }

    public VideoBackend ActiveBackend => _backend;
    public Brush Brush => IsBitmapBackend ? _bitmapBrush : _wmpBrush;
    public Brush SidebarBrush => IsBitmapBackend ? _bitmapSidebarBrush : _wmpSidebarBrush;
    public Brush PipBrush => IsBitmapBackend ? _bitmapPipBrush : _wmpPipBrush;

    private bool IsBitmapBackend => _backend is VideoBackend.MediaFoundation or VideoBackend.Ffmpeg;
    private TileBrush ActiveBrush => IsBitmapBackend ? _bitmapBrush : _wmpBrush;
    private TileBrush ActiveSidebarBrush => IsBitmapBackend ? _bitmapSidebarBrush : _wmpSidebarBrush;
    private TileBrush ActivePipBrush => IsBitmapBackend ? _bitmapPipBrush : _wmpPipBrush;

    public bool HasVideo => _path is not null;
    public Size NaturalSize => _naturalSize;

    /// <summary>用户手动暂停（持久化由 VM 负责），与窗口最小化（_wanted）和拖动冻结（_frozen）独立叠加。</summary>
    public bool IsPaused
    {
        get => _userPaused;
        set
        {
            if (_userPaused == value) return;
            _userPaused = value;
            SetActive(_wanted);
        }
    }

    public TimeSpan Position
    {
        get
        {
            try
            {
                if (_backend == VideoBackend.MediaFoundation) return _mfPlayer?.Position ?? TimeSpan.Zero;
                if (_backend == VideoBackend.Ffmpeg) return _ffmpegPlayer?.Position ?? TimeSpan.Zero;
                return _player.Position;
            }
            catch { return TimeSpan.Zero; }
        }
    }

    public TimeSpan Duration
    {
        get
        {
            try
            {
                if (_backend == VideoBackend.MediaFoundation) return _mfPlayer?.Duration ?? TimeSpan.Zero;
                if (_backend == VideoBackend.Ffmpeg) return _ffmpegPlayer?.Duration ?? TimeSpan.Zero;
                return _player.NaturalDuration.HasTimeSpan ? _player.NaturalDuration.TimeSpan : TimeSpan.Zero;
            }
            catch { return TimeSpan.Zero; }
        }
    }

    public bool HasAudio
    {
        get
        {
            try
            {
                if (_backend == VideoBackend.MediaFoundation) return _mfPlayer?.HasAudio ?? false;
                if (_backend == VideoBackend.Ffmpeg) return _ffmpegPlayer?.HasAudio ?? false;
                return _player.HasAudio;
            }
            catch { return false; }
        }
    }

    public void Seek(TimeSpan position)
    {
        if (_disposed || _path is null) return;
        var duration = Duration;
        if (position < TimeSpan.Zero) position = TimeSpan.Zero;
        if (duration > TimeSpan.Zero && position > duration) position = duration;

        if (_backend == VideoBackend.MediaFoundation && _mfPlayer is not null)
            _mfPlayer.Seek(position);
        else if (_backend == VideoBackend.Ffmpeg && _ffmpegPlayer is not null)
            _ffmpegPlayer.Seek(position);
        else if (_backend == VideoBackend.Wmp)
        {
            try { _player.Position = position; }
            catch { }
        }
    }

    /// <summary>播放失败且所有可用后端都已尝试过。第二个参数指示是否需要引导下载 ffmpeg。</summary>
    public event Action<string, bool>? Failed;

    /// <summary>媒体已打开、原生尺寸已可信。</summary>
    public event Action? Opened;

    /// <summary>后端切换导致主层/侧栏/画中画应重新绑定画刷。</summary>
    public event Action? BrushesChanged;

    /// <summary>当前生效的播放后端变化时触发。</summary>
    public event Action<VideoBackend>? BackendChanged;

    /// <summary>检测本机是否安装了旧版 Windows Media Player（WPF MediaPlayer 强依赖 wmp.dll）。</summary>
    public static bool IsWindowsMediaPlayerAvailable()
    {
        try
        {
            var sysWmp = Path.Combine(Environment.SystemDirectory, "wmp.dll");
            if (!File.Exists(sysWmp)) return false;

            using var key = Registry.LocalMachine.OpenSubKey(WmpClsidPath);
            var server = key?.GetValue(null) as string;
            if (string.IsNullOrWhiteSpace(server)) return false;
            var expanded = Environment.ExpandEnvironmentVariables(server.Trim('"'));
            return File.Exists(expanded);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void SetSidebarViewport(double width, double height)
    {
        _sidebarWidth = width;
        _sidebarHeight = height;
        ApplyFrame();
    }

    public void SetPipViewport(Rect viewport)
    {
        _pipViewport = viewport;
        ActivePipBrush.Viewport = viewport;
    }

    public void SetFrame(double width, double height, double panX, double panY, double zoom)
    {
        _frameWidth = width;
        _frameHeight = height;
        _panX = panX;
        _panY = panY;
        _zoom = zoom;
        ApplyFrame();
    }

    private void ApplyFrame()
    {
        var nat = _naturalSize;
        if (_frameWidth <= 0 || _frameHeight <= 0 || nat.Width <= 0 || nat.Height <= 0) return;

        var box = BackgroundFrame.ComputeVideoViewbox(
            _frameWidth, _frameHeight, nat.Width, nat.Height, _panX, _panY, _zoom);

        var main = ActiveBrush;
        main.Viewport = new Rect(0, 0, _frameWidth, _frameHeight);
        main.Viewbox = new Rect(box.X, box.Y, box.Width, box.Height);

        if (_sidebarWidth > 0 && _sidebarHeight > 0)
        {
            var side = ActiveSidebarBrush;
            side.Viewport = new Rect(0, 0, _sidebarWidth, _sidebarHeight);
            side.Viewbox = new Rect(
                box.X + 12 / _frameWidth * box.Width,
                box.Y + 12 / _frameHeight * box.Height,
                _sidebarWidth / _frameWidth * box.Width,
                _sidebarHeight / _frameHeight * box.Height);
        }
    }

    public int Volume
    {
        get => _volume;
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            if (_volume == clamped) return;
            _volume = clamped;
            ApplySound();
        }
    }

    private void ApplySound()
    {
        if (_disposed) return;

        if (_backend == VideoBackend.MediaFoundation && _mfPlayer is not null)
            _mfPlayer.Volume = _volume;
        else if (_backend == VideoBackend.Ffmpeg && _ffmpegPlayer is not null)
            _ffmpegPlayer.Volume = _volume;

        try
        {
            _player.IsMuted = _volume == 0;
            _player.Volume = _volume / 100.0;
        }
        catch (Exception)
        {
        }
    }

    public string DebugState
    {
        get
        {
            try
            {
                var src = string.IsNullOrEmpty(_path) ? "n/a" : Path.GetFileName(_path);
                if (_backend == VideoBackend.MediaFoundation && _mfPlayer is not null)
                    return $"backend=mf muted={_volume == 0} want={_volume} hasAudio={_mfPlayer.HasAudio} pos={_mfPlayer.Position.TotalSeconds:0.0}s source={src}";
                if (_backend == VideoBackend.Ffmpeg && _ffmpegPlayer is not null)
                    return $"backend=ffmpeg muted={_volume == 0} want={_volume} hasAudio={_ffmpegPlayer.HasAudio} pos={_ffmpegPlayer.Position.TotalSeconds:0.0}s source={src}";
                return $"backend=wmp muted={_player.IsMuted} volume={_player.Volume:0.##} want={_volume} " +
                       $"hasAudio={_player.HasAudio} pos={_player.Position.TotalSeconds:0.0}s source={src}";
            }
            catch (Exception ex)
            {
                return $"(unavailable: {ex.GetType().Name})";
            }
        }
    }

    /// <summary>换片。传 null 或空串就是卸掉视频。传 forceReload=true 允许在下载完 ffmpeg 后重载同一路径。</summary>
    public void Load(string? path, bool forceReload = false)
    {
        if (_disposed) return;
        if (!forceReload && string.Equals(_path, path, StringComparison.OrdinalIgnoreCase)) return;

        StopAllBackends();
        _path = path;
        _triedWmp = false;
        _triedMf = false;
        _triedFfmpeg = false;
        _lastError = null;
        _naturalSize = new Size(16, 9);

        if (string.IsNullOrEmpty(path)) return;

        TryNextBackend();
    }

    private void TryNextBackend()
    {
        if (_disposed || string.IsNullOrEmpty(_path)) return;
        var fullPath = Path.GetFullPath(_path);

        // 1. 优先尝试 WPF MediaPlayer（若检测到旧版 WMP 可用）。
        if (!_triedWmp)
        {
            _triedWmp = true;
            if (IsWindowsMediaPlayerAvailable())
            {
                SetBackend(VideoBackend.Wmp);
                try
                {
                    _player.Open(new Uri(fullPath));
                    ApplySound();
                    return;
                }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                }
            }
            else
            {
                _lastError = "Windows Media Player Legacy (wmp.dll) is not installed.";
            }
        }

        // 2. 回退到 Media Foundation（无旧版 WMP 的普通 Win10/11 均支持，0 体积）。
        if (!_triedMf)
        {
            _triedMf = true;
            if (MediaFoundationVideoPlayer.IsAvailable())
            {
                StopWmp();
                var mf = new MediaFoundationVideoPlayer(fullPath, Dispatcher.CurrentDispatcher, _volume);
                mf.Opened += OnBitmapPlayerOpened;
                mf.Failed += OnFallbackPlayerFailed;
                _mfPlayer = mf;
                SetBackend(VideoBackend.MediaFoundation);
                mf.SetActive(ShouldRun);
                mf.Start();
                return;
            }
            _lastError = "Media Foundation is not available.";
        }

        // 3. 回退到外部 ffmpeg 管道解码（Windows N / 精简版系统终极兜底）。
        if (!_triedFfmpeg)
        {
            _triedFfmpeg = true;
            var ffmpeg = FfmpegManager.FindFfmpeg();
            if (ffmpeg is not null)
            {
                StopFallbackPlayers();
                var ff = new FfmpegVideoPlayer(fullPath, ffmpeg, Dispatcher.CurrentDispatcher, _volume);
                ff.Opened += OnBitmapPlayerOpened;
                ff.Failed += OnFallbackPlayerFailed;
                _ffmpegPlayer = ff;
                SetBackend(VideoBackend.Ffmpeg);
                ff.SetActive(ShouldRun);
                ff.Start();
                return;
            }
        }

        // 所有可用后端都失败了。
        var needsFfmpeg = FfmpegManager.FindFfmpeg() is null;
        StopAllBackends();
        _path = null;
        var message = needsFfmpeg
            ? Loc.Current.Get("video.missingBackendNeedFfmpeg")
            : string.Format(Loc.Current.Get("video.playFailed"), _lastError ?? Loc.Current.Get("common.unknownError"));
        Failed?.Invoke(message, needsFfmpeg);
    }

    private void SetBackend(VideoBackend backend)
    {
        if (_backend == backend) return;
        _backend = backend;
        BrushesChanged?.Invoke();
        BackendChanged?.Invoke(backend);
    }

    private void OnBitmapPlayerOpened(WriteableBitmap bitmap, int width, int height)
    {
        if (_disposed || _path is null) return;
        _bitmapBrush.ImageSource = bitmap;
        _bitmapSidebarBrush.ImageSource = bitmap;
        _bitmapPipBrush.ImageSource = bitmap;

        _naturalSize = new Size(width, height);
        _bitmapPipBrush.Viewbox = new Rect(0, 0, width, height);
        if (_pipViewport.Width > 0 && _pipViewport.Height > 0)
            _bitmapPipBrush.Viewport = _pipViewport;
        ApplyFrame();
        BrushesChanged?.Invoke();
        Opened?.Invoke();
    }

    private void OnFallbackPlayerFailed(string message)
    {
        if (_disposed || _path is null) return;
        _lastError = message;
        StopFallbackPlayers();
        TryNextBackend();
    }

    private bool ShouldRun => _wanted && !_frozen && !_userPaused;

    public void SetActive(bool active)
    {
        _wanted = active;
        if (_disposed || _path is null) return;

        var shouldRun = ShouldRun;
        if (_backend == VideoBackend.MediaFoundation && _mfPlayer is not null)
            _mfPlayer.SetActive(shouldRun);
        else if (_backend == VideoBackend.Ffmpeg && _ffmpegPlayer is not null)
            _ffmpegPlayer.SetActive(shouldRun);
        else if (_backend == VideoBackend.Wmp)
        {
            try
            {
                if (shouldRun) _player.Play();
                else _player.Pause();
            }
            catch (Exception) { }
        }
    }

    public void FreezeForDrag()
    {
        if (_frozen || _disposed || _path is null) return;
        _frozen = true;
        SetActive(_wanted);
    }

    public void ResumeAfterDrag()
    {
        if (!_frozen) return;
        _frozen = false;
        SetActive(_wanted);
    }

    private void OnMediaOpened(object? sender, EventArgs e)
    {
        if (_backend != VideoBackend.Wmp) return;
        if (_player.NaturalVideoWidth > 0)
        {
            _drawing.Rect = new Rect(0, 0, _player.NaturalVideoWidth, _player.NaturalVideoHeight);
            _naturalSize = _drawing.Rect.Size;
            _wmpPipBrush.Viewbox = _drawing.Rect;
            if (_pipViewport.Width > 0 && _pipViewport.Height > 0)
                _wmpPipBrush.Viewport = _pipViewport;
            ApplyFrame();
            Opened?.Invoke();
        }
        ApplySound();
        SetActive(_wanted);
    }

    private void OnMediaFailed(object? sender, ExceptionEventArgs e)
    {
        if (_backend != VideoBackend.Wmp) return;
        _lastError = e.ErrorException?.Message ?? Loc.Current.Get("common.unknownError");
        StopWmp();
        TryNextBackend();
    }

    private void OnMediaEnded(object? sender, EventArgs e)
    {
        if (_backend != VideoBackend.Wmp || _path is null) return;
        try
        {
            _player.Position = TimeSpan.Zero;
            if (ShouldRun) _player.Play();
        }
        catch (Exception) { }
    }

    private void StopWmp()
    {
        try
        {
            _player.Stop();
            _player.Close();
        }
        catch (Exception) { }
    }

    private void StopFallbackPlayers()
    {
        if (_mfPlayer is { } mf)
        {
            _mfPlayer = null;
            mf.Opened -= OnBitmapPlayerOpened;
            mf.Failed -= OnFallbackPlayerFailed;
            mf.Dispose();
        }
        if (_ffmpegPlayer is { } ff)
        {
            _ffmpegPlayer = null;
            ff.Opened -= OnBitmapPlayerOpened;
            ff.Failed -= OnFallbackPlayerFailed;
            ff.Dispose();
        }
        _bitmapBrush.ImageSource = null;
        _bitmapSidebarBrush.ImageSource = null;
        _bitmapPipBrush.ImageSource = null;
    }

    private void StopAllBackends()
    {
        StopFallbackPlayers();
        StopWmp();
        SetBackend(VideoBackend.None);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _player.MediaOpened -= OnMediaOpened;
        _player.MediaFailed -= OnMediaFailed;
        _player.MediaEnded -= OnMediaEnded;

        StopAllBackends();
    }
}
