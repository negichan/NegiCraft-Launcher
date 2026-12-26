using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NegiCraftLauncher.Theme;

namespace NegiCraftLauncher.App.Controls;

/// <summary>
/// 不定态进度条动效：丝滑双段胶囊扫掠（Material 3 节奏），
/// 主段舒展滑出、尾段轻快衔接，两端通过圆角矩形裁剪平滑进出，无顿挫、无瞬移；
/// 并尊重 <see cref="MotionEngine.Enabled"/> 全局动画开关。
/// 仅在存在可见的不定态进度条时订阅 <see cref="CompositionTarget.Rendering"/>，平时零开销。
/// </summary>
public static class ProgressBarEffects
{
    private const double CycleMs = 1900.0;

    private static readonly ConditionalWeakTable<ProgressBar, State> States = new();
    private static readonly List<WeakReference<State>> Active = new();
    private static bool _registered;
    private static bool _renderingHooked;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;

        // 必须带 handledEventsToo: true，且额外挂 SizeChangedEvent 兜底：
        // 某些模板/折叠面板里的 ProgressBar 在 Loaded 阶段可能被路由拦截或尚未可见，
        // 首次布局（SizeChanged）时一定会触达并自动挂载。
        EventManager.RegisterClassHandler(
            typeof(ProgressBar), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnLoaded), handledEventsToo: true);

        EventManager.RegisterClassHandler(
            typeof(ProgressBar), FrameworkElement.UnloadedEvent,
            new RoutedEventHandler(OnUnloaded), handledEventsToo: true);

        EventManager.RegisterClassHandler(
            typeof(ProgressBar), FrameworkElement.SizeChangedEvent,
            new SizeChangedEventHandler(OnAnySizeChanged), handledEventsToo: true);
    }

    private static State GetState(ProgressBar bar) =>
        States.GetValue(bar, static item => new State(item));

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ProgressBar bar) return;
        GetState(bar).Attach();
    }

    private static void OnAnySizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not ProgressBar bar) return;
        GetState(bar).Attach();
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is ProgressBar bar && States.TryGetValue(bar, out var state))
            state.Detach();
    }

    private static void SetActive(State state, bool active)
    {
        if (active)
        {
            state.EnsureStarted();
            if (!Active.Any(w => w.TryGetTarget(out var target) && ReferenceEquals(target, state)))
                Active.Add(new WeakReference<State>(state));
        }
        else
        {
            Active.RemoveAll(w => !w.TryGetTarget(out var target) || ReferenceEquals(target, state));
        }

        if (Active.Count > 0 && !_renderingHooked)
        {
            _renderingHooked = true;
            CompositionTarget.Rendering += OnRendering;
        }
        else if (Active.Count == 0 && _renderingHooked)
        {
            _renderingHooked = false;
            CompositionTarget.Rendering -= OnRendering;
        }
    }

    private static void OnRendering(object? sender, EventArgs e)
    {
        for (var i = Active.Count - 1; i >= 0; i--)
        {
            if (!Active[i].TryGetTarget(out var state) || !state.Tick())
            {
                Active.RemoveAt(i);
            }
        }

        if (Active.Count == 0 && _renderingHooked)
        {
            _renderingHooked = false;
            CompositionTarget.Rendering -= OnRendering;
        }
    }

    /// <summary>无分配三次贝塞尔缓动求解（Newton 迭代 5 次足够亚像素精度）。</summary>
    private static double CubicBezier(double x, double x1, double y1, double x2, double y2)
    {
        if (x <= 0.0) return 0.0;
        if (x >= 1.0) return 1.0;

        var cx = 3.0 * x1;
        var bx = 3.0 * (x2 - x1) - cx;
        var ax = 1.0 - cx - bx;

        var cy = 3.0 * y1;
        var by = 3.0 * (y2 - y1) - cy;
        var ay = 1.0 - cy - by;

        var t = x;
        for (var i = 0; i < 5; i++)
        {
            var err = ((ax * t + bx) * t + cx) * t - x;
            var d = (3.0 * ax * t + 2.0 * bx) * t + cx;
            if (Math.Abs(d) < 1e-6) break;
            t -= err / d;
            t = Math.Clamp(t, 0.0, 1.0);
        }

        return ((ay * t + by) * t + cy) * t;
    }

    private static double SegmentEdge(double u, double start, double end, double x1, double y1, double x2, double y2)
    {
        if (u <= start) return 0.0;
        if (u >= end) return 1.0;
        return CubicBezier((u - start) / (end - start), x1, y1, x2, y2);
    }

    /// <summary>主段：舒展滑过（u ∈ [0.00, 0.62]）。</summary>
    private static (double Left, double Right) SamplePrimary(double u)
    {
        var right = SegmentEdge(u, 0.00, 0.44, 0.22, 0.0, 0.16, 1.0);
        var left = SegmentEdge(u, 0.16, 0.62, 0.42, 0.0, 0.20, 1.0);
        return (left, right);
    }

    /// <summary>尾段：略快衔接（u ∈ [0.50, 1.00]），与主段错开，不挤成一团。</summary>
    private static (double Left, double Right) SampleSecondary(double u)
    {
        var right = SegmentEdge(u, 0.50, 0.80, 0.20, 0.0, 0.20, 1.0);
        var left = SegmentEdge(u, 0.66, 1.00, 0.45, 0.0, 0.35, 1.0);
        return (left, right);
    }

    private sealed class State
    {
        private readonly ProgressBar _bar;
        private readonly DependencyPropertyDescriptor? _indeterminateDesc;
        private readonly Stopwatch _clock = new();
        private Border? _track;
        private Border? _indicator;
        private Border? _bar1;
        private Border? _bar2;
        private TranslateTransform? _tx1;
        private TranslateTransform? _tx2;
        private double _lastClipW = -1;
        private double _lastClipH = -1;
        private bool _attached;

        public State(ProgressBar bar)
        {
            _bar = bar;
            _indeterminateDesc = DependencyPropertyDescriptor.FromProperty(
                ProgressBar.IsIndeterminateProperty, typeof(ProgressBar));
        }

        public void Attach()
        {
            if (_attached)
            {
                ResolveParts();
                Sync();
                return;
            }

            _attached = true;
            _indeterminateDesc?.AddValueChanged(_bar, OnStateChanged);
            _bar.IsVisibleChanged += OnVisibleChanged;
            _bar.SizeChanged += OnSizeChanged;
            ResolveParts();
            Sync();
        }

        public void Detach()
        {
            if (!_attached) return;
            _attached = false;
            _indeterminateDesc?.RemoveValueChanged(_bar, OnStateChanged);
            _bar.IsVisibleChanged -= OnVisibleChanged;
            _bar.SizeChanged -= OnSizeChanged;
            _clock.Reset();
            ResetVisual();
            SetActive(this, false);
        }

        public void EnsureStarted()
        {
            if (!_clock.IsRunning)
                _clock.Restart();
        }

        private void OnStateChanged(object? sender, EventArgs e) => Sync();

        private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => Sync();

        private void OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateTrackClip();
            if (_attached && _bar.IsIndeterminate && _bar.IsVisible)
                Tick();
        }

        private void ResolveParts()
        {
            _bar.ApplyTemplate();
            _track = _bar.Template?.FindName("PART_Track", _bar) as Border;
            _indicator = _bar.Template?.FindName("PART_Indicator", _bar) as Border;
            _bar1 = _bar.Template?.FindName("PART_IndeterminateBar", _bar) as Border;
            _bar2 = _bar.Template?.FindName("PART_IndeterminateBar2", _bar) as Border;

            _tx1 = EnsureTranslate(_bar1);
            _tx2 = EnsureTranslate(_bar2);
            UpdateTrackClip();
        }

        private static TranslateTransform? EnsureTranslate(Border? border)
        {
            if (border is null) return null;
            if (border.RenderTransform is TranslateTransform existing) return existing;
            var tx = new TranslateTransform();
            border.RenderTransform = tx;
            return tx;
        }

        private void UpdateTrackClip()
        {
            if (_track is null) return;
            var w = _track.ActualWidth;
            var h = _track.ActualHeight;
            if (w <= 0.5 || h <= 0.5) return;
            if (Math.Abs(w - _lastClipW) < 0.25 && Math.Abs(h - _lastClipH) < 0.25) return;
            _lastClipW = w;
            _lastClipH = h;
            var r = Math.Min(_track.CornerRadius.TopLeft, h * 0.5);
            _track.Clip = new RectangleGeometry(new Rect(0, 0, w, h), r, r);
        }

        private void Sync()
        {
            if (!_attached)
            {
                SetActive(this, false);
                return;
            }

            ResolveParts();

            var running = _bar.IsIndeterminate && _bar.IsVisible;
            if (!running)
            {
                _clock.Reset();
                ResetVisual();
                SetActive(this, false);
                return;
            }

            if (_indicator is not null)
                _indicator.Opacity = 0;

            EnsureStarted();
            Tick();
            SetActive(this, MotionEngine.Enabled);
        }

        private void ResetVisual()
        {
            ApplySegment(_bar1, _tx1, 0, 0, 0);
            ApplySegment(_bar2, _tx2, 0, 0, 0);
            if (_indicator is not null && !_bar.IsIndeterminate)
                _indicator.ClearValue(UIElement.OpacityProperty);
        }

        private static void ApplySegment(Border? bar, TranslateTransform? tx, double trackWidth, double left, double right, double activeOpacity = 1.0)
        {
            if (bar is null || tx is null) return;
            var span = right - left;
            if (trackWidth <= 0.5 || span <= 0.004)
            {
                bar.Width = 0;
                tx.X = 0;
                bar.Opacity = 0;
                return;
            }

            tx.X = left * trackWidth;
            bar.Width = Math.Max(0, span * trackWidth);
            bar.Opacity = activeOpacity;
        }

        public bool Tick()
        {
            if (!_attached || !_bar.IsVisible || !_bar.IsIndeterminate)
            {
                _clock.Reset();
                ResetVisual();
                return false;
            }

            if (_track is null || _bar1 is null || _tx1 is null)
                ResolveParts();

            if (_track is null || _bar1 is null || _tx1 is null)
                return true;

            var trackWidth = _track.ActualWidth;
            if (trackWidth <= 0.5) return true;
            UpdateTrackClip();

            if (!MotionEngine.Enabled)
            {
                // 全局关掉动画时停在居中静态胶囊，不空转渲染帧。
                ApplySegment(_bar1, _tx1, trackWidth, 0.28, 0.72, 1.0);
                ApplySegment(_bar2, _tx2, trackWidth, 0, 0, 0);
                return false;
            }

            var u = ((_clock.Elapsed.TotalMilliseconds + 260.0) % CycleMs) / CycleMs;
            var (l1, r1) = SamplePrimary(u);
            var (l2, r2) = SampleSecondary(u);

            ApplySegment(_bar1, _tx1, trackWidth, l1, r1, 1.0);
            ApplySegment(_bar2, _tx2, trackWidth, l2, r2, 0.82);
            return true;
        }
    }
}
