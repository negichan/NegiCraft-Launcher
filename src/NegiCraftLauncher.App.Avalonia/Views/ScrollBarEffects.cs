using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace NegiCraftLauncher.App.Avalonia.Views;

/// <summary>
/// 全局滚动条动效（与 WPF 侧 <c>App/Controls/ScrollBarEffects.cs</c> 对齐）：
/// <list type="bullet">
/// <item><b>闲置自动淡出</b>：鼠标悬停滚动区域/滚动条、拖动滑块或正在滚动时平滑显形，
///   停止滚动 800ms 后平滑收起。</item>
/// <item><b>滚动拉伸回弹</b>：滚动时滑块沿滚动方向按速度轻微弹性拉伸（交叉轴微收），
///   停下来后平滑回缩到原始比例。</item>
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
    private const double FullStretchSpeed = 1200.0;

    private static readonly ConditionalWeakTable<ScrollBar, State> States = new();
    private static bool _registered;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;

        Control.LoadedEvent.AddClassHandler<ScrollBar>(OnScrollBarLoaded);
        Control.UnloadedEvent.AddClassHandler<ScrollBar>(OnScrollBarUnloaded);
        RangeBase.ValueChangedEvent.AddClassHandler<ScrollBar>(OnScrollBarValueChanged);
        InputElement.PointerEnteredEvent.AddClassHandler<ScrollBar>(OnScrollBarHoverChanged);
        InputElement.PointerExitedEvent.AddClassHandler<ScrollBar>(OnScrollBarHoverChanged);
        Thumb.DragStartedEvent.AddClassHandler<ScrollBar>(OnThumbDragStarted);
        Thumb.DragCompletedEvent.AddClassHandler<ScrollBar>(OnThumbDragCompleted);
        InputElement.PointerEnteredEvent.AddClassHandler<ScrollViewer>(OnScrollViewerHoverChanged);
        InputElement.PointerExitedEvent.AddClassHandler<ScrollViewer>(OnScrollViewerHoverChanged);
    }

    private static State GetState(ScrollBar sb) =>
        States.GetValue(sb, static item => new State(item));

    private static void OnScrollBarLoaded(ScrollBar sb, RoutedEventArgs e) =>
        GetState(sb).OnLoaded();

    private static void OnScrollBarUnloaded(ScrollBar sb, RoutedEventArgs e)
    {
        if (States.TryGetValue(sb, out var state))
            state.Reset();
    }

    private static void OnScrollBarValueChanged(ScrollBar sb, RangeBaseValueChangedEventArgs e)
    {
        if (!sb.IsLoaded || !sb.IsVisible) return;
        if (sb.Maximum <= sb.Minimum + 0.5) return;
        var delta = Math.Abs(e.NewValue - e.OldValue);
        if (delta < 0.05) return;

        GetState(sb).NotifyScroll(delta);
    }

    private static void OnScrollBarHoverChanged(ScrollBar sb, PointerEventArgs e) =>
        GetState(sb).RefreshVisibility();

    private static void OnThumbDragStarted(ScrollBar sb, VectorEventArgs e) =>
        GetState(sb).SetThumbDragging(true);

    private static void OnThumbDragCompleted(ScrollBar sb, VectorEventArgs e) =>
        GetState(sb).SetThumbDragging(false);

    private static void OnScrollViewerHoverChanged(ScrollViewer sv, PointerEventArgs e)
    {
        foreach (var sb in sv.GetVisualDescendants().OfType<ScrollBar>())
        {
            if (sb.TemplatedParent == sv)
                GetState(sb).SetHostHovered(sv.IsPointerOver);
        }
    }

    private sealed class State
    {
        private readonly ScrollBar _sb;
        private readonly DispatcherTimer _idleTimer;
        private readonly DispatcherTimer _frameTimer;
        private ScaleTransform? _scale;
        private Control? _visual;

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
            _frameTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, OnTick);
        }

        public void OnLoaded()
        {
            EnsureVisual();
            if (_sb.TemplatedParent is ScrollViewer sv)
                _hostHovered = sv.IsPointerOver;

            _opacity = ShouldShow() ? 1.0 : 0.0;
            _sb.Opacity = _opacity;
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
            _speed = _speed + (instSpeed - _speed) * 0.45;

            _recentlyScrolled = true;
            _idleTimer.Stop();
            _idleTimer.Start();

            EnsureAnimating();
        }

        public void Reset()
        {
            _idleTimer.Stop();
            _recentlyScrolled = false;
            _thumbDragging = false;
            _speed = 0;
            _extraPx = 0;
            StopAnimation();
            ApplyScale(1.0, 1.0);
        }

        private bool ShouldShow() =>
            _sb.IsPointerOver || _thumbDragging || _hostHovered || _recentlyScrolled;

        private void EnsureAnimating()
        {
            if (_animating || !_sb.IsLoaded) return;
            _animating = true;
            _lastFrameTicks = Stopwatch.GetTimestamp();
            _frameTimer.Start();
        }

        private void StopAnimation()
        {
            if (!_animating) return;
            _animating = false;
            _frameTimer.Stop();
        }

        private void OnTick(object? sender, EventArgs e)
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

            var targetOpacity = ShouldShow() ? 1.0 : 0.0;
            if (Math.Abs(targetOpacity - _opacity) > 0.005)
            {
                if (!PageTransition.ShouldAnimate)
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

            var sinceScroll = _lastScrollTicks == 0
                ? 1.0
                : (double)(now - _lastScrollTicks) / Stopwatch.Frequency;
            if (sinceScroll > 0.045)
                _speed *= Math.Exp(-SpeedDecayRate * dt);
            if (_speed < 5.0) _speed = 0;

            EnsureVisual();
            var vertical = _sb.Orientation == Orientation.Vertical;
            var thumbLen = _visual is null ? 0 : (vertical ? _visual.Bounds.Height : _visual.Bounds.Width);

            double targetExtra = 0;
            if (PageTransition.ShouldAnimate && thumbLen > 2.0 && _speed > 0)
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

            if (!PageTransition.ShouldAnimate)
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
            var thumb = _sb.GetVisualDescendants().OfType<Thumb>().FirstOrDefault();
            if (thumb is null) return;

            var target = thumb.GetVisualDescendants()
                .OfType<Border>()
                .FirstOrDefault(b => b.Name == "ThumbBar") ?? (Control)thumb;

            _visual = target;
            _scale = new ScaleTransform(1.0, 1.0);
            _visual.RenderTransformOrigin = RelativePoint.Center;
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
