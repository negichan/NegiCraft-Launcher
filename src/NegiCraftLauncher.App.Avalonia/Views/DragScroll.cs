using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace NegiCraftLauncher.App.Avalonia.Views;

/// <summary>
/// 全局列表滚动增强（与 WPF 侧 <c>App/Controls/DragScroll.cs</c> 对齐）：
/// <list type="bullet">
/// <item><b>滚轮可靠响应 + 平滑滚动</b>：在 <see cref="ScrollViewer"/> 的隧道阶段接管滚轮，
///   避免内嵌不可滚动的输入框 / 子容器把滚轮吞掉。</item>
/// <item><b>拖拽滑动 + 惯性</b>：按住左键拖拽列表，位移超过阈值后才捕获指针并取消子按钮按下态，
///   不影响点击、双击和右键菜单。</item>
/// </list>
/// </summary>
public static class DragScroll
{
    private const double DragThreshold = 6.0;
    private const double WheelStep = 72.0;
    private const double WheelSmoothSpeed = 14.0;
    private const double InertiaDecay = 5.5;
    private const double MinVelocity = 12.0;
    private const double MinReleaseSpeed = 60.0;
    private const double MaxVelocity = 4200.0;
    private const double SampleWindowSeconds = 0.10;
    private const double MaxReleasePauseSeconds = 0.08;

    private static readonly ConditionalWeakTable<ScrollViewer, State> States = new();
    private static bool _registered;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;

        InputElement.PointerWheelChangedEvent.AddClassHandler<ScrollViewer>(
            OnPointerWheelChanged, RoutingStrategies.Tunnel);

        InputElement.PointerPressedEvent.AddClassHandler<ScrollViewer>(
            OnPointerPressed, RoutingStrategies.Tunnel);

        InputElement.PointerMovedEvent.AddClassHandler<ScrollViewer>(
            OnPointerMoved, RoutingStrategies.Tunnel);

        InputElement.PointerReleasedEvent.AddClassHandler<ScrollViewer>(
            OnPointerReleased, RoutingStrategies.Tunnel);

        InputElement.PointerCaptureLostEvent.AddClassHandler<ScrollViewer>(
            OnPointerCaptureLost);

        Control.UnloadedEvent.AddClassHandler<ScrollViewer>(
            OnUnloaded);
    }

    private static bool IsTextEditorHost(ScrollViewer sv) =>
        sv.TemplatedParent is TextBox;

    private static bool CanScrollVertical(ScrollViewer sv) =>
        sv.Extent.Height - sv.Viewport.Height > 0.5;

    private static bool CanScrollHorizontal(ScrollViewer sv) =>
        sv.Extent.Width - sv.Viewport.Width > 0.5;

    private static double MaxOffsetX(ScrollViewer sv) =>
        Math.Max(0, sv.Extent.Width - sv.Viewport.Width);

    private static double MaxOffsetY(ScrollViewer sv) =>
        Math.Max(0, sv.Extent.Height - sv.Viewport.Height);

    private static bool HasRoomInDirection(double offset, double max, double delta) =>
        delta < 0 ? offset < max - 0.5 : offset > 0.5;

    private static bool HasScrollableDescendant(ScrollViewer outer, object? source, double delta, bool horizontal)
    {
        for (var node = source as Visual; node is not null && node != outer; node = node.GetVisualParent())
        {
            if (node is ScrollViewer inner && !IsTextEditorHost(inner))
            {
                if (horizontal)
                {
                    if (CanScrollHorizontal(inner) && HasRoomInDirection(inner.Offset.X, MaxOffsetX(inner), delta))
                        return true;
                }
                else
                {
                    if (CanScrollVertical(inner) && HasRoomInDirection(inner.Offset.Y, MaxOffsetY(inner), delta))
                        return true;
                }
            }
        }
        return false;
    }

    private static bool HasScrollableAncestor(ScrollViewer inner, double delta, bool horizontal)
    {
        for (var node = inner.GetVisualParent(); node is not null; node = node.GetVisualParent())
        {
            if (node is ScrollViewer outer && !IsTextEditorHost(outer))
            {
                if (horizontal)
                {
                    if (CanScrollHorizontal(outer) && HasRoomInDirection(outer.Offset.X, MaxOffsetX(outer), delta))
                        return true;
                }
                else
                {
                    if (CanScrollVertical(outer) && HasRoomInDirection(outer.Offset.Y, MaxOffsetY(outer), delta))
                        return true;
                }
            }
        }
        return false;
    }

    private static bool ShouldIgnoreDragSource(ScrollViewer sv, object? source)
    {
        for (var node = source as Visual; node is not null && node != sv; node = node.GetVisualParent())
        {
            if (node is TextBox or Slider or ScrollBar or Thumb)
                return true;
        }
        return false;
    }

    private static State GetState(ScrollViewer sv) =>
        States.GetValue(sv, static item => new State(item));

    private static void OnPointerWheelChanged(ScrollViewer sv, PointerWheelEventArgs e)
    {
        if (e.Handled || !sv.IsVisible || IsTextEditorHost(sv)) return;

        var horizontal = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y)
                         || ((e.KeyModifiers & KeyModifiers.Shift) != 0 && CanScrollHorizontal(sv));
        var rawDelta = horizontal
            ? (Math.Abs(e.Delta.X) > 0.001 ? e.Delta.X : e.Delta.Y)
            : e.Delta.Y;
        if (Math.Abs(rawDelta) < 0.001) return;

        if (!horizontal && !CanScrollVertical(sv)) return;
        if (horizontal && !CanScrollHorizontal(sv)) return;

        if (HasScrollableDescendant(sv, e.Source, rawDelta, horizontal))
            return;

        var state = GetState(sv);
        if (state.IsDragging)
        {
            e.Handled = true;
            return;
        }
        var current = horizontal ? sv.Offset.X : sv.Offset.Y;
        var max = horizontal ? MaxOffsetX(sv) : MaxOffsetY(sv);
        var atEdge = rawDelta < 0 ? current >= max - 0.5 : current <= 0.5;
        if (atEdge && !state.IsWheelActive(horizontal) && HasScrollableAncestor(sv, rawDelta, horizontal))
            return;

        state.AddWheelDelta(-rawDelta * WheelStep, horizontal);
        e.Handled = true;
    }

    private static void OnPointerPressed(ScrollViewer sv, PointerPressedEventArgs e)
    {
        if (!sv.IsVisible || IsTextEditorHost(sv)) return;
        if (!CanScrollVertical(sv) && !CanScrollHorizontal(sv)) return;
        if (e.Pointer.Type != PointerType.Mouse) return;

        var point = e.GetCurrentPoint(sv);
        if (!point.Properties.IsLeftButtonPressed) return;
        if (ShouldIgnoreDragSource(sv, e.Source)) return;

        var state = GetState(sv);
        if (e.ClickCount > 1 && !state.IsDragging)
        {
            state.StopAnimation();
            return;
        }

        state.BeginTrack(point.Position, e.Pointer);
    }

    private static void OnPointerMoved(ScrollViewer sv, PointerEventArgs e)
    {
        if (!States.TryGetValue(sv, out var state) || !state.IsTracking) return;

        var point = e.GetCurrentPoint(sv);
        if (!point.Properties.IsLeftButtonPressed)
        {
            state.CancelDrag();
            return;
        }

        if (state.HandleMove(point.Position, e.Pointer))
            e.Handled = true;
    }

    private static void OnPointerReleased(ScrollViewer sv, PointerReleasedEventArgs e)
    {
        if (!States.TryGetValue(sv, out var state) || !state.IsTracking) return;

        if (state.EndTrack(e.Pointer))
            e.Handled = true;
    }

    private static void OnPointerCaptureLost(ScrollViewer sv, PointerCaptureLostEventArgs e)
    {
        if (States.TryGetValue(sv, out var state) && state.IsDragging)
            state.CancelDrag();
    }

    private static void OnUnloaded(ScrollViewer sv, RoutedEventArgs e)
    {
        if (States.TryGetValue(sv, out var state))
            state.Reset();
    }

    private sealed class State
    {
        private readonly ScrollViewer _sv;
        private readonly List<(long Ticks, double X, double Y)> _samples = new(16);
        private readonly DispatcherTimer _timer;

        private Point _startPoint;
        private Vector _startOffset;
        private bool _dragAxisX;
        private bool _dragAxisY;
        private IPointer? _capturedPointer;

        private bool _animating;
        private long _lastFrameTicks;
        private double _velocityX;
        private double _velocityY;
        private double _wheelTargetX = double.NaN;
        private double _wheelTargetY = double.NaN;
        private double _prevOffsetX;
        private double _prevOffsetY;
        private double _lastWrittenX;
        private double _lastWrittenY;

        public bool IsTracking { get; private set; }
        public bool IsDragging { get; private set; }

        public State(ScrollViewer sv)
        {
            _sv = sv;
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, OnTick);
        }

        public bool IsWheelActive(bool horizontal) =>
            horizontal ? !double.IsNaN(_wheelTargetX) : !double.IsNaN(_wheelTargetY);

        public void BeginTrack(Point start, IPointer pointer)
        {
            StopAnimation();
            IsTracking = true;
            IsDragging = false;
            _startPoint = start;
            _startOffset = _sv.Offset;
            _dragAxisX = false;
            _dragAxisY = false;
            _capturedPointer = pointer;
            _samples.Clear();
            RecordSample(start);
        }

        public bool HandleMove(Point pos, IPointer pointer)
        {
            var dx = pos.X - _startPoint.X;
            var dy = pos.Y - _startPoint.Y;

            if (!IsDragging)
            {
                var canX = CanScrollHorizontal(_sv);
                var canY = CanScrollVertical(_sv);

                var startX = canX && Math.Abs(dx) >= DragThreshold;
                var startY = canY && Math.Abs(dy) >= DragThreshold;
                if (!startX && !startY)
                {
                    if (!canX || !canY) return false;
                    if (dx * dx + dy * dy < DragThreshold * DragThreshold) return false;
                }

                if (canX && canY)
                {
                    _dragAxisX = Math.Abs(dx) >= Math.Abs(dy);
                    _dragAxisY = !_dragAxisX;
                }
                else
                {
                    _dragAxisX = canX;
                    _dragAxisY = canY;
                }

                IsDragging = true;
                _startPoint = pos;
                _startOffset = _sv.Offset;
                _samples.Clear();
                RecordSample(pos);

                _capturedPointer = pointer;
                pointer.Capture(_sv);
                return true;
            }

            var targetX = _dragAxisX
                ? Math.Clamp(_startOffset.X - dx, 0, MaxOffsetX(_sv))
                : _sv.Offset.X;
            var targetY = _dragAxisY
                ? Math.Clamp(_startOffset.Y - dy, 0, MaxOffsetY(_sv))
                : _sv.Offset.Y;

            _prevOffsetX = _sv.Offset.X;
            _prevOffsetY = _sv.Offset.Y;
            _sv.Offset = new Vector(targetX, targetY);
            _lastWrittenX = targetX;
            _lastWrittenY = targetY;

            RecordSample(pos);
            return true;
        }

        public bool EndTrack(IPointer pointer)
        {
            if (!IsTracking) return false;

            var wasDragging = IsDragging;
            IsTracking = false;
            IsDragging = false;

            if (!wasDragging)
            {
                _capturedPointer = null;
                return false;
            }

            if (pointer.Captured == _sv) pointer.Capture(null);
            _capturedPointer = null;

            if (PageTransition.ShouldAnimate)
            {
                var (vx, vy) = ComputeReleaseVelocity();
                _velocityX = _dragAxisX ? vx : 0;
                _velocityY = _dragAxisY ? vy : 0;
                if (Math.Abs(_velocityX) >= MinReleaseSpeed || Math.Abs(_velocityY) >= MinReleaseSpeed)
                    EnsureAnimating();
            }

            return true;
        }

        public void CancelDrag()
        {
            IsTracking = false;
            if (!IsDragging)
            {
                _capturedPointer = null;
                return;
            }
            IsDragging = false;
            if (_capturedPointer?.Captured == _sv) _capturedPointer.Capture(null);
            _capturedPointer = null;
        }

        public void AddWheelDelta(double delta, bool horizontal)
        {
            _velocityX = 0;
            _velocityY = 0;

            if (horizontal)
            {
                var max = MaxOffsetX(_sv);
                var baseVal = double.IsNaN(_wheelTargetX) ? _sv.Offset.X : _wheelTargetX;
                var next = Math.Clamp(baseVal + delta, 0, max);
                if (!PageTransition.ShouldAnimate)
                {
                    _wheelTargetX = double.NaN;
                    _sv.Offset = new Vector(next, _sv.Offset.Y);
                    _prevOffsetX = _lastWrittenX = next;
                    return;
                }
                _wheelTargetX = next;
                _prevOffsetX = _lastWrittenX = _sv.Offset.X;
            }
            else
            {
                var max = MaxOffsetY(_sv);
                var baseVal = double.IsNaN(_wheelTargetY) ? _sv.Offset.Y : _wheelTargetY;
                var next = Math.Clamp(baseVal + delta, 0, max);
                if (!PageTransition.ShouldAnimate)
                {
                    _wheelTargetY = double.NaN;
                    _sv.Offset = new Vector(_sv.Offset.X, next);
                    _prevOffsetY = _lastWrittenY = next;
                    return;
                }
                _wheelTargetY = next;
                _prevOffsetY = _lastWrittenY = _sv.Offset.Y;
            }

            EnsureAnimating();
        }

        public void StopAnimation()
        {
            _velocityX = 0;
            _velocityY = 0;
            _wheelTargetX = double.NaN;
            _wheelTargetY = double.NaN;
            if (_animating)
            {
                _animating = false;
                _timer.Stop();
            }
        }

        public void Reset()
        {
            CancelDrag();
            StopAnimation();
        }

        private void EnsureAnimating()
        {
            if (_animating) return;
            _animating = true;
            _lastFrameTicks = Stopwatch.GetTimestamp();
            _prevOffsetX = _lastWrittenX = _sv.Offset.X;
            _prevOffsetY = _lastWrittenY = _sv.Offset.Y;
            _timer.Start();
        }

        private void OnTick(object? sender, EventArgs e)
        {
            if (!_sv.IsVisible)
            {
                StopAnimation();
                return;
            }

            var now = Stopwatch.GetTimestamp();
            var dt = (double)(now - _lastFrameTicks) / Stopwatch.Frequency;
            _lastFrameTicks = now;
            if (dt <= 0) return;
            if (dt > 0.05) dt = 0.05;

            var curX = _sv.Offset.X;
            var curY = _sv.Offset.Y;

            if (IsExternalJump(curX, _prevOffsetX, _lastWrittenX) ||
                IsExternalJump(curY, _prevOffsetY, _lastWrittenY))
            {
                StopAnimation();
                return;
            }

            var maxX = MaxOffsetX(_sv);
            var maxY = MaxOffsetY(_sv);
            var nextX = curX;
            var nextY = curY;
            var active = false;

            if (!double.IsNaN(_wheelTargetX))
            {
                _wheelTargetX = Math.Clamp(_wheelTargetX, 0, maxX);
                nextX = Approach(curX, _wheelTargetX, WheelSmoothSpeed, dt);
                if (Math.Abs(_wheelTargetX - nextX) < 0.5)
                {
                    nextX = _wheelTargetX;
                    _wheelTargetX = double.NaN;
                }
                else active = true;
            }
            if (!double.IsNaN(_wheelTargetY))
            {
                _wheelTargetY = Math.Clamp(_wheelTargetY, 0, maxY);
                nextY = Approach(curY, _wheelTargetY, WheelSmoothSpeed, dt);
                if (Math.Abs(_wheelTargetY - nextY) < 0.5)
                {
                    nextY = _wheelTargetY;
                    _wheelTargetY = double.NaN;
                }
                else active = true;
            }

            if (Math.Abs(_velocityX) >= MinVelocity)
            {
                nextX = Math.Clamp(curX + _velocityX * dt, 0, maxX);
                if (nextX <= 0.1 || nextX >= maxX - 0.1) _velocityX = 0;
                else
                {
                    _velocityX *= Math.Exp(-InertiaDecay * dt);
                    if (Math.Abs(_velocityX) >= MinVelocity) active = true;
                    else _velocityX = 0;
                }
            }
            if (Math.Abs(_velocityY) >= MinVelocity)
            {
                nextY = Math.Clamp(curY + _velocityY * dt, 0, maxY);
                if (nextY <= 0.1 || nextY >= maxY - 0.1) _velocityY = 0;
                else
                {
                    _velocityY *= Math.Exp(-InertiaDecay * dt);
                    if (Math.Abs(_velocityY) >= MinVelocity) active = true;
                    else _velocityY = 0;
                }
            }

            _prevOffsetX = curX;
            _prevOffsetY = curY;
            _sv.Offset = new Vector(nextX, nextY);
            _lastWrittenX = nextX;
            _lastWrittenY = nextY;

            if (!active) StopAnimation();
        }

        private static bool IsExternalJump(double current, double prev, double written)
        {
            var lo = Math.Min(prev, written) - 1.5;
            var hi = Math.Max(prev, written) + 1.5;
            return current < lo || current > hi;
        }

        private static double Approach(double current, double target, double speed, double dt) =>
            current + (target - current) * (1.0 - Math.Exp(-speed * dt));

        private void RecordSample(Point pos)
        {
            var now = Stopwatch.GetTimestamp();
            _samples.Add((now, pos.X, pos.Y));
            var cutoff = now - (long)(SampleWindowSeconds * Stopwatch.Frequency);
            while (_samples.Count > 2 && _samples[0].Ticks < cutoff)
                _samples.RemoveAt(0);
        }

        private (double Vx, double Vy) ComputeReleaseVelocity()
        {
            if (_samples.Count < 2) return (0, 0);

            var now = Stopwatch.GetTimestamp();
            var last = _samples[^1];
            var freq = (double)Stopwatch.Frequency;
            if ((now - last.Ticks) / freq > MaxReleasePauseSeconds) return (0, 0);

            var first = _samples[0];
            var elapsed = (last.Ticks - first.Ticks) / freq;
            if (elapsed <= 0.004) return (0, 0);

            var vx = Math.Clamp(-(last.X - first.X) / elapsed, -MaxVelocity, MaxVelocity);
            var vy = Math.Clamp(-(last.Y - first.Y) / elapsed, -MaxVelocity, MaxVelocity);
            return (vx, vy);
        }
    }
}
