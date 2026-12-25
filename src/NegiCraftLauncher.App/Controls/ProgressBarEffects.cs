using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NegiCraftLauncher.App.Controls;

/// <summary>
/// 不定态进度条动效：从左向右滑动，起步拉长、临近右端收缩，循环往复。
/// 驱动主题模板里的 <c>PART_IndeterminateBar</c>，避免与 WPF 自身改写 <c>PART_Indicator.Width</c> 冲突。
/// 仅在存在可见的不定态进度条时订阅 <see cref="CompositionTarget.Rendering"/>，平时零开销。
/// </summary>
public static class ProgressBarEffects
{
    private const double CycleMs = 1450.0;

    private static readonly ConditionalWeakTable<ProgressBar, State> States = new();
    private static readonly List<WeakReference<State>> Active = new();
    private static bool _registered;
    private static bool _renderingHooked;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;

        EventManager.RegisterClassHandler(
            typeof(ProgressBar), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnLoaded));

        EventManager.RegisterClassHandler(
            typeof(ProgressBar), FrameworkElement.UnloadedEvent,
            new RoutedEventHandler(OnUnloaded));
    }

    private static State GetState(ProgressBar bar) =>
        States.GetValue(bar, static item => new State(item));

    private static void OnLoaded(object sender, RoutedEventArgs e)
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

    /// <summary>计算当前归一化相位 u ∈ [0,1) 下滑条的左右边界比例。</summary>
    private static (double Left, double Right) SampleSweep(double u)
    {
        var headP = Math.Clamp(u / 0.74, 0.0, 1.0);
        var tailP = Math.Clamp((u - 0.06) / 0.94, 0.0, 1.0);

        var right = 1.0 - Math.Pow(1.0 - headP, 1.75);
        var left = Math.Pow(tailP, 1.75);
        return (left, Math.Max(left, right));
    }

    private sealed class State
    {
        private readonly ProgressBar _bar;
        private readonly DependencyPropertyDescriptor? _indeterminateDesc;
        private readonly Stopwatch _clock = new();
        private Border? _track;
        private Border? _indicator;
        private Border? _sweepBar;
        private TranslateTransform? _translate;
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
            if (_attached && _bar.IsIndeterminate && _bar.IsVisible)
                Tick();
        }

        private void ResolveParts()
        {
            _bar.ApplyTemplate();
            _track = _bar.Template?.FindName("PART_Track", _bar) as Border;
            _indicator = _bar.Template?.FindName("PART_Indicator", _bar) as Border;
            _sweepBar = _bar.Template?.FindName("PART_IndeterminateBar", _bar) as Border;

            if (_sweepBar is not null)
            {
                if (_sweepBar.RenderTransform is TranslateTransform existing)
                {
                    _translate = existing;
                }
                else
                {
                    _translate = new TranslateTransform();
                    _sweepBar.RenderTransform = _translate;
                }
            }
        }

        private void Sync()
        {
            if (!_attached || !_bar.IsLoaded)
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
            SetActive(this, true);
        }

        private void ResetVisual()
        {
            if (_sweepBar is not null)
                _sweepBar.Width = 0;
            if (_translate is not null)
                _translate.X = 0;
            if (_indicator is not null && !_bar.IsIndeterminate)
                _indicator.ClearValue(UIElement.OpacityProperty);
        }

        public bool Tick()
        {
            if (!_attached || !_bar.IsLoaded || !_bar.IsVisible || !_bar.IsIndeterminate)
            {
                _clock.Reset();
                ResetVisual();
                return false;
            }

            if (_track is null || _sweepBar is null || _translate is null)
                ResolveParts();

            if (_track is null || _sweepBar is null || _translate is null)
                return true;

            var trackWidth = _track.ActualWidth;
            if (trackWidth <= 0.5) return true;

            var u = (_clock.Elapsed.TotalMilliseconds % CycleMs) / CycleMs;
            var (left, right) = SampleSweep(u);
            var startX = left * trackWidth;
            var barWidth = Math.Max(0, (right - left) * trackWidth);

            _translate.X = startX;
            _sweepBar.Width = barWidth;
            return true;
        }
    }
}
