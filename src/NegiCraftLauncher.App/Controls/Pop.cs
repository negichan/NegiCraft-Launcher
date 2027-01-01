using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using NegiCraftLauncher.Theme;

namespace NegiCraftLauncher.App.Controls;

public static class Pop
{
    private static readonly ConditionalWeakTable<FrameworkElement, Runner> Runners = new();
    private static readonly ConditionalWeakTable<FrameworkElement, ScrimRunner> ScrimRunners = new();
    private static int _modalZCounter = 70;

    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.RegisterAttached(
        "IsOpen", typeof(bool), typeof(Pop), new PropertyMetadata(false, OnIsOpenChanged));
    public static readonly DependencyProperty ScrimIsOpenProperty = DependencyProperty.RegisterAttached(
        "ScrimIsOpen", typeof(bool), typeof(Pop), new PropertyMetadata(false, OnScrimIsOpenChanged));
    public static readonly DependencyProperty TriggerProperty = DependencyProperty.RegisterAttached(
        "Trigger", typeof(FrameworkElement), typeof(Pop), new PropertyMetadata(null));
    public static readonly DependencyProperty AnchorProperty = DependencyProperty.RegisterAttached(
        "Anchor", typeof(string), typeof(Pop), new PropertyMetadata("BottomLeft"));
    public static readonly DependencyProperty PinProperty = DependencyProperty.RegisterAttached(
        "Pin", typeof(string), typeof(Pop), new PropertyMetadata(""));
    public static readonly DependencyProperty PinGapProperty = DependencyProperty.RegisterAttached(
        "PinGap", typeof(double), typeof(Pop), new PropertyMetadata(6.0));
    public static readonly DependencyProperty TipProperty = DependencyProperty.RegisterAttached(
        "Tip", typeof(bool), typeof(Pop), new PropertyMetadata(false));
    public static readonly DependencyProperty TipAxisProperty = DependencyProperty.RegisterAttached(
        "TipAxis", typeof(string), typeof(Pop), new PropertyMetadata("Y"));

    public static bool GetIsOpen(DependencyObject target) => (bool)target.GetValue(IsOpenProperty);
    public static void SetIsOpen(DependencyObject target, bool value) => target.SetValue(IsOpenProperty, value);

    public static void Reposition(FrameworkElement target)
    {
        if (Runners.TryGetValue(target, out var runner))
            runner.RepositionIfOpen();
    }
    public static bool GetScrimIsOpen(DependencyObject target) => (bool)target.GetValue(ScrimIsOpenProperty);
    public static void SetScrimIsOpen(DependencyObject target, bool value) => target.SetValue(ScrimIsOpenProperty, value);
    public static FrameworkElement? GetTrigger(DependencyObject target) => (FrameworkElement?)target.GetValue(TriggerProperty);
    public static void SetTrigger(DependencyObject target, FrameworkElement? value) => target.SetValue(TriggerProperty, value);
    public static string GetAnchor(DependencyObject target) => (string)target.GetValue(AnchorProperty);
    public static void SetAnchor(DependencyObject target, string value) => target.SetValue(AnchorProperty, value);
    public static string GetPin(DependencyObject target) => (string)target.GetValue(PinProperty);
    public static void SetPin(DependencyObject target, string value) => target.SetValue(PinProperty, value);
    public static double GetPinGap(DependencyObject target) => (double)target.GetValue(PinGapProperty);
    public static void SetPinGap(DependencyObject target, double value) => target.SetValue(PinGapProperty, value);
    public static bool GetTip(DependencyObject target) => (bool)target.GetValue(TipProperty);
    public static void SetTip(DependencyObject target, bool value) => target.SetValue(TipProperty, value);
    public static string GetTipAxis(DependencyObject target) => (string)target.GetValue(TipAxisProperty);
    public static void SetTipAxis(DependencyObject target, string value) => target.SetValue(TipAxisProperty, value);

    private static void OnIsOpenChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement element) return;
        var runner = Runners.GetValue(element, static item => new Runner(item));
        if (args.NewValue is true) runner.Open();
        else runner.Close();
    }

    private static void OnScrimIsOpenChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement element) return;
        var runner = ScrimRunners.GetValue(element, static item => new ScrimRunner(item));
        if (args.NewValue is true) runner.Open();
        else runner.Close();
    }

    private sealed class ScrimRunner
    {
        private readonly FrameworkElement _target;
        private MotionTween? _fade;

        public ScrimRunner(FrameworkElement target)
        {
            _target = target;
            _target.Unloaded += (_, _) =>
            {
                _fade?.Cancel();
                _fade = null;
            };
        }

        public void Open()
        {
            _fade?.Cancel();
            if (_target.Visibility != Visibility.Visible)
            {
                _target.Opacity = 0;
                _target.Visibility = Visibility.Visible;
            }
            _target.IsHitTestVisible = true;
            if (!MotionEngine.Enabled || !_target.IsLoaded)
            {
                _target.Opacity = 1;
                return;
            }
            _fade = MotionTween.Start(_target, UIElement.OpacityProperty, 1, Motion.Slow, Motion.Enter);
        }

        public void Close()
        {
            _fade?.Cancel();
            _target.IsHitTestVisible = false;
            if (_target.Visibility != Visibility.Visible || !MotionEngine.Enabled || !_target.IsLoaded)
            {
                _target.Opacity = 0;
                _target.Visibility = Visibility.Collapsed;
                return;
            }
            _fade = MotionTween.Start(_target, UIElement.OpacityProperty, 0, Motion.ModalExit, Motion.Exit, () =>
            {
                if (!GetScrimIsOpen(_target))
                    _target.Visibility = Visibility.Collapsed;
            });
        }
    }

    private sealed class Runner
    {
        /// <summary>提示条模式的位移量：够看出"从哪儿出来"，又不会让小块头上下窜。</summary>
        private const double TipTravel = 6;

        private readonly FrameworkElement _target;
        private readonly ScaleTransform _scale = new();
        private readonly TranslateTransform _position = new();
        private readonly TransformGroup _transform = new();
        private readonly BitmapCache _cache = new(1.1);

        /// <summary>
        /// 收合后应该回到的透明度。不能靠 <c>ClearValue</c> —— 调用点的"隐藏态"
        /// 可能写在样式里（PopoverStyle 的 Opacity=0），清掉本地值不等于回到隐藏态。
        /// </summary>
        private readonly double _restOpacity;

        private CacheMode? _priorCache;
        private bool _cacheApplied;
        private bool _visible;
        private bool _isMeasuring;
        private double _pinX, _pinY, _enterX, _enterY;

        /// <summary>在飞的过渡句柄，只用于取消 —— 属性落值一律交给 <see cref="MotionTween"/>。</summary>
        private MotionTween? _tweenScaleX, _tweenScaleY, _tweenX, _tweenY, _tweenOpacity;

        public Runner(FrameworkElement target)
        {
            _target = target;
            _restOpacity = target.Opacity;
            _transform.Children.Add(_scale);
            _transform.Children.Add(_position);
            target.SizeChanged += OnTargetSizeChanged;
            target.Unloaded += (_, _) => Rest();
            target.Loaded += (_, _) =>
            {
                if (GetIsOpen(target)) Open();
            };
        }

        private void OnTargetSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!_visible || _isMeasuring || IsCenteredModal || GetTip(_target)) return;
            RepositionIfOpen();
        }

        public void RepositionIfOpen()
        {
            if (!_visible || _isMeasuring || IsCenteredModal || GetTip(_target)) return;
            Measure();
            CancelTweens();
            Settle();
        }

        private bool IsCenteredModal =>
            !GetTip(_target) && GetPin(_target).Length == 0 && GetAnchor(_target) == "Center";

        private static FrameworkElement? ResolveModalLayer(FrameworkElement modal)
        {
            if (modal.Parent is not FrameworkElement layer) return null;
            if (layer.Parent is System.Windows.Controls.UserControl uc
                && System.Windows.Controls.Panel.GetZIndex(uc) is >= 66 and < 800)
            {
                return uc;
            }
            if (System.Windows.Controls.Panel.GetZIndex(layer) is >= 66 and < 800)
                return layer;
            return null;
        }

        public void Open()
        {
            if (IsCenteredModal)
            {
                if (ResolveModalLayer(_target) is { } layer)
                {
                    if (_modalZCounter >= 790) _modalZCounter = 70;
                    System.Windows.Controls.Panel.SetZIndex(layer, ++_modalZCounter);
                }
                if (_target.Visibility != Visibility.Visible)
                    _target.Visibility = Visibility.Visible;
            }
            Measure();
            var tip = GetTip(_target);
            var isModal = IsCenteredModal;
            if (!_visible)
            {
                _scale.ScaleX = _scale.ScaleY = tip ? 1 : (isModal ? 0.96 : 0.96);
                _position.X = _pinX + _enterX;
                _position.Y = _pinY + (isModal ? 12 : _enterY);
                _target.Opacity = 0;
            }
            _visible = true;
            _target.RenderTransform = _transform;
            _target.Clip = null;
            _target.IsHitTestVisible = true;
            if (!MotionEngine.Enabled || !_target.IsLoaded)
            {
                Settle();
                return;
            }
            if (tip)
            {
                _tweenX = MotionTween.Start(
                    _position, TranslateTransform.XProperty, _pinX, Motion.Hover, Motion.Enter);
                _tweenY = MotionTween.Start(
                    _position, TranslateTransform.YProperty, _pinY, Motion.Hover, Motion.Enter);
                _tweenOpacity = MotionTween.Start(
                    _target, UIElement.OpacityProperty, 1, Motion.Hover, Motion.Enter, Settle);
                return;
            }
            // Centered glass modals animate directly without 1.1x BitmapCache to keep text and edges razor sharp.
            if (!isModal) CacheForAnimation();
            var curve = Motion.Enter;
            var duration = isModal ? Motion.Slow : Motion.Base;
            _tweenScaleX = MotionTween.Start(_scale, ScaleTransform.ScaleXProperty, 1, duration, curve);
            _tweenScaleY = MotionTween.Start(_scale, ScaleTransform.ScaleYProperty, 1, duration, curve);
            _tweenX = MotionTween.Start(_position, TranslateTransform.XProperty, _pinX, duration, curve);
            _tweenY = MotionTween.Start(_position, TranslateTransform.YProperty, _pinY, duration, curve);
            _tweenOpacity = MotionTween.Start(_target, UIElement.OpacityProperty, 1, duration, curve, Settle);
        }

        public void Close()
        {
            _target.IsHitTestVisible = false;
            if (!_visible || !MotionEngine.Enabled || !_target.IsLoaded)
            {
                Rest();
                return;
            }
            _target.RenderTransform = _transform;
            if (GetTip(_target))
            {
                _tweenX = MotionTween.Start(
                    _position, TranslateTransform.XProperty, _pinX + _enterX, Motion.Fast, Motion.Exit);
                _tweenY = MotionTween.Start(
                    _position, TranslateTransform.YProperty, _pinY + _enterY, Motion.Fast, Motion.Exit);
                _tweenOpacity = MotionTween.Start(
                    _target, UIElement.OpacityProperty, 0, Motion.Fast, Motion.Exit, Rest);
                return;
            }
            var isModal = IsCenteredModal;
            if (!isModal) CacheForAnimation();
            var curve = Motion.Exit;
            var duration = isModal ? Motion.ModalExit : Motion.Base;
            var exitY = isModal ? 8 : _enterY * 0.75;
            _tweenX = MotionTween.Start(_position, TranslateTransform.XProperty, _pinX, duration, curve);
            _tweenScaleX = MotionTween.Start(_scale, ScaleTransform.ScaleXProperty, 0.97, duration, curve);
            _tweenScaleY = MotionTween.Start(_scale, ScaleTransform.ScaleYProperty, 0.97, duration, curve);
            _tweenY = MotionTween.Start(_position, TranslateTransform.YProperty, _pinY + exitY, duration, curve);
            _tweenOpacity = MotionTween.Start(_target, UIElement.OpacityProperty, 0, duration, curve, Rest);
        }

        private void CacheForAnimation()
        {
            if (_cacheApplied) return;
            _priorCache = _target.CacheMode;
            _target.SetCurrentValue(UIElement.CacheModeProperty, _cache);
            _cacheApplied = true;
        }

        private void CancelTweens()
        {
            _tweenScaleX?.Cancel();
            _tweenScaleY?.Cancel();
            _tweenX?.Cancel();
            _tweenY?.Cancel();
            _tweenOpacity?.Cancel();
            _tweenScaleX = _tweenScaleY = _tweenX = _tweenY = _tweenOpacity = null;
        }

        private void ClearClocks()
        {
            CancelTweens();
            if (_cacheApplied)
            {
                if (ReferenceEquals(_target.CacheMode, _cache))
                    _target.SetCurrentValue(UIElement.CacheModeProperty, _priorCache);
                _cacheApplied = false;
            }
        }

        private void Settle()
        {
            ClearClocks();
            _scale.ScaleX = _scale.ScaleY = 1;
            _position.X = _pinX;
            _position.Y = _pinY;
            _target.Opacity = 1;
            _target.RenderTransform = _pinX == 0 && _pinY == 0 ? null : _transform;
        }

        private void Rest()
        {
            ClearClocks();
            _visible = false;
            _scale.ScaleX = _scale.ScaleY = 1;
            _position.X = _position.Y = 0;
            _target.RenderTransform = null;
            _target.Clip = null;
            _target.Opacity = _restOpacity;
            _target.IsHitTestVisible = false;
            if (IsCenteredModal) _target.Visibility = Visibility.Collapsed;
        }

        private void Measure()
        {
            var (fx, fy) = AnchorFraction(GetAnchor(_target));
            _target.RenderTransformOrigin = new Point(fx, fy);
            _pinX = _pinY = _enterX = 0;
            if (GetTip(_target))
            {
                // 提示条不做锚定定位：它靠对齐方式固定位置，只需要一个"从哪边冒出来"的偏移。
                if (GetTipAxis(_target) == "X") _enterX = -TipTravel;
                else _enterY = -TipTravel;
                return;
            }
            _enterY = fy >= 0.5 ? 8 : -8;
            var pin = GetPin(_target);
            var trigger = GetTrigger(_target);
            if (pin.Length == 0 || trigger is null || !trigger.IsVisible ||
                _target.Parent is not FrameworkElement host ||
                trigger.ActualWidth < 1 || trigger.ActualHeight < 1) return;

            _isMeasuring = true;
            var oldTransform = _target.RenderTransform;
            try
            {
                // Flush layout with Identity transform so ActualHeight/ActualWidth and popAt
                // always reflect the CURRENT ItemsSource (fixes shared DlResFilterPop keeping
                // the previous dropdown's stale height when switching between tall and short lists).
                _target.RenderTransform = null;
                _target.InvalidateMeasure();
                _target.UpdateLayout();
                if (_target.ActualWidth < 1) return;

                var triggerAt = trigger.TransformToVisual(host).Transform(new Point());
                var popAt = _target.TransformToVisual(host).Transform(new Point());
                var width = _target.ActualWidth;
                var x = pin switch
                {
                    "UnderCenter" => triggerAt.X + (trigger.ActualWidth - width) / 2,
                    "UnderRight" or "AboveRight" => triggerAt.X + trigger.ActualWidth - width,
                    _ => triggerAt.X,
                };
                x = Math.Clamp(x, 12, Math.Max(12, host.ActualWidth - width - 12));
                _pinX = x - popAt.X;
                var popHeight = _target.ActualHeight;
                var gap = GetPinGap(_target);
                var maxY = Math.Max(12, host.ActualHeight - popHeight - 12);
                double y;
                if (pin.StartsWith("Above", StringComparison.Ordinal))
                {
                    y = triggerAt.Y - popHeight - gap;
                    _enterY = 8;
                    _target.RenderTransformOrigin = new Point(fx, 1);
                }
                else
                {
                    var belowY = triggerAt.Y + trigger.ActualHeight + gap;
                    var spaceBelow = host.ActualHeight - 12 - belowY;
                    var spaceAbove = triggerAt.Y - gap - 12;
                    if (popHeight > spaceBelow && spaceAbove > spaceBelow)
                    {
                        y = triggerAt.Y - popHeight - gap;
                        _enterY = 8;
                        _target.RenderTransformOrigin = new Point(fx, 1);
                    }
                    else
                    {
                        y = belowY;
                        _enterY = -8;
                        _target.RenderTransformOrigin = new Point(fx, 0);
                    }
                }
                _pinY = Math.Clamp(y, 12, maxY) - popAt.Y;
            }
            catch (InvalidOperationException)
            {
                _pinX = _pinY = 0;
            }
            finally
            {
                _target.RenderTransform = oldTransform;
                _isMeasuring = false;
            }
        }

        private static (double X, double Y) AnchorFraction(string anchor) => anchor switch
        {
            "BottomRight" => (1, 1),
            "BottomCenter" => (0.5, 1),
            "TopRight" => (1, 0),
            "TopCenter" => (0.5, 0),
            "TopLeft" => (0, 0),
            "Center" => (0.5, 0.5),
            _ => (0, 1),
        };
    }
}
