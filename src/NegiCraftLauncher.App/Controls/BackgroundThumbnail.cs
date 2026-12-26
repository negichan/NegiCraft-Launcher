using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NegiCraftLauncher.App.Media;

namespace NegiCraftLauncher.App.Controls;

public sealed class BackgroundThumbnail : Image
{
    public static readonly DependencyProperty PathProperty = DependencyProperty.Register(
        nameof(Path), typeof(string), typeof(BackgroundThumbnail), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty IsVideoProperty = DependencyProperty.Register(
        nameof(IsVideo), typeof(bool), typeof(BackgroundThumbnail), new PropertyMetadata(false, Changed));
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(double), typeof(BackgroundThumbnail), new PropertyMetadata(0.0, CornerChanged));
    private static readonly DependencyPropertyKey IsLoadingPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsLoading), typeof(bool), typeof(BackgroundThumbnail), new PropertyMetadata(false));
    public static readonly DependencyProperty IsLoadingProperty = IsLoadingPropertyKey.DependencyProperty;
    private static readonly DependencyPropertyKey HasThumbnailPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(HasThumbnail), typeof(bool), typeof(BackgroundThumbnail), new PropertyMetadata(false));
    public static readonly DependencyProperty HasThumbnailProperty = HasThumbnailPropertyKey.DependencyProperty;
    private int _request;

    public string? Path { get => (string?)GetValue(PathProperty); set => SetValue(PathProperty, value); }
    public bool IsVideo { get => (bool)GetValue(IsVideoProperty); set => SetValue(IsVideoProperty, value); }
    public double CornerRadius { get => (double)GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }
    public bool IsLoading => (bool)GetValue(IsLoadingProperty);
    public bool HasThumbnail => (bool)GetValue(HasThumbnailProperty);

    public BackgroundThumbnail()
    {
        Loaded += (_, _) => Refresh();
        SizeChanged += (_, _) => ApplyCornerClip();
        Unloaded += (_, _) => Release();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) Refresh();
            else Release();
        };
    }

    private static void Changed(DependencyObject target, DependencyPropertyChangedEventArgs args) =>
        ((BackgroundThumbnail)target).Refresh();

    private static void CornerChanged(DependencyObject target, DependencyPropertyChangedEventArgs args) =>
        ((BackgroundThumbnail)target).ApplyCornerClip();

    // Image 在 UniformToFill 下 MeasureOverride 会返回按原图比例放大后的尺寸（超出槽位），
    // Grid 会按 max(DesiredSize, slot) 排布 ⇒ 元素实际宽/高溢出内缩框，圆角处图片穿出描边。
    // 这里把 DesiredSize 钳回可用槽位，元素边界严格等于父容器分配的区域。
    protected override Size MeasureOverride(Size availableSize)
    {
        var desired = base.MeasureOverride(availableSize);
        if (!double.IsInfinity(availableSize.Width)) desired.Width = Math.Min(desired.Width, availableSize.Width);
        if (!double.IsInfinity(availableSize.Height)) desired.Height = Math.Min(desired.Height, availableSize.Height);
        return desired;
    }

    // WPF Image.ArrangeOverride 在 UniformToFill 下同样返回放大后的尺寸，导致元素从左上角往右/下
    // 溢出父槽位、ActualWidth 变大，自绘圆角 Clip 也跟着外扩。这里把元素尺寸锁回分配的槽位。
    protected override Size ArrangeOverride(Size finalSize)
    {
        base.ArrangeOverride(finalSize);
        return finalSize;
    }

    // WPF Image 没有圆角属性，外层 Border 的 ClipToBounds 也只裁矩形，圆角得自己给裁剪几何。
    private void ApplyCornerClip()
    {
        var r = Math.Max(0, CornerRadius);
        if (r <= 0 || ActualWidth <= 0 || ActualHeight <= 0)
        {
            Clip = null;
            return;
        }
        var clip = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), r, r);
        clip.Freeze();
        Clip = clip;
    }

    private void Release()
    {
        _request++;
        Source = null;
        SetValue(IsLoadingPropertyKey, false);
        SetValue(HasThumbnailPropertyKey, false);
    }

    private async void Refresh()
    {
        Release();
        if (!IsLoaded || !IsVisible || string.IsNullOrEmpty(Path)) return;
        var request = _request;
        SetValue(IsLoadingPropertyKey, true);
        var image = await BackgroundThumbnailCache.GetAsync(Path, IsVideo);
        if (request != _request || !IsLoaded || !IsVisible) return;
        Source = image;
        SetValue(HasThumbnailPropertyKey, image is not null);
        SetValue(IsLoadingPropertyKey, false);
    }
}
