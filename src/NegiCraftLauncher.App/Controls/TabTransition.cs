using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using NegiCraftLauncher.Theme;

namespace NegiCraftLauncher.App.Controls;

/// <summary>
/// Subtle tab-content entrance transition (fade + 8px upward settle) reusing
/// <see cref="MotionTween"/>. Automatically skips when an ancestor <see cref="PageTransition"/>
/// is already animating so opening a page never double-animates.
/// </summary>
public static class TabTransition
{
    private const double Distance = 12.0;
    private static readonly ConditionalWeakTable<FrameworkElement, Runner> Runners = new();

    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(TabTransition), new PropertyMetadata(false, Changed));

    public static bool GetEnabled(DependencyObject target) => (bool)target.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject target, bool value) => target.SetValue(EnabledProperty, value);

    private static void Changed(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement element) return;
        if (args.NewValue is true)
            Runners.GetValue(element, static item => new Runner(item)).Enter();
        else if (Runners.TryGetValue(element, out var runner))
            runner.Reset();
    }

    private sealed class Runner
    {
        private readonly FrameworkElement _target;
        private readonly double _restOpacity;
        private readonly TranslateTransform _position = new();
        private MotionTween? _tweenFade, _tweenMove;

        public Runner(FrameworkElement target)
        {
            _target = target;
            _restOpacity = target.Opacity;
            target.RenderTransform = _position;
            target.Unloaded += (_, _) => Reset();
            target.IsVisibleChanged += (_, _) =>
            {
                if (target.IsVisible) Enter();
                else Reset();
            };
        }

        public void Enter()
        {
            if (!_target.IsLoaded || !_target.IsVisible || !GetEnabled(_target)) return;
            Reset();
            if (!MotionEngine.Enabled || PageTransition.IsActiveOnAncestor(_target)) return;

            _tweenFade = MotionTween.Start(
                _target, UIElement.OpacityProperty, _restOpacity, Motion.TabFade, Motion.Enter, from: 0);
            _tweenMove = MotionTween.Start(
                _position, TranslateTransform.YProperty, 0, Motion.TabMove, Motion.Enter, Reset, from: Distance);
        }

        public void Reset()
        {
            _tweenFade?.Cancel();
            _tweenMove?.Cancel();
            _tweenFade = _tweenMove = null;
            _target.Opacity = _restOpacity;
            _position.Y = 0;
        }
    }
}
