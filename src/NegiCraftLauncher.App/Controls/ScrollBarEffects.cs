using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NegiCraftLauncher.Theme;

namespace NegiCraftLauncher.App.Controls;

/// <summary>
/// 全局滚动条动效（对齐下载页游戏版本列表的细条悬浮风格）：
/// <list type="bullet">
/// <item><b>闲置自动淡出</b>：鼠标悬停滚动区域/滚动条、拖动滑块或正在滚动时平滑显形，
///   停止滚动 800ms 后平滑收起。</item>
/// <item><b>滚动拉伸回弹</b>：滚动时滑块沿滚动方向按速度产生轻微弹性拉伸（交叉轴微收），
///   停下来后平滑回缩到原始比例；靠近顶/底边自动收敛，不顶出轨道。</item>
/// </list>
/// </summary>
public static class ScrollBarEffects
{
    private const double IdleHideMs = 800.0;
    private const double FadeInSpeed = 16.0;
    private const double FadeOutSpeed = 7.5;
    private const double StretchAttackSpeed = 18.0;
    private const double StretchReturnSpeed = 8.0;
    private const double SpeedDecayRate = 12.0;
    private const double FullStretchSpeed = 1200.0; // DIP/s

    private static readonly ConditionalWeakTable<ScrollBar, State> States = new();
    private static bool _registered;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;

        EventManager.RegisterClassHandler(
            typeof(ScrollBar), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnScrollBarLoaded));

        EventManager.RegisterClassHandler(
            typeof(ScrollBar), FrameworkElement.UnloadedEvent,
            new RoutedEventHandler(OnScrollBarUnloaded));

        EventManager.RegisterClassHandler(
            typeof(ScrollBar), RangeBase.ValueChangedEvent,
            new RoutedPropertyChangedEventHandler<double>(OnScrollBarValueChanged));

        EventManager.RegisterClassHandler(
            typeof(ScrollBar), UIElement.MouseEnterEvent,
            new MouseEventHandler(OnScrollBarHoverChanged));

        EventManager.RegisterClassHandler(
            typeof(ScrollBar), UIElement.MouseLeaveEvent,
            new MouseEventHandler(OnScrollBarHoverChanged));

        EventManager.RegisterClassHandler(
            typeof(ScrollBar), Thumb.DragStartedEvent,
            new DragStartedEventHandler(OnThumbDragStarted));

        EventManager.RegisterClassHandler(
            typeof(ScrollBar), Thumb.DragCompletedEvent,
            new DragCompletedEventHandler(OnThumbDragCompleted));

        EventManager.RegisterClassHandler(
            typeof(ScrollViewer), UIElement.MouseEnterEvent,
            new MouseEventHandler(OnScrollViewerHoverChanged));

        EventManager.RegisterClassHandler(
            typeof(ScrollViewer), UIElement.MouseLeaveEvent,
            new MouseEventHandler(OnScrollViewerHoverChanged));
    }

    private static State GetState(ScrollBar sb) =>
        States.GetValue(sb, static item => new State(item));

    private static void OnScrollBarLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ScrollBar sb) return;
        var state = GetState(sb);
        state.OnLoaded();
    }

    private static void OnScrollBarUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is ScrollBar sb && States.TryGetValue(sb, out var state))
            state.Reset();
    }

    private static void OnScrollBarValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (sender is not ScrollBar sb || !sb.IsLoaded || !sb.IsVisible) return;
        if (sb.Maximum <= sb.Minimum + 0.5) return;
        var delta = Math.Abs(e.NewValue - e.OldValue);
        if (delta < 0.05) return;

        GetState(sb).NotifyScroll(delta);
    }

    private static void OnScrollBarHoverChanged(object sender, MouseEventArgs e)
    {
        if (sender is ScrollBar sb)
            GetState(sb).RefreshVisibility();
    }

    private static void OnThumbDragStarted(object sender, DragStartedEventArgs e)
    {
        if (sender is ScrollBar sb)
            GetState(sb).SetThumbDragging(true);
    }

    private static void OnThumbDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (sender is ScrollBar sb)
            GetState(sb).SetThumbDragging(false);
    }

    private static void OnScrollViewerHoverChanged(object sender, MouseEventArgs e)
    {
        if (sender is not ScrollViewer sv) return;
        if (sv.Template?.FindName("PART_VerticalScrollBar", sv) is ScrollBar vBar)
            GetState(vBar).SetHostHovered(sv.IsMouseOver);
        if (sv.Template?.FindName("PART_HorizontalScrollBar", sv) is ScrollBar hBar)
            GetState(hBar).SetHostHovered(sv.IsMouseOver);
    }

    private sealed class State
    {
        private readonly ScrollBar _sb;
        private readonly DispatcherTimer _idleTimer;
        private ScaleTransform? _scale;
        private FrameworkElement? _visual;
        private FrameworkElement? _parentHost;

        private bool _hostHovered;
        private bool _thumbDragging;
        private bool _recentlyScrolled;
        private bool _animating;
        private long _lastFrameTicks;
        private long _lastScrollTicks;
        private double _speed;
        private double _extraPx;
        private double _opacity;

        public State(ScrollBar sb)
        {
            _sb = sb;
            _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(IdleHideMs) };
            _idleTimer.Tick += (_, _) =>
            {
                _idleTimer.Stop();
                _recentlyScrolled = false;
                EnsureAnimating();
            };
        }

        public void OnLoaded()
        {
            EnsureVisual();

            // 独立的叠加滚动条（如 DlListScrollBar）：顺便监听直接父容器悬停
            if (_sb.TemplatedParent is not ScrollViewer &&
                VisualTreeHelper.GetParent(_sb) is FrameworkElement parent &&
                !ReferenceEquals(parent, _parentHost))
            {
                DetachParentHover();
                _parentHost = parent;
                _parentHost.MouseEnter += OnParentHover;
                _parentHost.MouseLeave += OnParentHover;
                _hostHovered = _parentHost.IsMouseOver;
            }
            else if (_sb.TemplatedParent is ScrollViewer sv)
            {
                _hostHovered = sv.IsMouseOver;
            }

            _opacity = ShouldShow() ? 1.0 : 0.0;
            _sb.Opacity = _opacity;
        }

        private void OnParentHover(object sender, MouseEventArgs e)
        {
            _hostHovered = _parentHost?.IsMouseOver ?? false;
            EnsureAnimating();
        }

        private void DetachParentHover()
        {
            if (_parentHost is null) return;
            _parentHost.MouseEnter -= OnParentHover;
            _parentHost.MouseLeave -= OnParentHover;
            _parentHost = null;
        }

        public void SetHostHovered(bool hovered)
        {
            if (_hostHovered == hovered) return;
            _hostHovered = hovered;
            EnsureAnimating();
        }

        public void SetThumbDragging(bool dragging)
        {
            _thumbDragging = dragging;
            EnsureAnimating();
        }

        public void RefreshVisibility() => EnsureAnimating();

        public void NotifyScroll(double delta)
        {
            var now = Stopwatch.GetTimestamp();
            var dt = _lastScrollTicks == 0
                ? 0.016
                : Math.Clamp((double)(now - _lastScrollTicks) / Stopwatch.Frequency, 0.008, 0.08);
            _lastScrollTicks = now;

            var instSpeed = Math.Min(delta / dt, FullStretchSpeed * 2.5);
            // EMA 平滑：单格滚轮也有清晰的拉伸起伏，连滚不闪烁
            _speed = _speed + (instSpeed - _speed) * 0.45;

            _recentlyScrolled = true;
            _idleTimer.Stop();
            _idleTimer.Start();

            EnsureAnimating();
        }

        public void Reset()
        {
            _idleTimer.Stop();
            DetachParentHover();
            _recentlyScrolled = false;
            _thumbDragging = false;
            _speed = 0;
            _extraPx = 0;
            StopAnimation();
            ApplyScale(1.0, 1.0);
        }

        private bool ShouldShow() =>
            _sb.IsMouseOver || _thumbDragging || _hostHovered || _recentlyScrolled || Negi.GetOn(_sb);

        private void EnsureAnimating()
        {
            if (_animating || !_sb.IsLoaded) return;
            _animating = true;
            _lastFrameTicks = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnRendering;
        }

        private void StopAnimation()
        {
            if (!_animating) return;
            _animating = false;
            CompositionTarget.Rendering -= OnRendering;
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            if (!_sb.IsVisible)
            {
                _speed = 0;
                _extraPx = 0;
                ApplyScale(1.0, 1.0);
                StopAnimation();
                return;
            }

            var now = Stopwatch.GetTimestamp();
            var dt = (double)(now - _lastFrameTicks) / Stopwatch.Frequency;
            _lastFrameTicks = now;
            if (dt <= 0) return;
            if (dt > 0.05) dt = 0.05;

            var active = false;

            // 1. 透明度平滑显隐
            var targetOpacity = ShouldShow() ? 1.0 : 0.0;
            if (Math.Abs(targetOpacity - _opacity) > 0.005)
            {
                if (!MotionEngine.Enabled)
                {
                    _opacity = targetOpacity;
                }
                else
                {
                    var speed = targetOpacity > _opacity ? FadeInSpeed : FadeOutSpeed;
                    _opacity += (targetOpacity - _opacity) * (1.0 - Math.Exp(-speed * dt));
                    if (Math.Abs(targetOpacity - _opacity) <= 0.005) _opacity = targetOpacity;
                    else active = true;
                }
                _sb.Opacity = _opacity;
            }

            // 2. 滑块弹性拉伸与回缩
            var sinceScroll = _lastScrollTicks == 0
                ? 1.0
                : (double)(now - _lastScrollTicks) / Stopwatch.Frequency;
            if (sinceScroll > 0.045)
                _speed *= Math.Exp(-SpeedDecayRate * dt);
            if (_speed < 5.0) _speed = 0;

            EnsureVisual();
            var vertical = _sb.Orientation == Orientation.Vertical;
            var thumbLen = _visual is null ? 0 : (vertical ? _visual.ActualHeight : _visual.ActualWidth);

            double targetExtra = 0;
            if (MotionEngine.Enabled && thumbLen > 2.0 && _speed > 0)
            {
                var nearEdge = _sb.Value <= _sb.Minimum + 1.0 || _sb.Value >= _sb.Maximum - 1.0;
                if (!nearEdge)
                {
                    var u = Math.Clamp(_speed / FullStretchSpeed, 0.0, 1.0);
                    var eased = 1.0 - (1.0 - u) * (1.0 - u);
                    if (_thumbDragging) eased *= 0.30;
                    var maxExtra = Math.Clamp(thumbLen * 0.42, 8.0, 32.0);
                    targetExtra = eased * maxExtra;
                }
            }

            if (!MotionEngine.Enabled)
            {
                _extraPx = 0;
                ApplyScale(1.0, 1.0);
            }
            else if (Math.Abs(targetExtra - _extraPx) > 0.1 || _extraPx > 0.1)
            {
                var stretchSpeed = targetExtra > _extraPx ? StretchAttackSpeed : StretchReturnSpeed;
                _extraPx += (targetExtra - _extraPx) * (1.0 - Math.Exp(-stretchSpeed * dt));
                if (_extraPx < 0.15 && targetExtra < 0.15)
                {
                    _extraPx = 0;
                    ApplyScale(1.0, 1.0);
                }
                else
                {
                    var ratio = _extraPx / Math.Max(thumbLen, 1.0);
                    var scaleMain = 1.0 + ratio;
                    var scaleCross = Math.Max(0.76, 1.0 - ratio * 0.25);
                    if (vertical) ApplyScale(scaleCross, scaleMain);
                    else ApplyScale(scaleMain, scaleCross);
                    active = true;
                }
            }

            if (_speed > 0) active = true;
            if (!active) StopAnimation();
        }

        private void EnsureVisual()
        {
            if (_visual is not null) return;
            if (_sb.Template?.FindName("PART_Track", _sb) is not Track { Thumb: { } thumb }) return;

            var target = thumb.Template?.FindName("ThumbBar", thumb) as FrameworkElement ?? thumb;
            _visual = target;
            _scale = new ScaleTransform(1.0, 1.0);
            _visual.RenderTransformOrigin = new Point(0.5, 0.5);
            _visual.RenderTransform = _scale;
        }

        private void ApplyScale(double sx, double sy)
        {
            if (_scale is null) return;
            _scale.ScaleX = sx;
            _scale.ScaleY = sy;
        }
    }
}
