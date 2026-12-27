using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using NegiCraftLauncher.Theme;

namespace NegiCraftLauncher.App.Controls;

/// <summary>
/// Animated launcher-logo loading indicator (the voxel fox with leek gently hops,
/// squashes softly on landing, tilts playfully, and casts a pulsing ground shadow).
/// Automatically stops all animations when hidden, unloaded, or when reduced motion is active.
/// </summary>
public sealed class LogoLoader : Grid
{
    private static readonly BitmapImage SharedLogo = CreateSharedLogo();

    public static readonly DependencyProperty LogoSizeProperty = DependencyProperty.Register(
        nameof(LogoSize), typeof(double), typeof(LogoLoader),
        new PropertyMetadata(48.0, OnLogoSizeChanged));

    public double LogoSize
    {
        get => (double)GetValue(LogoSizeProperty);
        set => SetValue(LogoSizeProperty, value);
    }

    private readonly Image _logo;
    private readonly Ellipse _shadow;
    private readonly ScaleTransform _squash = new(1, 1);
    private readonly RotateTransform _tilt = new(0);
    private readonly TranslateTransform _hop = new(0, 0);
    private readonly ScaleTransform _shadowScale = new(1, 1);
    private bool _running;

    public LogoLoader()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;

        var group = new TransformGroup();
        group.Children.Add(_squash);
        group.Children.Add(_tilt);
        group.Children.Add(_hop);

        _shadow = new Ellipse
        {
            Fill = new SolidColorBrush(Color.FromArgb(0x48, 0, 0, 0)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _shadowScale,
        };

        _logo = new Image
        {
            Source = SharedLogo,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            RenderTransformOrigin = new Point(0.5, 1.0),
            RenderTransform = group,
        };
        RenderOptions.SetBitmapScalingMode(_logo, BitmapScalingMode.HighQuality);

        Children.Add(_shadow);
        Children.Add(_logo);
        ApplySize();

        Loaded += (_, _) => SyncAnimation();
        Unloaded += (_, _) => StopAnimation();
        IsVisibleChanged += (_, _) => SyncAnimation();
    }

    private static BitmapImage CreateSharedLogo()
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri("pack://application:,,,/Assets/app.png", UriKind.Absolute);
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private static void OnLogoSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is LogoLoader loader)
            loader.ApplySize();
    }

    private void ApplySize()
    {
        var size = Math.Max(12, LogoSize);
        var hopHeadroom = Math.Max(3, size * 0.2);
        Width = size * 1.15;
        Height = size + hopHeadroom;

        _logo.Width = size;
        _logo.Height = size;
        _logo.Margin = new Thickness(0, 0, 0, Math.Max(1, size * 0.04));

        _shadow.Width = size * 0.68;
        _shadow.Height = Math.Max(2.5, size * 0.12);

        if (_running)
        {
            StopAnimation();
            SyncAnimation();
        }
    }

    private void SyncAnimation()
    {
        if (!IsLoaded || !IsVisible || !MotionEngine.Enabled)
        {
            StopAnimation();
            return;
        }
        if (_running) return;

        var size = Math.Max(12, LogoSize);
        var jump = -Math.Max(2.5, size * 0.17);
        var cycle = TimeSpan.FromMilliseconds(920);

        // Hop Y: land -> quick spring up -> float peak -> soft land -> brief settle
        var hopAnim = new DoubleAnimationUsingKeyFrames { Duration = cycle, RepeatBehavior = RepeatBehavior.Forever };
        hopAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.0)));
        hopAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.14)));
        hopAnim.KeyFrames.Add(new EasingDoubleKeyFrame(jump, KeyTime.FromPercent(0.42),
            new CubicEase { EasingMode = EasingMode.EaseOut }));
        hopAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.70),
            new CubicEase { EasingMode = EasingMode.EaseIn }));
        hopAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1.0)));

        // Squash & stretch
        var sxAnim = new DoubleAnimationUsingKeyFrames { Duration = cycle, RepeatBehavior = RepeatBehavior.Forever };
        sxAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(0.0)));
        sxAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.07, KeyTime.FromPercent(0.12)));
        sxAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0.95, KeyTime.FromPercent(0.32)));
        sxAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(0.55)));
        sxAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.06, KeyTime.FromPercent(0.72)));
        sxAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(0.92)));

        var syAnim = new DoubleAnimationUsingKeyFrames { Duration = cycle, RepeatBehavior = RepeatBehavior.Forever };
        syAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(0.0)));
        syAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0.92, KeyTime.FromPercent(0.12)));
        syAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.05, KeyTime.FromPercent(0.32)));
        syAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(0.55)));
        syAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0.93, KeyTime.FromPercent(0.72)));
        syAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(0.92)));

        // Playful subtle tilt
        var tiltAnim = new DoubleAnimationUsingKeyFrames { Duration = cycle, RepeatBehavior = RepeatBehavior.Forever };
        tiltAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.0)));
        tiltAnim.KeyFrames.Add(new EasingDoubleKeyFrame(-4.5, KeyTime.FromPercent(0.36)));
        tiltAnim.KeyFrames.Add(new EasingDoubleKeyFrame(4.0, KeyTime.FromPercent(0.62)));
        tiltAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.90)));

        // Ground shadow shrinks slightly while airborne
        var shxAnim = new DoubleAnimationUsingKeyFrames { Duration = cycle, RepeatBehavior = RepeatBehavior.Forever };
        shxAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(0.0)));
        shxAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.08, KeyTime.FromPercent(0.14)));
        shxAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0.68, KeyTime.FromPercent(0.42)));
        shxAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.06, KeyTime.FromPercent(0.70)));
        shxAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(1.0)));

        var shOpAnim = new DoubleAnimationUsingKeyFrames { Duration = cycle, RepeatBehavior = RepeatBehavior.Forever };
        shOpAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(0.0)));
        shOpAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0.50, KeyTime.FromPercent(0.42)));
        shOpAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(0.70)));

        _running = true;
        _hop.BeginAnimation(TranslateTransform.YProperty, hopAnim);
        _squash.BeginAnimation(ScaleTransform.ScaleXProperty, sxAnim);
        _squash.BeginAnimation(ScaleTransform.ScaleYProperty, syAnim);
        _tilt.BeginAnimation(RotateTransform.AngleProperty, tiltAnim);
        _shadowScale.BeginAnimation(ScaleTransform.ScaleXProperty, shxAnim);
        _shadow.BeginAnimation(OpacityProperty, shOpAnim);
    }

    private void StopAnimation()
    {
        if (!_running) return;
        _running = false;
        _hop.BeginAnimation(TranslateTransform.YProperty, null);
        _squash.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _squash.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _tilt.BeginAnimation(RotateTransform.AngleProperty, null);
        _shadowScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _shadow.BeginAnimation(OpacityProperty, null);
        _hop.Y = 0;
        _squash.ScaleX = 1;
        _squash.ScaleY = 1;
        _tilt.Angle = 0;
        _shadowScale.ScaleX = 1;
        _shadow.Opacity = 1;
    }
}
