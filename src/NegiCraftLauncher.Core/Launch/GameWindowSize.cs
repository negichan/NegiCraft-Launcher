namespace NegiCraftLauncher.Core.Launch;

/// <summary>
/// 当前显示器有多大。<see cref="Width"/> / <see cref="Height"/> 是<b>物理像素</b>，<see cref="Scale"/> 是系统缩放
/// （<c>1.5</c> ＝ 150%）。默认游戏窗口按它等比缩放，可"问屏幕"只有界面层会 —— WPF 与 Avalonia 各一套 API，
/// Core 又不许引 UI 框架 —— 所以由那边在 UI 线程上读好递进来，启动这边只拿结果。
/// </summary>
public sealed record ScreenSize(int Width, int Height, double Scale = 1.0);

/// <summary>游戏窗口开多大。<c>--width</c> / <c>--height</c> 量的是客户区，不含标题栏。</summary>
public static class GameWindowSize
{
    /// <summary>读不到显示器尺寸时的兜底窗口大小（常规 720p 窗口，避免顶满 1080p 屏幕）。</summary>
    public const int DefaultWidth = 1280;
    public const int DefaultHeight = 720;

    /// <summary>默认窗口占当前显示器边长的比例（2/3：1080p→1280×720，4K→2560×1440，留出标题栏和任务栏）。</summary>
    private const double DefaultScreenRatio = 2.0 / 3.0;

    /// <summary>
    /// 像话的边长。比下限小的只可能是打到一半的数字（先打了个 2，后面还没跟上来）；
    /// 上限防的是多按一位的 19200 —— 那种尺寸一开窗就超出了显卡能画的范围。
    /// </summary>
    public const int MinEdge = 320;
    public const int MaxEdge = 16384;

    /// <summary>不在上面那个范围里的一律当"没填"。</summary>
    public static int? Sanitise(int? edge) => edge is >= MinEdge and <= MaxEdge ? edge : null;

    /// <summary>给定显示器与 Java 大版本时的默认窗口尺寸。</summary>
    public static (int Width, int Height) DefaultFor(ScreenSize? screen, int javaMajor = 21) =>
        Resolve(null, null, screen, javaMajor);

    /// <param name="width">实例自己定的宽；<c>null</c> ＝ 按当前显示器比例取默认窗口大小。</param>
    /// <param name="height">实例自己定的高；<c>null</c> ＝ 按当前显示器比例取默认窗口大小。</param>
    /// <param name="screen">当前显示器大小；<c>null</c> ＝ 读不到，回退到 <see cref="DefaultWidth"/> × <see cref="DefaultHeight"/>。</param>
    /// <param name="javaMajor">游戏用的 Java 大版本，只用来判断它认不认 DPI 缩放。</param>
    public static (int Width, int Height) Resolve(int? width, int? height, ScreenSize? screen, int javaMajor)
    {
        var w = Sanitise(width);
        var h = Sanitise(height);
        if (screen is not { Width: > 0, Height: > 0 } usable) return (w ?? DefaultWidth, h ?? DefaultHeight);

        double baseWidth = usable.Width;
        double baseHeight = usable.Height;

        // Java 8 的进程不声明 DPI 感知，LWJGL 也不替它声明：Windows 把它的坐标按系统缩放"虚拟化"，
        // --width 1920 在 125% 的屏上是 2400 个物理像素。Java 9 起 JVM 自己就是感知的，参数即物理像素。
        // 所以老 Java 要先换算成逻辑尺寸，再按比例取窗口大小，避免撑出当前显示器。
        var scale = usable.Scale;
        if (javaMajor < 9 && double.IsFinite(scale) && scale > 1)
        {
            baseWidth /= scale;
            baseHeight /= scale;
        }

        // 取 2/3 并凑整为偶数，确保窗口模式下标题栏、边框和任务栏都能正常露出，不会看起来像无边框全屏。
        var defaultWidth = RoundToEven(baseWidth * DefaultScreenRatio);
        var defaultHeight = RoundToEven(baseHeight * DefaultScreenRatio);

        defaultWidth = Math.Clamp(defaultWidth, MinEdge, MaxEdge);
        defaultHeight = Math.Clamp(defaultHeight, MinEdge, MaxEdge);

        return (w ?? defaultWidth, h ?? defaultHeight);
    }

    private static int RoundToEven(double value) => (int)Math.Round(value / 2.0, MidpointRounding.AwayFromZero) * 2;
}
