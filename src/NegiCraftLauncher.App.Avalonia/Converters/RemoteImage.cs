using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.App.Avalonia.Converters;

/// <summary>
/// 异步加载远程图标与封面图（内存缓存 + 在途去重 + 并发限流 + 按目标宽度解码 + 回收防串图）。
/// 解码失败时静默保留底层占位底图或首字母。
/// </summary>
public static class RemoteImage
{
    public const int DefaultDecodeWidth = 360;

    public static readonly AttachedProperty<string?> SourceUrlProperty =
        AvaloniaProperty.RegisterAttached<Image, string?>("SourceUrl", typeof(RemoteImage));

    public static readonly AttachedProperty<int> DecodeWidthProperty =
        AvaloniaProperty.RegisterAttached<Image, int>("DecodeWidth", typeof(RemoteImage), DefaultDecodeWidth);

    private static readonly ConcurrentDictionary<string, Bitmap> Cache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> InFlight = new(StringComparer.Ordinal);
    private static readonly ConcurrentQueue<string> CacheOrder = new();
    private static readonly SemaphoreSlim LoadGate = new(6, 6);
    private const int MaxCacheEntries = 240;

    static RemoteImage()
    {
        SourceUrlProperty.Changed.AddClassHandler<Image>(OnImagePropertyChanged);
        DecodeWidthProperty.Changed.AddClassHandler<Image>(OnImagePropertyChanged);
    }

    public static string? GetSourceUrl(Image image) => image.GetValue(SourceUrlProperty);

    public static void SetSourceUrl(Image image, string? value) => image.SetValue(SourceUrlProperty, value);

    public static int GetDecodeWidth(Image image) => image.GetValue(DecodeWidthProperty);

    public static void SetDecodeWidth(Image image, int value) => image.SetValue(DecodeWidthProperty, value);

    private static void OnImagePropertyChanged(Image image, AvaloniaPropertyChangedEventArgs e)
    {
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

        Dispatcher.UIThread.Post(() =>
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

    private static Task<Bitmap?> GetOrFetchAsync(string url, int decodeWidth, string cacheKey)
    {
        if (Cache.TryGetValue(cacheKey, out var cached))
            return Task.FromResult<Bitmap?>(cached);

        return InFlight.GetOrAdd(cacheKey, key => FetchAndCacheAsync(url, decodeWidth, key));
    }

    private static async Task<Bitmap?> FetchAndCacheAsync(string url, int decodeWidth, string cacheKey)
    {
        try
        {
            await LoadGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (Cache.TryGetValue(cacheKey, out var cached)) return cached;

                using var response = await NclHttp.Shared.GetAsync(url, HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return null;
                var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                if (bytes.Length == 0) return null;

                Bitmap bmp;
                using (var ms = new MemoryStream(bytes))
                {
                    bmp = Bitmap.DecodeToWidth(ms, decodeWidth);
                }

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
            return null;
        }
        finally
        {
            InFlight.TryRemove(cacheKey, out _);
        }
    }
}
