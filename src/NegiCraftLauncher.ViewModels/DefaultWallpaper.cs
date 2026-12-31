using NegiCraftLauncher.Raster;

namespace NegiCraftLauncher.ViewModels;

/// <summary>
/// 内置默认壁纸：打包进程序集的 <c>default_wallpaper.jpg</c>。
///
/// <para>图片出厂前已按 1180:720（59:36）壳比例左对齐裁好（等价于取景 <c>PanX=100, PanY=0, Zoom=100</c>
/// 的取景框），所以视图层用 <c>UniformToFill</c> 直接铺就是设计取景，宽高比不拉伸变形，
/// 也不占用用户的自定义背景路径与取景参数。</para>
///
/// <para>解码结果进程内缓存一份（默认壁纸是固定图，不像自选壁纸会换路径）；未注入解码器
/// （离屏探针 / 单元测试）或解码失败时回落到纯代码生成的像素场景，保证首页永不空白。</para>
/// </summary>
public static class DefaultWallpaper
{
    private static readonly object Gate = new();
    private static PixelBuffer? _cached;

    public static PixelBuffer Load(IBitmapDecoder? decoder)
    {
        lock (Gate)
        {
            if (_cached is not null) return _cached;
        }

        PixelBuffer? loaded = null;
        if (decoder is not null)
        {
            try
            {
                using var stream = typeof(DefaultWallpaper).Assembly.GetManifestResourceStream("default_wallpaper.jpg");
                if (stream is not null)
                {
                    using var ms = new MemoryStream();
                    stream.CopyTo(ms);
                    loaded = PixelBuffer.Downsample(
                        decoder.DecodeBytes(ms.ToArray()),
                        MainWindowViewModel.BackgroundMaxLongEdge);
                }
            }
            catch
            {
                // 资源缺失或解码异常：静默回落到代码生成场景，不让启动器因默认壁纸起不来。
            }
        }

        var result = loaded ?? PixelArt.CreateBackground(dark: true);
        lock (Gate)
        {
            _cached ??= result;
            return _cached;
        }
    }
}
