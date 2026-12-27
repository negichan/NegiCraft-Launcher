using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using NegiCraftLauncher.Theme;

namespace NegiCraftLauncher.App.Controls;

/// <summary>
/// Attached expand/collapse and chevron-rotation transitions reusing the shared
/// <see cref="MotionTween"/> clock (so no XAML Storyboards or bare millisecond literals).
/// </summary>
public static class CollapseMotion
{
    private static readonly ConditionalWeakTable<FrameworkElement, CollapseRunner> CollapseRunners = new();
    private static readonly ConditionalWeakTable<FrameworkElement, RotateRunner> RotateRunners = new();

    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.RegisterAttached(
        "IsOpen", typeof(bool), typeof(CollapseMotion), new PropertyMetadata(false, OnIsOpenChanged));

    public static readonly DependencyProperty RotateOpenProperty = DependencyProperty.RegisterAttached(
        "RotateOpen", typeof(bool), typeof(CollapseMotion), new PropertyMetadata(false, OnRotateOpenChanged));

    public static bool GetIsOpen(DependencyObject obj) => (bool)obj.GetValue(IsOpenProperty);
    public static void SetIsOpen(DependencyObject obj, bool value) => obj.SetValue(IsOpenProperty, value);

    public static bool GetRotateOpen(DependencyObject obj) => (bool)obj.GetValue(RotateOpenProperty);
    public static void SetRotateOpen(DependencyObject obj, bool value) => obj.SetValue(RotateOpenProperty, value);

    private static void OnIsOpenChanged(DependencyObject obj, DependencyPropertyChangedEventArgs args)
    {
        if (obj is not FrameworkElement element) return;
        CollapseRunners.GetValue(element, static item => new CollapseRunner(item)).Update((bool)args.NewValue);
    }

    private static void OnRotateOpenChanged(DependencyObject obj, DependencyPropertyChangedEventArgs args)
    {
        if (obj is not FrameworkElement element) return;
        RotateRunners.GetValue(element, static item => new RotateRunner(item)).Update((bool)args.NewValue);
    }

    private sealed class CollapseRunner
    {
        private readonly FrameworkElement _target;
        private readonly ScaleTransform _scale = new(1, 0);
        private MotionTween? _scaleTween;
        private MotionTween? _fadeTween;
        private bool _initialized;

        public CollapseRunner(FrameworkElement target)
        {
            _target = target;
            _target.LayoutTransform = _scale;
            _target.ClipToBounds = true;
            _target.Loaded += (_, _) =>
            {
                if (!_initialized) ApplyImmediate(GetIsOpen(_target));
            };
        }

        private void ApplyImmediate(bool open)
        {
            _initialized = true;
            _scale.ScaleY = open ? 1 : 0;
            _target.Opacity = open ? 1 : 0;
            _target.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        }

        public void Update(bool open)
        {
            if (!_target.IsLoaded)
            {
                ApplyImmediate(open);
                return;
            }
            _initialized = true;
            _scaleTween?.Cancel();
            _fadeTween?.Cancel();

            if (open)
            {
                if (_target.Visibility != Visibility.Visible)
                {
                    _scale.ScaleY = 0;
                    _target.Opacity = 0;
                    _target.Visibility = Visibility.Visible;
                }
                _scaleTween = MotionTween.Start(_scale, ScaleTransform.ScaleYProperty, 1, Motion.Slow, Motion.Enter);
                _fadeTween = MotionTween.Start(_target, UIElement.OpacityProperty, 1, Motion.Base, Motion.Enter);
            }
            else
            {
                if (_target.Visibility != Visibility.Visible)
                {
                    ApplyImmediate(false);
                    return;
                }
                _scaleTween = MotionTween.Start(_scale, ScaleTransform.ScaleYProperty, 0, Motion.Base, Motion.Exit, () =>
                {
                    if (!GetIsOpen(_target))
                        _target.Visibility = Visibility.Collapsed;
                });
                _fadeTween = MotionTween.Start(_target, UIElement.OpacityProperty, 0, Motion.Fast, Motion.Exit);
            }
        }
    }

    private sealed class RotateRunner
    {
        private readonly FrameworkElement _target;
        private readonly RotateTransform _rotate = new(0);
        private MotionTween? _tween;
        private bool _initialized;

        public RotateRunner(FrameworkElement target)
        {
            _target = target;
            _target.RenderTransformOrigin = new Point(0.5, 0.5);
            _target.RenderTransform = _rotate;
            _target.Loaded += (_, _) =>
            {
                if (!_initialized)
                {
                    _initialized = true;
                    _rotate.Angle = GetRotateOpen(_target) ? 180 : 0;
                }
            };
        }

        public void Update(bool open)
        {
            var angle = open ? 180.0 : 0.0;
            if (!_target.IsLoaded)
            {
                _initialized = true;
                _rotate.Angle = angle;
                return;
            }
            _initialized = true;
            _tween?.Cancel();
            _tween = MotionTween.Start(_rotate, RotateTransform.AngleProperty, angle, Motion.Base, Motion.Enter);
        }
    }
}
