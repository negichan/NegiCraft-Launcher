using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NegiCraftLauncher.App.Controls;

/// <summary>
/// 单行文本超长时平滑往返滚动（未溢出时静止且无遮罩，隐藏/卸载/回收时自动停止动画）。
/// </summary>
public sealed class MarqueeText : FrameworkElement
{
    private const double ScrollSpeedPxPerSec = 50.0;
    private const double MinScrollSeconds = 0.9;
    private const double StartPauseSeconds = 1.2;
    private const double EndPauseSeconds = 1.0;
    private const double RightFadePx = 10.0;

    private readonly TextBlock _textBlock;
    private readonly TranslateTransform _transform = new();
    private bool _isAnimating;
    private double _lastOverflow;
    private double _lastWidth;
    private string _lastText = "";
    private bool _isLoaded;

    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(
            nameof(Text),
            typeof(string),
            typeof(MarqueeText),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure, OnVisualChanged));

    public static readonly DependencyProperty FontFamilyProperty =
        TextBlock.FontFamilyProperty.AddOwner(
            typeof(MarqueeText),
            new FrameworkPropertyMetadata(OnTextAppearanceChanged));

    public static readonly DependencyProperty FontSizeProperty =
        TextBlock.FontSizeProperty.AddOwner(
            typeof(MarqueeText),
            new FrameworkPropertyMetadata(14.0, FrameworkPropertyMetadataOptions.AffectsMeasure, OnTextAppearanceChanged));

    public static readonly DependencyProperty FontWeightProperty =
        TextBlock.FontWeightProperty.AddOwner(
            typeof(MarqueeText),
            new FrameworkPropertyMetadata(FontWeights.Normal, FrameworkPropertyMetadataOptions.AffectsMeasure, OnTextAppearanceChanged));

    public static readonly DependencyProperty ForegroundProperty =
        TextBlock.ForegroundProperty.AddOwner(
            typeof(MarqueeText),
            new FrameworkPropertyMetadata(Brushes.White, OnTextAppearanceChanged));

    public static readonly DependencyProperty TextStyleProperty =
        DependencyProperty.Register(
            nameof(TextStyle),
            typeof(Style),
            typeof(MarqueeText),
            new FrameworkPropertyMetadata(null, OnTextStyleChanged));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public FontFamily FontFamily
    {
        get => (FontFamily)GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public FontWeight FontWeight
    {
        get => (FontWeight)GetValue(FontWeightProperty);
        set => SetValue(FontWeightProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public Style? TextStyle
    {
        get => (Style?)GetValue(TextStyleProperty);
        set => SetValue(TextStyleProperty, value);
    }

    public MarqueeText()
    {
        ClipToBounds = true;

        _textBlock = new TextBlock
        {
            TextWrapping = TextWrapping.NoWrap,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = _transform,
            UseLayoutRounding = true,
        };

        AddVisualChild(_textBlock);
        AddLogicalChild(_textBlock);

        Loaded += (_, _) =>
        {
            _isLoaded = true;
            UpdateMarquee(forceRestart: true);
        };
        Unloaded += (_, _) =>
        {
            _isLoaded = false;
            StopAnimation();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) UpdateMarquee(forceRestart: true);
            else StopAnimation();
        };
        SizeChanged += (_, _) => UpdateMarquee(forceRestart: false);
    }

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) =>
        index == 0 ? _textBlock : throw new ArgumentOutOfRangeException(nameof(index));

    protected override Size MeasureOverride(Size availableSize)
    {
        _textBlock.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        var desired = _textBlock.DesiredSize;
        var width = double.IsInfinity(availableSize.Width)
            ? desired.Width
            : Math.Min(desired.Width, availableSize.Width);
        return new Size(width, desired.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _textBlock.Measure(new Size(double.PositiveInfinity, finalSize.Height));
        var contentWidth = Math.Max(finalSize.Width, _textBlock.DesiredSize.Width);
        _textBlock.Arrange(new Rect(0, 0, contentWidth, finalSize.Height));
        return finalSize;
    }

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var self = (MarqueeText)d;
        self._textBlock.Text = self.Text ?? "";
        self.UpdateMarquee(forceRestart: true);
    }

    private static void OnTextAppearanceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var self = (MarqueeText)d;
        if (e.Property == FontFamilyProperty) self._textBlock.FontFamily = self.FontFamily;
        else if (e.Property == FontSizeProperty) self._textBlock.FontSize = self.FontSize;
        else if (e.Property == FontWeightProperty) self._textBlock.FontWeight = self.FontWeight;
        else if (e.Property == ForegroundProperty) self._textBlock.Foreground = self.Foreground;

        self.InvalidateMeasure();
        self.UpdateMarquee(forceRestart: true);
    }

    private static void OnTextStyleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var self = (MarqueeText)d;
        self._textBlock.Style = self.TextStyle;
        self.InvalidateMeasure();
        self.UpdateMarquee(forceRestart: true);
    }

    private void UpdateMarquee(bool forceRestart)
    {
        if (!_isLoaded || !IsVisible || ActualWidth <= 1)
        {
            StopAnimation();
            return;
        }

        _textBlock.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var textWidth = _textBlock.DesiredSize.Width;
        var overflow = textWidth - ActualWidth;
        var text = Text ?? "";

        if (overflow <= 1.5)
        {
            StopAnimation();
            _lastOverflow = 0;
            _lastWidth = ActualWidth;
            _lastText = text;
            return;
        }

        if (!forceRestart &&
            Math.Abs(overflow - _lastOverflow) < 0.5 &&
            Math.Abs(ActualWidth - _lastWidth) < 0.5 &&
            string.Equals(text, _lastText, StringComparison.Ordinal) &&
            _isAnimating)
        {
            return;
        }

        _lastOverflow = overflow;
        _lastWidth = ActualWidth;
        _lastText = text;

        StartOneWayAnimation(overflow + 6.0);
    }

    private void ApplyRightFadeMask(double width)
    {
        var fadeStart = Math.Clamp(1.0 - RightFadePx / Math.Max(width, RightFadePx + 1.0), 0.78, 0.97);
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 0, 0, 0), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 0, 0, 0), fadeStart));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0, 0, 0), 1.0));
        brush.Freeze();
        OpacityMask = brush;
    }

    private void StartOneWayAnimation(double distance)
    {
        StopAnimation();

        _isAnimating = true;
        ApplyRightFadeMask(ActualWidth);

        var scrollSec = Math.Max(MinScrollSeconds, distance / ScrollSpeedPxPerSec);
        var t1 = TimeSpan.FromSeconds(StartPauseSeconds);
        var t2 = t1 + TimeSpan.FromSeconds(scrollSec);
        var t3 = t2 + TimeSpan.FromSeconds(EndPauseSeconds);
        var t4 = t3 + TimeSpan.FromSeconds(scrollSec);

        // 停留 -> 往返匀速滚动。
        var anim = new DoubleAnimationUsingKeyFrames
        {
            Duration = t4,
            RepeatBehavior = RepeatBehavior.Forever,
        };
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, TimeSpan.Zero));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(0, t1));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(-distance, t2));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(-distance, t3));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(0, t4));

        _transform.BeginAnimation(TranslateTransform.XProperty, anim);
    }

    private void StopAnimation()
    {
        _isAnimating = false;
        _transform.BeginAnimation(TranslateTransform.XProperty, null);
        _transform.X = 0;
        OpacityMask = null;
    }
}
