#if DEBUG
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Effects;
using NegiCraftLauncher.Core.Localization;
using NegiCraftLauncher.Theme;
using NegiCraftLauncher.ViewModels;

namespace NegiCraftLauncher.App;

/// <summary>
/// 设置页里那块 <c>Debug</c> 分区（左侧导航项 + 右侧卡片）。**只有 Debug 构建才存在。**
///
/// <para><b>为什么是"代码建 UI"而不是写在 MainWindow.xaml 里</b>：XAML 没有 <c>#if</c>，
/// 写进 XAML 就一定会被编成 BAML 进 Release 包。这个文件整体包在 <c>#if DEBUG</c> 里，
/// Release 下编译为空，连 <see cref="MainWindow.OnDebugSectionAttach"/> 的声明和调用点
/// 都被编译器一并消掉 —— "发版不编译"由编译器保证，而不是运行期藏起来。</para>
///
/// <para>挂载点是 XAML 里两个空面板（<c>SettingsNavPanel</c> / <c>SettingsCardsPanel</c>），
/// 它们本身不带任何 Debug 信息，Release 下就是两个普通容器。</para>
///
/// <para><b>状态不落盘</b>：这几个开关只活在内存里，重开就回默认。要持久化得往
/// <c>LauncherSettings</c>（Core 工程，Release 也会编译）里加字段，那就违背"发版不带 Debug"
/// 的初衷了。</para>
///
/// <para>⚠️ 改这里要同步 <c>App.Avalonia/Views/MainWindow.Debug.cs</c>，两边是逐行对照的两份。</para>
/// </summary>
public partial class MainWindow
{
    /// <summary>设置页里这一项的标签。与其它标签一样是个普通字符串，只是不进 XAML。</summary>
    private const string DebugTab = "Debug";

    /// <summary>阴影两层的出厂不透明度。Tailwind shadow-lg 两层都是 10% 黑，
    /// 与 <c>MainWindow.xaml</c> 里两个 caster 的 <c>Opacity="0.10"</c> 对应。</summary>
    private const double BaseShadowOpacity = 0.10;

    /// <summary>两处模糊的出厂半径（px），也是滑块的默认值：
    /// 侧栏玻璃背板 18（对齐 mockup 的 <c>blur(18px)</c>）、
    /// 停靠条与启动进度卡共用的浮卡投影 30（对齐 <c>BoxShadow "0 10 30 -12"</c>）。</summary>
    private const double BaseSidebarBlur = 18;
    private const double BaseCardBlur = 30;

    private MainWindowViewModel? _dbgVm;
    private Button? _dbgNavButton;
    private FrameworkElement? _dbgPanel;
    private CheckBox? _dbgShadowToggle;
    private CheckBox? _dbgFakeRunToggle;
    private bool _dbgSyncingFakeRun;
    private Slider? _dbgShadowOpacity;
    private TextBlock? _dbgShadowOpacityText;
    private Slider? _dbgSidebarBlur;
    private TextBlock? _dbgSidebarBlurText;
    private Slider? _dbgCardBlur;
    private TextBlock? _dbgCardBlurText;

    /// <summary>投影层那两个可改写的 Effect。XAML 里内联声明的 Freezable 可能被冻结，
    /// 所以建分区时先 <c>Clone()</c> 一份可写的挂回去。</summary>
    private DropShadowEffect? _dbgShadowWideEffect;
    private DropShadowEffect? _dbgShadowTightEffect;

    /// <summary>侧栏背板里那几层各自挂的 BlurEffect（像素场景 / 用户图片 / 视频，互斥显示）。
    /// 按树收而不是逐个点名：以后加一层背景不用回来改这里。</summary>
    private readonly List<BlurEffect> _sidebarBlurs = [];

    private BlurEffect? _dbgLaunchBlur;

    partial void OnDebugSectionAttach(MainWindowViewModel? vm)
    {
        EnsureDebugSection();

        if (!ReferenceEquals(_dbgVm, vm))
        {
            if (_dbgVm is not null) _dbgVm.PropertyChanged -= OnDebugVmPropertyChanged;
            _dbgVm = vm;
            if (_dbgVm is not null) _dbgVm.PropertyChanged += OnDebugVmPropertyChanged;
        }

        SyncDebugTab();
        SyncDebugFakeRunToggle();
    }

    /// <summary>幂等：只建一次（DataContext 换过之后只是重新接线，不重建控件树）。</summary>
    private void EnsureDebugSection()
    {
        if (_dbgNavButton is not null) return;

        // 投影层的 Effect 换成可写副本，否则调不透明度会撞 Freezable 冻结。
        if (ShellShadowWide.Effect is DropShadowEffect wide)
        {
            _dbgShadowWideEffect = wide.Clone();
            ShellShadowWide.Effect = _dbgShadowWideEffect;
        }

        if (ShellShadowTight.Effect is DropShadowEffect tight)
        {
            _dbgShadowTightEffect = tight.Clone();
            ShellShadowTight.Effect = _dbgShadowTightEffect;
        }

        // 侧栏磨砂：背板里每一层各一份 BlurEffect，换成可写副本收上来。
        CollectSidebarBlurs(SidebarBackdrop);

        // 启动进度卡投影：FloatShadowStyle 的 setter 里的 Freezable 会被冻结，
        // 所以 Clone 一份可写的挂回去。
        _dbgLaunchBlur = WritableBlur(LaunchProgressShadow);

        _dbgNavButton = new Button
        {
            Style = (Style)FindResource("SetNavBtnStyle"),
            Content = BuildDebugNavContent(),
        };
        _dbgNavButton.Click += (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm) vm.SelectSettingsTabCommand.Execute(DebugTab);
        };
        SettingsNavPanel.Children.Add(_dbgNavButton);

        _dbgPanel = BuildDebugPanel();
        SettingsCardsPanel.Children.Add(_dbgPanel);
    }

    private NegiStackPanel BuildDebugPanel()
    {
        var panel = new NegiStackPanel
        {
            Spacing = 12,
            Visibility = Visibility.Collapsed,
        };
        panel.Children.Add(BuildDebugCard());
        panel.Children.Add(BuildDebugPreviewCard());
        return panel;
    }

    private Border BuildDebugPreviewCard()
    {
        var stack = new NegiStackPanel();

        // 崩溃诊断弹窗（3 种状态）
        stack.Children.Add(ActionRow(
            "debug.crash.title",
            "debug.crash.desc",
            [
                ActionButton("debug.crash.missingDep", vm => vm.PreviewCrashDialogCommand.Execute("missingDep")),
                ActionButton("debug.crash.oom", vm => vm.PreviewCrashDialogCommand.Execute("oom")),
                ActionButton("debug.crash.unknown", vm => vm.PreviewCrashDialogCommand.Execute("unknown")),
            ]));

        // 实时日志窗口 & 首页「日志」快捷按钮
        stack.Children.Add(ActionRow(
            "debug.log.title",
            "debug.log.desc",
            [
                ActionButton("debug.log.open", vm => vm.PreviewGameLogWindowCommand.Execute(null)),
                ActionButton("debug.log.toggleBtn", vm => vm.ToggleDebugGameSessionCommand.Execute(null)),
            ]));

        // 假启动实例（仅改运行中状态，不拉起游戏进程）
        _dbgFakeRunToggle = new CheckBox { IsChecked = false, VerticalAlignment = VerticalAlignment.Center };
        _dbgFakeRunToggle.Checked += (_, _) => ApplyFakeRunState(true);
        _dbgFakeRunToggle.Unchecked += (_, _) => ApplyFakeRunState(false);
        stack.Children.Add(OptionRow("debug.fakeRun.title", "debug.fakeRun.desc", _dbgFakeRunToggle));

        // 账户登录弹窗
        stack.Children.Add(ActionRow(
            "debug.auth.title",
            "debug.auth.desc",
            [
                ActionButton("debug.auth.external", vm => vm.OpenExternalAuthDialogCommand.Execute(null)),
                ActionButton("debug.auth.microsoft", vm => vm.AddMicrosoftAccountCommand.Execute(null)),
                ActionButton("debug.auth.offline", vm => vm.AddOfflineAccountCommand.Execute(null)),
            ],
            divider: false));

        var card = new Border
        {
            CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(20, 4, 20, 4),
            Child = stack,
        };
        card.SetResourceReference(Border.BackgroundProperty, "InstCardBaseBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "InstSurfaceBorderBrush");
        return card;
    }

    private Button ActionButton(string textKey, Action<MainWindowViewModel> onClick)
    {
        var btn = new Button
        {
            Style = (Style)FindResource("SetActionBtnStyle"),
        };
        BindLoc(btn, ContentControl.ContentProperty, textKey);
        btn.Click += (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm) onClick(vm);
        };
        return btn;
    }

    private static Border ActionRow(string titleKey, string descKey, IEnumerable<UIElement> buttons, bool divider = true)
    {
        var right = new NegiStackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var btn in buttons) right.Children.Add(btn);

        var grid = new NegiGrid { Columns = "* Auto" };
        grid.Children.Add(Titled(titleKey, descKey));
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return Row(grid, divider);
    }

    private Border BuildDebugCard()
    {
        var stack = new NegiStackPanel();

        stack.Children.Add(HintRow("debug.title", "debug.desc"));

        // ---- 窗口阴影 ----
        _dbgShadowToggle = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
        _dbgShadowToggle.Checked += (_, _) => ApplyShadowState();
        _dbgShadowToggle.Unchecked += (_, _) => ApplyShadowState();
        stack.Children.Add(OptionRow("debug.shadow.title", "debug.shadow.desc", _dbgShadowToggle));

        _dbgShadowOpacity = new Slider { Minimum = 0, Maximum = 100, Value = 100, Width = 210 };
        _dbgShadowOpacityText = ValueText("100%");
        _dbgShadowOpacity.ValueChanged += (_, _) => ApplyShadowState();
        stack.Children.Add(SliderRow("debug.shadowOpacity.title", _dbgShadowOpacity, _dbgShadowOpacityText));

        // ---- 模糊半径（两处，出厂值就是 XAML 里写死的那个）----
        _dbgSidebarBlur = BlurSlider(BaseSidebarBlur);
        _dbgSidebarBlurText = ValueText($"{BaseSidebarBlur:0} px");
        _dbgSidebarBlur.ValueChanged += (_, _) => ApplySidebarBlurState();
        stack.Children.Add(SliderRow("debug.sidebarBlur.title", _dbgSidebarBlur, _dbgSidebarBlurText));

        _dbgCardBlur = BlurSlider(BaseCardBlur);
        _dbgCardBlurText = ValueText($"{BaseCardBlur:0} px");
        _dbgCardBlur.ValueChanged += (_, _) => ApplyCardBlurState();
        stack.Children.Add(SliderRow("debug.cardBlur.title", _dbgCardBlur, _dbgCardBlurText, divider: false));

        var card = new Border
        {
            CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(20, 4, 20, 4),
            Child = stack,
        };
        card.SetResourceReference(Border.BackgroundProperty, "InstCardBaseBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "InstSurfaceBorderBrush");

        ApplyShadowState();
        ApplySidebarBlurState();
        ApplyCardBlurState();
        return card;
    }

    // ---- 生效 ----

    private void ApplySidebarBlurState()
    {
        if (_dbgSidebarBlur is null || _dbgSidebarBlurText is null) return;

        _dbgSidebarBlurText.Text = $"{_dbgSidebarBlur.Value:0} px";
        foreach (var blur in _sidebarBlurs)
        {
            blur.Radius = _dbgSidebarBlur.Value;
        }
    }

    private void ApplyCardBlurState()
    {
        if (_dbgCardBlur is null || _dbgCardBlurText is null) return;

        _dbgCardBlurText.Text = $"{_dbgCardBlur.Value:0} px";
        if (_dbgLaunchBlur is not null) _dbgLaunchBlur.Radius = _dbgCardBlur.Value;
    }

    private void ApplyShadowState()
    {
        if (_dbgShadowToggle is null || _dbgShadowOpacity is null) return;

        var visibility = _dbgShadowToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ShellShadowWide.Visibility = visibility;
        ShellShadowTight.Visibility = visibility;

        if (_dbgShadowOpacityText is not null)
        {
            _dbgShadowOpacityText.Text = $"{_dbgShadowOpacity.Value:0}%";
        }

        var opacity = BaseShadowOpacity * (_dbgShadowOpacity.Value / 100d);
        if (_dbgShadowWideEffect is not null) _dbgShadowWideEffect.Opacity = opacity;
        if (_dbgShadowTightEffect is not null) _dbgShadowTightEffect.Opacity = opacity;
    }

    private void ApplyFakeRunState(bool isOn)
    {
        if (_dbgSyncingFakeRun) return;
        if (DataContext is MainWindowViewModel vm)
        {
            vm.IsDebugFakeLaunchMode = isOn;
            SyncDebugFakeRunToggle();
        }
    }

    private void SyncDebugFakeRunToggle()
    {
        if (_dbgFakeRunToggle is null) return;
        var expected = (DataContext as MainWindowViewModel)?.IsDebugFakeLaunchMode == true;
        if (_dbgFakeRunToggle.IsChecked == expected) return;

        _dbgSyncingFakeRun = true;
        try
        {
            _dbgFakeRunToggle.IsChecked = expected;
        }
        finally
        {
            _dbgSyncingFakeRun = false;
        }
    }

    private void SyncDebugTab()
    {
        var isDebug = (DataContext as MainWindowViewModel)?.CurrentSettingsTab == DebugTab;

        if (_dbgNavButton is not null) Negi.SetOn(_dbgNavButton, isDebug);
        if (_dbgPanel is not null) _dbgPanel.Visibility = isDebug ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnDebugVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.CurrentSettingsTab)) SyncDebugTab();
        else if (e.PropertyName is nameof(MainWindowViewModel.IsDebugFakeLaunchMode)) SyncDebugFakeRunToggle();
    }

    // ---- 行构件（照抄 XAML 里那种卡的排布，只为不再造一套视觉） ----

    /// <summary>模糊半径滑块：0~60px，一格一像素。出厂值由调用方传，就是 XAML 里写死的那个半径。</summary>
    private static Slider BlurSlider(double value) => new()
    {
        Minimum = 0,
        Maximum = 60,
        Value = value,
        Width = 210,
        IsSnapToTickEnabled = true,
        TickFrequency = 1,
    };

    /// <summary>把目标上那份 BlurEffect 换成可写副本（原值带过来）并返回副本。</summary>
    private static BlurEffect? WritableBlur(FrameworkElement target)
    {
        if (target.Effect is not BlurEffect original) return null;

        var clone = original.Clone();
        target.Effect = clone;
        return clone;
    }

    /// <summary>递归收一棵<b>逻辑</b>树上的 BlurEffect。用逻辑树是因为这里在 DataContext
    /// 接线时就跑，视觉树还没建，<c>VisualTreeHelper</c> 会拿到空。</summary>
    private void CollectSidebarBlurs(DependencyObject node)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
        {
            if (child is UIElement ui && ui.Effect is BlurEffect original)
            {
                var clone = original.Clone();
                ui.Effect = clone;
                _sidebarBlurs.Add(clone);
            }

            CollectSidebarBlurs(child);
        }
    }

    private static NegiGrid BuildDebugNavContent()
    {
        var grid = new NegiGrid { Columns = "Auto *" };
        var icon = new NegiCraftLauncher.Icons.MaterialIcon
        {
            Kind = NegiCraftLauncher.Icons.MaterialIconKind.Tune,
            Width = 16,
            Height = 16,
            Opacity = 0.85,
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.SetBinding(
            System.Windows.Controls.Control.ForegroundProperty,
            new System.Windows.Data.Binding("Foreground")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1),
            });
        var text = new TextBlock
        {
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        BindLoc(text, TextBlock.TextProperty, "debug.tab");
        Grid.SetColumn(text, 1);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        return grid;
    }

    /// <summary>卡片顶部那条说明行：有底色提示 + 下分隔线，高度自适应（文字会折行）。</summary>
    private static Border HintRow(string title, string desc)
    {
        var border = new Border
        {
            Padding = new Thickness(0, 14, 0, 14),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = Titled(title, desc),
        };
        border.SetResourceReference(Border.BorderBrushProperty, "GlassRowDividerBrush");
        return border;
    }

    private static Border OptionRow(string title, string desc, UIElement control, bool divider = true)
    {
        var grid = new NegiGrid { Columns = "* Auto" };
        grid.Children.Add(Titled(title, desc));
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return Row(grid, divider);
    }

    private static Border SliderRow(string titleKey, Slider slider, TextBlock value, bool divider = true)
    {
        var label = new TextBlock
        {
            FontSize = 13.5,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        BindLoc(label, TextBlock.TextProperty, titleKey);
        label.SetResourceReference(TextBlock.ForegroundProperty, "GlassTextPrimaryBrush");

        var right = new NegiStackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        right.Children.Add(slider);
        right.Children.Add(value);

        var grid = new NegiGrid { Columns = "* Auto" };
        grid.Children.Add(label);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return Row(grid, divider);
    }

    private static Border Row(UIElement content, bool divider)
    {
        var border = new Border
        {
            MinHeight = 64,
            Padding = new Thickness(0, 14, 0, 14),
            BorderThickness = divider ? new Thickness(0, 0, 0, 1) : new Thickness(0),
            Child = content,
        };
        if (divider) border.SetResourceReference(Border.BorderBrushProperty, "GlassRowDividerBrush");
        return border;
    }

    private static NegiStackPanel Titled(string titleKey, string descKey)
    {
        var panel = new NegiStackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        var titleBlock = new TextBlock
        {
            FontSize = 13.5,
            FontWeight = FontWeights.Medium,
        };
        BindLoc(titleBlock, TextBlock.TextProperty, titleKey);
        titleBlock.SetResourceReference(TextBlock.ForegroundProperty, "GlassTextPrimaryBrush");
        var descBlock = new TextBlock
        {
            FontSize = 12,
            LineHeight = 17,
            TextWrapping = TextWrapping.Wrap,
        };
        BindLoc(descBlock, TextBlock.TextProperty, descKey);
        descBlock.SetResourceReference(TextBlock.ForegroundProperty, "GlassTextSecondaryBrush");
        panel.Children.Add(titleBlock);
        panel.Children.Add(descBlock);
        return panel;
    }

    private static void BindLoc(DependencyObject target, DependencyProperty property, string key) =>
        BindingOperations.SetBinding(target, property, new Binding($"[{key}]") { Source = Loc.Current });

    private static TextBlock ValueText(string text)
    {
        var block = new TextBlock
        {
            Text = text,
            MinWidth = 48,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, "GlassTextPrimaryBrush");
        return block;
    }
}
#endif
