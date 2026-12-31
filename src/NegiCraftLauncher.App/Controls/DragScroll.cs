using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NegiCraftLauncher.Theme;

namespace NegiCraftLauncher.App.Controls;

/// <summary>
/// 全局列表滚动增强：
/// <list type="bullet">
/// <item><b>滚轮可靠响应 + 平滑滚动</b>：在 <see cref="ScrollViewer"/> 的隧道阶段接管滚轮（避免内嵌不可滚动的
///   输入框 / 子容器把滚轮吞掉），并按比例支持高精度触控板/滚轮小步长。</item>
/// <item><b>拖拽滑动 + 惯性</b>：像游戏/移动端列表一样按住左键上下（或左右）拖拽列表；
///   位移超过阈值才捕获鼠标并取消子按钮的按下态，所以点击、双击、右键菜单完全不受影响。</item>
/// </list>
///
/// <para>通过类处理器一次挂载到所有 <see cref="ScrollViewer"/>，不用改主题模板源
/// （<c>Controls.xaml</c> 是 Avalonia 主题生成器的唯一源），也不会影响 <c>TextBox</c>
/// 的拖拽选字或 <c>Slider</c>/<c>ScrollBar</c> 自己的拖动。</para>
/// </summary>
public static class DragScroll
{
    private const double DragThreshold = 6.0;
    private const double WheelStep = 96.0;
    private const double WheelSmoothSpeed = 10.5;
    private const double InertiaDecay = 5.5;
    private const double MinVelocity = 12.0;
    private const double MinReleaseSpeed = 60.0;
    private const double MaxVelocity = 4200.0;
    private const double SampleWindowSeconds = 0.10;
    private const double MaxReleasePauseSeconds = 0.08;

    private static readonly ConditionalWeakTable<ScrollViewer, State> States = new();
    private static bool _registered;

    /// <summary>在某棵子树上禁用拖拽滚动（例如需要自己处理左键拖拽的区域）。</summary>
    public static readonly DependencyProperty IgnoreProperty =
        DependencyProperty.RegisterAttached(
            "Ignore", typeof(bool), typeof(DragScroll),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIgnore(DependencyObject target) => (bool)target.GetValue(IgnoreProperty);
    public static void SetIgnore(DependencyObject target, bool value) => target.SetValue(IgnoreProperty, value);

    public static void Register()
    {
        if (_registered) return;
        _registered = true;

        EventManager.RegisterClassHandler(
            typeof(ScrollViewer), UIElement.PreviewMouseWheelEvent,
            new MouseWheelEventHandler(OnPreviewMouseWheel));

        EventManager.RegisterClassHandler(
            typeof(ScrollViewer), UIElement.PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(OnPreviewMouseLeftButtonDown));

        EventManager.RegisterClassHandler(
            typeof(ScrollViewer), UIElement.PreviewMouseMoveEvent,
            new MouseEventHandler(OnPreviewMouseMove));

        EventManager.RegisterClassHandler(
            typeof(ScrollViewer), UIElement.PreviewMouseLeftButtonUpEvent,
            new MouseButtonEventHandler(OnPreviewMouseLeftButtonUp));

        EventManager.RegisterClassHandler(
            typeof(ScrollViewer), UIElement.LostMouseCaptureEvent,
            new MouseEventHandler(OnLostMouseCapture));

        EventManager.RegisterClassHandler(
            typeof(ScrollViewer), FrameworkElement.UnloadedEvent,
            new RoutedEventHandler(OnUnloaded));
    }

    private static bool IsTextEditorHost(ScrollViewer sv) =>
        sv.TemplatedParent is TextBoxBase or PasswordBox;

    private static bool IsItemUnitScroll(ScrollViewer sv) =>
        sv.CanContentScroll &&
        sv.TemplatedParent is ItemsControl ic &&
        VirtualizingPanel.GetScrollUnit(ic) == ScrollUnit.Item;

    private static bool CanScrollVertical(ScrollViewer sv) => sv.ScrollableHeight > 0.5;
    private static bool CanScrollHorizontal(ScrollViewer sv) => sv.ScrollableWidth > 0.5;

    private static bool HasScrollableDescendant(ScrollViewer outer, DependencyObject? source, int delta, bool horizontal)
    {
        for (var node = source; node is not null && node != outer; node = ParentOf(node))
        {
            if (node is ScrollViewer inner && !IsTextEditorHost(inner))
            {
                if (horizontal)
                {
                    if (CanScrollHorizontal(inner) && HasRoomInDirection(inner.HorizontalOffset, inner.ScrollableWidth, delta))
                        return true;
                }
                else
                {
                    if (CanScrollVertical(inner) && HasRoomInDirection(inner.VerticalOffset, inner.ScrollableHeight, delta))
                        return true;
                }
            }
        }
        return false;
    }

    private static bool HasScrollableAncestor(ScrollViewer inner, int delta, bool horizontal)
    {
        for (var node = ParentOf(inner); node is not null; node = ParentOf(node))
        {
            if (node is ScrollViewer outer && !IsTextEditorHost(outer))
            {
                if (horizontal)
                {
                    if (CanScrollHorizontal(outer) && HasRoomInDirection(outer.HorizontalOffset, outer.ScrollableWidth, delta))
                        return true;
                }
                else
                {
                    if (CanScrollVertical(outer) && HasRoomInDirection(outer.VerticalOffset, outer.ScrollableHeight, delta))
                        return true;
                }
            }
        }
        return false;
    }

    private static bool HasRoomInDirection(double offset, double max, int delta) =>
        delta < 0 ? offset < max - 0.5 : offset > 0.5;

    private static bool ShouldIgnoreDragSource(ScrollViewer sv, DependencyObject? source)
    {
        if (GetIgnore(sv)) return true;
        for (var node = source; node is not null && node != sv; node = ParentOf(node))
        {
            if (node is DependencyObject d && GetIgnore(d)) return true;
            if (node is TextBoxBase or PasswordBox or Slider or ScrollBar or Thumb)
                return true;
        }
        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject node)
    {
        if (node is Visual or System.Windows.Media.Media3D.Visual3D)
            return VisualTreeHelper.GetParent(node);
        return LogicalTreeHelper.GetParent(node);
    }

    private static State GetState(ScrollViewer sv) =>
        States.GetValue(sv, static item => new State(item));

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || e.Delta == 0) return;
        if (sender is not ScrollViewer sv || !sv.IsVisible) return;
        if (IsTextEditorHost(sv)) return;

        var horizontal = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 && CanScrollHorizontal(sv);
        if (!horizontal && !CanScrollVertical(sv))
        {
            // 当前 ScrollViewer 这条轴滚不动：如果是纯横向列表，不拦纵向滚轮；否则继续向上冒泡
            return;
        }

        // 若指针落在更里层且该方向还能滚的 ScrollViewer 里，优先让里层先滚
        if (HasScrollableDescendant(sv, e.OriginalSource as DependencyObject, e.Delta, horizontal))
            return;

        // 已经在顶/底边缘且外层还有可滚容器时，放行给外层
        var state = GetState(sv);
        if (state.IsDragging)
        {
            e.Handled = true;
            return;
        }
        var current = horizontal ? sv.HorizontalOffset : sv.VerticalOffset;
        var max = horizontal ? sv.ScrollableWidth : sv.ScrollableHeight;
        var atEdge = e.Delta < 0 ? current >= max - 0.5 : current <= 0.5;
        if (atEdge && !state.IsWheelActive(horizontal) && HasScrollableAncestor(sv, e.Delta, horizontal))
            return;

        if (IsItemUnitScroll(sv))
        {
            var lines = e.Delta < 0 ? 3 : -3;
            for (var i = 0; i < Math.Abs(lines); i++)
            {
                if (horizontal)
                {
                    if (lines > 0) sv.LineRight();
                    else sv.LineLeft();
                }
                else
                {
                    if (lines > 0) sv.LineDown();
                    else sv.LineUp();
                }
            }
            e.Handled = true;
            return;
        }

        var deltaOffset = -(e.Delta / 120.0) * WheelStep;
        state.AddWheelDelta(deltaOffset, horizontal);
        e.Handled = true;
    }

    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ScrollViewer sv || !sv.IsVisible) return;
        if (IsTextEditorHost(sv) || IsItemUnitScroll(sv)) return;
        if (!CanScrollVertical(sv) && !CanScrollHorizontal(sv)) return;
        if (ShouldIgnoreDragSource(sv, e.OriginalSource as DependencyObject)) return;

        var state = GetState(sv);
        // 双击时让第二击正常走双击启动语义（别启动拖拽跟踪）
        if (e.ClickCount > 1 && !state.IsDragging)
        {
            state.StopAnimation();
            return;
        }

        state.BeginTrack(e.GetPosition(sv));
    }

    private static void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not ScrollViewer sv) return;
        if (!States.TryGetValue(sv, out var state) || !state.IsTracking) return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            state.CancelDrag();
            return;
        }

        var pos = e.GetPosition(sv);
        if (state.HandleMove(pos))
            e.Handled = true;
    }

    private static void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ScrollViewer sv) return;
        if (!States.TryGetValue(sv, out var state) || !state.IsTracking) return;

        if (state.EndTrack())
            e.Handled = true;
    }

    private static void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (sender is not ScrollViewer sv) return;
        if (States.TryGetValue(sv, out var state) && state.IsDragging && e.OriginalSource == sv)
            state.CancelDrag();
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is ScrollViewer sv && States.TryGetValue(sv, out var state))
            state.Reset();
    }

    private sealed class State
    {
        private readonly ScrollViewer _sv;
        private readonly List<(long Ticks, double X, double Y)> _samples = new(16);

        private Point _startPoint;
        private double _startOffsetX;
        private double _startOffsetY;
        private bool _dragAxisX;
        private bool _dragAxisY;

        private bool _animating;
        private long _lastFrameTicks;
        private TimeSpan _lastRenderingTime = TimeSpan.MinValue;
        private double _velocityX;
        private double _velocityY;
        private double _wheelTargetX = double.NaN;
        private double _wheelTargetY = double.NaN;
        private double _wheelCurrentX = double.NaN;
        private double _wheelCurrentY = double.NaN;
        private double _prevOffsetX;
        private double _prevOffsetY;
        private double _lastWrittenX;
        private double _lastWrittenY;

        public bool IsTracking { get; private set; }
        public bool IsDragging { get; private set; }

        public State(ScrollViewer sv)
        {
            _sv = sv;
        }

        public bool IsWheelActive(bool horizontal) =>
            horizontal ? !double.IsNaN(_wheelTargetX) : !double.IsNaN(_wheelTargetY);

        public void BeginTrack(Point start)
        {
            // 手按上去就立刻接住滑动中的列表，和游戏/手机里的手感一致
            StopAnimation();

            IsTracking = true;
            IsDragging = false;
            _startPoint = start;
            _startOffsetX = _sv.HorizontalOffset;
            _startOffsetY = _sv.VerticalOffset;
            _dragAxisX = false;
            _dragAxisY = false;
            _samples.Clear();
            RecordSample(start);
        }

        public bool HandleMove(Point pos)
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

                // 若两个轴都能滚，按初始拖拽的主方向锁定，避免歪着划时画面乱飘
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
                _startOffsetX = _sv.HorizontalOffset;
                _startOffsetY = _sv.VerticalOffset;
                _samples.Clear();
                RecordSample(pos);

                _sv.CaptureMouse();
                return true;
            }

            if (_dragAxisX)
            {
                var targetX = Math.Clamp(_startOffsetX - dx, 0, Math.Max(0, _sv.ScrollableWidth));
                _prevOffsetX = _sv.HorizontalOffset;
                _sv.ScrollToHorizontalOffset(targetX);
                _lastWrittenX = targetX;
            }
            if (_dragAxisY)
            {
                var targetY = Math.Clamp(_startOffsetY - dy, 0, Math.Max(0, _sv.ScrollableHeight));
                _prevOffsetY = _sv.VerticalOffset;
                _sv.ScrollToVerticalOffset(targetY);
                _lastWrittenY = targetY;
            }

            RecordSample(pos);
            return true;
        }

        public bool EndTrack()
        {
            if (!IsTracking) return false;

            var wasDragging = IsDragging;
            IsTracking = false;
            IsDragging = false;

            if (!wasDragging) return false;

            if (_sv.IsMouseCaptured) _sv.ReleaseMouseCapture();

            if (MotionEngine.Enabled)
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
            if (!IsDragging) return;
            IsDragging = false;
            if (_sv.IsMouseCaptured) _sv.ReleaseMouseCapture();
        }

        public void AddWheelDelta(double delta, bool horizontal)
        {
            // 滚轮与惯性互斥：一滚滚轮就把拖拽惯性清掉
            _velocityX = 0;
            _velocityY = 0;

            if (horizontal)
            {
                var max = Math.Max(0, _sv.ScrollableWidth);
                var baseVal = double.IsNaN(_wheelTargetX) ? _sv.HorizontalOffset : _wheelTargetX;
                var next = Math.Clamp(baseVal + delta, 0, max);
                if (!MotionEngine.Enabled)
                {
                    _wheelTargetX = double.NaN;
                    _wheelCurrentX = double.NaN;
                    _sv.ScrollToHorizontalOffset(next);
                    _lastWrittenX = next;
                    return;
                }
                if (double.IsNaN(_wheelCurrentX)) _wheelCurrentX = _sv.HorizontalOffset;
                _wheelTargetX = next;
                _prevOffsetX = _sv.HorizontalOffset;
                _lastWrittenX = _sv.HorizontalOffset;
            }
            else
            {
                var max = Math.Max(0, _sv.ScrollableHeight);
                var baseVal = double.IsNaN(_wheelTargetY) ? _sv.VerticalOffset : _wheelTargetY;
                var next = Math.Clamp(baseVal + delta, 0, max);
                if (!MotionEngine.Enabled)
                {
                    _wheelTargetY = double.NaN;
                    _wheelCurrentY = double.NaN;
                    if (next <= 0.5) _sv.ScrollToTop();
                    else _sv.ScrollToVerticalOffset(next);
                    _prevOffsetY = next;
                    _lastWrittenY = next;
                    return;
                }
                if (double.IsNaN(_wheelCurrentY)) _wheelCurrentY = _sv.VerticalOffset;
                _wheelTargetY = next;
                _prevOffsetY = _sv.VerticalOffset;
                _lastWrittenY = _sv.VerticalOffset;
            }

            EnsureAnimating();
        }

        public void StopAnimation()
        {
            _velocityX = 0;
            _velocityY = 0;
            _wheelTargetX = double.NaN;
            _wheelTargetY = double.NaN;
            _wheelCurrentX = double.NaN;
            _wheelCurrentY = double.NaN;
            if (_animating)
            {
                _animating = false;
                CompositionTarget.Rendering -= OnRendering;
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
            _lastFrameTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            _lastRenderingTime = TimeSpan.MinValue;
            _prevOffsetX = _lastWrittenX = _sv.HorizontalOffset;
            _prevOffsetY = _lastWrittenY = _sv.VerticalOffset;
            CompositionTarget.Rendering += OnRendering;
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            if (!_sv.IsVisible)
            {
                StopAnimation();
                return;
            }

            // WPF 同一 vsync 帧内可能多次触发 Rendering，按 RenderingTime 去重避免帧步长抖动。
            if (e is RenderingEventArgs args)
            {
                if (args.RenderingTime == _lastRenderingTime) return;
                _lastRenderingTime = args.RenderingTime;
            }

            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            var dt = (double)(now - _lastFrameTicks) / System.Diagnostics.Stopwatch.Frequency;
            _lastFrameTicks = now;
            if (dt <= 0) return;
            if (dt > 0.05) dt = 0.05;

            var curX = _sv.HorizontalOffset;
            var curY = _sv.VerticalOffset;

            // 外部直接改了滚动位置（比如拖滚动条 / ScrollToTop），立刻让路，绝不跟它打架；
            // 虚拟化列表 ScrollTo* 可能延迟到下次布局且行高重估会修正 VerticalOffset，
            // 不能因为几像素~几十像素的布局修正就把平滑滚轮动画杀掉（否则滚到顶部会卡住一点点挪）。
            var jumpTolerance = _sv.CanContentScroll ? Math.Max(120.0, _sv.ViewportHeight * 0.35) : 1.5;
            if (IsExternalJump(curX, _prevOffsetX, _lastWrittenX, jumpTolerance) ||
                IsExternalJump(curY, _prevOffsetY, _lastWrittenY, jumpTolerance))
            {
                StopAnimation();
                return;
            }

            var maxX = Math.Max(0, _sv.ScrollableWidth);
            var maxY = Math.Max(0, _sv.ScrollableHeight);
            var active = false;

            // 1. 滚轮平滑逼近：使用内部浮点游标推进，避免虚拟化列表异步/取整后的 VerticalOffset
            // 反过来拖慢或抖动缓动曲线；到达目标后立即复位。
            if (!double.IsNaN(_wheelTargetX))
            {
                _wheelTargetX = Math.Clamp(_wheelTargetX, 0, maxX);
                var cur = double.IsNaN(_wheelCurrentX) ? curX : _wheelCurrentX;
                var nextX = Approach(cur, _wheelTargetX, WheelSmoothSpeed, dt);
                if (Math.Abs(_wheelTargetX - nextX) < 0.5 || (_wheelTargetX <= 0.5 && nextX < 1.5))
                {
                    nextX = _wheelTargetX <= 0.5 ? 0 : _wheelTargetX;
                    _wheelTargetX = double.NaN;
                    _wheelCurrentX = double.NaN;
                }
                else
                {
                    _wheelCurrentX = nextX;
                    active = true;
                }
                _prevOffsetX = curX;
                _sv.ScrollToHorizontalOffset(nextX);
                _lastWrittenX = nextX;
            }
            if (!double.IsNaN(_wheelTargetY))
            {
                _wheelTargetY = Math.Clamp(_wheelTargetY, 0, maxY);
                var cur = double.IsNaN(_wheelCurrentY) ? curY : _wheelCurrentY;
                var nextY = Approach(cur, _wheelTargetY, WheelSmoothSpeed, dt);
                if (Math.Abs(_wheelTargetY - nextY) < 0.5 || (_wheelTargetY <= 0.5 && nextY < 1.5))
                {
                    nextY = _wheelTargetY <= 0.5 ? 0 : _wheelTargetY;
                    _wheelTargetY = double.NaN;
                    _wheelCurrentY = double.NaN;
                }
                else
                {
                    _wheelCurrentY = nextY;
                    active = true;
                }
                _prevOffsetY = curY;
                if (nextY == 0) _sv.ScrollToTop();
                else _sv.ScrollToVerticalOffset(nextY);
                _lastWrittenY = nextY;
            }

            // 2. 拖拽释放后的惯性滑行
            if (Math.Abs(_velocityX) >= MinVelocity)
            {
                var nextX = Math.Clamp(curX + _velocityX * dt, 0, maxX);
                _prevOffsetX = curX;
                _sv.ScrollToHorizontalOffset(nextX);
                _lastWrittenX = nextX;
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
                var nextY = Math.Clamp(curY + _velocityY * dt, 0, maxY);
                _prevOffsetY = curY;
                _sv.ScrollToVerticalOffset(nextY);
                _lastWrittenY = nextY;
                if (nextY <= 0.1 || nextY >= maxY - 0.1) _velocityY = 0;
                else
                {
                    _velocityY *= Math.Exp(-InertiaDecay * dt);
                    if (Math.Abs(_velocityY) >= MinVelocity) active = true;
                    else _velocityY = 0;
                }
            }

            if (!active) StopAnimation();
        }

        private static bool IsExternalJump(double current, double prev, double written, double tolerance)
        {
            var lo = Math.Min(prev, written) - tolerance;
            var hi = Math.Max(prev, written) + tolerance;
            return current < lo || current > hi;
        }

        private static double Approach(double current, double target, double speed, double dt) =>
            current + (target - current) * (1.0 - Math.Exp(-speed * dt));

        private void RecordSample(Point pos)
        {
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            _samples.Add((now, pos.X, pos.Y));
            var cutoff = now - (long)(SampleWindowSeconds * System.Diagnostics.Stopwatch.Frequency);
            while (_samples.Count > 2 && _samples[0].Ticks < cutoff)
                _samples.RemoveAt(0);
        }

        private (double Vx, double Vy) ComputeReleaseVelocity()
        {
            if (_samples.Count < 2) return (0, 0);

            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            var last = _samples[^1];
            var freq = (double)System.Diagnostics.Stopwatch.Frequency;
            // 松手前已经停稳了一会儿，就不要硬甩出去
            if ((now - last.Ticks) / freq > MaxReleasePauseSeconds) return (0, 0);

            var first = _samples[0];
            var elapsed = (last.Ticks - first.Ticks) / freq;
            if (elapsed <= 0.004) return (0, 0);

            // 偏移方向与手指移动方向相反
            var vx = Math.Clamp(-(last.X - first.X) / elapsed, -MaxVelocity, MaxVelocity);
            var vy = Math.Clamp(-(last.Y - first.Y) / elapsed, -MaxVelocity, MaxVelocity);
            return (vx, vy);
        }
    }
}
