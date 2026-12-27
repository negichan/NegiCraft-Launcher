using System.Windows.Media.Animation;

namespace NegiCraftLauncher.Theme;

/// <summary>
/// 全项目动画的时长与曲线。改这里 = 改全局节奏，业务代码不要再写裸毫秒数。
///
/// <para>时长按"用户能感知的节奏"分档命名（Fast / Base / Slow），不按具体毫秒命名：
/// 以后要整体调速，改这里的数值就够，调用点不用动。</para>
///
/// <para>曲线两条，对应"元素从哪里来、到哪里去"的语义 —— 进入用 <see cref="Enter"/>（快出慢停），
/// 退出用 <see cref="Exit"/>（慢起快走）。</para>
/// </summary>
public static class Motion
{
    /// <summary>瞬时。只用于降级路径，业务代码不该直接引用。</summary>
    public static readonly TimeSpan Instant = TimeSpan.Zero;

    /// <summary>按下反馈：按钮压下去那一下要"弹"，再慢就发黏。</summary>
    public static readonly TimeSpan Press = TimeSpan.FromMilliseconds(60);

    /// <summary>按钮级微反馈：按下、hover 变色。</summary>
    public static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(100);

    /// <summary>hover 过渡：比按下稍慢，跟手但不抢戏。</summary>
    public static readonly TimeSpan Hover = TimeSpan.FromMilliseconds(125);

    /// <summary>常规过渡：淡入、6~8px 位移。</summary>
    public static readonly TimeSpan Base = TimeSpan.FromMilliseconds(160);

    /// <summary>明显位移：页面入场、弹窗入场。</summary>
    public static readonly TimeSpan Slow = TimeSpan.FromMilliseconds(240);

    /// <summary>弹窗退场：比常规快一点但保持肉眼可感知，避免 100ms 一闪而过。</summary>
    public static readonly TimeSpan ModalExit = TimeSpan.FromMilliseconds(200);

    /// <summary>Tab 切换淡入与位移：比页面切换更柔和，避免前几帧闪一下。</summary>
    public static readonly TimeSpan TabFade = TimeSpan.FromMilliseconds(260);

    public static readonly TimeSpan TabMove = TimeSpan.FromMilliseconds(320);

    /// <summary>主窗口首次显现：比页面过渡慢一档，配合 Enter 曲线柔和落定（只做纯淡入，不晃 3D 小人）。</summary>
    public static readonly TimeSpan Reveal = TimeSpan.FromMilliseconds(500);

    /// <summary>元素进入：柔和减速（ease-out-cubic，避免前几帧过冲闪烁）。</summary>
    public static KeySpline Enter { get; } = new(0.22, 0.61, 0.36, 1);

    /// <summary>元素退出：平稳加速离场（ease-in）。</summary>
    public static KeySpline Exit { get; } = new(0.32, 0, 0.67, 0);

    /// <summary>
    /// 缓动函数的等价物。只有非关键帧动画（<see cref="DoubleAnimation"/>）需要它；
    /// <see cref="MotionTween"/> 默认走 KeySpline，用不到这里。
    /// </summary>
    public static IEasingFunction EaseOut() => new CubicEase { EasingMode = EasingMode.EaseOut };
}
