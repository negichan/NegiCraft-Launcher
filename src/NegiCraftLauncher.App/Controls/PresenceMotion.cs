using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using NegiCraftLauncher.Theme;

namespace NegiCraftLauncher.App.Controls;

/// <summary>
/// 通用入场 / 退场过渡行为：绑定 <see cref="IsVisibleProperty"/> 即可获得平滑的淡入淡出 + 缩放 + 位移，
/// 退场结束后自动设为 <see cref="Visibility.Collapsed"/> 且退场期间不拦点击。
/// 也可通过 <see cref="EnterOnLoadProperty"/> 让动态加入集合的项（如「其他运行中实例」）入场时平滑滑入。
/// 统一走 <see cref="MotionTween"/>，受全局 <see cref="MotionEngine.Enabled"/> 与速度倍率控制。
/// </summary>
public static class PresenceMotion
{
    private static readonly ConditionalWeakTable<FrameworkElement, Runner> Runners = new();

    public static readonly DependencyProperty IsVisibleProperty = DependencyProperty.RegisterAttached(
        "IsVisible", typeof(bool?), typeof(PresenceMotion),
        new PropertyMetadata(null, OnStateChanged));

    public static readonly DependencyProperty InvertProperty = DependencyProperty.RegisterAttached(
        "Invert", typeof(bool), typeof(PresenceMotion),
        new PropertyMetadata(false, OnStateChanged));

    public static readonly DependencyProperty EnterOnLoadProperty = DependencyProperty.RegisterAttached(
        "EnterOnLoad", typeof(bool), typeof(PresenceMotion),
        new PropertyMetadata(false, OnEnterOnLoadChanged));

    public static readonly DependencyProperty OffsetXProperty = DependencyProperty.RegisterAttached(
        "OffsetX", typeof(double), typeof(PresenceMotion), new PropertyMetadata(0.0));

    public static readonly DependencyProperty OffsetYProperty = DependencyProperty.RegisterAttached(
        "OffsetY", typeof(double), typeof(PresenceMotion), new PropertyMetadata(0.0));

    public static readonly DependencyProperty ScaleFromProperty = DependencyProperty.RegisterAttached(
        "ScaleFrom", typeof(double), typeof(PresenceMotion), new PropertyMetadata(1.0));

    public static readonly DependencyProperty DurationProperty = DependencyProperty.RegisterAttached(
        "Duration", typeof(TimeSpan), typeof(PresenceMotion), new PropertyMetadata(TimeSpan.Zero));

    public static bool? GetIsVisible(DependencyObject target) => (bool?)target.GetValue(IsVisibleProperty);
    public static void SetIsVisible(DependencyObject target, bool? value) => target.SetValue(IsVisibleProperty, value);

    public static bool GetInvert(DependencyObject target) => (bool)target.GetValue(InvertProperty);
    public static void SetInvert(DependencyObject target, bool value) => target.SetValue(InvertProperty, value);

    public static bool GetEnterOnLoad(DependencyObject target) => (bool)target.GetValue(EnterOnLoadProperty);
    public static void SetEnterOnLoad(DependencyObject target, bool value) => target.SetValue(EnterOnLoadProperty, value);

    public static double GetOffsetX(DependencyObject target) => (double)target.GetValue(OffsetXProperty);
    public static void SetOffsetX(DependencyObject target, double value) => target.SetValue(OffsetXProperty, value);

    public static double GetOffsetY(DependencyObject target) => (double)target.GetValue(OffsetYProperty);
    public static void SetOffsetY(DependencyObject target, double value) => target.SetValue(OffsetYProperty, value);

    public static double GetScaleFrom(DependencyObject target) => (double)target.GetValue(ScaleFromProperty);
    public static void SetScaleFrom(DependencyObject target, double value) => target.SetValue(ScaleFromProperty, value);

    public static TimeSpan GetDuration(DependencyObject target) => (TimeSpan)target.GetValue(DurationProperty);
    public static void SetDuration(DependencyObject target, TimeSpan value) => target.SetValue(DurationProperty, value);

    private static bool EffectiveVisible(DependencyObject target) =>
        (GetIsVisible(target) == true) ^ GetInvert(target);

    private static void OnStateChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement element) return;
        Runners.GetValue(element, static item => new Runner(item)).ApplyState(EffectiveVisible(element));
    }

    private static void OnEnterOnLoadChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement element) return;
        if (args.NewValue is true)
        {
            Runners.GetValue(element, static item => new Runner(item)).EnableEnterOnLoad();
        }
    }

    private sealed class Runner
    {
        private readonly FrameworkElement _target;
        private readonly bool _originalHitTest;
        private readonly ScaleTransform _scale = new(1, 1);
        private readonly TranslateTransform _move = new(0, 0);
        private MotionTween? _fade, _scaleX, _scaleY, _moveX, _moveY;
        private bool _hasIsVisibleState;
        private bool _lastShown;
        private bool _enterOnLoad;
        private bool _initialized;

        public Runner(FrameworkElement target)
        {
            _target = target;
            _originalHitTest = target.IsHitTestVisible;
            if (target.RenderTransform is null || target.RenderTransform == Transform.Identity)
            {
                var group = new TransformGroup();
                group.Children.Add(_scale);
                group.Children.Add(_move);
                target.RenderTransform = group;
                target.RenderTransformOrigin = new Point(0.5, 0.5);
            }
            target.Loaded += OnLoaded;
            target.Unloaded += OnUnloaded;
        }

        public void EnableEnterOnLoad()
        {
            _enterOnLoad = true;
            if (_target.IsLoaded) PlayEnter(fromStart: true);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_hasIsVisibleState)
            {
                var show = EffectiveVisible(_target);
                if (!_initialized)
                {
                    _initialized = true;
                    _lastShown = show;
                    Snap(show);
                }
                else if (show)
                {
                    PlayEnter(fromStart: true);
                }
            }
            else if (_enterOnLoad)
            {
                PlayEnter(fromStart: true);
            }
        }

        private void OnUnloaded(object sender, RoutedEventArgs e) => CancelAll();

        public void ApplyState(bool show)
        {
            _hasIsVisibleState = true;
            if (!_target.IsLoaded)
            {
                _lastShown = show;
                _initialized = true;
                Snap(show);
                return;
            }

            if (_initialized && _lastShown == show) return;
            _initialized = true;
            _lastShown = show;

            if (show) PlayEnter(fromStart: true);
            else PlayExit();
        }

        private void PlayEnter(bool fromStart)
        {
            CancelAll();
            _target.Visibility = Visibility.Visible;
            _target.IsHitTestVisible = _originalHitTest;

            if (!MotionEngine.Enabled)
            {
                Snap(true);
                return;
            }

            var duration = GetDuration(_target);
            if (duration <= TimeSpan.Zero) duration = Motion.Base;

            var ox = GetOffsetX(_target);
            var oy = GetOffsetY(_target);
            var sf = GetScaleFrom(_target);

            _fade = MotionTween.Start(_target, UIElement.OpacityProperty, 1.0, duration, Motion.Enter,
                from: fromStart ? 0.0 : null);
            if (Math.Abs(sf - 1.0) > 0.001)
            {
                _scaleX = MotionTween.Start(_scale, ScaleTransform.ScaleXProperty, 1.0, duration, Motion.Enter,
                    from: fromStart ? sf : null);
                _scaleY = MotionTween.Start(_scale, ScaleTransform.ScaleYProperty, 1.0, duration, Motion.Enter,
                    from: fromStart ? sf : null);
            }
            if (Math.Abs(ox) > 0.01)
            {
                _moveX = MotionTween.Start(_move, TranslateTransform.XProperty, 0.0, duration, Motion.Enter,
                    from: fromStart ? ox : null);
            }
            if (Math.Abs(oy) > 0.01)
            {
                _moveY = MotionTween.Start(_move, TranslateTransform.YProperty, 0.0, duration, Motion.Enter,
                    from: fromStart ? oy : null);
            }
        }

        private void PlayExit()
        {
            CancelAll();
            _target.IsHitTestVisible = false;

            if (!MotionEngine.Enabled)
            {
                Snap(false);
                return;
            }

            var duration = GetDuration(_target);
            if (duration <= TimeSpan.Zero) duration = Motion.Base;

            var ox = GetOffsetX(_target);
            var oy = GetOffsetY(_target);
            var sf = GetScaleFrom(_target);

            _fade = MotionTween.Start(_target, UIElement.OpacityProperty, 0.0, duration, Motion.Exit, () =>
            {
                if (!_lastShown)
                {
                    _target.Visibility = Visibility.Collapsed;
                }
            });
            if (Math.Abs(sf - 1.0) > 0.001)
            {
                _scaleX = MotionTween.Start(_scale, ScaleTransform.ScaleXProperty, sf, duration, Motion.Exit);
                _scaleY = MotionTween.Start(_scale, ScaleTransform.ScaleYProperty, sf, duration, Motion.Exit);
            }
            if (Math.Abs(ox) > 0.01)
            {
                _moveX = MotionTween.Start(_move, TranslateTransform.XProperty, ox, duration, Motion.Exit);
            }
            if (Math.Abs(oy) > 0.01)
            {
                _moveY = MotionTween.Start(_move, TranslateTransform.YProperty, oy, duration, Motion.Exit);
            }
        }

        private void Snap(bool show)
        {
            CancelAll();
            _target.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            _target.IsHitTestVisible = show && _originalHitTest;
            _target.Opacity = show ? 1.0 : 0.0;
            _scale.ScaleX = show ? 1.0 : GetScaleFrom(_target);
            _scale.ScaleY = show ? 1.0 : GetScaleFrom(_target);
            _move.X = show ? 0.0 : GetOffsetX(_target);
            _move.Y = show ? 0.0 : GetOffsetY(_target);
        }

        private void CancelAll()
        {
            _fade?.Cancel();
            _scaleX?.Cancel();
            _scaleY?.Cancel();
            _moveX?.Cancel();
            _moveY?.Cancel();
            _fade = _scaleX = _scaleY = _moveX = _moveY = null;
        }
    }
}
