using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NegiCraftLauncher.Core.Localization;
using NegiCraftLauncher.Pet;
using NegiCraftLauncher.Raster;
using NegiCraftLauncher.Theme;
using NegiCraftLauncher.ViewModels;
using Forms = System.Windows.Forms;

namespace NegiCraftLauncher.App;

/// <summary>
/// 主窗口。逐条对应 Avalonia 侧 <c>App/Views/MainWindow.axaml.cs</c> 的事件处理，
/// 差别只在平台 API：
/// <list type="bullet">
/// <item><c>BeginMoveDrag</c> → <see cref="Window.DragMove"/>（必须按着左键调）。</item>
/// <item><c>StorageProvider.OpenFilePickerAsync</c> → <see cref="Microsoft.Win32.OpenFileDialog"/>。</item>
/// <item><c>TrayIcon</c>（Avalonia 自带）→ WinForms 的 <see cref="Forms.NotifyIcon"/>，WPF 没有托盘 API。
///   但<b>菜单不交给 WinForms</b>：<see cref="Forms.ContextMenuStrip"/> 画的是系统原生外观，
///   与深色主题对不上。托盘只用 <c>NotifyIcon</c> 显示图标，右键自己弹 WPF 的
///   <see cref="ContextMenu"/>（<c>TrayMenu</c>），样式走主题里那套 ContextMenu / MenuItem。</item>
/// </list>
/// </summary>
public partial class MainWindow : Window
{
    private MainWindowViewModel? _vm;
    private PetWindow? _petWindow;
    private Forms.NotifyIcon? _trayIcon;
    private ContextMenu? _trayMenu;
    private MenuItem? _petTrayMenuItem;
    private bool _isExplicitExit;

    /// <summary>
    /// 视频背景。一份 <c>MediaPlayer</c> 供主背景层和侧栏背板两处复用，
    /// 见 <see cref="Media.VideoBackgroundController"/>。
    /// </summary>
    private readonly Media.VideoBackgroundController _videoBackground = new();

    private bool _bgToneDirty = true;
    private bool _bgToneQueued;
    private bool _dragPerfHold;

    /// <summary>图标现在是不是亮底档（深色图标）。</summary>
    private bool _winCtrlLight;

    /// <summary>最近一次采到的平均相对亮度，只在调试桥上用。</summary>
    private double? _lastLum;

    public MainWindow()
    {
        InitializeComponent();
        ApplyPerformanceModeIfNeeded();
        SetupTrayIcon();
        DataContextChanged += OnDataContextChangedHandler;

        // 图标浮层改挂在头部左侧的实例图标磁贴下方，左沿对齐图标、往下让 8。
        IconPickerPopup.CustomPopupPlacementCallback = (popupSize, targetSize, _) => new[]
        {
            new CustomPopupPlacement(
                new Point(0, targetSize.Height + 8),
                PopupPrimaryAxis.Horizontal),
        };

        // 自选壁纸与视频同构：一个 brush 挂两处元素，取景只改 brush（见 ApplyBackgroundFraming）。
        BgCustomImage.Fill = _customBackground;
        SidebarCustomImage.Fill = _sidebarCustomBackground;

        _videoBackground.Failed += OnVideoBackgroundFailed;
        _videoBackground.BrushesChanged += SyncVideoBrushes;
        _videoBackground.BackendChanged += _ => UpdateVideoStatusWithBackend();
        // 视频的原生尺寸要等 MediaOpened 才可信，那一刻重算一次画中画（之前是 16:9 占位）。
        _videoBackground.Opened += () =>
        {
            if (_vm is { } openVm)
            {
                openVm.HasBackgroundVideoError = false;
                openVm.NeedsFfmpegDownload = false;
            }
            UpdateVideoStatusWithBackend();
            UpdateBackgroundShot();
            InvalidateWindowButtonTone();
            SyncVideoPlaybackControls();
        };
        IsVisibleChanged += (_, _) => UpdateVideoPlayback();
        StateChanged += (_, _) => UpdateVideoPlayback();
        InitVideoPlaybackUiTimer();

        // 音量浮层是"喇叭中心 − 浮层宽/2"算出来的，窗口一改尺寸那个中心就变了。
        // 只在鼠标进喇叭时算一次的话，改过窗口宽度后再悬停，箭头会指到别处去。
        SizeChanged += (_, _) => RepositionVolumePanel();

        // 首页 3D 模型的位置存的是比例，所以每次首页有了新尺寸都要重摆一次；
        // 拖拽本身只报增量，怎么换算、存哪儿都由这边定（见 LayoutHomeSkinPreview）。
        PageHome.SizeChanged += (_, _) => LayoutHomeSkinPreview();
        SkinPreview.PositionDragged += OnHomeSkinPreviewDragged;

        // 实例页的列数按页宽算（UniformGrid 只吃列数，不会自己算）。
        PageInstances.SizeChanged += (_, _) => UpdateInstanceColumns();

        // 背景调节窗跟着主窗口的可见性走：主窗口最小化或收进托盘时它不能一个人留在桌面上，
        // 还原时又得自己回来。挂在事件上而不是挂在 OnMinimizeClick / OnCloseClick 里 ——
        // "启动后隐藏启动器"那条路是 VM 直接调 Hide() 的，只盯按钮会漏。
        IsVisibleChanged += (_, _) => SyncBackgroundTuningVisibility();
        StateChanged += (_, _) => SyncBackgroundTuningVisibility();
        LocationChanged += (_, _) => FollowMainWindowIfNotPlaced();

        // Static backgrounds are sampled on changes; video uses a fixed contrast backing.
        IsVisibleChanged += (_, _) => SyncToneSampling();
        StateChanged += (_, _) => SyncToneSampling();
        Deactivated += (_, _) => SyncToneSampling();
        Activated += (_, _) =>
        {
            _bgToneDirty = true;
            SyncToneSampling();
            _vm?.NotifyMicrosoftLoginWindowActivated();
        };

        // 悬停浮层的开合时序不在这里：见 Controls/HoverReveal.cs。

        // 首帧就要定色，不能等第一个 tick —— 否则窗口会先闪一下错色的图标。
        Loaded += (_, _) => SyncToneSampling();

        // 首页小人的落点要在排版彻底落定之后再摆一次：障碍是量出来的，量得太早会把人推歪，
        // 而推开之后没人再把它摆回来（Avalonia 侧实测踩过，见那边 Opened 里的注释）。
        ContentRendered += (_, _) => LayoutHomeSkinPreview();
    }

    /// <summary>
    /// 等首次背景解码、布局、磨砂裁切和亮度采样全部落定后再显示窗口，避免首帧黑闪或壁纸/色板跳变。
    /// 分层透明窗用 <c>Opacity=0</c> 在后台完成首帧渲染，再按 <c>Motion.Reveal</c> 淡入显现；
    /// 不透明性能模式则先等背景就绪再直接 <c>Show()</c>（避免非分层窗切透明度闪烁）。
    /// </summary>
    internal async Task RevealWhenReadyAsync(
        MainWindowViewModel vm,
        Action? afterShow = null,
        Views.SplashHandle? splash = null)
    {
        var timeout = TimeSpan.FromMilliseconds(2000);
        var minSplash = Task.CompletedTask;

        if (_performanceMode)
        {
            await vm.WaitForInitialBackgroundAsync(timeout);
            ApplyCustomBackgroundImage();
            ApplyWallpaperSurfaceTokens(vm.WallpaperDominantRgb);
            Show();
            afterShow?.Invoke();
            ApplyBackgroundFraming();
            UpdateWindowButtonTone();
            LayoutHomeSkinPreview();
            await minSplash;
            if (splash is not null) await splash.DismissAsync();
            BringToFront();
            return;
        }

        var rendered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRendered(object? sender, EventArgs args) => rendered.TrySetResult(true);

        Opacity = 0;
        ContentRendered += OnRendered;
        try
        {
            await vm.WaitForInitialBackgroundAsync(timeout);
            ApplyCustomBackgroundImage();
            ApplyWallpaperSurfaceTokens(vm.WallpaperDominantRgb);

            Show();
            afterShow?.Invoke();

            // 等首帧完成渲染 + 空闲布局轮次落定（侧栏 84x720 裁切、小人位置、标题栏图标明暗）。
            await Task.WhenAny(rendered.Task, Task.Delay(timeout));
            await Dispatcher.InvokeAsync(() =>
            {
                ApplyBackgroundFraming();
                UpdateWindowButtonTone();
                LayoutHomeSkinPreview();
            }, DispatcherPriority.Loaded);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            await minSplash;
        }
        finally
        {
            ContentRendered -= OnRendered;
            if (splash is not null) _ = splash.DismissAsync();

            // Bring MainWindow explicitly to the foreground after dismissing the cross-thread splash.
            BringToFront();

            if (!MotionEngine.Enabled)
            {
                Opacity = 1;
            }
            else
            {
                // Smooth EaseInOut grow-in (CSS ease-in-out: 0.42, 0, 0.58, 1).
                var easeInOut = new System.Windows.Media.Animation.KeySpline(0.42, 0, 0.58, 1);
                var easeIn = new System.Windows.Media.Animation.KeySpline(0.42, 0, 1.0, 1.0);
                var shellScale = new ScaleTransform(0.88, 0.88);
                Shell.RenderTransformOrigin = new Point(0.5, 0.5);
                Shell.RenderTransform = shellScale;

                // 先把侧边栏和启动栏停在两侧并隐藏，等主窗口完全显现后再开始移入动画。
                var sidebarSlide = new TranslateTransform(-76, 0);
                SidebarBackdrop.RenderTransform = sidebarSlide;
                Sidebar.RenderTransform = sidebarSlide;
                SidebarBackdrop.Opacity = 0;
                Sidebar.Opacity = 0;

                TranslateTransform? dockSlide = null;
                if (PageHome.IsVisible)
                {
                    dockSlide = new TranslateTransform(96, 0);
                    DockCard.RenderTransform = dockSlide;
                    DockCard.Opacity = 0;
                }

                MotionTween.Start(shellScale, ScaleTransform.ScaleXProperty, 1.0, Motion.Reveal, easeInOut);
                MotionTween.Start(shellScale, ScaleTransform.ScaleYProperty, 1.0, Motion.Reveal, easeInOut, () =>
                {
                    Shell.RenderTransform = null;
                });
                MotionTween.Start(this, OpacityProperty, 1.0, Motion.Reveal, easeInOut, () =>
                {
                    MotionTween.Start(SidebarBackdrop, OpacityProperty, 1.0, Motion.TabFade, easeIn);
                    MotionTween.Start(Sidebar, OpacityProperty, 1.0, Motion.TabFade, easeIn);
                    MotionTween.Start(sidebarSlide, TranslateTransform.XProperty, 0.0, Motion.TabMove, easeIn, () =>
                    {
                        SidebarBackdrop.RenderTransform = null;
                        Sidebar.RenderTransform = null;
                    });

                    if (dockSlide is not null)
                    {
                        MotionTween.Start(DockCard, OpacityProperty, 1.0, Motion.TabFade, easeIn);
                        MotionTween.Start(dockSlide, TranslateTransform.XProperty, 0.0, Motion.TabMove, easeIn, () =>
                        {
                            DockCard.RenderTransform = null;
                        });
                    }
                }, from: 0);
            }
        }
    }

    private void BringToFront()
    {
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    /// <summary>调试桥通过它拿桌宠窗口（可以关着，所以可空）。</summary>
    public PetWindow? PetWindowInstance => _petWindow;

    /// <summary>
    /// WPF 的 <c>Border</c> 即使 <c>ClipToBounds=True</c> 也只裁矩形，圆角得自己给一条裁剪几何，
    /// 否则满幅的首页背景会在四个角上露出直角。
    /// <para>半径 <c>22</c> 与 XAML 里 <c>Shell</c> 的 <c>CornerRadius="22"</c> 一致。
    /// 这条几何裁剪本身是带抗锯齿的（45° 弧上边界像素约 44% 覆盖），窗口边缘看着毛糙
    /// 不是它的锅。</para>
    /// </summary>
    private void OnShellSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyShellClip(e.NewSize.Width, e.NewSize.Height);

        // 取景的余量是按壳尺寸算的，尺寸一变就要重算（视频的 Viewport 也绑在这个尺寸上）。
        ApplyBackgroundFraming();
    }

    private double _lastMaskWidth;
    private double _lastMaskHeight;
    private double _lastMaskRadius;

    private void ApplyShellClip(double width, double height)
    {
        var r = WindowState == WindowState.Maximized ? 0 : _shellCornerRadius;
        if (r <= 0 || width <= 0 || height <= 0)
        {
            if (Shell.Clip is not null) Shell.Clip = null;
            if (Shell.OpacityMask is not null) Shell.OpacityMask = null;
            _lastMaskWidth = 0;
            _lastMaskHeight = 0;
            _lastMaskRadius = 0;
            return;
        }

        if (_performanceMode)
        {
            if (Shell.OpacityMask is not null) Shell.OpacityMask = null;
            if (Shell.Clip is not RectangleGeometry existing ||
                Math.Abs(existing.Rect.Width - width) >= 0.1 ||
                Math.Abs(existing.Rect.Height - height) >= 0.1 ||
                Math.Abs(existing.RadiusX - r) >= 0.1)
            {
                var clip = new RectangleGeometry(new Rect(0, 0, width, height), r, r);
                clip.Freeze();
                Shell.Clip = clip;
            }
            return;
        }

        // 透明窗模式下改用 8-bit alpha OpacityMask 而非 UIElement.Clip：
        // MILCore 的 RectangleGeometry 几何裁剪在分层透明窗（AllowsTransparency）上常退化为硬边锯齿，
        // DrawingBrush + GeometryDrawing 会走完整抗锯齿光栅化，圆角弧度与 Skia/Avalonia 一样顺滑。
        if (Shell.Clip is not null) Shell.Clip = null;
        if (Math.Abs(_lastMaskWidth - width) >= 0.1 ||
            Math.Abs(_lastMaskHeight - height) >= 0.1 ||
            Math.Abs(_lastMaskRadius - r) >= 0.1)
        {
            var rect = new Rect(0, 0, width, height);
            var geom = new RectangleGeometry(rect, r, r);
            geom.Freeze();
            var drawing = new GeometryDrawing(Brushes.Black, null, geom);
            drawing.Freeze();
            var mask = new DrawingBrush(drawing)
            {
                Stretch = Stretch.None,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = rect,
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = rect,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
            };
            mask.Freeze();
            Shell.OpacityMask = mask;
            _lastMaskWidth = width;
            _lastMaskHeight = height;
            _lastMaskRadius = r;
        }
    }

    /// <summary>
    /// 侧栏磨砂背板同理：<c>ClipToBounds=True</c> 只裁矩形，圆角得自己给一条裁剪几何，
    /// 否则被 <c>BlurEffect</c> 放大的背景图会从四个圆角外漏出来（看着就是矩形 + 角上一圈糊）。
    /// 半径要和 XAML 里的 <c>CornerRadius="18"</c> 保持一致。
    /// </summary>
    private void OnSidebarBackdropSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (SidebarBackdrop.Clip is not RectangleGeometry existing ||
            Math.Abs(existing.Rect.Width - e.NewSize.Width) >= 0.1 ||
            Math.Abs(existing.Rect.Height - e.NewSize.Height) >= 0.1)
        {
            var clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height), 18, 18);
            clip.Freeze();
            SidebarBackdrop.Clip = clip;
        }
        ApplyBackgroundFraming();
    }

    /// <summary>
    /// 下载列表卡片同理：行的 hover 底色是满幅矩形，不裁圆角就会在卡片四角顶出直角。
    /// 半径和 XAML 里的 <c>CornerRadius="20"</c> 一致。
    /// </summary>
    private void OnDlListCardSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is Border card && e.NewSize.Width > 0 && e.NewSize.Height > 0)
        {
            if (card.Clip is RectangleGeometry existing &&
                Math.Abs(existing.Rect.Width - e.NewSize.Width) < 0.1 &&
                Math.Abs(existing.Rect.Height - e.NewSize.Height) < 0.1)
            {
                return;
            }
            var clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height), 20, 20);
            clip.Freeze();
            card.Clip = clip;
        }
    }

    // ==========================================================
    // 下载页（版本 / 模组 / 整合包 / 资源包 / 光影）：卡片内部 6px 滚动条（闲置淡出，悬停/滚动显形）
    // ==========================================================

    private ScrollViewer? _dlListViewer;
    private ScrollViewer? _dlResListViewer;
    private ScrollViewer? _dlResGridViewer;
    private bool _dlScrollSyncing;
    private DispatcherTimer? _dlScrollIdleTimer;
    private bool _dlResScrollSyncing;
    private DispatcherTimer? _dlResScrollIdleTimer;

    private ScrollViewer? ActiveResScrollViewer() =>
        _vm?.IsResGridView == true ? _dlResGridViewer : _dlResListViewer;

    /// <summary>
    /// ListBox 自己的滚动条藏在卡片里，这里在卡片内右侧盖一根无箭头的 6px 细滑块。
    /// 把内部 ScrollViewer 的四个数抄给它；闲置 800ms 自动收起。
    /// </summary>
    private void OnDlListScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is ScrollViewer viewer) _dlListViewer = viewer;
        if (DlListScrollBar is null) return;
        SyncOverlayScrollBar(DlListScrollBar, ref _dlScrollSyncing, ref _dlScrollIdleTimer, e);
    }

    private void OnDlResScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is ScrollViewer viewer)
        {
            if (ReferenceEquals(sender, DlResGridView)) _dlResGridViewer = viewer;
            else if (ReferenceEquals(sender, DlResListView)) _dlResListViewer = viewer;
        }
        if (DlResScrollBar is null) return;
        if (!ReferenceEquals(e.OriginalSource, ActiveResScrollViewer())) return;
        SyncOverlayScrollBar(DlResScrollBar, ref _dlResScrollSyncing, ref _dlResScrollIdleTimer, e);
    }

    private static void SyncOverlayScrollBar(
        ScrollBar bar,
        ref bool syncing,
        ref DispatcherTimer? idleTimer,
        ScrollChangedEventArgs e)
    {
        var max = Math.Max(0, e.ExtentHeight - e.ViewportHeight);
        var vis = e.ExtentHeight > e.ViewportHeight + 0.5 ? Visibility.Visible : Visibility.Collapsed;

        syncing = true;
        if (Math.Abs(bar.Maximum - max) > 0.1) bar.Maximum = max;
        if (Math.Abs(bar.ViewportSize - e.ViewportHeight) > 0.1) bar.ViewportSize = e.ViewportHeight;
        if (Math.Abs(bar.Value - e.VerticalOffset) > 0.1) bar.Value = e.VerticalOffset;
        if (bar.Visibility != vis) bar.Visibility = vis;
        syncing = false;

        if (Math.Abs(e.VerticalChange) > 0.1)
        {
            if (!Negi.GetOn(bar)) Negi.SetOn(bar, true);
            idleTimer ??= CreateScrollIdleTimer(bar);
            idleTimer.Stop();
            idleTimer.Start();
        }
    }

    private static DispatcherTimer CreateScrollIdleTimer(ScrollBar bar)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Negi.SetOn(bar, false);
        };
        return timer;
    }

    private void OnDlListScrollBarValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_dlScrollSyncing) return;
        _dlListViewer?.ScrollToVerticalOffset(e.NewValue);
    }

    private void OnDlResScrollBarValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_dlResScrollSyncing) return;
        ActiveResScrollViewer()?.ScrollToVerticalOffset(e.NewValue);
    }

    private void OnDlResSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        _vm?.SearchResourcesCommand.Execute(null);
    }

    private void OnDlResFilterBtnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement btn || btn.Tag is not string slot) return;
        if (DlResFilterPop is not null) Controls.Pop.SetTrigger(DlResFilterPop, btn);
        _vm?.ToggleResFilterPopCommand.Execute(slot);
    }

    private void OnDlResPageBtnClick(object sender, RoutedEventArgs e)
    {
        ActiveResScrollViewer()?.ScrollToTop();
    }

    private static readonly RectangleGeometry DlModIconClip = CreateFrozenClip(44, 44, 10);
    private static readonly Dictionary<(int W, int H), RectangleGeometry> DlCardClipCache = new();

    private static RectangleGeometry CreateFrozenClip(double width, double height, double radius)
    {
        var geometry = new RectangleGeometry(new Rect(0, 0, width, height), radius, radius);
        geometry.Freeze();
        return geometry;
    }

    private void OnDlResIconSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not Border tile || e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
        if (Math.Abs(e.NewSize.Width - 44) < 0.1 && Math.Abs(e.NewSize.Height - 44) < 0.1)
        {
            if (!ReferenceEquals(tile.Clip, DlModIconClip)) tile.Clip = DlModIconClip;
            return;
        }
        if (tile.Clip is RectangleGeometry existing &&
            Math.Abs(existing.Rect.Width - e.NewSize.Width) < 0.1 &&
            Math.Abs(existing.Rect.Height - e.NewSize.Height) < 0.1)
        {
            return;
        }
        tile.Clip = CreateFrozenClip(e.NewSize.Width, e.NewSize.Height, 10);
    }

    private void OnDlResCardContentSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not FrameworkElement el || e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
        var key = ((int)Math.Round(e.NewSize.Width * 2), (int)Math.Round(e.NewSize.Height * 2));
        if (!DlCardClipCache.TryGetValue(key, out var clip))
        {
            if (DlCardClipCache.Count > 32) DlCardClipCache.Clear();
            clip = CreateFrozenClip(e.NewSize.Width, e.NewSize.Height, 14);
            DlCardClipCache[key] = clip;
        }
        if (!ReferenceEquals(el.Clip, clip)) el.Clip = clip;
    }

    /// <summary>绘制右下角下载圆钮外圈 3px 白色进度弧（50×50，中心 25,25，半径 23.5）。</summary>
    private void UpdateDlTaskProgressRing(double percent)
    {
        if (DlTaskRingArc is null) return;

        var clamped = Math.Clamp(percent, 0, 100);
        if (clamped <= 0.1)
        {
            DlTaskRingArc.Data = null;
            return;
        }

        const double cx = 25.0;
        const double cy = 25.0;
        const double r = 23.5;

        if (clamped >= 99.9)
        {
            var full = new EllipseGeometry(new Point(cx, cy), r, r);
            full.Freeze();
            DlTaskRingArc.Data = full;
            return;
        }

        var angle = clamped / 100.0 * Math.PI * 2.0;
        var start = new Point(cx, cy - r);
        var end = new Point(cx + r * Math.Sin(angle), cy - r * Math.Cos(angle));

        var figure = new PathFigure { StartPoint = start, IsClosed = false, IsFilled = false };
        figure.Segments.Add(new ArcSegment(end, new Size(r, r), 0, clamped > 50.0, SweepDirection.Clockwise, true));

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        geometry.Freeze();
        DlTaskRingArc.Data = geometry;
    }

    // ==========================================================
    // 首页 3D 模型：位置（左键拖）
    // ==========================================================

    /// <summary>没拖过时模型站在设计稿的锚点上 —— 主页的像素回归基准钉在这里，动不得。</summary>
    private const double HomeSkinAnchorLeft = 92;
    private const double HomeSkinAnchorTop = 44;

    /// <summary>
    /// 把"想要的舞台落点"夹成合法落点：身体不出首页，也不压到侧栏、停靠卡与右上角那排上。
    /// 数学在共享层 <c>HomeStageLayout</c> 一份，两端撞同一处会停在同一像素上。
    /// </summary>
    private (double X, double Y) ClampHomeSkinPlace(double wantX, double wantY)
    {
        var pageW = PageHome.ActualWidth;
        var pageH = PageHome.ActualHeight;
        if (pageW <= 0 || pageH <= 0) return (wantX, wantY);   // 还没排版（或不在首页）

        var f = SkinPreview.Footprint;
        return HomeStageLayout.Clamp(
            wantX, wantY, pageW, pageH,
            new PageBox(f.X, f.Y, f.Width, f.Height),
            PageBoxOf(Sidebar), PageBoxOf(DockCard), PageBoxOf(TopRightControls));
    }

    /// <summary>
    /// 元素在首页坐标里的矩形。侧栏、停靠卡和右上角那排都是<b>量出来的</b>，不是写死的数 ——
    /// 它们改边距、改宽度（那排的宽度还随喇叭在不在变），这里的障碍跟着变。
    /// </summary>
    private PageBox PageBoxOf(FrameworkElement element)
    {
        var p = element.TranslatePoint(new Point(0, 0), PageHome);
        return new PageBox(p.X, p.Y, element.RenderSize.Width, element.RenderSize.Height);
    }

    /// <summary>调试桥用：撞墙验收要判"停在障碍外沿对不对"，先得看得见这几块量成了什么。</summary>
    public string HomeSkinKeepOutForDebug =>
        $"sidebar={PageBoxOf(Sidebar)} dock={PageBoxOf(DockCard)} topRight={PageBoxOf(TopRightControls)}";

    /// <summary>按存着（或复位成 null）的比例重摆一次。比例是<b>身体左上角</b>相对首页宽高的比。</summary>
    private void LayoutHomeSkinPreview()
    {
        if (_vm is null || PageHome.ActualWidth <= 0 || PageHome.ActualHeight <= 0) return;

        var f = SkinPreview.Footprint;
        var (x, y) = ClampHomeSkinPlace(
            _vm.HomeSkinModelX is { } xf ? xf * PageHome.ActualWidth - f.X : HomeSkinAnchorLeft,
            _vm.HomeSkinModelY is { } yf ? yf * PageHome.ActualHeight - f.Y : HomeSkinAnchorTop);

        Canvas.SetLeft(SkinPreview, x);
        Canvas.SetTop(SkinPreview, y);
    }

    /// <summary>左键拖来的增量（DIP）：就地挪，再把新位置换成比例写回 VM —— 落盘归 VM，视图不知道设置文件。</summary>
    private void OnHomeSkinPreviewDragged(double dx, double dy)
    {
        var pageW = PageHome.ActualWidth;
        var pageH = PageHome.ActualHeight;
        if (_vm is null || pageW <= 0 || pageH <= 0) return;

        var (x, y) = ClampHomeSkinPlace(Canvas.GetLeft(SkinPreview) + dx, Canvas.GetTop(SkinPreview) + dy);
        Canvas.SetLeft(SkinPreview, x);
        Canvas.SetTop(SkinPreview, y);

        // 存身体的比例：窗口再怎么缩放都站在同一处，而且恒在 0..1 之内 ——
        // 存舞台左上角的话，贴到左边缘会是个负数，读回来夹一次就和屏幕上不一致了。
        var f = SkinPreview.Footprint;
        _vm.HomeSkinModelX = (x + f.X) / pageW;
        _vm.HomeSkinModelY = (y + f.Y) / pageH;
    }

    /// <summary>调试桥入口：喂一对 DIP 增量，走的正是左键拖动那条路（见 <see cref="OnHomeSkinPreviewDragged"/>）。</summary>
    public void DragHomeSkinPreviewForDebug(double dx, double dy) => OnHomeSkinPreviewDragged(dx, dy);

    // ==========================================================
    // 实例页：列数、⋯ 菜单
    // ==========================================================

    /// <summary>卡片的最小宽度（稿子里的 <c>minmax(268px,1fr)</c>）。放不下就少一列，不硬缩。</summary>
    private const double InstanceCardMinWidth = 268;
    private const double InstanceGutter = 12;

    /// <summary>
    /// 按页宽算列数交给 UniformGrid：卡片既要等宽（自适应拉伸）又要等高
    /// （底行那句「最近游玩」是贴底摆的），WrapPanel 两样都给不了。
    /// </summary>
    private void OnInstancesFolderSwitched()
    {
        // 切换目录后立即复位虚拟化滚动位置，避免沿用上一目录的滚动偏移。
        FindVisual<ScrollViewer>(InstGridListBox)?.ScrollToTop();
        FindVisual<ScrollViewer>(InstListListBox)?.ScrollToTop();

        InstListHost.BeginAnimation(UIElement.OpacityProperty, null);
        InstListHostShift.BeginAnimation(TranslateTransform.YProperty, null);

        if (!MotionEngine.Enabled || !PageInstances.IsVisible)
        {
            InstListHost.Opacity = 1;
            InstListHostShift.Y = 0;
            return;
        }

        // 用更柔和的曲线和略长时长做淡入 + 轻上移，避免从全透明闪切造成的生硬感。
        var fade = new System.Windows.Media.Animation.DoubleAnimation
        {
            From = 0.28,
            To = 1.0,
            Duration = TimeSpan.FromMilliseconds(280),
            EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
        };
        var move = new System.Windows.Media.Animation.DoubleAnimation
        {
            From = 6,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(320),
            EasingFunction = new System.Windows.Media.Animation.QuarticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
        };
        InstListHost.BeginAnimation(UIElement.OpacityProperty, fade);
        InstListHostShift.BeginAnimation(TranslateTransform.YProperty, move);
    }

    private void UpdateInstanceColumns()
    {
        var w = PageInstances.ActualWidth;
        if (_vm is null || w <= 0) return;   // 还没排版（或不在实例页），等下一次尺寸变化

        _vm.InstanceColumns = Math.Max(1, (int)((w + InstanceGutter) / (InstanceCardMinWidth + InstanceGutter)));
    }

    /// <summary>
    /// 「⋯」只是把这一行自己那条右键菜单就地开起来 —— 菜单只写一份，右键和按钮走同一个。
    /// 往上找带 ContextMenu 的那个 Button（卡片本体 / 列表行 / 目录行都是它），逻辑树在这一段是通的。
    /// </summary>
    private void OnRowMoreClick(object sender, RoutedEventArgs e)
    {
        for (FrameworkElement? node = sender as FrameworkElement; node is not null; node = node.Parent as FrameworkElement)
        {
            if (node is not Button { ContextMenu: { } } card) continue;

            card.ContextMenu.PlacementTarget = card;
            card.ContextMenu.IsOpen = true;
            e.Handled = true;
            return;
        }
    }

    /// <summary>
    /// 列表行双击 = 直接启动（老玩家的肌肉记忆）。第一击已经触发过单击选中，
    /// 这里只补第二击；启动守卫（运行中禁用）在 VM 的命令里统一拦。
    /// </summary>
    private void OnInstanceRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: InstanceModel instance } && _vm is { } vm)
        {
            vm.LaunchInstanceCommand.Execute(instance);
            e.Handled = true;
        }
    }

    // ==========================================================
    // 账户信息卡（悬停侧栏底部头像）
    // ==========================================================

    // 和音量浮层同一套开合时序，也一并搬到 Controls/HoverReveal.cs 了。
    // 犹豫期 130ms / 收合轮询 140ms 这两个数字现在写在 XAML 的附加属性上。

    /// <summary>
    /// 播放器该不该在跑。
    ///
    /// <para>背景画面现在每一页都在，"在不在首页"就不再是暂停的理由了；只剩一条：
    /// 窗口收进托盘时暂停 —— 那时候没人看也没人听。</para>
    /// </summary>
    private void UpdateVideoPlayback()
    {
        _videoBackground.SetActive(IsVisible && WindowState != WindowState.Minimized);
    }

    private void OnVideoBackgroundFailed(string message, bool needsFfmpeg)
    {
        if (_vm is not { } vm) return;
        vm.HasBackgroundVideoError = true;
        vm.NeedsFfmpegDownload = needsFfmpeg;
        vm.BackgroundVideoStatus = message;
        vm.ShowBanner(message);
        ApplyVideoFallbackPosterAsync(vm.VideoBackgroundPath);
    }

    /// <summary>
    /// 换 DataContext 时把上一份 VM 的事件全摘掉再挂新的。
    /// WPF 没有 Avalonia 的 <c>OnDataContextChanged</c> 可重写，只能订阅事件。
    /// </summary>
    private void OnDataContextChangedHandler(object? sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is not null)
        {
            _vm.HideWindowRequested -= Hide;
            _vm.ShowWindowRequested -= Restore;
            _vm.ExitApplicationRequested -= ExitApplication;
            _vm.RestartApplicationRequested -= RestartApplication;
            _vm.OpenPetRequested -= OnOpenPetRequested;
            _vm.RecallPetRequested -= ClosePetWindow;
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _vm.BackgroundVideoRemoved -= OnBackgroundVideoRemoved;
            _vm.ThemeChanged -= OnThemeChanged;
            _vm.MotionPreferenceChanged -= ApplyMotionPreference;
            _vm.BackgroundFramingChanged -= ApplyBackgroundFraming;
            _vm.RequestAddModFile -= OnRequestAddModFile;
            _vm.RequestExportSelectedMods -= OnRequestExportSelectedMods;
            _vm.RequestAddResourcePackFile -= OnRequestAddResourcePackFile;
            _vm.RequestAddShaderPackFile -= OnRequestAddShaderPackFile;
            _vm.RequestExportInstance -= OnRequestExportInstance;
            _vm.RequestImportDatapack -= OnRequestImportDatapack;
            _vm.RequestUpgradeModpack -= OnRequestUpgradeModpack;
            _vm.InstancesFolderSwitched -= OnInstancesFolderSwitched;
            _vm.RequestOpenGameLogWindow -= OnRequestOpenGameLogWindow;
            _vm.RequestBringMainWindowToFront -= OnRequestBringMainWindowToFront;
            _vm.ServerDetailMotdChanged -= OnServerDetailMotdChanged;
            _vm.RequestExportDiagnostics -= OnRequestExportDiagnostics;
            _vm.CopyTextRequested -= OnCopyTextRequested;
            _vm.CreateShortcutRequested -= OnCreateShortcutRequested;
            _vm.ResScrollToTopRequested -= OnResScrollToTopRequested;
        }

        _vm = DataContext as MainWindowViewModel;
        if (_vm is not null)
        {
            Converters.RemoteImage.MaxDiskCacheMb = _vm.ImageCacheMaxMb;
            _vm.OnImageCacheLimitChanged = maxMb => Converters.RemoteImage.MaxDiskCacheMb = maxMb;
            _vm.OnImageCacheCleared = Converters.RemoteImage.ClearMemoryCache;
            _vm.HideWindowRequested += Hide;
            _vm.ShowWindowRequested += Restore;
            _vm.ExitApplicationRequested += ExitApplication;
            _vm.RestartApplicationRequested += RestartApplication;
            _vm.OpenPetRequested += OnOpenPetRequested;
            _vm.RecallPetRequested += ClosePetWindow;
            _vm.PropertyChanged += OnViewModelPropertyChanged;
            _vm.BackgroundVideoRemoved += OnBackgroundVideoRemoved;
            _vm.ThemeChanged += OnThemeChanged;
            _vm.MotionPreferenceChanged += ApplyMotionPreference;

            // 取景只改变换、不碰像素，所以单独一条事件：拖动平移时一次调色都不该发生。
            _vm.BackgroundFramingChanged += ApplyBackgroundFraming;
            _vm.RequestAddModFile += OnRequestAddModFile;
            _vm.RequestExportSelectedMods += OnRequestExportSelectedMods;
            _vm.RequestAddResourcePackFile += OnRequestAddResourcePackFile;
            _vm.RequestAddShaderPackFile += OnRequestAddShaderPackFile;
            _vm.RequestExportInstance += OnRequestExportInstance;
            _vm.RequestImportDatapack += OnRequestImportDatapack;
            _vm.RequestUpgradeModpack += OnRequestUpgradeModpack;
            _vm.InstancesFolderSwitched += OnInstancesFolderSwitched;
            _vm.RequestOpenGameLogWindow += OnRequestOpenGameLogWindow;
            _vm.RequestBringMainWindowToFront += OnRequestBringMainWindowToFront;
            _vm.ServerDetailMotdChanged += OnServerDetailMotdChanged;
            _vm.RequestExportDiagnostics += OnRequestExportDiagnostics;
            _vm.CopyTextRequested += OnCopyTextRequested;
            _vm.CreateShortcutRequested += OnCreateShortcutRequested;
            _vm.ResScrollToTopRequested += OnResScrollToTopRequested;

            // 动画档位要在第一帧之前就定下来：DataContext 换完才定的话，
            // 首页那一下入场动画会按旧的（可能是"关"）跑。
            ApplyMotionPreference(_vm.MotionPreference);

            // 设置里存着视频壁纸的话，DataContext 一到就该把它挂上。
            ApplyVideoBackground();

            // 解码可能在窗口订阅之前就完成了（VM 是先建好再挂 DataContext 的），
            // 所以这里主动取一次，不能只等 PropertyChanged。
            ApplyCustomBackgroundImage();
            ApplyBackgroundBlur();
            ApplyBackgroundFraming();
            ApplyWallpaperSurfaceTokens(_vm.WallpaperDominantRgb);
            UpdateDlTaskProgressRing(_vm.ActiveDownloadProgress);
            UpdateResDetailMarkdown(_vm.ResDetailBodyMarkdown);
            SyncCrashDialogWindow();
            SyncScreenshotPreviewWindow();
            UpdateServerDetailMotd();
        }

        if (_settingsViewsInitialized || _vm?.CurrentPage == "settings")
        {
            EnsureSettingsViews();
        }
    }

    /// <summary>
    /// 设置页那一档动画（跟随系统 / 总是开 / 总是关）落到动画引擎上。
    ///
    /// <para>判据在共享层（<c>MotionPreferenceExtensions.Override</c>），
    /// 这边只负责把结果写进 <c>MotionEngine.Override</c>。
    /// Theme 工程刻意不引用 ViewModels（桌宠也要引它），所以判据不放在那边。</para>
    /// </summary>
    private void ApplyMotionPreference(MotionPreference preference) =>
        MotionEngine.Override = preference.Override();

    /// <summary>
    /// 设置页里那块 <c>Debug</c> 分区的挂载点（导航项 + 卡片）。
    /// <para><b>刻意做成 partial void</b>：实现在 <c>MainWindow.Debug.cs</c>，整个文件包在
    /// <c>#if DEBUG</c> 里。Release 构建下那个文件编译为空，编译器会把这条声明和所有调用
    /// 一并消掉 —— 于是"Debug 分区不参与发版编译"这件事由编译器保证，而不是靠运行期隐藏。</para>
    /// <para>XAML 没有 <c>#if</c>，所以这块 UI 只能代码建（见 <c>MainWindow.Debug.cs</c>）。</para>
    /// </summary>
    partial void OnDebugSectionAttach(MainWindowViewModel? vm);

    // ==========================================================
    // 对话框输入
    // ==========================================================

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.BgBlur)) ApplyBackgroundBlur();
        if (e.PropertyName == nameof(MainWindowViewModel.CurrentPage) && _vm?.CurrentPage == "settings")
        {
            EnsureSettingsViews();
        }
        if (e.PropertyName == nameof(MainWindowViewModel.CurrentSettingsTab))
        {
            PageSettingsScroll.ScrollToTop();
        }

        if (e.PropertyName is nameof(MainWindowViewModel.BgArt)
                         or nameof(MainWindowViewModel.BgBrightness)
                         or nameof(MainWindowViewModel.BgBlur)
                         or nameof(MainWindowViewModel.IsCustomBackground)
                         or nameof(MainWindowViewModel.IsVideoBackground))
        {
            InvalidateWindowButtonTone();
            SyncToneSampling();
        }
        // 换图 / 调完色：像素换了，取景的余量取决于图片原生尺寸，也可能跟着换 ⇒ 重挂位图 + 重算取景。
        if (e.PropertyName == nameof(MainWindowViewModel.BgCustomArt))
        {
            ApplyCustomBackgroundImage();
            ApplyBackgroundFraming();
            return;
        }

        if (e.PropertyName == nameof(MainWindowViewModel.WallpaperDominantRgb) && _vm is not null)
        {
            ApplyWallpaperSurfaceTokens(_vm.WallpaperDominantRgb);
            return;
        }

        if (e.PropertyName == nameof(MainWindowViewModel.ActiveDownloadProgress) && _vm is not null)
        {
            UpdateDlTaskProgressRing(_vm.ActiveDownloadProgress);
            return;
        }

        if (e.PropertyName == nameof(MainWindowViewModel.ResDetailBodyMarkdown) && _vm is not null)
        {
            UpdateResDetailMarkdown(_vm.ResDetailBodyMarkdown);
            return;
        }

        if (e.PropertyName == nameof(MainWindowViewModel.SelectedResDetailVersion) && _vm is not null)
        {
            ScrollResVersionIntoView(_vm.SelectedResDetailVersion);
            return;
        }

        // 换片 / 清空视频：重建画刷并挂到两个元素上。
        if (e.PropertyName is nameof(MainWindowViewModel.VideoBackgroundPath)
            or nameof(MainWindowViewModel.BackgroundVideoQuality))
        {
            ApplyVideoBackground();
            return;
        }

        // 音量（含"静音 = 音量 0"那一格）：只改播放器音量，不用重新换片。
        // VideoBackgroundSound 现在只是音量的别名，VM 会连着发一声 —— 两个名字走同一条分支，
        // 省得"一个更新了另一个没更新"再分叉一次。
        if (e.PropertyName is nameof(MainWindowViewModel.VideoBackgroundVolume)
                         or nameof(MainWindowViewModel.VideoBackgroundSound))
        {
            _videoBackground.Volume = _vm?.VideoBackgroundVolume ?? 0;
            return;
        }

        if (e.PropertyName == nameof(MainWindowViewModel.VideoBackgroundPaused))
        {
            _videoBackground.IsPaused = _vm?.VideoBackgroundPaused ?? false;
            return;
        }

        // 音量浮层每次**开**都要重新对一次喇叭：它横向位置是算出来的，而"算"这件事不能只挂在
        // 鼠标进入那一下 —— 从别的路径打开（调试动词、以后加快捷键）就会停在右边框上。
        if (e.PropertyName == nameof(MainWindowViewModel.IsVolumePopOpen) && _vm?.IsVolumePopOpen == true)
        {
            RepositionVolumePanel();
            return;
        }

        if (e.PropertyName == nameof(MainWindowViewModel.IsCrashDialogOpen))
        {
            SyncCrashDialogWindow();
            return;
        }

        if (e.PropertyName == nameof(MainWindowViewModel.IsScreenshotPreviewOpen))
        {
            SyncScreenshotPreviewWindow();
            return;
        }

        // 背景调节窗口只认这一个标志（见 SyncBackgroundTuningWindow）。
        if (e.PropertyName == nameof(MainWindowViewModel.IsBgTuningOpen))
        {
            // 开窗顺手刷一次画中画：视频的原生分辨率要等 MediaOpened 才知道，
            // 那一刻没有 PropertyChanged 落到取景上，借"打开"这个时机补一次。
            UpdateBackgroundShot();
            SyncBackgroundTuningWindow();
            return;
        }

        // 位置比例变了（拖完一格 / 按「复位位置」/ 关掉开关顺带清掉），或开关本身变了：重摆一次。
        // 开关必须跟着走 —— 清掉的是"存着的比例"，Canvas 上还留着上一次拖出来的像素，
        // 不重摆就会看见重新打开的小人站在老地方。
        if (e.PropertyName is nameof(MainWindowViewModel.HomeSkinModelX)
                         or nameof(MainWindowViewModel.HomeSkinModelY)
                         or nameof(MainWindowViewModel.ShowHomeSkinModel))
        {
            LayoutHomeSkinPreview();
            return;
        }

        if (e.PropertyName == nameof(MainWindowViewModel.IsExternalAuthDialogOpen) && _vm is not null && _vm.IsExternalAuthDialogOpen)
        {
            ExternalAuthPasswordBox.Clear();
            SetExternalAuthPasswordVisible(false);
            return;
        }

        if (e.PropertyName == nameof(MainWindowViewModel.IsInstPopOpen) && _vm is not null && _vm.IsInstPopOpen)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ScrollInstPopToCurrent);
            return;
        }

        if (e.PropertyName == nameof(MainWindowViewModel.IsOfflineAccountDialogOpen) && _vm is not null && _vm.IsOfflineAccountDialogOpen)
        {
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Input,
                new Action(() =>
                {
                    if (_vm is null || !_vm.IsOfflineAccountDialogOpen) return;
                    OfflineNameBox.Focus();
                    OfflineNameBox.SelectAll();
                }));
            return;
        }

        if (e.PropertyName != nameof(MainWindowViewModel.IsDialogOpen) || _vm is null || !_vm.IsDialogOpen) return;

        // 输入框才是这个对话框存在的理由，所以它拿焦点并全选。
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Input,
            new Action(() =>
            {
                if (_vm is null || !_vm.IsDialogOpen || !_vm.DialogHasInput) return;
                DialogInputBox.Focus();
                DialogInputBox.SelectAll();
            }));
    }

    /// <summary>
    /// 按当前壁纸主色调混合出统一深色玻璃 Token（24% 主色 + 76% #0C0C0E，84% 不透明度；侧栏 70%），
    /// 选中态叠加 12% 白色均匀提亮。
    /// </summary>
    private void ApplyWallpaperSurfaceTokens(uint dominantRgb)
    {
        var domR = (byte)((dominantRgb >> 16) & 0xFF);
        var domG = (byte)((dominantRgb >> 8) & 0xFF);
        var domB = (byte)(dominantRgb & 0xFF);

        // 24% dominant + 76% #0C0C0E (12, 12, 14)
        var tintR = (byte)Math.Clamp((int)Math.Round(domR * 0.24 + 12 * 0.76), 0, 255);
        var tintG = (byte)Math.Clamp((int)Math.Round(domG * 0.24 + 12 * 0.76), 0, 255);
        var tintB = (byte)Math.Clamp((int)Math.Round(domB * 0.24 + 14 * 0.76), 0, 255);

        // 选中卡：同色底座叠加 12% 纯白平铺提亮
        var selR = (byte)Math.Clamp((int)Math.Round(tintR * 0.88 + 255 * 0.12), 0, 255);
        var selG = (byte)Math.Clamp((int)Math.Round(tintG * 0.88 + 255 * 0.12), 0, 255);
        var selB = (byte)Math.Clamp((int)Math.Round(tintB * 0.88 + 255 * 0.12), 0, 255);

        var hoverR = (byte)Math.Clamp((int)Math.Round(tintR * 0.94 + 255 * 0.06), 0, 255);
        var hoverG = (byte)Math.Clamp((int)Math.Round(tintG * 0.94 + 255 * 0.06), 0, 255);
        var hoverB = (byte)Math.Clamp((int)Math.Round(tintB * 0.94 + 255 * 0.06), 0, 255);

        Resources["InstCardBaseBrush"] = FreezeBrush(Color.FromArgb(0xD6, tintR, tintG, tintB));
        Resources["InstCardSelectedBrush"] = FreezeBrush(Color.FromArgb(0xD6, selR, selG, selB));
        Resources["InstCardHoverTintBrush"] = FreezeBrush(Color.FromArgb(0xE0, hoverR, hoverG, hoverB));
        Resources["InstCardNewBrush"] = FreezeBrush(Color.FromArgb(0x73, tintR, tintG, tintB));
        Resources["SidebarBgBrush"] = FreezeBrush(Color.FromArgb(0xB3, tintR, tintG, tintB));
        Resources["InstPopGlassBrush"] = FreezeBrush(Color.FromArgb(0xDB, tintR, tintG, tintB));
        Resources["InstMenuGlassBrush"] = FreezeBrush(Color.FromArgb(0xF5, tintR, tintG, tintB));
        Resources["InstCurrentBgBrush"] = Resources["InstCardSelectedBrush"];
        Resources["InstCurrentHoverBgBrush"] = FreezeBrush(Color.FromArgb(0xE0, selR, selG, selB));
    }

    private static SolidColorBrush FreezeBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void OnDialogInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm?.ConfirmDialogCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm?.CancelDialogCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnOfflineNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (_vm?.IsOfflineInputValid == true)
            {
                _vm.ConfirmOfflineAccountCommand.Execute(null);
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm?.CancelOfflineAccountCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnOfflineNameLostFocus(object sender, RoutedEventArgs e) =>
        _vm?.FetchOfflinePreviewNow();

    // ==========================================================
    // 提示胶囊与画中画的页面内拖动
    // ==========================================================
    // 两个元素默认靠"对齐 + Margin"摆在壳里，一被抓住就换成左上角定位 —— 之后改 Margin
    // 就是纯粹的跟手，不会再被对齐方式拽回去。位置不落盘：每次开机回到默认摆位。

    private FrameworkElement? _floating;
    private Point _floatGrab;

    private void OnHintPillMouseDown(object sender, MouseButtonEventArgs e) =>
        BeginFloatDrag(sender as FrameworkElement, e);

    private void OnBackgroundShotMouseDown(object sender, MouseButtonEventArgs e) =>
        BeginFloatDrag(sender as FrameworkElement, e);

    private void BeginFloatDrag(FrameworkElement? el, MouseButtonEventArgs e)
    {
        if (el is null || Shell is null) return;

        var top = el.TranslatePoint(new Point(0, 0), Shell);
        var at = e.GetPosition(Shell);
        _floatGrab = new Point(at.X - top.X, at.Y - top.Y);   // 抓的是哪儿，别跳

        el.HorizontalAlignment = HorizontalAlignment.Left;
        el.VerticalAlignment = VerticalAlignment.Top;
        el.Margin = new Thickness(top.X, top.Y, 0, 0);

        _floating = el;
        el.CaptureMouse();
        e.Handled = true;
    }

    private void OnFloatDragMove(object sender, MouseEventArgs e)
    {
        if (_floating is null || e.LeftButton != MouseButtonState.Pressed) return;

        var at = e.GetPosition(Shell);
        var w = _floating.ActualWidth;
        var h = _floating.ActualHeight;
        _floating.Margin = new Thickness(
            Math.Clamp(at.X - _floatGrab.X, 8, Math.Max(8, Shell.ActualWidth - w - 8)),
            Math.Clamp(at.Y - _floatGrab.Y, 8, Math.Max(8, Shell.ActualHeight - h - 8)),
            0, 0);
    }

    private void OnFloatDragEnd(object sender, MouseButtonEventArgs e) => EndFloatDrag(sender as FrameworkElement);

    private void OnFloatDragLostCapture(object sender, MouseEventArgs e) => EndFloatDrag(sender as FrameworkElement);

    private void EndFloatDrag(FrameworkElement? el)
    {
        if (_floating is null) return;
        _floating = null;
        el?.ReleaseMouseCapture();
    }

    private void OnPopoverBackdropMouseDown(object sender, MouseButtonEventArgs e) =>
        _vm?.CloseAllPopoversCommand.Execute(null);

    private void OnDialogBackdropMouseDown(object sender, MouseButtonEventArgs e) =>
        // 点外面是取消而不是确认，对话框就不可能被误提交。
        _vm?.CancelDialogCommand.Execute(null);

    private void OnOfflineBackdropMouseDown(object sender, MouseButtonEventArgs e) =>
        _vm?.CancelOfflineAccountCommand.Execute(null);

    private Views.GameLogWindow? _gameLogWindow;

    private void OnRequestOpenGameLogWindow()
    {
        if (_gameLogWindow is null || !_gameLogWindow.IsLoaded)
        {
            // 不设 Owner：让实时日志成为完全独立的顶级窗口（独立 Alt+Tab / 任务栏预览，关闭时不联动主窗口）
            _gameLogWindow = new Views.GameLogWindow
            {
                DataContext = _vm,
            };
            _gameLogWindow.Closed += (_, _) => _gameLogWindow = null;
            _gameLogWindow.Show();
        }
        else
        {
            if (_gameLogWindow.WindowState == WindowState.Minimized)
                _gameLogWindow.WindowState = WindowState.Normal;
            _gameLogWindow.Activate();
        }
    }

    private Views.CrashDialogWindow? _crashDialogWindow;

    private void SyncCrashDialogWindow()
    {
        if (_vm?.IsCrashDialogOpen == true)
        {
            if (_crashDialogWindow is null || !_crashDialogWindow.IsLoaded)
            {
                // 不设 Owner：崩溃诊断为独立顶级窗口，游戏崩溃时主窗口隐藏/最小化也能直接弹出，并可与实时日志并行对照。
                var window = new Views.CrashDialogWindow
                {
                    DataContext = _vm,
                };
                window.Closed += (_, _) =>
                {
                    if (ReferenceEquals(_crashDialogWindow, window))
                        _crashDialogWindow = null;
                    if (_vm?.IsCrashDialogOpen == true)
                        _vm.CloseCrashDialogCommand.Execute(null);
                };
                _crashDialogWindow = window;
                window.Show();
            }
            else
            {
                if (_crashDialogWindow.WindowState == WindowState.Minimized)
                    _crashDialogWindow.WindowState = WindowState.Normal;
                _crashDialogWindow.Activate();
            }
        }
        else if (_crashDialogWindow is { } existing)
        {
            _crashDialogWindow = null;
            if (existing.IsLoaded)
                existing.Close();
        }
    }

    private Views.ScreenshotPreviewWindow? _screenshotPreviewWindow;

    private void SyncScreenshotPreviewWindow()
    {
        if (_vm?.IsScreenshotPreviewOpen == true)
        {
            if (_screenshotPreviewWindow is null || !_screenshotPreviewWindow.IsLoaded)
            {
                // 不设 Owner：独立顶级窗口，单实例复用，与主窗口解耦，避免 Alt+Tab / 任务栏联动隐藏。
                var window = new Views.ScreenshotPreviewWindow
                {
                    DataContext = _vm,
                };
                window.Closed += (_, _) =>
                {
                    if (ReferenceEquals(_screenshotPreviewWindow, window))
                        _screenshotPreviewWindow = null;
                    if (_vm?.IsScreenshotPreviewOpen == true)
                        _vm.CloseScreenshotPreviewCommand.Execute(null);
                };
                _screenshotPreviewWindow = window;
                window.Show();
            }
            else
            {
                if (_screenshotPreviewWindow.WindowState == WindowState.Minimized)
                    _screenshotPreviewWindow.WindowState = WindowState.Normal;
                _screenshotPreviewWindow.Activate();
            }
        }
        else if (_screenshotPreviewWindow is { } existing)
        {
            _screenshotPreviewWindow = null;
            if (existing.IsLoaded)
                existing.Close();
        }
    }

    private void OnServerDialogBackdropMouseDown(object sender, MouseButtonEventArgs e) =>
        _vm?.CancelAddServerCommand.Execute(null);

    private void OnServerDetailBackdropMouseDown(object sender, MouseButtonEventArgs e) =>
        _vm?.CloseServerDetailCommand.Execute(null);

    private void OnServerDetailMotdChanged() =>
        Dispatcher.BeginInvoke(UpdateServerDetailMotd);

    private void UpdateServerDetailMotd()
    {
        if (ServerDetailMotdText is null) return;
        ServerDetailMotdText.Inlines.Clear();

        var srv = _vm?.SelectedServerDetail;
        if (srv is null) return;

        if (srv.MotdSpans.Count > 0)
        {
            foreach (var span in srv.MotdSpans)
            {
                var run = new System.Windows.Documents.Run(span.Text);
                try
                {
                    var color = (Color)ColorConverter.ConvertFromString(span.ColorHex);
                    run.Foreground = new SolidColorBrush(color);
                }
                catch
                {
                    run.Foreground = new SolidColorBrush(Color.FromRgb(0xE4, 0xE4, 0xE7));
                }
                if (span.Bold) run.FontWeight = FontWeights.Bold;
                if (span.Italic) run.FontStyle = FontStyles.Italic;
                if (span.Underline && span.Strikethrough)
                {
                    var group = new TextDecorationCollection();
                    foreach (var d in TextDecorations.Underline) group.Add(d);
                    foreach (var d in TextDecorations.Strikethrough) group.Add(d);
                    run.TextDecorations = group;
                }
                else if (span.Underline)
                {
                    run.TextDecorations = TextDecorations.Underline;
                }
                else if (span.Strikethrough)
                {
                    run.TextDecorations = TextDecorations.Strikethrough;
                }
                ServerDetailMotdText.Inlines.Add(run);
            }
            return;
        }

        var fallback = !string.IsNullOrWhiteSpace(srv.Motd)
            ? srv.Motd
            : NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.srv.detail.noMotd");
        ServerDetailMotdText.Inlines.Add(new System.Windows.Documents.Run(fallback)
        {
            Foreground = new SolidColorBrush(Color.FromRgb(0xA1, 0xA1, 0xAA)),
        });
    }

    private void OnRequestBringMainWindowToFront()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private bool _externalAuthPasswordVisible;

    private void ScrollInstPopToCurrent()
    {
        if (_vm?.CurrentInstance is not { } current) return;
        InstPopScrollViewer.UpdateLayout();
        InstPopItemsControl.UpdateLayout();

        if (InstPopItemsControl.ItemContainerGenerator.ContainerFromItem(current) is not FrameworkElement container)
        {
            InstPopScrollViewer.ScrollToHome();
            return;
        }

        try
        {
            var top = container.TranslatePoint(new Point(0, 0), InstPopItemsControl).Y;
            var viewport = InstPopScrollViewer.ViewportHeight > 0 ? InstPopScrollViewer.ViewportHeight : InstPopScrollViewer.MaxHeight;
            var target = Math.Max(0, top - (viewport - container.ActualHeight) / 2.0);
            InstPopScrollViewer.ScrollToVerticalOffset(Math.Min(target, InstPopScrollViewer.ScrollableHeight));
        }
        catch
        {
            container.BringIntoView();
        }
    }

    private void OnExternalAuthBackdropMouseDown(object sender, MouseButtonEventArgs e) =>
        _vm?.CancelExternalAuthCommand.Execute(null);

    private void OnExternalAuthServerSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_vm is { IsExternalAuthDialogOpen: true, IsCustomExternalAuthServer: true })
        {
            Dispatcher.BeginInvoke(() => ExternalAuthServerBox.Focus());
        }
    }

    private void OnExternalAuthPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_vm is not null && sender is PasswordBox box && !_externalAuthPasswordVisible)
        {
            _vm.ExternalAuthPasswordInput = box.Password;
        }
    }

    private void OnToggleExternalAuthPasswordClick(object sender, RoutedEventArgs e) =>
        SetExternalAuthPasswordVisible(!_externalAuthPasswordVisible, restoreFocus: true);

    private void SetExternalAuthPasswordVisible(bool visible, bool restoreFocus = false)
    {
        _externalAuthPasswordVisible = visible;
        if (visible)
        {
            ExternalAuthPasswordBox.Visibility = Visibility.Collapsed;
            ExternalAuthPasswordTextBox.Visibility = Visibility.Visible;
            ExternalAuthEyeShowGlyph.Visibility = Visibility.Collapsed;
            ExternalAuthEyeHideGlyph.Visibility = Visibility.Visible;
            ExternalAuthPasswordToggleBtn.ToolTip = Loc.Current.Get("acc.ext.hidePassword");
            if (restoreFocus)
            {
                ExternalAuthPasswordTextBox.Focus();
                ExternalAuthPasswordTextBox.CaretIndex = ExternalAuthPasswordTextBox.Text.Length;
            }
        }
        else
        {
            if (_vm is not null && ExternalAuthPasswordBox.Password != _vm.ExternalAuthPasswordInput)
            {
                ExternalAuthPasswordBox.Password = _vm.ExternalAuthPasswordInput;
            }
            ExternalAuthPasswordTextBox.Visibility = Visibility.Collapsed;
            ExternalAuthPasswordBox.Visibility = Visibility.Visible;
            ExternalAuthEyeShowGlyph.Visibility = Visibility.Visible;
            ExternalAuthEyeHideGlyph.Visibility = Visibility.Collapsed;
            ExternalAuthPasswordToggleBtn.ToolTip = Loc.Current.Get("acc.ext.showPassword");
            if (restoreFocus)
            {
                ExternalAuthPasswordBox.Focus();
            }
        }
    }

    private void OnExternalAuthKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _vm is null || !_vm.CanSubmitExternalAuth) return;
        e.Handled = true;
        _vm.ConfirmExternalAuthCommand.Execute(null);
    }

    private void OnInstallBackdropMouseDown(object sender, MouseButtonEventArgs e) =>
        _vm?.CloseInstallSheetCommand.Execute(null);

    private void OnInstallIconBackdropMouseDown(object sender, MouseButtonEventArgs e) =>
        _vm?.CloseInstallIconPickerCommand.Execute(null);

    private void OnResDetailBackdropMouseDown(object sender, MouseButtonEventArgs e) =>
        _vm?.CloseResDetailCommand.Execute(null);

    private void OnResGalleryBackdropMouseDown(object sender, MouseButtonEventArgs e) =>
        _vm?.CloseResGalleryPreviewCommand.Execute(null);

    private void UpdateResDetailMarkdown(string? markdown)
    {
        if (ResDetailMarkdownViewer is null) return;
        ResDetailMarkdownViewer.Document = BuildMarkdownDocument(markdown);
    }

    // 自动选中的版本常常在很靠下的位置（上千个版本里按实例挑出来的），列表不滚过去的话
    // 用户只看到最上面几张、找不到高亮的那张。列表是虚拟化的，目标多半还没生成容器，
    // 所以交给面板自己的 BringIndexIntoView（ListBox.ScrollIntoView 走的同一条路）。
    private void ScrollResVersionIntoView(ResDetailVersionModel? version)
    {
        if (version is null || ResDetailVersionList is null) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_vm is not { IsResDetailOpen: true } || !ReferenceEquals(_vm.SelectedResDetailVersion, version)
                || ResDetailVersionList is not { } list)
            {
                return;
            }

            // 列表绑定的是分组后的 ResDetailVersionGroups，不是平铺的 ResDetailVersions；
            // 仅在目标组实际处于展开态时才滚动过去，切换筛选后不再把未展开的组强行滚出来。
            var groupIndex = -1;
            for (var i = 0; i < _vm.ResDetailVersionGroups.Count; i++)
            {
                var g = _vm.ResDetailVersionGroups[i];
                if (g.IsExpanded && g.Versions.Contains(version))
                {
                    groupIndex = i;
                    break;
                }
            }

            if (groupIndex >= 0 && groupIndex < list.Items.Count
                && FindVisual<NegiVirtualizingStackPanel>(list) is { } panel)
            {
                panel.BringIndexIntoViewPublic(groupIndex);
            }
        }));
    }

    private static T? FindVisual<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindVisual<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private FlowDocument BuildMarkdownDocument(string? markdown)
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(0),
            FontSize = 13,
            LineHeight = 21,
            Foreground = new SolidColorBrush(Color.FromArgb(0xDC, 0xFF, 0xFF, 0xFF)),
            FontFamily = FontFamily,
        };
        if (string.IsNullOrWhiteSpace(markdown)) return doc;

        var normalized = System.Net.WebUtility.HtmlDecode(markdown.Replace("\r\n", "\n").Replace('\r', '\n'));
        // Convert simple HTML tags frequently found in Modrinth READMEs into Markdown-friendly form.
        normalized = System.Text.RegularExpressions.Regex.Replace(normalized, @"<\s*br\s*/?\s*>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        normalized = System.Text.RegularExpressions.Regex.Replace(normalized, @"<\s*a[^>]*href\s*=\s*[""']([^""']+)[""'][^>]*>(.*?)<\s*/\s*a\s*>",
            m =>
            {
                var inner = System.Text.RegularExpressions.Regex.Replace(m.Groups[2].Value, @"<[^>]+>", "").Trim();
                return inner.Length > 0 ? $"[{inner}]({m.Groups[1].Value})" : "";
            },
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
        normalized = System.Text.RegularExpressions.Regex.Replace(normalized, @"<\s*h1[^>]*>(.*?)<\s*/\s*h1\s*>", "\n# $1\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
        normalized = System.Text.RegularExpressions.Regex.Replace(normalized, @"<\s*h2[^>]*>(.*?)<\s*/\s*h2\s*>", "\n## $1\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
        normalized = System.Text.RegularExpressions.Regex.Replace(normalized, @"<\s*h3[^>]*>(.*?)<\s*/\s*h3\s*>", "\n### $1\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
        normalized = System.Text.RegularExpressions.Regex.Replace(normalized, @"<\s*(?:strong|b)[^>]*>(.*?)<\s*/\s*(?:strong|b)\s*>", "**$1**", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
        normalized = System.Text.RegularExpressions.Regex.Replace(normalized, @"<\s*(?:em|i)[^>]*>(.*?)<\s*/\s*(?:em|i)\s*>", "*$1*", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
        normalized = System.Text.RegularExpressions.Regex.Replace(normalized, @"<\s*code[^>]*>(.*?)<\s*/\s*code\s*>", "`$1`", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
        normalized = System.Text.RegularExpressions.Regex.Replace(normalized, @"<\s*/?\s*(?:p|div|center|section|summary|details|ul|ol|li|hr)[^>]*>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        normalized = System.Text.RegularExpressions.Regex.Replace(normalized, @"<img[^>]*>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        normalized = System.Text.RegularExpressions.Regex.Replace(normalized, @"<[^>]+>", "");

        var lines = normalized.Split('\n');
        var i = 0;
        var inCode = false;
        var codeLines = new List<string>();
        var headingFg = new SolidColorBrush(Color.FromRgb(0xFA, 0xFA, 0xFA));
        var mutedFg = new SolidColorBrush(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF));
        var quoteBorder = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
        var codeBg = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        var hrBrush = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));

        void FlushCodeBlock()
        {
            if (codeLines.Count == 0) return;
            var p = new Paragraph(new Run(string.Join("\n", codeLines)))
            {
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                LineHeight = 18,
                Foreground = new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)),
                Background = codeBg,
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 4, 0, 10),
            };
            doc.Blocks.Add(p);
            codeLines.Clear();
        }

        while (i < lines.Length)
        {
            var rawLine = lines[i];
            var trimmed = rawLine.Trim();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                if (inCode)
                {
                    inCode = false;
                    FlushCodeBlock();
                }
                else
                {
                    inCode = true;
                }
                i++;
                continue;
            }

            if (inCode)
            {
                codeLines.Add(rawLine);
                i++;
                continue;
            }

            if (trimmed.Length == 0)
            {
                i++;
                continue;
            }

            // Skip image-only lines after cleanup
            var strippedImgs = System.Text.RegularExpressions.Regex.Replace(trimmed, @"!\[[^\]]*\]\([^)]+\)", "").Trim();
            if (strippedImgs.Length == 0)
            {
                i++;
                continue;
            }
            trimmed = strippedImgs;

            // Horizontal rule
            if (trimmed is "---" or "***" or "___" ||
                System.Text.RegularExpressions.Regex.IsMatch(trimmed, @"^([-*_]\s*){3,}$"))
            {
                doc.Blocks.Add(new BlockUIContainer(new Border
                {
                    Height = 1,
                    Background = hrBrush,
                    Margin = new Thickness(0, 8, 0, 8),
                }));
                i++;
                continue;
            }

            // Heading
            var hMatch = System.Text.RegularExpressions.Regex.Match(trimmed, @"^(#{1,6})\s+(.*)$");
            if (hMatch.Success)
            {
                var level = hMatch.Groups[1].Value.Length;
                var hp = new Paragraph
                {
                    Foreground = headingFg,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = level switch { 1 => 18, 2 => 15.5, 3 => 14, _ => 13 },
                    Margin = new Thickness(0, doc.Blocks.Count == 0 ? 0 : 12, 0, 5),
                    LineHeight = level switch { 1 => 25, 2 => 22, _ => 20 },
                };
                AppendMarkdownInlines(hp.Inlines, hMatch.Groups[2].Value.Trim());
                doc.Blocks.Add(hp);
                i++;
                continue;
            }

            // Blockquote
            if (trimmed.StartsWith(">", StringComparison.Ordinal))
            {
                var quoteText = new List<string>();
                while (i < lines.Length && lines[i].Trim().StartsWith(">", StringComparison.Ordinal))
                {
                    quoteText.Add(lines[i].Trim().TrimStart('>').Trim());
                    i++;
                }
                var qp = new Paragraph
                {
                    Foreground = mutedFg,
                    BorderBrush = quoteBorder,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(12, 2, 0, 2),
                    Margin = new Thickness(2, 4, 0, 8),
                };
                AppendMarkdownInlines(qp.Inlines, string.Join("\n", quoteText));
                doc.Blocks.Add(qp);
                continue;
            }

            // Pipe table
            if (trimmed.Contains('|') && i + 1 < lines.Length &&
                System.Text.RegularExpressions.Regex.IsMatch(lines[i + 1].Trim(), @"^\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)+\|?$"))
            {
                var tableRows = new List<string[]> { SplitTableRow(trimmed) };
                i += 2;
                while (i < lines.Length && lines[i].Trim().Contains('|') && lines[i].Trim().Length > 0)
                {
                    tableRows.Add(SplitTableRow(lines[i].Trim()));
                    i++;
                }
                var colCount = tableRows.Max(r => r.Length);
                var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 4, 0, 10) };
                for (var c = 0; c < colCount; c++) table.Columns.Add(new TableColumn());
                var rowGroup = new TableRowGroup();
                for (var r = 0; r < tableRows.Count; r++)
                {
                    var tr = new TableRow
                    {
                        Background = r == 0 ? new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)) : Brushes.Transparent,
                    };
                    for (var c = 0; c < colCount; c++)
                    {
                        var cellText = c < tableRows[r].Length ? tableRows[r][c] : "";
                        var cp = new Paragraph { Margin = new Thickness(0), FontWeight = r == 0 ? FontWeights.SemiBold : FontWeights.Normal };
                        AppendMarkdownInlines(cp.Inlines, cellText);
                        tr.Cells.Add(new TableCell(cp)
                        {
                            Padding = new Thickness(8, 5, 8, 5),
                            BorderBrush = hrBrush,
                            BorderThickness = new Thickness(0, 0, 0, 1),
                        });
                    }
                    rowGroup.Rows.Add(tr);
                }
                table.RowGroups.Add(rowGroup);
                doc.Blocks.Add(table);
                continue;
            }

            // Bullet or numbered list
            var ulMatch = System.Text.RegularExpressions.Regex.Match(trimmed, @"^[-*+]\s+(.*)$");
            var olMatch = System.Text.RegularExpressions.Regex.Match(trimmed, @"^(\d+)\.\s+(.*)$");
            if (ulMatch.Success || olMatch.Success)
            {
                var lp = new Paragraph
                {
                    Margin = new Thickness(16, 1, 0, 3),
                    TextIndent = -12,
                };
                var prefix = ulMatch.Success ? "•  " : $"{olMatch.Groups[1].Value}. ";
                lp.Inlines.Add(new Run(prefix) { Foreground = mutedFg });
                AppendMarkdownInlines(lp.Inlines, ulMatch.Success ? ulMatch.Groups[1].Value : olMatch.Groups[2].Value);
                doc.Blocks.Add(lp);
                i++;
                continue;
            }

            // Normal paragraph
            var para = new Paragraph { Margin = new Thickness(0, 0, 0, 8) };
            AppendMarkdownInlines(para.Inlines, trimmed);
            doc.Blocks.Add(para);
            i++;
        }

        if (inCode) FlushCodeBlock();
        return doc;
    }

    private static string[] SplitTableRow(string line) =>
        line.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();

    private void AppendMarkdownInlines(InlineCollection inlines, string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        const string pattern =
            @"(\[([^\]]+)\]\((https?://[^\s)]+)\))" +
            @"|(`([^`]+)`)" +
            @"|(\*\*([^*]+)\*\*|__([^_]+)__)" +
            @"|(~~([^~]+)~~)" +
            @"|(\*([^*\s][^*]*)\*)" +
            @"|(https?://[^\s<>]+)";

        var linkFg = new SolidColorBrush(Color.FromRgb(0x93, 0xC5, 0xFD));
        var inlineCodeBg = new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
        var last = 0;

        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, pattern))
        {
            if (m.Index > last)
                inlines.Add(new Run(text[last..m.Index]));

            if (m.Groups[1].Success)
            {
                var url = m.Groups[3].Value;
                var link = new Hyperlink(new Run(m.Groups[2].Value))
                {
                    Foreground = linkFg,
                    TextDecorations = null,
                    Cursor = Cursors.Hand,
                };
                link.Click += (_, _) => _vm?.OpenResDetailLinkCommand.Execute(url);
                inlines.Add(link);
            }
            else if (m.Groups[4].Success)
            {
                inlines.Add(new Run(m.Groups[5].Value)
                {
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 12,
                    Background = inlineCodeBg,
                });
            }
            else if (m.Groups[6].Success)
            {
                var val = m.Groups[7].Success ? m.Groups[7].Value : m.Groups[8].Value;
                inlines.Add(new Bold(new Run(val)));
            }
            else if (m.Groups[9].Success)
            {
                inlines.Add(new Run(m.Groups[10].Value) { TextDecorations = TextDecorations.Strikethrough });
            }
            else if (m.Groups[11].Success)
            {
                inlines.Add(new Italic(new Run(m.Groups[12].Value)));
            }
            else if (m.Groups[13].Success)
            {
                var url = m.Groups[13].Value;
                var link = new Hyperlink(new Run(url))
                {
                    Foreground = linkFg,
                    TextDecorations = null,
                    Cursor = Cursors.Hand,
                };
                link.Click += (_, _) => _vm?.OpenResDetailLinkCommand.Execute(url);
                inlines.Add(link);
            }

            last = m.Index + m.Length;
        }

        if (last < text.Length)
            inlines.Add(new Run(text[last..]));
    }

    private void OnResScrollToTopRequested()
    {
        _dlResListViewer?.ScrollToTop();
        _dlResGridViewer?.ScrollToTop();
    }

    private void OnCopyTextRequested(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); } catch { }
    }

    private void OnCreateShortcutRequested(InstanceModel instance)
    {
        try
        {
            var path = Services.ShortcutHelper.CreateDesktopShortcut(instance.Source.Id, instance.Name);
            if (!string.IsNullOrEmpty(path))
            {
                _vm?.ShowBanner(string.Format(Loc.Current.Get("instances.menu.shortcutCreated"), Path.GetFileName(path)));
            }
            else
            {
                _vm?.ShowBanner(string.Format(Loc.Current.Get("instances.menu.shortcutFailed"), "Unknown"));
            }
        }
        catch (Exception ex)
        {
            _vm?.ShowBanner(string.Format(Loc.Current.Get("instances.menu.shortcutFailed"), ex.Message));
        }
    }

    private void OnPickInstallIconClick(object sender, RoutedEventArgs e)
    {
        var vm = _vm;
        if (vm is null) return;

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.iconTitle"),
            Filter = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.iconFilter"),
            Multiselect = false,
        };

        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var path = dialog.FileName;
            byte[] pngBytes;
            if (Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase) &&
                new FileInfo(path).Length <= 512 * 1024)
            {
                pngBytes = File.ReadAllBytes(path);
            }
            else
            {
                using var stream = File.OpenRead(path);
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                BitmapSource frame = decoder.Frames[0];
                var maxDim = Math.Max(frame.PixelWidth, frame.PixelHeight);
                if (maxDim > 256)
                {
                    var scale = 256.0 / maxDim;
                    frame = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
                }
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(frame));
                using var ms = new MemoryStream();
                encoder.Save(ms);
                pngBytes = ms.ToArray();
            }

            vm.SetInstallCustomIconPngCommand.Execute(pngBytes);
        }
        catch (Exception ex)
        {
            vm.ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.readImageFailed"), ex.Message));
        }
    }

    private void OnTileSubTextLoaded(object sender, RoutedEventArgs e) =>
        ScheduleTileSubMarquee(sender as TextBlock);

    private void OnTileSubTextSizeChanged(object sender, SizeChangedEventArgs e) =>
        ScheduleTileSubMarquee(sender as TextBlock);

    private void OnTileSubTextUpdated(object? sender, System.Windows.Data.DataTransferEventArgs e) =>
        ScheduleTileSubMarquee(sender as TextBlock);

    private void OnTileSubClipSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is Grid clip && VisualTreeHelper.GetChildrenCount(clip) > 0 &&
            VisualTreeHelper.GetChild(clip, 0) is TextBlock tb)
        {
            ScheduleTileSubMarquee(tb);
        }
    }

    private void ScheduleTileSubMarquee(TextBlock? tb)
    {
        if (tb is null || !tb.IsLoaded) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => UpdateTileSubMarquee(tb));
    }

    private static void UpdateTileSubMarquee(TextBlock tb)
    {
        if (!tb.IsLoaded || VisualTreeHelper.GetParent(tb) is not FrameworkElement clip)
        {
            return;
        }

        if (clip.ActualWidth <= 0 || tb.ActualWidth <= 0) return;

        var overflow = tb.ActualWidth - clip.ActualWidth;
        if (overflow <= 1.0)
        {
            tb.HorizontalAlignment = HorizontalAlignment.Center;
            tb.Tag = null;
            if (tb.RenderTransform is TranslateTransform existing && !existing.IsFrozen)
            {
                existing.BeginAnimation(TranslateTransform.XProperty, null);
                existing.X = 0;
            }
            return;
        }

        var rounded = Math.Ceiling(overflow + 4.0);
        tb.HorizontalAlignment = HorizontalAlignment.Left;
        if (tb.Tag is double prev && Math.Abs(prev - rounded) < 0.5 &&
            tb.RenderTransform is TranslateTransform current && !current.IsFrozen)
        {
            return;
        }

        tb.Tag = rounded;
        if (tb.RenderTransform is not TranslateTransform transform || transform.IsFrozen)
        {
            transform = new TranslateTransform(0, 0);
            tb.RenderTransform = transform;
        }

        var travelSeconds = Math.Clamp(rounded / 26.0, 1.4, 3.2);
        const double holdSeconds = 0.85;
        var t1 = TimeSpan.FromSeconds(holdSeconds);
        var t2 = t1 + TimeSpan.FromSeconds(travelSeconds);
        var t3 = t2 + TimeSpan.FromSeconds(holdSeconds);
        var t4 = t3 + TimeSpan.FromSeconds(travelSeconds);

        var anim = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(t1)));
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(-rounded, KeyTime.FromTimeSpan(t2), new KeySpline(0.42, 0, 0.58, 1)));
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(-rounded, KeyTime.FromTimeSpan(t3)));
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromTimeSpan(t4), new KeySpline(0.42, 0, 0.58, 1)));
        transform.BeginAnimation(TranslateTransform.XProperty, anim);
    }

    private void OnModRowMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null || sender is not FrameworkElement { DataContext: ModItemModel item }) return;
        for (var cur = e.OriginalSource as DependencyObject; cur is not null && !ReferenceEquals(cur, sender); cur = VisualTreeHelper.GetParent(cur))
        {
            if (cur is System.Windows.Controls.Primitives.ButtonBase) return;
        }
        _vm.ToggleModSelection(item, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
        e.Handled = true;
    }

    private void OnModDetailBackdropMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm is not null) _vm.IsModDetailOpen = false;
    }

    private void OnCopyModPathClick(object sender, RoutedEventArgs e)
    {
        var path = _vm?.SelectedModDetail?.FilePath;
        if (string.IsNullOrEmpty(path)) return;
        try { Clipboard.SetText(path); } catch { }
    }

    private void OnInstRenameVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is System.Windows.Controls.TextBox tb)
        {
            Dispatcher.BeginInvoke(() =>
            {
                tb.Focus();
                tb.SelectAll();
            });
        }
    }

    private void OnInstRenameLostFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        _vm?.CommitRenameInstanceCommand.Execute(null);

    private void OnInstRenameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm?.CommitRenameInstanceCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm?.CancelRenameInstanceCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnInstallNameVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is System.Windows.Controls.TextBox tb)
        {
            Dispatcher.BeginInvoke(() =>
            {
                tb.Focus();
                tb.SelectAll();
            });
        }
    }

    private void OnInstallNameLostFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        _vm?.CommitEditInstallNameCommand.Execute(null);

    private void OnInstallNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm?.CommitEditInstallNameCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm?.CancelEditInstallNameCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnInstConfigBackdropMouseDown(object sender, MouseButtonEventArgs e) =>
        _vm?.CloseInstanceConfigCommand.Execute(null);

    /// <summary>点询问窗外面 = 取消：关闭这种事不该有一个"点空白也能触发"的出口。</summary>
    private void OnClosePromptBackdropMouseDown(object sender, MouseButtonEventArgs e) =>
        _vm?.CancelCloseCommand.Execute(null);

    private void OnMultiplayerSettingsBackdropMouseDown(object sender, MouseButtonEventArgs e) =>
        _vm?.Multiplayer.CloseSettingsCommand.Execute(null);

    // ==========================================================
    // Shift 蹲下
    // ==========================================================

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftShift or Key.RightShift) SkinPreview.Sneaking = true;

        // 关闭询问窗是拦在"退出"前面的一道，Esc 关它等于按取消 —— 不能让 Esc 顺带把窗口也关了。
        if (e.Key == Key.Escape && _vm is { IsClosePromptOpen: true })
        {
            _vm.CancelCloseCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Esc 的第二档：先收浮层（下拉 / 图标选择 / 运行时选择），都收干净了在管理页里才是「返回」。
        // 对话框开着时不动 —— 它有自己的 Esc（取消），这里抢了反而把确认流程打断。
        if (e.Key == Key.Escape && _vm is { IsDialogOpen: false } vm)
        {
            if (vm.IsServerDialogOpen)
            {
                vm.CancelAddServerCommand.Execute(null);
                e.Handled = true;
            }
            else if (vm.IsServerDetailOpen)
            {
                vm.CloseServerDetailCommand.Execute(null);
                e.Handled = true;
            }
            else if (vm.IsExternalAuthDialogOpen)
            {
                vm.CancelExternalAuthCommand.Execute(null);
                e.Handled = true;
            }
            else if (vm.IsMicrosoftLoginDialogOpen)
            {
                vm.CancelMicrosoftLoginCommand.Execute(null);
                e.Handled = true;
            }
            else if (vm.IsOfflineAccountDialogOpen)
            {
                vm.CancelOfflineAccountCommand.Execute(null);
                e.Handled = true;
            }
            else if (vm.IsInstallIconPickerOpen)
            {
                vm.IsInstallIconPickerOpen = false;
                e.Handled = true;
            }
            else if (vm.IsResGalleryPreviewOpen)
            {
                vm.CloseResGalleryPreviewCommand.Execute(null);
                e.Handled = true;
            }
            else if (vm.IsResTargetMenuOpen || vm.IsResWorldMenuOpen || vm.IsResPackTargetMenuOpen)
            {
                vm.IsResTargetMenuOpen = false;
                vm.IsResWorldMenuOpen = false;
                vm.IsResPackTargetMenuOpen = false;
                e.Handled = true;
            }
            else if (vm.IsResDetailOpen)
            {
                vm.CloseResDetailCommand.Execute(null);
                e.Handled = true;
            }
            else if (vm.IsModDetailOpen)
            {
                vm.IsModDetailOpen = false;
                e.Handled = true;
            }
            else if (vm.HasSelectedMods && vm.CurrentPage == "instance_manage" && vm.ConfigTab == "模组")
            {
                vm.ClearModSelectionCommand.Execute(null);
                e.Handled = true;
            }
            else if (vm.IsRenamingInstance)
            {
                vm.CancelRenameInstanceCommand.Execute(null);
                e.Handled = true;
            }
            else if (vm.IsEditingInstallName)
            {
                vm.CancelEditInstallNameCommand.Execute(null);
                e.Handled = true;
            }
            else if (vm.IsInstallSheetOpen)
            {
                vm.CloseInstallSheetCommand.Execute(null);
                e.Handled = true;
            }
            else if (vm.IsIconPickerOpen || vm.IsInstJavaChooserOpen)
            {
                vm.IsIconPickerOpen = false;
                vm.IsInstJavaChooserOpen = false;
                e.Handled = true;
            }
            else if (vm.HasOpenPopover)
            {
                vm.CloseAllPopoversCommand.Execute(null);
                e.Handled = true;
            }
            else if (vm.CurrentPage == "instance_manage")
            {
                vm.BackToInstancesCommand.Execute(null);
                e.Handled = true;
            }
        }
    }

    private void OnWindowKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftShift or Key.RightShift) SkinPreview.Sneaking = false;
    }
}
