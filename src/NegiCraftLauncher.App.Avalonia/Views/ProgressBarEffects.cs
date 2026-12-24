using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace NegiCraftLauncher.App.Avalonia.Views;

/// <summary>
/// 不定态进度条动效（与 WPF 侧 <c>App/Controls/ProgressBarEffects.cs</c> 对齐）：
/// 从左向右滑动，起步拉长、临近右端收缩，循环往复。
/// </summary>
public static class ProgressBarEffects
{
    private const double CycleMs = 1450.0;

    private static readonly ConditionalWeakTable<ProgressBar, State> States = new();
    private static bool _registered;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;

        Control.LoadedEvent.AddClassHandler<ProgressBar>(OnLoaded);
        Control.UnloadedEvent.AddClassHandler<ProgressBar>(OnUnloaded);
    }

    private static State GetState(ProgressBar bar) =>
        States.GetValue(bar, static item => new State(item));

    private static void OnLoaded(ProgressBar bar, RoutedEventArgs e) =>
        GetState(bar).Attach();

    private static void OnUnloaded(ProgressBar bar, RoutedEventArgs e)
    {
        if (States.TryGetValue(bar, out var state))
            state.Detach();
    }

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
        private readonly DispatcherTimer _timer;
        private readonly Stopwatch _clock = new();
        private Border? _track;
        private Border? _indicator;
        private Border? _sweepBar;
        private TranslateTransform? _translate;
        private bool _attached;

        public State(ProgressBar bar)
        {
            _bar = bar;
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, OnTick);
        }

        public void Attach()
        {
            if (_attached)
            {
                Sync();
                return;
            }

            _attached = true;
            _bar.PropertyChanged += OnPropertyChanged;
            ResolveParts();
            Sync();
        }

        public void Detach()
        {
            if (!_attached) return;
            _attached = false;
            _bar.PropertyChanged -= OnPropertyChanged;
            _timer.Stop();
            _clock.Reset();
            ResetVisual();
        }

        private void OnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == ProgressBar.IsIndeterminateProperty ||
                e.Property == Visual.IsVisibleProperty ||
                e.Property == Visual.BoundsProperty ||
                e.Property == TemplatedControl.TemplateProperty)
            {
                Sync();
            }
        }

        private void ResolveParts()
        {
            var descendants = _bar.GetVisualDescendants().OfType<Border>();
            _track = descendants.FirstOrDefault(b => b.Name == "PART_Track");
            _indicator = descendants.FirstOrDefault(b => b.Name == "PART_Indicator");
            _sweepBar = descendants.FirstOrDefault(b => b.Name == "PART_IndeterminateBar");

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
                _timer.Stop();
                _clock.Reset();
                return;
            }

            if (_track is null || _sweepBar is null)
                ResolveParts();

            var running = _bar.IsIndeterminate && _bar.IsEffectivelyVisible;
            if (!running)
            {
                _timer.Stop();
                _clock.Reset();
                ResetVisual();
                return;
            }

            if (_indicator is not null)
                _indicator.Opacity = 0;

            if (!_clock.IsRunning)
                _clock.Restart();

            ApplyFrame();
            if (!_timer.IsEnabled)
                _timer.Start();
        }

        private void ResetVisual()
        {
            if (_sweepBar is not null)
                _sweepBar.Width = 0;
            if (_translate is not null)
                _translate.X = 0;
            if (_indicator is not null)
                _indicator.Opacity = 1;
        }

        private void OnTick(object? sender, EventArgs e)
        {
            if (!_attached || !_bar.IsLoaded || !_bar.IsEffectivelyVisible || !_bar.IsIndeterminate)
            {
                _timer.Stop();
                _clock.Reset();
                ResetVisual();
                return;
            }

            ApplyFrame();
        }

        private void ApplyFrame()
        {
            if (_track is null || _sweepBar is null || _translate is null)
                ResolveParts();

            if (_track is null || _sweepBar is null || _translate is null)
                return;

            var trackWidth = _track.Bounds.Width;
            if (trackWidth <= 0.5) return;

            var u = (_clock.Elapsed.TotalMilliseconds % CycleMs) / CycleMs;
            var (left, right) = SampleSweep(u);
            var startX = left * trackWidth;
            var barWidth = Math.Max(0, (right - left) * trackWidth);

            _translate.X = startX;
            _sweepBar.Width = barWidth;
        }
    }
}
