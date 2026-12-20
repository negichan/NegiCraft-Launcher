namespace NegiCraftLauncher.Core.Launch;

/// <summary>
/// 主屏有多大。<see cref="Width"/> / <see cref="Height"/> 是<b>物理像素</b>，<see cref="Scale"/> 是系统缩放
/// （<c>1.5</c> ＝ 150%）。游戏窗口默认按它封顶，可"问屏幕"只有界面层会 —— WPF 与 Avalonia 各一套 API，
/// Core 又不许引 UI 框架 —— 所以由那边在 UI 线程上读好递进来，启动这边只拿结果。
/// </summary>
public sealed record ScreenSize(int Width, int Height, double Scale = 1.0);

/// <summary>游戏窗口开多大。<c>--width</c> / <c>--height</c> 量的是客户区，不含标题栏。</summary>
public static class GameWindowSize
{
    /// <summary>没设时的默认：1080p 整屏大小。1080p 屏上正好一屏，更大的屏上也是一扇够用的大窗。</summary>
    public const int DefaultWidth = 1920;
    public const int DefaultHeight = 1080;

    /// <summary>
    /// 像话的边长。比下限小的只可能是打到一半的数字（先打了个 2，后面还没跟上来）；
    /// 上限防的是多按一位的 19200 —— 那种尺寸一开窗就超出了显卡能画的范围。
    /// </summary>
    public const int MinEdge = 320;
    public const int MaxEdge = 16384;

    /// <summary>不在上面那个范围里的一律当"没填"。</summary>
    public static int? Sanitise(int? edge) => edge is >= MinEdge and <= MaxEdge ? edge : null;

    /// <param name="width">实例自己定的宽；<c>null</c> ＝ 没设。</param>
    /// <param name="height">实例自己定的高；<c>null</c> ＝ 没设。</param>
    /// <param name="screen">主屏大小；<c>null</c> ＝ 读不到，不封顶。</param>
    /// <param name="javaMajor">游戏用的 Java 大版本，只用来判断它认不认 DPI 缩放。</param>
    public static (int Width, int Height) Resolve(int? width, int? height, ScreenSize? screen, int javaMajor)
    {
        var w = Sanitise(width);
        var h = Sanitise(height);
        if (screen is not { Width: > 0, Height: > 0 } usable) return (w ?? DefaultWidth, h ?? DefaultHeight);

        // 默认值不超过屏幕 —— 只管没填的那一边。1366×768 的笔记本上开 1920×1080，右边和底下一截
        // 永远够不着；而用户自己填的边是他的明确要求，满屏还是小窗都由他。
        var maxWidth = usable.Width;
        var maxHeight = usable.Height;

        // Java 8 的进程不声明 DPI 感知，LWJGL 也不替它声明：Windows 把它的坐标按系统缩放"虚拟化"，
        // --width 1920 在 125% 的屏上是 2400 个物理像素。Java 9 起 JVM 自己就是感知的，参数即物理像素。
        // 所以老 Java 要按逻辑尺寸封顶，宁可窗口小一圈，也不能撑出屏幕。
        var scale = usable.Scale;
        if (javaMajor < 9 && double.IsFinite(scale) && scale > 1)
        {
            maxWidth = (int)(usable.Width / scale);
            maxHeight = (int)(usable.Height / scale);
        }

        return (w ?? Math.Min(DefaultWidth, maxWidth), h ?? Math.Min(DefaultHeight, maxHeight));
    }
}
