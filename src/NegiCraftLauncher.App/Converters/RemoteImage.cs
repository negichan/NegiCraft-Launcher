using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.App.Converters;

/// <summary>
/// 异步加载远程图标与封面图（内存缓存 + 在途去重 + 并发限流 + 按目标宽度解码 + 回收防串图）。
/// 解码失败时静默保留底层的渐变或首字母占位。
/// </summary>
public static class RemoteImage
{
    public const int DefaultDecodeWidth = 360;

    public static readonly DependencyProperty SourceUrlProperty =
        DependencyProperty.RegisterAttached(
            "SourceUrl",
            typeof(string),
            typeof(RemoteImage),
            new PropertyMetadata(null, OnImagePropertyChanged));

    public static readonly DependencyProperty DecodeWidthProperty =
        DependencyProperty.RegisterAttached(
            "DecodeWidth",
            typeof(int),
            typeof(RemoteImage),
            new PropertyMetadata(DefaultDecodeWidth, OnImagePropertyChanged));

    private static readonly ConcurrentDictionary<string, BitmapSource> Cache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Task<BitmapSource?>> InFlight = new(StringComparer.Ordinal);
    private static readonly ConcurrentQueue<string> CacheOrder = new();
    private static readonly SemaphoreSlim LoadGate = new(6, 6);
    private const int MaxCacheEntries = 240;

    /// <summary>磁盘缓存上限（MB），0 表示无限制；由设置页实时同步。</summary>
    public static int MaxDiskCacheMb { get; set; } = 512;

    /// <summary>清空内存中的已解码图片缓存（配合磁盘缓存清理使用）。</summary>
    public static void ClearMemoryCache()
    {
        Cache.Clear();
        while (CacheOrder.TryDequeue(out _)) { }
    }

    public static string? GetSourceUrl(DependencyObject obj) => (string?)obj.GetValue(SourceUrlProperty);

    public static void SetSourceUrl(DependencyObject obj, string? value) => obj.SetValue(SourceUrlProperty, value);

    public static int GetDecodeWidth(DependencyObject obj) => (int)obj.GetValue(DecodeWidthProperty);

    public static void SetDecodeWidth(DependencyObject obj, int value) => obj.SetValue(DecodeWidthProperty, value);

    private static void OnImagePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Image image) return;

        var url = GetSourceUrl(image);
        image.Source = null;
        if (string.IsNullOrWhiteSpace(url) ||
            (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
             !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var decodeWidth = GetDecodeWidth(image);
        if (decodeWidth <= 0) decodeWidth = DefaultDecodeWidth;
        var cacheKey = $"{decodeWidth}\0{url}";

        if (Cache.TryGetValue(cacheKey, out var cached))
        {
            image.Source = cached;
            return;
        }

        _ = LoadIntoImageAsync(image, url, decodeWidth, cacheKey);
    }

    private static async Task LoadIntoImageAsync(Image image, string url, int decodeWidth, string cacheKey)
    {
        var bmp = await GetOrFetchAsync(url, decodeWidth, cacheKey).ConfigureAwait(false);
        if (bmp is null) return;

        await image.Dispatcher.InvokeAsync(() =>
        {
            var currentWidth = GetDecodeWidth(image);
            if (currentWidth <= 0) currentWidth = DefaultDecodeWidth;
            if (currentWidth == decodeWidth &&
                string.Equals(GetSourceUrl(image), url, StringComparison.Ordinal))
            {
                image.Source = bmp;
            }
        }, DispatcherPriority.Background);
    }

    private static Task<BitmapSource?> GetOrFetchAsync(string url, int decodeWidth, string cacheKey)
    {
        if (Cache.TryGetValue(cacheKey, out var cached))
            return Task.FromResult<BitmapSource?>(cached);

        return InFlight.GetOrAdd(cacheKey, key => FetchAndCacheAsync(url, decodeWidth, key));
    }

    private static async Task<BitmapSource?> FetchAndCacheAsync(string url, int decodeWidth, string cacheKey)
    {
        try
        {
            await LoadGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (Cache.TryGetValue(cacheKey, out var cached)) return cached;

                var bytes = ImageDiskCache.TryRead(url);
                if (bytes is null)
                {
                    using var response = await NclHttp.Shared.GetAsync(url, HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode) return null;
                    bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    if (bytes.Length == 0) return null;
                    ImageDiskCache.Save(url, bytes, MaxDiskCacheMb);
                }

                var bmp = new BitmapImage();
                using (var ms = new MemoryStream(bytes))
                {
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = decodeWidth;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                }
                bmp.Freeze();

                if (Cache.TryAdd(cacheKey, bmp))
                {
                    CacheOrder.Enqueue(cacheKey);
                    while (CacheOrder.Count > MaxCacheEntries && CacheOrder.TryDequeue(out var oldest))
                    {
                        Cache.TryRemove(oldest, out _);
                    }
                }

                return bmp;
            }
            finally
            {
                LoadGate.Release();
            }
        }
        catch
        {
            // 网络或解码失败（例如老系统缺少 WebP 解码器）时静默保留占位底图。
            return null;
        }
        finally
        {
            InFlight.TryRemove(cacheKey, out _);
        }
    }
}

/// <summary>将 "#RRGGBB" 字符串转换为 Color，用于卡片封面渐变。</summary>
public sealed class HexToColorConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        ParseHex(value as string);

    internal static Color ParseHex(string? hex)
    {
        if (hex is { Length: 7 or 9 } && hex[0] == '#')
        {
            try
            {
                return (Color)ColorConverter.ConvertFromString(hex);
            }
            catch
            {
            }
        }
        return Color.FromRgb(0x3C, 0x43, 0x55);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>按起止色和方向缓存并冻结封面渐变画刷，避免每张卡片重复创建画刷与渐变停靠点。</summary>
public sealed class CoverGradientBrushConverter : IMultiValueConverter
{
    private static readonly ConcurrentDictionary<string, LinearGradientBrush> BrushCache = new(StringComparer.Ordinal);

    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        var startHex = values.Length > 0 ? values[0] as string ?? "#3C4355" : "#3C4355";
        var endHex = values.Length > 1 ? values[1] as string ?? "#1D222C" : "#1D222C";
        var vertical = string.Equals(parameter as string, "vertical", StringComparison.OrdinalIgnoreCase);
        var key = vertical ? $"V\0{startHex}\0{endHex}" : $"D\0{startHex}\0{endHex}";

        return BrushCache.GetOrAdd(key, _ =>
        {
            var start = HexToColorConverter.ParseHex(startHex);
            var end = HexToColorConverter.ParseHex(endHex);
            var brush = new LinearGradientBrush(
                start,
                end,
                new Point(0, 0),
                vertical ? new Point(0, 1) : new Point(1, 1));
            brush.Freeze();
            return brush;
        });
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
