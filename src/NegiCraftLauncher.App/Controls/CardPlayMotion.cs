using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NegiCraftLauncher.Theme;

namespace NegiCraftLauncher.App.Controls;

/// <summary>
/// 实例卡片 / 列表行那颗「启动」键的展开动画：非当前实例平时是一颗 34 的图标钮，鼠标移上来长成
/// 74 的「启动」胶囊（就是当前实例常驻的那一颗），移开再收回去；当前实例一直展开。
/// 对应稿子 <c>.card-play-btn</c>（design/styles.css）上 padding / gap / max-width 的三条过渡。
///
/// <para><b>动的只有三个 double</b>：按键的 <see cref="FrameworkElement.MinWidth"/>、装「启动」的那个壳的
/// <see cref="FrameworkElement.MaxWidth"/> 和 <see cref="UIElement.Opacity"/>。内容整体居中，壳一宽按键
/// 就往左长，右边缘贴着卡片不动 —— 视觉上等于稿子里"左右 padding 9 → 13"。
/// 壳的目标宽取的是<b>文字实宽</b>而不是一个够大的上限：两条 tween 同一条曲线，壳长满时按键刚好
/// 长到 74，图标相对按键只会单调右移。换成偏大的上限，壳会先一步长满，图标先往左漂两三像素再回来。</para>
///
/// <para><b>为什么不写在样式的 Storyboard 里</b>：和 <see cref="ButtonMotion"/> 同一个理由 —— 模板动画
/// 不认 <see cref="MotionEngine"/> 的全局开关和速度倍率；而且标签在 Content 里，不在模板的名字域中，
/// 样式的故事板点不到它。</para>
///
/// <para><b>基值归样式，动画归这里</b>：<see cref="MotionTween"/> 落地写的是本地值，会一直压着样式里的值。
/// 所以样式里照旧写全"非当前 / 当前"两态的 MinWidth、MaxWidth、Opacity（首帧就是对的，不用等 Loaded）；
/// 之后每一次状态变化 —— 悬停进出、<see cref="Current"/> 翻转 —— 都必须经过这里，让本地值跟上。
/// 漏一次本地值就和样式打架：悬停过的实例被设为当前之后，还是 34 宽。</para>
/// </summary>
public static class CardPlayMotion
{
    private static readonly ConditionalWeakTable<Button, Runner> Runners = new();

    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(CardPlayMotion), new PropertyMetadata(false, Changed));
    public static readonly DependencyProperty CurrentProperty = DependencyProperty.RegisterAttached(
        "Current", typeof(bool), typeof(CardPlayMotion), new PropertyMetadata(false, Changed));
    /// <summary>标记：按键内容里装「启动」的那个元素，由 Runner 驱动它的 MaxWidth / Opacity。</summary>
    public static readonly DependencyProperty LabelProperty = DependencyProperty.RegisterAttached(
        "Label", typeof(bool), typeof(CardPlayMotion), new PropertyMetadata(false));

    /// <summary>非当前实例、没悬停时的宽（图标钮）。</summary>
    public const double CollapsedWidth = 34;

    /// <summary>展开后的最小宽（「启动」胶囊）。</summary>
    public const double ExpandedWidth = 74;

    public static bool GetEnabled(DependencyObject target) => (bool)target.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject target, bool value) => target.SetValue(EnabledProperty, value);
    public static bool GetCurrent(DependencyObject target) => (bool)target.GetValue(CurrentProperty);
    public static void SetCurrent(DependencyObject target, bool value) => target.SetValue(CurrentProperty, value);
    public static bool GetLabel(DependencyObject target) => (bool)target.GetValue(LabelProperty);
    public static void SetLabel(DependencyObject target, bool value) => target.SetValue(LabelProperty, value);

    private static void Changed(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not Button button) return;
        if (GetEnabled(button))
            Runners.GetValue(button, static item => new Runner(item)).Update();
        else if (Runners.TryGetValue(button, out var runner))
            runner.Reset();
    }

    private sealed class Runner
    {
        private readonly Button _target;
        private FrameworkElement? _label;
        private MotionTween? _width, _labelWidth, _labelOpacity;

        public Runner(Button target)
        {
            _target = target;
            target.MouseEnter += (_, _) => Update();
            target.MouseLeave += (_, _) => Update();
            // 标签在 Content 里，进可视树之前找不到 —— 所以 Loaded 时再看一眼，把它接过来。
            target.Loaded += (_, _) => Update();
            target.Unloaded += (_, _) => Snap();
            target.IsVisibleChanged += (_, _) =>
            {
                if (target.IsVisible) Update();
                else Snap();
            };
        }

        /// <summary>按现在状态走一遍：悬停中或当前实例就展开，否则收起。还没进可视树就直接落位。</summary>
        public void Update() => Apply(hovered: _target.IsMouseOver, animate: _target.IsLoaded);

        /// <summary>按"没悬停"直接落位。不可见 / 已卸载时调 —— 这时读到的 IsMouseOver 可能是过期的。</summary>
        public void Snap() => Apply(hovered: false, animate: false);

        /// <summary>Enabled 被撤掉：动画停掉、本地值清掉，按键还给样式管。</summary>
        public void Reset()
        {
            Stop();
            _target.ClearValue(FrameworkElement.MinWidthProperty);
            if (_label is null) return;
            _label.ClearValue(FrameworkElement.MaxWidthProperty);
            _label.ClearValue(UIElement.OpacityProperty);
        }

        private void Apply(bool hovered, bool animate)
        {
            var expanded = GetCurrent(_target) || hovered;
            _width = Move(_width, _target, FrameworkElement.MinWidthProperty,
                expanded ? ExpandedWidth : CollapsedWidth, Motion.Base, animate);

            // 标签在 Content 里，进可视树之前找不到；找不着就算了 —— 样式里的基值已经是这一态。
            var label = _label ??= FindLabel(_target);
            if (label is null) return;

            _labelWidth = Move(_labelWidth, label, FrameworkElement.MaxWidthProperty,
                expanded ? RoomOf(label) : 0, Motion.Base, animate);
            _labelOpacity = Move(_labelOpacity, label, UIElement.OpacityProperty,
                expanded ? 1 : 0, Motion.Fast, animate);
        }

        private void Stop()
        {
            _width?.Cancel();
            _labelWidth?.Cancel();
            _labelOpacity?.Cancel();
            _width = _labelWidth = _labelOpacity = null;
        }

        /// <summary>
        /// 和 <see cref="ButtonMotion"/> 的 Retarget 同一条规矩：旧的先收掉（它可能还在飞），
        /// 已经站在目标值上就不起 tween。新 tween 从当前显示值起步，所以展开到一半移开鼠标是从半路收回去。
        /// </summary>
        private static MotionTween? Move(
            MotionTween? previous, DependencyObject target, DependencyProperty property,
            double to, TimeSpan duration, bool animate)
        {
            previous?.Cancel();
            var current = (double)target.GetValue(property);

            // NaN / ∞ 当不了起点，直接落位。当前实例的标签在样式里就是不设上限（∞）——
            // 样式量不到实宽，只能写"不拦"；接手的第一步就是把它钉到实宽上。
            if (!double.IsFinite(current))
            {
                target.SetValue(property, to);
                return null;
            }

            if (Math.Abs(current - to) < 0.0001) return null;
            if (!animate)
            {
                target.SetValue(property, to);
                return null;
            }

            return MotionTween.Start(target, property, to, duration, Motion.Enter);
        }

        /// <summary>在按键的可视树里找带 <see cref="Label"/> 标记的那个元素。</summary>
        private static FrameworkElement? FindLabel(DependencyObject node)
        {
            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is not FrameworkElement element) continue;
                if (GetLabel(element)) return element;
                if (FindLabel(element) is { } found) return found;
            }

            return null;
        }

        /// <summary>
        /// 壳的实宽 = 里面那段内容量出来的宽（含图标和字之间那 6 的间距）。
        /// 量的是内容不是壳自己 —— 壳上挂着 MaxWidth=0，量它只会得到 0。
        /// </summary>
        private static double RoomOf(FrameworkElement label)
        {
            if (VisualTreeHelper.GetChild(label, 0) is not FrameworkElement content) return 0;
            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return Math.Ceiling(content.DesiredSize.Width);
        }
    }
}
