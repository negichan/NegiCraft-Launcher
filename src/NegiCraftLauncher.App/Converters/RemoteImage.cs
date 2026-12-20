using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.App.Converters;

/// <summary>
/// 异步加载远程图标与封面图（带内存缓存与回收防串图）。解码失败时静默保留底层的渐变或首字母占位。
/// </summary>
public static class RemoteImage
{
    public static readonly DependencyProperty SourceUrlProperty =
        DependencyProperty.RegisterAttached(
            "SourceUrl",
            typeof(string),
            typeof(RemoteImage),
            new PropertyMetadata(null, OnSourceUrlChanged));

    private static readonly ConcurrentDictionary<string, BitmapSource> Cache = new(StringComparer.Ordinal);
    private static readonly ConcurrentQueue<string> CacheOrder = new();
    private const int MaxCacheEntries = 240;

    public static string? GetSourceUrl(DependencyObject obj) => (string?)obj.GetValue(SourceUrlProperty);

    public static void SetSourceUrl(DependencyObject obj, string? value) => obj.SetValue(SourceUrlProperty, value);

    private static void OnSourceUrlChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Image image) return;

        var url = e.NewValue as string;
        image.Source = null;
        if (string.IsNullOrWhiteSpace(url) ||
            (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
             !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        if (Cache.TryGetValue(url, out var cached))
        {
            image.Source = cached;
            return;
        }

        _ = LoadAsync(image, url);
    }

    private static async Task LoadAsync(Image image, string url)
    {
        try
        {
            using var response = await NclHttp.Shared.GetAsync(url, HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return;
            var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (bytes.Length == 0) return;

            var bmp = new BitmapImage();
            using (var ms = new MemoryStream(bytes))
            {
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 360;
                bmp.StreamSource = ms;
                bmp.EndInit();
            }
            bmp.Freeze();

            if (Cache.TryAdd(url, bmp))
            {
                CacheOrder.Enqueue(url);
                while (CacheOrder.Count > MaxCacheEntries && CacheOrder.TryDequeue(out var oldest))
                {
                    Cache.TryRemove(oldest, out _);
                }
            }

            await image.Dispatcher.InvokeAsync(() =>
            {
                if (string.Equals(GetSourceUrl(image), url, StringComparison.Ordinal))
                {
                    image.Source = bmp;
                }
            });
        }
        catch
        {
            // 网络或解码失败（例如老系统缺少 WebP 解码器）时静默保留占位底图。
        }
    }
}

/// <summary>将 "#RRGGBB" 字符串转换为 Color，用于卡片封面渐变。</summary>
public sealed class HexToColorConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string hex && hex.Length is 7 or 9 && hex[0] == '#')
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
