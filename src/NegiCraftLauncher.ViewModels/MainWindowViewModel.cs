using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NegiCraftLauncher.Core;
using NegiCraftLauncher.Core.Auth;
using NegiCraftLauncher.Core.Instances;
using NegiCraftLauncher.Core.Java;
using NegiCraftLauncher.Core.Launch;
using NegiCraftLauncher.Core.Modrinth;
using NegiCraftLauncher.Core.Modpacks;
using NegiCraftLauncher.Core.Net;
using NegiCraftLauncher.Core.Versions;
using NegiCraftLauncher.Core.WallpaperEngine;
using NegiCraftLauncher.Raster;
using SourceKind = NegiCraftLauncher.Core.Settings.DownloadSource;
using GameFolder = NegiCraftLauncher.Core.Settings.GameFolder;
using DetectedRegion = NegiCraftLauncher.Core.Settings.DetectedRegion;

namespace NegiCraftLauncher.ViewModels;

public partial class MainWindowViewModel : ViewModelBase
{
    /// <summary>
    /// 方块图标的 key 清单 —— 每个 key 对应 <c>Raster/Assets/block_&lt;key&gt;.png</c>
    /// 一张内嵌的 <b>1024x1024 原图</b>等距渲染图（见 <see cref="BlockAssets"/>）。
    ///
    /// <para>整张表有两个用处：原版实例按 id 散列挑一块；「实例图标」里给用户挑的预设。</para>
    ///
    /// <para><b>挑的都是 40px 下还认得出、且彼此颜色/造型差得开</b>的：土石木做底色，
    /// 带图案的那几块最认得出，矿物块饱和度高、适合拉开实例之间的差异。宁可少几块，
    /// 也别让实例列表出现一排分不清的灰方块。</para>
    ///
    /// <para><b>加一块方块</b>：往 <c>Raster/Assets/</c> 丢一张 <c>block_&lt;key&gt;.png</c>，
    /// 再把 key 加进这张表 + 在 <see cref="BlockNames"/> 里补个中文名
    /// （csproj 用的是 <c>Assets\block_*.png</c> 通配，不用改工程文件）。
    /// </para>
    /// </summary>
    private static readonly string[] BlockIconKeys =
    {
        // 土石木：颜色最收敛的一组，做底色。
        "grass", "dirt", "stone", "cobble", "planks", "log", "sand", "brick",

        // 带「图案」的几块：40px 下最认得出的就是它们。
        "bookshelf", "crafting", "furnace", "tnt",

        // 矿物块：饱和度高，一眼能区分开，适合拉开实例之间的差异。
        "gold", "diamond", "emerald", "redstone", "glowstone",

        // 只给加载器专用的（不进散列池，见 ForgeBlockType）。
        "anvil",
    };

    /// <summary>
    /// 原版实例按 id 散列挑方块时的候选池 = 上面整张表，<b>减掉加载器专用的那几块</b>。
    /// 直接引用它而不是另抄一份，省得两边走神（加一块方块要改两个地方是 bug 的温床）。
    /// </summary>
    private static readonly string[] BlockIcons =
        BlockIconKeys.Where(t => t != ForgeBlockType).ToArray();

    /// <summary>
    /// 方块 key → 中文名，「实例图标」那排预设的 tooltip 用它。
    /// 缺一个名字不会崩（<see cref="BlockDisplayName"/> 会退回 key 本身），但挑图时认不出是哪块 ——
    /// 加方块时顺手补上。
    /// </summary>
    private static readonly Dictionary<string, string> BlockNames = new(StringComparer.Ordinal)
    {
        ["grass"] = "草方块",
        ["dirt"] = "泥土",
        ["stone"] = "石头",
        ["cobble"] = "圆石",
        ["planks"] = "橡木木板",
        ["log"] = "橡木原木",
        ["sand"] = "沙子",
        ["brick"] = "砖块",
        ["bookshelf"] = "书架",
        ["crafting"] = "工作台",
        ["furnace"] = "熔炉",
        ["tnt"] = "TNT",
        ["gold"] = "金块",
        ["diamond"] = "钻石块",
        ["emerald"] = "绿宝石块",
        ["redstone"] = "红石块",
        ["glowstone"] = "萤石",
        ["anvil"] = "铁砧（Forge）",
    };

    private static string BlockDisplayName(string key) =>
        BlockNames.TryGetValue(key, out var name) ? name : key;
    private readonly Launcher _launcher;
    private readonly ModrinthClient _modrinth = new();
    private ModrinthInstaller _modrinthInstaller = new();
    /// <summary>
    /// 盘上图标（<c>icon.png</c> / 外部只读图标）的解码缓存：键是路径，值带文件指纹。
    /// 同一个路径上换了图，指纹对不上就重解 —— 盘上文件才是唯一的状态。
    /// </summary>
    private readonly Dictionary<string, (string Stamp, PixelBuffer Bitmap)> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Stamp, ModMeta? Meta)> _modMetaCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Stamp, PixelBuffer? Bitmap)> _itemIconCache = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _modScanCts;
    private CancellationTokenSource? _rpIconCts;
    private CancellationTokenSource? _worldIconCts;
    private readonly List<ResourceModel> _gameResources = new();

    private bool _applyingSettings;
    private CancellationTokenSource? _saveDebounce;
    private CancellationTokenSource? _resourceLoad;
    private CancellationTokenSource? _bannerTimer;
    private TaskCompletionSource<string?>? _dialogTcs;

    /// <summary>The view hides and restores itself; the VM only says when.</summary>
    public event Action? HideWindowRequested;
    public event Action? ShowWindowRequested;
    public event Action? OpenPetRequested;
    public event Action? RecallPetRequested;

    /// <summary>
    /// Raised whenever the light/dark choice changes. The VM does not know how a given UI
    /// framework switches themes, so the view subscribes and applies it.
    /// </summary>
    public event Action<bool>? ThemeChanged;

    /// <summary>
    /// Raised whenever the animation preference changes. The VM does not know how a given UI
    /// framework gates its animations, so the view subscribes and applies it — same shape as
    /// <see cref="ThemeChanged"/>.
    /// </summary>
    public event Action<MotionPreference>? MotionPreferenceChanged;

    /// <summary>
    /// 读主屏大小，给游戏窗口的默认值封顶用（见 <c>GameWindowSize</c>）。问屏幕是平台的事、而且得在 UI 线程上问，
    /// 所以由视图层注入，启动前在命令里调一次。没注入（离屏探针）或者读不到就是 <c>null</c>，不封顶。
    /// </summary>
    public Func<ScreenSize?>? PrimaryScreenProvider { get; set; }

    [ObservableProperty]
    private bool _isPetActive;

    public string? PetCustomName
    {
        get => _launcher.Settings.PetCustomName;
        set
        {
            var trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (_launcher.Settings.PetCustomName != trimmed)
            {
                _launcher.Settings.PetCustomName = trimmed;
                PersistSettings();
                OnPropertyChanged();
                OnPropertyChanged(nameof(EffectivePetName));
            }
        }
    }

    public string EffectivePetName =>
        !string.IsNullOrWhiteSpace(PetCustomName)
            ? PetCustomName
            : (CurrentAccount?.Name ?? "pingplus");

    /// <summary>
    /// 桌宠是否用 GPU 硬件渲染。设置页与桌宠右键菜单改的是同一个值（走 <c>IPetHost.UseGpu</c>）。
    ///
    /// <para>只有 Windows(WPF) 侧有这条后端；Avalonia 侧读到了也只是忽略，但值照存不误 ——
    /// 两边共用一份 settings.json，不存的话在 mac/Linux 上跑一次就会把 Windows 侧的开关抹掉。</para>
    /// </summary>
    public bool PetUseGpu
    {
        get => _launcher.Settings.PetUseGpu;
        set
        {
            if (_launcher.Settings.PetUseGpu == value) return;

            _launcher.Settings.PetUseGpu = value;
            PersistSettings();
            OnPropertyChanged();
        }
    }

    [RelayCommand]
    private void OpenPet() => OpenPetRequested?.Invoke();

    [RelayCommand]
    private void RecallPet() => RecallPetRequested?.Invoke();

    public MultiplayerViewModel Multiplayer { get; }

    private string? GetMultiplayerPlayerName() =>
        _launcher.RunningSession is { HasExited: false, PlayerName: { Length: > 0 } runningName }
            ? runningName
            : CurrentAccount?.Name;

    public MainWindowViewModel(IBitmapDecoder? decoder = null)
    {
        // ⚠️ 必须是构造参数，不能是 init 属性：对象初始化器跑在构造函数**之后**，
        //    而下面的 ApplySettingsToUi 就会去解保存的壁纸 —— 用 init 的话那次解码永远
        //    拿到 null 解码器，用户重启后自选壁纸静默变回内置场景（踩过，两端都中）。
        Decoder = decoder;

        _launcher = new Launcher();
        _launcher.Initialize();

        Multiplayer = new MultiplayerViewModel(
            GetMultiplayerPlayerName,
            text => CopyTextRequested?.Invoke(text),
            ShowBanner,
            OpenFolder);
        Multiplayer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MultiplayerViewModel.CustomNodesText))
                PersistSettings();
        };

        // 加载器目录先从磁盘缓存装进内存（同步、几毫秒）：安装弹窗一打开就有数据，不用等网络。
        // 新不新由下面 LoadGameVersionsAsync 里那次后台条件刷新去确认。
        LoaderCatalog.LoadPersistentCache();

        var hasCustomBg = (!string.IsNullOrEmpty(_launcher.Settings.CustomBackgroundPath) &&
                           File.Exists(_launcher.Settings.CustomBackgroundPath)) ||
                          (!string.IsNullOrEmpty(_launcher.Settings.VideoBackgroundPath) &&
                           File.Exists(_launcher.Settings.VideoBackgroundPath));
        _bgArt = hasCustomBg ? null : DefaultWallpaper.Load(Decoder);

        ApplySettingsToUi(_launcher.Settings);
        Downloads.CollectionChanged += OnDownloadsCollectionChanged;
        LoadDownloadHistory();
        RefreshAccounts();
        RefreshInstances();
        RefreshJavaOptions();

        _ = LoadGameVersionsAsync();
        StartRegionProbe();
        _ = ApplySmartDefaultSourcesAsync();
    }

    public string LauncherVersion => _launcher.Version;

    // ==========================================================
    // Page
    // ==========================================================

    [ObservableProperty]
    private string _currentPage = "home";

    public bool IsOnHome => CurrentPage == "home";

    public bool IsInstancesActive => CurrentPage is "instances" or "instance_manage";

    /// <summary>
    /// 上一次所在的页面。用来算页面切换的方向（见 <see cref="PageDirection"/>）。
    ///
    /// <para>初值是 <c>"home"</c>，与 <c>_currentPage</c> 的初值一致 —— 应用起来就在首页，
    /// 所以"从首页到实例页"的方向是算得出来的。</para>
    /// </summary>
    private string _previousPage = "home";

    /// <summary>
    /// 本次切换的方向。两端视图层读它来决定新页从哪边滑进来。
    ///
    /// <para><b>为什么放在 VM 而不是视图里算</b>：方向要按"上一页 → 下一页"判，
    /// 而视图层只知道"现在在第几页"（可见性是绑定的，改页是异步的）。
    /// 放在共享层还能保证 WPF 与 Avalonia 给出同一个方向。</para>
    /// </summary>
    public PageDirection LastPageDirection { get; private set; } = PageDirection.None;

    partial void OnCurrentPageChanged(string value)
    {
        // 方向在这里算，而不是在 Go 里 —— <c>CurrentPage</c> 有十几处赋值点
        // （进实例配置、关实例配置、启动后回首页……），只挑 Go 那一处算会漏掉。
        LastPageDirection = PageOrder.Between(_previousPage, value);
        _previousPage = value;

        OnPropertyChanged(nameof(IsOnHome));
        OnPropertyChanged(nameof(IsInstancesActive));
        OnPropertyChanged(nameof(LastPageDirection));
        CloseAllPopovers();
    }

    [RelayCommand]
    private void Go(string page)
    {
        CurrentPage = page;

        // 从游戏回来「最近游玩」该变了：进实例页顺手重读一遍模型，
        // 比在启动流程里到处插通知省事（LastPlayed 是 GameLauncher 写的，这边只读）。
        if (page == "instances")
        {
            foreach (var i in Instances) i.Refresh();
        }
    }

    // ==========================================================
    // Background & appearance
    // ==========================================================

    /// <summary>The generated pixel scene, platform-neutral pixels. Null once a photo is picked.</summary>
    [ObservableProperty]
    private PixelBuffer? _bgArt;

    // Drives which background is shown: the generated pixel scene is stretched to fill, a picked
    // photo keeps its own aspect and is cropped instead. The photo itself is decoded by the view,
    // so the VM stays free of any image codec.
    [ObservableProperty]
    private string? _customBackgroundPath;

    public bool IsCustomBackground => CustomBackgroundPath is not null;

    /// <summary>
    ///     背景是否被用户改过（选了图或选了视频）。"调整 / 恢复默认"两个按钮看的是它 ——
    ///     只按 <see cref="IsCustomBackground" /> 的话，换成视频壁纸后按钮会整排消失。
    /// </summary>
    public bool HasCustomBackground => IsCustomBackground || IsVideoBackground;

    partial void OnCustomBackgroundPathChanged(string? value)
    {
        // 背景图与视频壁纸互斥：后写的赢。这里只在"真的选了图"时清视频，
        // 清空（value is null）不触发，否则 ApplySettingsToUi 读回设置时会互相清空。
        if (value is not null && VideoBackgroundPath is not null) VideoBackgroundPath = null;

        OnPropertyChanged(nameof(IsCustomBackground));
        OnPropertyChanged(nameof(HasCustomBackground));
        RaiseFramingVisibility();
        RememberBackground(value, video: false);
        PersistSettings();

        // 自选壁纸的像素由共享层持有（解码 + 调色都在那儿做），这里只是通知它"图换了"。
        RequestBackgroundDecode();
    }

    /// <summary>
    /// 视频壁纸的文件路径。<b>VM 只持有路径，不持有任何播放器</b> ——
    /// <c>MediaPlayer</c> 是 WPF 类型，而本工程被 Avalonia 侧共用。
    /// 视图订阅这个属性，自己去建播放器和画刷（见 App 的 <c>Media/VideoBackgroundController</c>）。
    /// </summary>
    [ObservableProperty]
    private string? _videoBackgroundPath;

    public bool IsVideoBackground => VideoBackgroundPath is not null;

    partial void OnVideoBackgroundPathChanged(string? value)
    {
        // 视频优先：一旦有视频就把背景图让出来（见 LauncherSettings.VideoBackgroundPath 的注释）。
        if (value is not null && CustomBackgroundPath is not null) CustomBackgroundPath = null;
        // 切换或新选视频时默认自动播放。
        if (value is not null && VideoBackgroundPaused) VideoBackgroundPaused = false;

        OnPropertyChanged(nameof(IsVideoBackground));
        OnPropertyChanged(nameof(HasCustomBackground));
        OnPropertyChanged(nameof(ShowVideoSoundButton));
        RaiseFramingVisibility();
        // 视频没了，喇叭和它底下那条都该消失 —— 按钮的显隐走绑定，浮层得自己收。
        if (value is null) IsVolumePopOpen = false;
        RememberBackground(value, video: true);
        PersistSettings();
    }

    /// <summary>
    /// 是否出声 —— <b>就是"音量不为 0"</b>，不是第二个开关。
    ///
    /// <para>名字留着是因为两端都绑着它（WPF 的喇叭图标、两边那行"出声"复选框），
    /// 绑的还是同一个 bool，只是它现在跟着音量走。设 <c>true</c> 会把音量回成上一次那个非 0 值，
    /// 设 <c>false</c> 就是音量归 0。</para>
    ///
    /// <para>⚠️ 以前这是一个独立的布尔，和音量各管各的：拖到 0 会顺手关掉它，把音量拖回去却没人
    /// 把它打开，于是"音量 40 了还是没声"。一个状态两份记录就一定会分叉 —— 现在只有音量这一份。</para>
    ///
    /// <para>和 <see cref="VideoBackgroundPath"/> 一样，VM 只存值、不碰播放器 ——
    /// 真正把它应用到 <c>MediaPlayer</c> 的是视图侧的 <c>VideoBackgroundController</c>。</para>
    /// </summary>
    public bool VideoBackgroundSound
    {
        get => VideoBackgroundVolume > 0;
        set => VideoBackgroundVolume = value ? _lastAudibleVolume : 0;
    }

    /// <summary>
    /// 视频壁纸的音量，0–100。<b>0 就是静音</b>（默认 0：背景视频是替用户放着的，
    /// 突然出声很唐突，想要声音的用户自己把音量拉起来）。
    /// </summary>
    [ObservableProperty]
    private int _videoBackgroundVolume;

    /// <summary>上一次非 0 的音量；点喇叭"取消静音"回到这一格，而不是硬回 100。</summary>
    private int _lastAudibleVolume = 100;

    partial void OnVideoBackgroundVolumeChanged(int value)
    {
        // 输入框/绑定都可能送来越界值，先夹回去（夹完会再进来一次，那次就走正常分支）。
        var clamped = Math.Clamp(value, 0, 100);
        if (clamped != value)
        {
            VideoBackgroundVolume = clamped;
            return;
        }

        if (clamped > 0) _lastAudibleVolume = clamped;
        // 喇叭图标和那行复选框绑的是 VideoBackgroundSound：它没有自己的 setter 了，
        // 音量一动就得替它喊一声，否则图标会停在上一态。
        OnPropertyChanged(nameof(VideoBackgroundSound));
        PersistSettings();
    }

    /// <summary>
    /// 右上角那个喇叭按钮是否出现。<b>只看"是不是视频背景"</b> —— 背景现在每一页都在，
    /// 音频也是一整条，所以喇叭跟着背景走，不再跟着页走。
    /// </summary>
    public bool ShowVideoSoundButton => IsVideoBackground;

    /// <summary>
    /// 喇叭底下那条竖排音量条是否展开。视图侧靠鼠标进出驱动（悬停喇叭就展开），
    /// 值本身放 VM 只是为了复用 <c>Pop</c> 那套开合动画。
    /// </summary>
    [ObservableProperty]
    private bool _isVolumePopOpen;

    [ObservableProperty]
    private double _bgBlur;

    // -100 (darkest) .. 100 (brightest); half the range maps to 0.5 alpha so the art stays readable
    [ObservableProperty]
    private double _bgBrightness;

    /// <summary>
    /// 背景调节窗口是否开着。它<b>不再是主窗口里的弹层</b>：弹层整个盖在它正在调的那块背景上，
    /// 而且加了取景和调色之后卡片已经顶到窗口底边，所以挪到窗口外面做成一个独立小窗。
    /// </summary>
    [ObservableProperty]
    private bool _isBgTuningOpen;

    /// <summary>
    /// 取景手势层（拖背景平移 + 滚轮缩放）与提示胶囊 / 画中画 / 底部说明是否出现 ——
    /// <b>只在调节窗开着、而且有自选内容可调的时候</b>。
    ///
    /// <para>平常状态背景就该只是一张背景：按住不该能拖，滚轮更不该被"缩放背景"吃掉。
    /// 以前这里还挂一个 <see cref="IsOnHome" />，因为背景只在首页露出；现在背景每页都在，
    /// 取景跟着调节窗走就对了，在哪一页都能取景。</para>
    /// </summary>
    public bool IsFramingVisible => IsBgTuningOpen && HasCustomBackground;

    partial void OnIsBgTuningOpenChanged(bool value) => RaiseFramingVisibility();

    /// <summary>门控是算出来的，任何一路输入变了都要重发（换图、换视频、开关窗）。</summary>
    private void RaiseFramingVisibility() => OnPropertyChanged(nameof(IsFramingVisible));

    /// <summary>调节窗贴在主窗口的哪一侧：false=右。右侧屏幕余量不够时视图会翻到左边。</summary>
    [ObservableProperty]
    private bool _bgTuningLeft;

    /// <summary>
    /// 调节窗的位置（屏幕坐标）。<b>null = 用户没拖过</b>，由视图按"贴主窗口一侧"自己算；
    /// 拖过一次之后就固定下来，下次开机还在老地方。
    /// </summary>
    [ObservableProperty]
    private double? _bgTuningX;

    [ObservableProperty]
    private double? _bgTuningY;

    // 视图拖完窗口只管把位置写回这三个属性，落盘统一在这里做 —— 视图不该知道设置文件的存在。
    // PersistSettings 自带防抖，一次拖动连改三个值也只落盘一次。
    partial void OnBgTuningLeftChanged(bool value) => PersistSettings();
    partial void OnBgTuningXChanged(double? value) => PersistSettings();
    partial void OnBgTuningYChanged(double? value) => PersistSettings();

    // ── 取景与调色 ────────────────────────────────────────────────────────
    // 这六个都是"滑块值"（百分比 / 度），不是像素也不是矩阵系数：换算全在
    // Raster/BackgroundFrame.cs 与 Raster/ColorMatrix.cs 里，两端共用一份。
    //
    // 两条变更通知是**分开的**：取景只改变换（零像素工作），调色要重跑色彩内核。
    // 拖动平移如果也触发调色，就是每帧白烧几百万像素 —— 用户的头號红线是帧率。

    /// <summary>横向平移，单位 = 可平移范围的百分比（−100..100）。</summary>
    [ObservableProperty]
    private double _bgPanX;

    /// <summary>纵向平移，同上。</summary>
    [ObservableProperty]
    private double _bgPanY;

    /// <summary>缩放，100 = 今天的居中裁切铺满。</summary>
    [ObservableProperty]
    private double _bgZoom;

    [ObservableProperty]
    private double _bgContrast;

    [ObservableProperty]
    private double _bgSaturation;

    /// <summary>色相旋转，−180..180 度。</summary>
    [ObservableProperty]
    private double _bgHue;

    /// <summary>取景变了：视图重算变换即可，不用碰像素。</summary>
    public event Action? BackgroundFramingChanged;

    /// <summary>调色变了：需要重跑 <c>ImageGrade</c>。</summary>
    public event Action? BackgroundGradeChanged;

    public double BgDarkOpacity => BgBrightness < 0 ? -BgBrightness / 200 : 0;

    public double BgLightOpacity => BgBrightness > 0 ? BgBrightness / 200 : 0;

    partial void OnBgBrightnessChanged(double value)
    {
        // The number box writes straight through, so snap typed values back into range.
        var clamped = Math.Clamp(value, -100, 100);
        if (!clamped.Equals(value))
        {
            BgBrightness = clamped;
            return;
        }

        OnPropertyChanged(nameof(BgDarkOpacity));
        OnPropertyChanged(nameof(BgLightOpacity));
        PersistSettings();
    }

    partial void OnBgBlurChanged(double value)
    {
        var clamped = Math.Clamp(value, 0, 40);
        if (!clamped.Equals(value))
        {
            BgBlur = clamped;
            return;
        }

        PersistSettings();
    }

    partial void OnBgPanXChanged(double value)
    {
        if (ClampBack(value, -100, 100, out var c)) { BgPanX = c; return; }
        RaiseFraming();
    }

    partial void OnBgPanYChanged(double value)
    {
        if (ClampBack(value, -100, 100, out var c)) { BgPanY = c; return; }
        RaiseFraming();
    }

    partial void OnBgZoomChanged(double value)
    {
        // 下限跟着共享层的 MinZoom 走（100% 仍是 cover 铺满，更小则是"图之外露主题底色"）。
        // NaN 的兜底必须是 100 而不是下限：一个坏值不该把背景缩成一小块。
        if (ClampBack(value, BackgroundFrame.MinZoom, BackgroundFrame.MaxZoom, 100, out var c)) { BgZoom = c; return; }
        RaiseFraming();
    }

    partial void OnBgContrastChanged(double value)
    {
        if (ClampBack(value, -100, 100, out var c)) { BgContrast = c; return; }
        RaiseGrade();
    }

    partial void OnBgSaturationChanged(double value)
    {
        if (ClampBack(value, -100, 100, out var c)) { BgSaturation = c; return; }
        RaiseGrade();
    }

    partial void OnBgHueChanged(double value)
    {
        if (ClampBack(value, -180, 180, out var c)) { BgHue = c; return; }
        RaiseGrade();
    }

    private void RaiseFraming()
    {
        BackgroundFramingChanged?.Invoke();
        PersistSettings();
    }

    private void RaiseGrade()
    {
        Regrade();
        BackgroundGradeChanged?.Invoke();
        PersistSettings();
    }

    /// <summary>
    /// 数字框是直写属性的，所以手输的越界值 / 非有限值要夹回去（沿用 <c>BgBrightness</c> 那套写法）。
    /// 返回 true 表示"值被改过，重新赋值后会有第二次回调，这次就到此为止"。
    /// </summary>
    /// <summary>非有限值的兜底：参数域含 0 就回 0，否则回下限。</summary>
    private static bool ClampBack(double value, double min, double max, out double clamped) =>
        ClampBack(value, min, max, min <= 0 && max >= 0 ? 0 : min, out clamped);

    private static bool ClampBack(double value, double min, double max, double nonFinite, out double clamped)
    {
        clamped = double.IsFinite(value) ? Math.Clamp(value, min, max) : nonFinite;
        return !clamped.Equals(value);
    }

    // ==========================================================
    // 自选壁纸：解码一次 + 调色一次，三个绘制点共用
    // ==========================================================

    /// <summary>视图注入的解码器；没注入（离屏探针、单测）就不出自选壁纸，安静回落到生成场景。</summary>
    public IBitmapDecoder? Decoder { get; }

    /// <summary>
    /// 壁纸解码的长边上限。窗口只有 1180×720，缩到 1920 在 150%+ 缩放下仍然足够清晰；
    /// 相比 2560/4K 可显著降低常驻像素缓冲内存与首帧调色耗时（单张 2560 约 16MB，1920 约 9MB）。
    /// </summary>
    public const int BackgroundMaxLongEdge = 1920;

    /// <summary>解码出来的原图（直通 alpha 已在 <c>PixelBuffer.FromBgra</c> 里预乘过）。</summary>
    private PixelBuffer? _bgSource;

    /// <summary>调色输出。可反复就地重写，见 <see cref="Regrade"/> 的单飞说明。</summary>
    private PixelBuffer? _bgOut;

    private PixelBuffer? _bgGraded;
    private CancellationTokenSource? _bgDecode;
    private bool _gradeRunning;
    private bool _gradePending;

    /// <summary>
    /// 自选壁纸最终上屏的像素。主层、侧栏磨砂背板、设置里那张 52×34 缩略图都绑这一个 ⇒
    /// 一张图只解码一次、只调色一次。<b>没调色时它就是原图同一个实例</b>（直通，不复制），
    /// 所以默认参数下像素一字不差。
    /// </summary>
    public PixelBuffer? BgCustomArt => _bgGraded;

    /// <summary>
    /// 最近一次自选壁纸解码的结论。壁纸没出来是"静默回落"的（不能因为一张坏图让启动器崩），
    /// 所以必须留一个能问的地方 —— 调试桥的 <c>state</c> 会把它打出来。
    /// </summary>
    public string BackgroundDecodeState { get; private set; } = "idle";

    private TaskCompletionSource<bool>? _initialBackgroundReady;

    /// <summary>等待启动阶段首次自选壁纸解码与调色完成（带超时保护，永不卡死启动）。</summary>
    public Task WaitForInitialBackgroundAsync(TimeSpan timeout)
    {
        var ready = _initialBackgroundReady?.Task;
        if (ready is null || ready.IsCompleted) return Task.CompletedTask;
        return Task.WhenAny(ready, Task.Delay(timeout));
    }

    /// <summary>换图 / 清图：重新解码。latest-wins，旧请求直接作废。</summary>
    private void RequestBackgroundDecode()
    {
        _bgDecode?.Cancel();
        _gradeRunning = false;
        _gradePending = false;

        var path = CustomBackgroundPath;
        if (path is null)
        {
            BackgroundDecodeState = "cleared";
            _bgSource = null;
            _bgOut = null;
            PublishGraded(null);
            _initialBackgroundReady?.TrySetResult(true);
            return;
        }

        if (Decoder is null)
        {
            BackgroundDecodeState = "no decoder injected";
            _bgSource = null;
            PublishGraded(null);
            _initialBackgroundReady?.TrySetResult(true);
            return;
        }

        _initialBackgroundReady ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var decoder = Decoder;
        var cts = new CancellationTokenSource();
        _bgDecode = cts;

        // 解码放后台线程：磁盘读 + 一张 4K 照片的解码是几十毫秒量级，
        // 不能挡在"刚选完文件"那一下。
        _ = Task.Run(() =>
        {
            PixelBuffer? decoded = null;
            try
            {
                // 缩放放在这里、不交给解码器：两端必须缩同一档、用同一个算法，
                // 否则同一张图在 WPF 与 Avalonia 上就不是同一份像素（见 IBitmapDecoder）。
                decoded = PixelBuffer.Downsample(decoder.Decode(path), BackgroundMaxLongEdge);
                BackgroundDecodeState = $"ok {decoded.Width}x{decoded.Height}";
            }
            catch (Exception ex)
            {
                decoded = null;
                BackgroundDecodeState = $"{ex.GetType().Name}: {ex.Message}";
            }

            if (cts.IsCancellationRequested) return;
            AppDispatcher.Current.Post(() =>
            {
                if (cts.IsCancellationRequested) return;
                _bgSource = decoded;
                _bgOut = null;   // 尺寸可能变了，输出缓冲重建
                if (decoded is null && !IsVideoBackground && BgArt is null)
                {
                    BgArt = DefaultWallpaper.Load(Decoder);
                }
                Regrade();
            });
        }, cts.Token);
    }

    private void Regrade()
    {
        var source = _bgSource;
        if (source is null)
        {
            PublishGraded(null);
            return;
        }

        var matrix = ColorMatrix.Build(BgContrast, BgSaturation, BgHue);
        if (ColorMatrix.IsIdentity(matrix))
        {
            // 没调色 ⇒ 直接发布原图那一个实例，一次拷贝都不做。默认参数下像素一字不差。
            PublishGraded(source);
            return;
        }

        if (_gradeRunning)
        {
            _gradePending = true;   // 单飞 + 补跑：拖动时永远收敛到最新一组值，不会排队积压
            return;
        }

        _gradeRunning = true;
        var output = EnsureOutput(source);

        // 反复就地重写同一个输出缓冲是安全的，因为：
        // ① 视图把 PixelBuffer 转成位图时**必定复制**（WPF 的 BitmapSource.Create、
        //    Avalonia 的 Lock + MemoryCopy），已经上屏的那张不受后续改写影响；
        // ② 只有回到 UI 线程才发 PropertyChanged。
        // ⚠️ 哪天给转换器加了缓存 / 共享位图，这条前提就断了，得改成每次新分配。
        //
        // 一次调色只有几毫秒，不做中途取消：算完发现有了更进一步的请求就不发布、直接补跑。
        _ = Task.Run(() =>
        {
            ImageGrade.Grade(source.Pixels, output.Pixels, matrix);
            AppDispatcher.Current.Post(() =>
            {
                _gradeRunning = false;
                if (_gradePending)
                {
                    _gradePending = false;
                    Regrade();
                    return;
                }

                // 期间换了图的话 _bgSource 已经不是我刚算的那一张，新请求会自己发布。
                if (ReferenceEquals(_bgSource, source)) PublishGraded(_bgOut);
            });
        });
    }

    private PixelBuffer EnsureOutput(PixelBuffer source)
    {
        var output = _bgOut;
        if (output is not null && output.Width == source.Width && output.Height == source.Height)
        {
            return output;
        }

        output = new PixelBuffer(source.Width, source.Height);
        _bgOut = output;
        return output;
    }

    [ObservableProperty]
    private uint _wallpaperDominantRgb = 0x122026u;

    private void PublishGraded(PixelBuffer? art)
    {
        var changed = !ReferenceEquals(_bgGraded, art);
        if (changed)
        {
            _bgGraded = art;
            WallpaperDominantRgb = SampleDominantRgb(art);
            OnPropertyChanged(nameof(BgCustomArt));
        }

        _initialBackgroundReady?.TrySetResult(true);
    }

    private static uint SampleDominantRgb(PixelBuffer? buffer)
    {
        if (buffer is null || buffer.Width <= 0 || buffer.Height <= 0 || buffer.Pixels.Length == 0)
        {
            return 0x122026u;
        }

        double wR = 0, wG = 0, wB = 0, wTotal = 0;
        var stepX = Math.Max(1, buffer.Width / 16);
        var stepY = Math.Max(1, buffer.Height / 16);
        for (var y = 0; y < buffer.Height; y += stepY)
        {
            var rowOffset = y * buffer.Width;
            for (var x = 0; x < buffer.Width; x += stepX)
            {
                var px = buffer.Pixels[rowOffset + x];
                var r8 = (px >> 16) & 0xFF;
                var g8 = (px >> 8) & 0xFF;
                var b8 = px & 0xFF;
                var r = r8 / 255.0;
                var g = g8 / 255.0;
                var b = b8 / 255.0;
                var max = Math.Max(r, Math.Max(g, b));
                var min = Math.Min(r, Math.Min(g, b));
                var sat = max == 0 ? 0 : (max - min) / max;
                var weight = 0.25 + sat * 1.5;
                wR += r8 * weight;
                wG += g8 * weight;
                wB += b8 * weight;
                wTotal += weight;
            }
        }

        if (wTotal <= 0) return 0x122026u;
        var dr = (uint)Math.Clamp((int)Math.Round(wR / wTotal), 0, 255);
        var dg = (uint)Math.Clamp((int)Math.Round(wG / wTotal), 0, 255);
        var db = (uint)Math.Clamp((int)Math.Round(wB / wTotal), 0, 255);
        return (dr << 16) | (dg << 8) | db;
    }

    [RelayCommand]
    private void SetBackground(string path)
    {
        if (!IsReadableImage(path))
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("bg.unreadableImage"));
            return;
        }

        CustomBackgroundPath = Path.GetFullPath(path);

        // 切回首页预览取景，再打开调节窗。
        CurrentPage = "home";
        IsBgTuningOpen = true;
    }

    /// <summary>
    /// Check readability here; image decoding belongs to the asynchronous decoder.
    /// </summary>
    private static bool IsReadableImage(string path)
    {
        try
        {
            // Full decoding already runs on the background worker.
            using var stream = File.OpenRead(path);
            return stream.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 视频壁纸的候选扩展名。这里只做粗筛，真正的判据是"能不能播"——
    /// 播不了由视图侧的 <c>MediaFailed</c> 兜底报错。
    /// </summary>
    private static readonly string[] VideoExtensions =
        [".mp4", ".webm", ".avi", ".mkv", ".mov", ".m4v", ".wmv", ".mpg", ".mpeg"];

    [RelayCommand]
    private void SetVideoBackground(string path)
    {
        if (!IsPlayableVideo(path))
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("bg.invalidVideo"));
            return;
        }

        VideoBackgroundPath = Path.GetFullPath(path);

        CurrentPage = "home";
        IsBgTuningOpen = true;
    }

    private static bool IsPlayableVideo(string path)
    {
        try
        {
            return File.Exists(path)
                   && VideoExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 把 Wallpaper Engine 当前选中的壁纸搬过来。
    ///
    /// <para><b>只搬视频壁纸。</b>场景 / 网页 / 应用三类要靠 WE 自己的引擎渲染（场景是实时 3D 管线、
    /// 网页是内嵌浏览器），我们渲染不了；也刻意<b>不做</b>「拿 preview.jpg 当静态背景」的兜底 ——
    /// 那等于把用户的动态壁纸悄悄换成一张截图，比什么都不做更糟。这几类一律只报类型、不动背景。</para>
    /// </summary>
    [RelayCommand]
    private void SyncWallpaperEngine()
    {
        var current = WallpaperEngineLocator.GetCurrent(refresh: true);
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        if (current is null)
        {
            ShowBanner(l.Get("we.notFound"));
            return;
        }

        var title = string.IsNullOrWhiteSpace(current.Title) ? l.Get("we.defaultTitle") : current.Title!;

        if (current.Kind != WallpaperEngineKind.Video)
        {
            ShowBanner(string.Format(l.Get("we.unsupportedKind"), title, DescribeKind(current.Kind)));
            return;
        }

        if (current.VideoPath is null)
        {
            ShowBanner(string.Format(l.Get("we.missingVideo"), title));
            return;
        }

        SetVideoBackground(current.VideoPath);
        ShowBanner(string.Format(l.Get("we.synced"), title));
    }

    private static string DescribeKind(WallpaperEngineKind kind) => NegiCraftLauncher.Core.Localization.Loc.Current.Get(kind switch
    {
        WallpaperEngineKind.Scene => "we.kind.scene",
        WallpaperEngineKind.Web => "we.kind.web",
        WallpaperEngineKind.Application => "we.kind.app",
        _ => "we.kind.unknown",
    });

    [RelayCommand]
    private void OpenBgTuning()
    {
        CurrentPage = "home";
        IsBgTuningOpen = true;
    }

    [RelayCommand]
    private void CloseBgTuning() => IsBgTuningOpen = false;

    [RelayCommand]
    private void ResetBackgroundTuning()
    {
        // 只把"调过的东西"归零，**不动用户选的那张背景** —— 调节窗里的这颗按钮是"我调坏了，
        // 回到没调过的样子"，不是"换回默认壁纸"。后者在设置页的「背景」那一行，是另一回事。
        BgBlur = 0;
        BgBrightness = 0;
        BgPanX = 0;
        BgPanY = 0;
        BgZoom = 100;
        BgContrast = 0;
        BgSaturation = 0;
        BgHue = 0;
    }

    [RelayCommand]
    private void ResetBackground()
    {
        BgArt = DefaultWallpaper.Load(Decoder);
        VideoBackgroundPath = null;
        // 复位到"静音"就是音量 0；顺手把"上一次非 0"记回 100，免得点喇叭又回到某个陈年刻度。
        _lastAudibleVolume = 100;
        VideoBackgroundVolume = 0;
        CustomBackgroundPath = null;
        BgBlur = 0;
        BgBrightness = 0;
        BgPanX = 0;
        BgPanY = 0;
        BgZoom = 100;
        BgContrast = 0;
        BgSaturation = 0;
        BgHue = 0;
        IsBgTuningOpen = false;
    }

    // ==========================================================
    // 首页 3D 模型（皮肤小人）
    // ==========================================================

    /// <summary>
    /// 主页那块 3D 皮肤模型是否出现，<b>默认开</b>。
    ///
    /// <para>关掉时把拖过的位置一起清掉：一个看不见的东西没有"停在哪儿"可言，重新打开就该站在
    /// 设计锚点上。读设置那一次例外 —— 那一刻 <see cref="HomeSkinModelX" /> 还没轮到赋值，
    /// 清了就把用户拖出来的位置抹在启动路上。</para>
    /// </summary>
    [ObservableProperty]
    private bool _homeSkinModelVisible = true;

    [ObservableProperty]
    private bool _experimentalMultiplayerEnabled;

    partial void OnExperimentalMultiplayerEnabledChanged(bool value)
    {
        if (!value && !_applyingSettings)
        {
            if (CurrentPage == "multiplayer") CurrentPage = "home";
            Multiplayer.StopService();
        }

        PersistSettings();
    }

    partial void OnHomeSkinModelVisibleChanged(bool value)
    {
        if (!value && !_applyingSettings)
        {
            HomeSkinModelX = null;
            HomeSkinModelY = null;
        }

        PersistSettings();
        OnPropertyChanged(nameof(ShowHomeSkinModel));
    }

    /// <summary>
    /// 模型在首页可用区里的位置，<b>单位是宽高的比例</b>（0..1）。视图只管把拖完的比例写回来，
    /// 落盘统一在这里（和 <see cref="BgTuningX" /> 同一套路）。
    /// </summary>
    [ObservableProperty]
    private double? _homeSkinModelX;

    [ObservableProperty]
    private double? _homeSkinModelY;

    partial void OnHomeSkinModelXChanged(double? value)
    {
        PersistSettings();
        OnPropertyChanged(nameof(HasHomeSkinModelPosition));
    }

    partial void OnHomeSkinModelYChanged(double? value)
    {
        PersistSettings();
        OnPropertyChanged(nameof(HasHomeSkinModelPosition));
    }

    /// <summary>「复位位置」这颗按钮只在拖过之后才有得按。</summary>
    public bool HasHomeSkinModelPosition => HomeSkinModelX is not null || HomeSkinModelY is not null;

    /// <summary>首页那层 Canvas 的可见性：没账号就没人可画，开关关掉就整块不出现。</summary>
    public bool ShowHomeSkinModel => HasAccount && HomeSkinModelVisible;

    [RelayCommand]
    private void ResetHomeSkinModelPosition()
    {
        if (HomeSkinModelX is null && HomeSkinModelY is null) return;

        HomeSkinModelX = null;
        HomeSkinModelY = null;
    }

    // ==========================================================
    // Accounts
    // ==========================================================

    [ObservableProperty]
    private PixelBuffer? _avatarBitmap;

    public ObservableCollection<AccountModel> Accounts { get; } = new();

    public bool HasAccounts => Accounts.Count > 0;

    [ObservableProperty]
    private AccountModel? _currentAccount;

    /// <summary>Drives the home 3D preview: with no account there is nobody to render.</summary>
    public bool HasAccount => CurrentAccount is not null;

    [ObservableProperty]
    private bool _isAccPopOpen;

    /// <summary>
    /// 悬停侧栏底部头像弹出的账户信息卡。与 <see cref="IsAccPopOpen"/>（点出来的账户列表）
    /// 互斥：列表开着时不显示这张卡，反过来点头像开列表时这张卡也让位。
    /// 开合由 view 侧的悬停轮询驱动，这里只存状态。
    /// </summary>
    [ObservableProperty]
    private bool _isAccountInfoOpen;

    /// <summary>信息卡上的账户名。没有账户时说清楚是"未登录"，别留一片空白。</summary>
    public string AccountInfoName => CurrentAccount?.Name ?? NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.notLoggedIn");

    /// <summary>信息卡上的登录方式；一个账户都没有时，这行改成引导去添加。</summary>
    public string AccountInfoType => CurrentAccount?.Type ?? NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.typeEmpty");

    public string AccountInfoTypeShort => CurrentAccount?.TypeShort ?? NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.notLoggedIn");

    public string AccountInfoHint => NegiCraftLauncher.Core.Localization.Loc.Current.Get(CurrentAccount is null ? "acc.hint.empty" : "acc.hint.manage");

    public bool HasCurrentAccount => CurrentAccount is not null;

    // ---- 添加离线账户弹窗（缓存优先 + 防抖节流预览皮肤头像） ----
    private const int OfflinePreviewDebounceMs = 260;
    private const int OfflinePreviewThrottleMs = 350;
    private static readonly TimeSpan OfflineMissCacheTtl = TimeSpan.FromMinutes(2);

    private CancellationTokenSource? _offlinePreviewCts;
    private int _offlinePreviewSeq;
    private string? _lastFetchedOfflineName;
    private bool _offlineFetchStarted;
    private long _lastOfflineOnlineFetchTick;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _offlineMissCache =
        new(StringComparer.OrdinalIgnoreCase);

    [ObservableProperty]
    private bool _isOfflineAccountDialogOpen;

    [ObservableProperty]
    private string _offlineAccountInput = "";

    [ObservableProperty]
    private PixelBuffer? _offlineAvatarBitmap;

    public string OfflineTrimmedName => OfflineAccountInput.Trim();

    public int OfflineInputLength => OfflineTrimmedName.Length;

    public string OfflineInputLengthText => $"{OfflineInputLength}/16";

    public bool IsOfflineInputEmpty => OfflineTrimmedName.Length == 0;

    public bool IsOfflineInputValid => OfflineAccountFactory.IsValidPlayerName(OfflineTrimmedName);

    public bool IsOfflineInputInvalid => !IsOfflineInputEmpty && !IsOfflineInputValid;

    public bool IsOfflineDuplicateName =>
        IsOfflineInputValid &&
        Accounts.Any(a => !a.IsMicrosoft &&
                          string.Equals(a.Name, OfflineTrimmedName, StringComparison.OrdinalIgnoreCase));

    public string OfflineConfirmButtonText =>
        NegiCraftLauncher.Core.Localization.Loc.Current.Get(IsOfflineDuplicateName ? "acc.offline.confirmSwitch" : "acc.offline.confirmAdd");

    public bool HasOfflineInlineHint => IsOfflineInputInvalid || IsOfflineDuplicateName;

    public string OfflineInlineHintText =>
        IsOfflineInputInvalid
            ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.offline.invalid")
            : IsOfflineDuplicateName
                ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.offline.duplicate")
                : "";

    partial void OnIsOfflineAccountDialogOpenChanged(bool value)
    {
        if (!value)
        {
            CancelOfflinePreview();
        }
    }

    partial void OnOfflineAccountInputChanged(string value)
    {
        NotifyOfflinePreviewMetadata();
        ScheduleOfflinePreview(immediate: false);
    }

    private void NotifyOfflinePreviewMetadata()
    {
        OnPropertyChanged(nameof(OfflineTrimmedName));
        OnPropertyChanged(nameof(OfflineInputLength));
        OnPropertyChanged(nameof(OfflineInputLengthText));
        OnPropertyChanged(nameof(IsOfflineInputEmpty));
        OnPropertyChanged(nameof(IsOfflineInputValid));
        OnPropertyChanged(nameof(IsOfflineInputInvalid));
        OnPropertyChanged(nameof(IsOfflineDuplicateName));
        OnPropertyChanged(nameof(OfflineConfirmButtonText));
        OnPropertyChanged(nameof(HasOfflineInlineHint));
        OnPropertyChanged(nameof(OfflineInlineHintText));
    }

    private void CancelOfflinePreview()
    {
        _offlinePreviewSeq++;
        _offlineFetchStarted = false;
        var cts = Interlocked.Exchange(ref _offlinePreviewCts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    private void ScheduleOfflinePreview(bool immediate)
    {
        var name = OfflineTrimmedName;
        if (string.Equals(_lastFetchedOfflineName, name, StringComparison.OrdinalIgnoreCase) &&
            OfflineAccountFactory.IsValidPlayerName(name))
        {
            return;
        }

        CancelOfflinePreview();

        if (!OfflineAccountFactory.IsValidPlayerName(name))
        {
            _lastFetchedOfflineName = null;
            OfflineAvatarBitmap = NoAccountAvatar;
            return;
        }

        // 1. 内存缓存瞬时命中（零等待、零 IO、零网络）
        if (SkinRepository.TryGetCached(name) is { } cached)
        {
            var cachedPixels = SkinTexture.Decode(cached.Bytes)?.ToRenderPixels()
                               ?? DefaultSkins.Pixels(cached.IsSlim);
            OfflineAvatarBitmap = AvatarComposer.Create(cachedPixels);
            _lastFetchedOfflineName = name;
            return;
        }

        var cts = new CancellationTokenSource();
        _offlinePreviewCts = cts;
        var seq = _offlinePreviewSeq;
        _lastFetchedOfflineName = null;
        _ = FetchOfflinePreviewAsync(name, seq, immediate, cts);
    }

    /// <summary>输入框失焦时立即结束防抖并拉取该名称的皮肤头像。</summary>
    public void FetchOfflinePreviewNow()
    {
        if (!IsOfflineAccountDialogOpen || !IsOfflineInputValid) return;
        if (string.Equals(_lastFetchedOfflineName, OfflineTrimmedName, StringComparison.OrdinalIgnoreCase)) return;
        if (_offlineFetchStarted) return;
        ScheduleOfflinePreview(immediate: true);
    }

    private async Task FetchOfflinePreviewAsync(
        string name,
        int seq,
        bool immediate,
        CancellationTokenSource cts)
    {
        var ct = cts.Token;
        try
        {
            // 2. 先查本地缓存（磁盘缓存 / 内置皮肤），命中即刻上屏，无需等待防抖或节流。
            var local = await SkinRepository.TryGetLocalAsync(name, ct);
            if (seq != _offlinePreviewSeq || ct.IsCancellationRequested) return;

            if (local is not null)
            {
                var localPixels = SkinTexture.Decode(local.Data.Bytes)?.ToRenderPixels()
                                  ?? DefaultSkins.Pixels(local.Data.IsSlim);
                var localAvatar = AvatarComposer.Create(localPixels);
                await AppDispatcher.Current.InvokeAsync(() =>
                {
                    if (seq != _offlinePreviewSeq || ct.IsCancellationRequested) return;
                    _lastFetchedOfflineName = name;
                    _offlineFetchStarted = false;
                    OfflineAvatarBitmap = localAvatar;
                });
                return;
            }

            // 3. 短时负缓存：近期已确认拉不到的名字不再重复请求网络
            if (_offlineMissCache.TryGetValue(name, out var missUntil) && missUntil > DateTime.UtcNow)
            {
                var missAvatar = SkinRepository.IsSlimForPlayerName(name) ? NoAccountAvatar : DefaultAvatar;
                await AppDispatcher.Current.InvokeAsync(() =>
                {
                    if (seq != _offlinePreviewSeq || ct.IsCancellationRequested) return;
                    _lastFetchedOfflineName = name;
                    _offlineFetchStarted = false;
                    OfflineAvatarBitmap = missAvatar;
                });
                return;
            }

            // 4. 在线拉取前执行防抖 + 节流，防止连续输入频繁打外部接口
            if (!immediate)
            {
                await Task.Delay(OfflinePreviewDebounceMs, ct);
            }

            var lastTick = Interlocked.Read(ref _lastOfflineOnlineFetchTick);
            if (lastTick > 0)
            {
                var elapsedMs = Environment.TickCount64 - lastTick;
                var waitMs = OfflinePreviewThrottleMs - elapsedMs;
                if (waitMs > 0)
                {
                    await Task.Delay((int)waitMs, ct);
                }
            }

            if (seq != _offlinePreviewSeq || ct.IsCancellationRequested) return;
            _offlineFetchStarted = true;
            Interlocked.Exchange(ref _lastOfflineOnlineFetchTick, Environment.TickCount64);

            var result = await SkinRepository.GetOrFetchWithSourceAsync(name, forceRefresh: false, ct);
            if (seq != _offlinePreviewSeq || ct.IsCancellationRequested) return;

            PixelBuffer avatar;
            if (result is not null)
            {
                _offlineMissCache.TryRemove(name, out _);
                var pixels = SkinTexture.Decode(result.Data.Bytes)?.ToRenderPixels()
                             ?? DefaultSkins.Pixels(result.Data.IsSlim);
                avatar = AvatarComposer.Create(pixels);
            }
            else
            {
                _offlineMissCache[name] = DateTime.UtcNow.Add(OfflineMissCacheTtl);
                var isSlim = SkinRepository.IsSlimForPlayerName(name);
                avatar = isSlim ? NoAccountAvatar : DefaultAvatar;
            }

            await AppDispatcher.Current.InvokeAsync(() =>
            {
                if (seq != _offlinePreviewSeq || ct.IsCancellationRequested) return;
                _lastFetchedOfflineName = name;
                _offlineFetchStarted = false;
                OfflineAvatarBitmap = avatar;
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 输入继续变化或弹窗关闭，静默忽略。
        }
        catch
        {
            await AppDispatcher.Current.InvokeAsync(() =>
            {
                if (seq != _offlinePreviewSeq || ct.IsCancellationRequested) return;
                var isSlim = SkinRepository.IsSlimForPlayerName(name);
                _lastFetchedOfflineName = name;
                _offlineFetchStarted = false;
                OfflineAvatarBitmap = isSlim ? NoAccountAvatar : DefaultAvatar;
            });
        }
        finally
        {
            Interlocked.CompareExchange(ref _offlinePreviewCts, null, cts);
            cts.Dispose();
        }
    }

    partial void OnCurrentAccountChanged(AccountModel? value)
    {
        foreach (var a in Accounts) a.IsCurrent = ReferenceEquals(a, value);
        AvatarBitmap = value?.AvatarBitmap ?? NoAccountAvatar;
        OnPropertyChanged(nameof(HasAccount));
        OnPropertyChanged(nameof(HasCurrentAccount));
        OnPropertyChanged(nameof(ShowHomeSkinModel));
        OnPropertyChanged(nameof(EffectivePetName));
        OnPropertyChanged(nameof(AccountInfoName));
        OnPropertyChanged(nameof(AccountInfoType));
        OnPropertyChanged(nameof(AccountInfoTypeShort));
        OnPropertyChanged(nameof(AccountInfoHint));
    }

    [RelayCommand]
    private void ToggleAccPop()
    {
        IsAccPopOpen = !IsAccPopOpen;
        // 悬停信息卡和点出来的列表不同时在场：头像正悬着的时候点头，这张卡先让位。
        IsAccountInfoOpen = false;
        IsInstPopOpen = false;
    }

    [RelayCommand]
    private void SelectAccount(AccountModel account)
    {
        CurrentAccount = account;
        _launcher.Accounts.SetCurrent(account.Source);
        IsAccPopOpen = false;
    }

    [RelayCommand]
    private void AddOfflineAccount()
    {
        IsAccPopOpen = false;
        IsAccountInfoOpen = false;
        CancelOfflinePreview();
        _lastFetchedOfflineName = null;
        OfflineAccountInput = "";
        OfflineAvatarBitmap = NoAccountAvatar;
        NotifyOfflinePreviewMetadata();
        IsOfflineAccountDialogOpen = true;
    }

    [RelayCommand]
    private void ConfirmOfflineAccount()
    {
        if (!IsOfflineInputValid) return;
        var name = OfflineTrimmedName;
        CancelOfflinePreview();
        IsOfflineAccountDialogOpen = false;
        _launcher.Accounts.AddOffline(name);
        RefreshAccounts();
    }

    [RelayCommand]
    private void CancelOfflineAccount()
    {
        CancelOfflinePreview();
        IsOfflineAccountDialogOpen = false;
    }

    [RelayCommand]
    private void OpenOfficialBuyPage() =>
        OpenResDetailLink("https://www.minecraft.net/get-minecraft");

    // ---- 添加微软账户弹窗（标准 OAuth 2.0 设备码流程，Client ID 由用户自行配置） ----
    private CancellationTokenSource? _msLoginCts;
    private SemaphoreSlim? _msPollSignal;
    private int _msLoginSeq;

    [ObservableProperty]
    private bool _isMicrosoftLoginDialogOpen;

    [ObservableProperty]
    private bool _isMsLoginBusy;

    [ObservableProperty]
    private bool _hasMsDeviceCode;

    [ObservableProperty]
    private string _msUserCode = "";

    [ObservableProperty]
    private string _msVerificationUri = "";

    [ObservableProperty]
    private string _msStatusText = "";

    [ObservableProperty]
    private string _msErrorText = "";

    [ObservableProperty]
    private string _msCountdownText = "";

    public bool HasMsStatusText => !string.IsNullOrWhiteSpace(MsStatusText);
    public bool HasMsErrorText => !string.IsNullOrWhiteSpace(MsErrorText);
    public bool HasMsCountdownText => !string.IsNullOrWhiteSpace(MsCountdownText);
    public bool CanRetryMsLogin => !IsMsLoginBusy && HasMsErrorText;

    partial void OnIsMicrosoftLoginDialogOpenChanged(bool value)
    {
        if (!value)
        {
            CancelMicrosoftLoginFlow();
        }
    }

    partial void OnIsMsLoginBusyChanged(bool value) =>
        OnPropertyChanged(nameof(CanRetryMsLogin));

    partial void OnMsStatusTextChanged(string value) =>
        OnPropertyChanged(nameof(HasMsStatusText));

    partial void OnMsErrorTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasMsErrorText));
        OnPropertyChanged(nameof(CanRetryMsLogin));
    }

    partial void OnMsCountdownTextChanged(string value) =>
        OnPropertyChanged(nameof(HasMsCountdownText));

    private void CancelMicrosoftLoginFlow()
    {
        _msLoginSeq++;
        var cts = Interlocked.Exchange(ref _msLoginCts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }
        // 不在此处 Dispose：后台异步流程可能仍在等待，交给 StartMicrosoftLoginAsync 的 finally 释放。
        _msPollSignal = null;
        IsMsLoginBusy = false;
    }

    /// <summary>用户切回启动器窗口时立即唤醒一次设备码轮询，避免多等一个轮询周期。</summary>
    public void NotifyMicrosoftLoginWindowActivated()
    {
        if (!IsMicrosoftLoginDialogOpen || !IsMsLoginBusy || !HasMsDeviceCode) return;
        if (_msPollSignal is { CurrentCount: 0 } signal)
        {
            try { signal.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private void ResetMicrosoftLoginState()
    {
        HasMsDeviceCode = false;
        MsUserCode = "";
        MsVerificationUri = "";
        MsStatusText = "";
        MsErrorText = "";
        MsCountdownText = "";
    }

    [RelayCommand]
    private async Task AddMicrosoftAccountAsync()
    {
        IsAccPopOpen = false;
        IsAccountInfoOpen = false;
        CancelMicrosoftLoginFlow();
        ResetMicrosoftLoginState();
        IsMicrosoftLoginDialogOpen = true;
        await StartMicrosoftLoginAsync();
    }

    [RelayCommand]
    private void CancelMicrosoftLogin()
    {
        CancelMicrosoftLoginFlow();
        IsMicrosoftLoginDialogOpen = false;
    }

    [RelayCommand]
    private void CopyMicrosoftCode()
    {
        if (string.IsNullOrWhiteSpace(MsUserCode)) return;
        CopyTextRequested?.Invoke(MsUserCode);
        ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.copied"));
    }

    [RelayCommand]
    private void OpenMicrosoftVerificationUrl()
    {
        if (!string.IsNullOrWhiteSpace(MsUserCode))
        {
            CopyTextRequested?.Invoke(MsUserCode);
            MsStatusText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.copiedHint");
        }
        OpenResDetailLink(MsVerificationUri);
    }

    [RelayCommand]
    private async Task StartMicrosoftLoginAsync()
    {
        if (IsMsLoginBusy) return;

        var clientId = MicrosoftAuthConfig.ResolveClientId();
        if (string.IsNullOrEmpty(clientId))
        {
#if DEBUG
            MsErrorText = string.Format(
                NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.err.noClientIdDebug"),
                MicrosoftAuthConfig.EnvVarName);
#else
            MsErrorText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.err.noClientIdRelease");
#endif
            return;
        }

        if (!MicrosoftAuthConfig.IsLikelyValidClientId(clientId))
        {
            MsErrorText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.err.invalidClientId");
            return;
        }

        CancelMicrosoftLoginFlow();
        ResetMicrosoftLoginState();

        var cts = new CancellationTokenSource();
        using var pollSignal = new SemaphoreSlim(0, 1);
        _msLoginCts = cts;
        _msPollSignal = pollSignal;
        var seq = _msLoginSeq;
        IsMsLoginBusy = true;
        MsStatusText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.fetching");

        CancellationTokenSource? countdownCts = null;
        try
        {
            var client = new MicrosoftAuthClient();
            var deviceCode = await client.RequestDeviceCodeAsync(clientId, cts.Token);
            if (seq != _msLoginSeq || cts.IsCancellationRequested) return;

            MsUserCode = deviceCode.UserCode;
            MsVerificationUri = deviceCode.VerificationUri;
            HasMsDeviceCode = true;
            MsStatusText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.openAndEnter");

            countdownCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Max(30, deviceCode.ExpiresInSeconds));
            _ = UpdateMicrosoftCountdownAsync(deadline, seq, countdownCts.Token);

            var statusProgress = new Progress<string>(msg =>
            {
                if (seq == _msLoginSeq && !cts.IsCancellationRequested)
                {
                    MsStatusText = msg;
                }
            });

            var oauth = await client.PollDeviceCodeTokenAsync(clientId, deviceCode, statusProgress, cts.Token, pollSignal);
            countdownCts.Cancel();
            MsCountdownText = "";

            if (seq != _msLoginSeq || cts.IsCancellationRequested) return;

            HasMsDeviceCode = false;
            MsStatusText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.completing");

            var account = await client.CompleteLoginFromOAuthAsync(clientId, oauth, statusProgress, cts.Token);
            if (seq != _msLoginSeq || cts.IsCancellationRequested) return;

            _launcher.Accounts.Add(account);
            IsMicrosoftLoginDialogOpen = false;
            RefreshAccounts();
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.loggedIn"), account.Name));
        }
        catch (MicrosoftAuthException ex) when (ex.Kind == MicrosoftAuthErrorKind.Cancelled)
        {
            // 用户主动取消或关闭弹窗，静默结束。
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // 用户主动取消或关闭弹窗，静默结束。
        }
        catch (MicrosoftAuthException ex)
        {
            if (seq != _msLoginSeq) return;
            HasMsDeviceCode = false;
            MsStatusText = "";
            MsCountdownText = "";
            MsErrorText = ex.Message;
        }
        catch (Exception ex)
        {
            if (seq != _msLoginSeq) return;
            HasMsDeviceCode = false;
            MsStatusText = "";
            MsCountdownText = "";
            MsErrorText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.failed"), ex.Message);
        }
        finally
        {
            countdownCts?.Cancel();
            countdownCts?.Dispose();
            Interlocked.CompareExchange(ref _msLoginCts, null, cts);
            cts.Dispose();
            if (seq == _msLoginSeq)
            {
                IsMsLoginBusy = false;
                _msPollSignal = null;
            }
        }
    }

    private async Task UpdateMicrosoftCountdownAsync(
        DateTimeOffset deadline,
        int seq,
        CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && seq == _msLoginSeq)
            {
                var remaining = deadline - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    await AppDispatcher.Current.InvokeAsync(() =>
                    {
                        if (seq == _msLoginSeq) MsCountdownText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.expiring");
                    });
                    return;
                }

                var text = string.Format(
                    NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.ms.remaining"),
                    $"{(int)remaining.TotalMinutes:D2}",
                    $"{remaining.Seconds:D2}");
                await AppDispatcher.Current.InvokeAsync(() =>
                {
                    if (seq == _msLoginSeq) MsCountdownText = text;
                });
                await Task.Delay(1000, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // 授权完成或取消。
        }
    }

    [RelayCommand]
    private async Task RemoveAccountAsync(AccountModel account)
    {
        IsAccPopOpen = false;

        var ok = await ShowDialogAsync(
            NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.remove.title"),
            string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.remove.message"), account.Name, account.Type),
            null, null,
            NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.common.delete"),
            isDanger: true);
        if (ok is null) return;

        _launcher.Accounts.Remove(account.Source);
        RefreshAccounts();
    }

    private void RefreshAccounts()
    {
        var currentId = _launcher.Accounts.Current?.Id;

        Accounts.Clear();
        foreach (var account in _launcher.Accounts.Accounts)
        {
            var isSlim = SkinRepository.IsSlimForPlayerName(account.Name);
            var initialAvatar = isSlim ? NoAccountAvatar : DefaultAvatar;
            var model = new AccountModel(account) { AvatarBitmap = initialAvatar };
            Accounts.Add(model);
            _ = LoadAvatarAsync(model);
        }

        CurrentAccount = Accounts.FirstOrDefault(a => a.Id == currentId) ?? Accounts.FirstOrDefault();
        AvatarBitmap = CurrentAccount?.AvatarBitmap ?? NoAccountAvatar;
        OnPropertyChanged(nameof(HasAccounts));
    }

    private static PixelBuffer DefaultAvatar { get; } = AvatarComposer.Create(DefaultSkins.Pixels(slim: false));

    /// <summary>Shown in the sidebar while there is no account at all, or as the initial Alex placeholder.</summary>
    private static PixelBuffer NoAccountAvatar { get; } = AvatarComposer.Create(DefaultSkins.Pixels(slim: true));

    private async Task LoadAvatarAsync(AccountModel model)
    {
        var skinData = await SkinRepository.GetOrFetchFromUrlAsync(
            model.Name,
            model.Source.SkinUrl,
            model.Source.IsSlimSkin);

        var pixels = skinData is not null
            ? SkinTexture.Decode(skinData.Bytes)?.ToRenderPixels()
            : null;

        pixels ??= DefaultSkins.Pixels(skinData?.IsSlim ?? SkinRepository.IsSlimForPlayerName(model.Name));

        var avatar = AvatarComposer.Create(pixels);
        await AppDispatcher.Current.InvokeAsync(() =>
        {
            model.AvatarBitmap = avatar;
            if (ReferenceEquals(model, CurrentAccount))
            {
                AvatarBitmap = avatar;
            }
        });
    }

    // ==========================================================
    // Instances
    // ==========================================================

    /// <summary>Every instance, shown in the dock popover.</summary>
    public ObservableCollection<InstanceModel> Instances { get; } = new();

    /// <summary>The instances page grid, narrowed by the search box.</summary>
    [ObservableProperty]
    private ObservableCollection<InstanceModel> _visibleInstances = new();

    [ObservableProperty]
    private ObservableCollection<InstanceGridRow> _visibleInstanceGridRows = new();

    [ObservableProperty]
    private ObservableCollection<InstanceListEntry> _visibleInstanceListEntries = new();

    [ObservableProperty]
    private InstanceModel? _currentInstance;

    [ObservableProperty]
    private bool _isInstPopOpen;

    [ObservableProperty]
    private string _instPopSearch = "";

    public BatchObservableCollection<InstanceModel> FilteredPopInstances { get; } = new();

    public bool HasFilteredPopInstances => FilteredPopInstances.Count > 0;

    private bool _instPopCollectionHooked;

    partial void OnInstPopSearchChanged(string value) => ApplyInstPopFilter();

    private void EnsureInstPopFilterHooked()
    {
        if (_instPopCollectionHooked) return;
        _instPopCollectionHooked = true;
        Instances.CollectionChanged += (_, _) =>
        {
            if (IsInstPopOpen) ApplyInstPopFilter();
        };
    }

    private void ApplyInstPopFilter()
    {
        var q = InstPopSearch?.Trim() ?? "";
        IEnumerable<InstanceModel> matches = Instances;
        if (q.Length > 0)
        {
            matches = matches.Where(i =>
                i.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.MetaText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.Source.Id.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        FilteredPopInstances.ReplaceAll(matches);
        OnPropertyChanged(nameof(HasFilteredPopInstances));
    }

    [ObservableProperty]
    private string _instanceSearch = "";

    /// <summary>加载器筛选，「全部」= 不筛。</summary>
    [ObservableProperty]
    private string _instanceLoader = LoaderOptionModel.AllName;

    /// <summary>排序：最近游玩（默认，没启动过的沉底）或名称。</summary>
    [ObservableProperty]
    private string _instanceSort = "最近游玩";

    [ObservableProperty]
    private string _instanceVersion = VersionOptionModel.AllName;

    /// <summary>
    /// 视图按页宽算出来的列数 —— UniformGrid 吃它才能既自适应拉伸又保证同一行的卡片等高。
    /// 这是个布局量，不是设置，不落盘。
    /// </summary>
    [ObservableProperty]
    private int _instanceColumns = 3;

    partial void OnInstanceColumnsChanged(int value) => RebuildVisibleInstanceGridRows();

    public bool HasInstances => Instances.Count > 0;

    /// <summary>筛选下拉的选项：「全部」+ 实例里真出现过的加载器（去重、按名字排）。</summary>
    public ObservableCollection<LoaderOptionModel> LoaderChoices { get; } = new();

    /// <summary>游戏版本筛选下拉的选项：「全部版本」+ 实例里出现过的版本（倒序）。</summary>
    public ObservableCollection<VersionOptionModel> VersionChoices { get; } = new();

    /// <summary>有没有条件在筛（决定空状态说哪句话）。</summary>
    public bool HasInstanceFilter =>
        InstanceSearch.Trim().Length > 0 ||
        InstanceLoader != LoaderOptionModel.AllName ||
        InstanceVersion != VersionOptionModel.AllName;

    /// <summary>有实例，但被搜索/筛选筛到一条不剩 —— 空状态要换一套话术。</summary>
    public bool HasNoInstanceMatches => HasInstances && VisibleInstances.Count == 0;

    /// <summary>筛空了的一句话提示：跟着筛法走，只点了筛选时给出准确提示。</summary>
    public string InstanceEmptyHint
    {
        get
        {
            var hasQuery = InstanceSearch.Trim().Length > 0;
            var hasLoader = InstanceLoader != LoaderOptionModel.AllName;
            var hasVersion = InstanceVersion != VersionOptionModel.AllName;
            if (hasQuery && (hasLoader || hasVersion)) return NegiCraftLauncher.Core.Localization.Loc.Current.Get("instances.empty.hint.queryAndFilter");
            if (hasQuery) return NegiCraftLauncher.Core.Localization.Loc.Current.Get("instances.empty.hint.query");
            if (hasVersion && hasLoader) return NegiCraftLauncher.Core.Localization.Loc.Current.Get("instances.empty.hint.versionAndLoader");
            if (hasVersion) return NegiCraftLauncher.Core.Localization.Loc.Current.Get("instances.empty.hint.version");
            return NegiCraftLauncher.Core.Localization.Loc.Current.Get("instances.empty.hint.loader");
        }
    }

    /// <summary>一键清掉搜索词、版本筛选和加载器筛选。空态里光出主意不给出口，等于没说。</summary>
    [RelayCommand]
    private void ClearInstanceFilters()
    {
        InstanceLoader = LoaderOptionModel.AllName;
        InstanceVersion = VersionOptionModel.AllName;
        InstanceSearch = "";
        MarkLoaderSelected();
        MarkVersionSelected();
    }

    /// <summary>实例页工具条那颗刷新：外部装的版本不用等游戏退出或切目录才出现。</summary>
    [RelayCommand]
    private void RefreshInstancesList() => RefreshInstances();

    /// <summary>加载器筛选的下拉。选项来自 <see cref="LoaderChoices" />，所以列表比"所有存在的加载器"短得多。</summary>
    [ObservableProperty]
    private bool _isLoaderPopOpen;

    [ObservableProperty]
    private bool _isVersionPopOpen;

    [ObservableProperty]
    private bool _isInstSortPopOpen;

    /// <summary>按钮前缀已有「加载器:」「版本:」，值文本直接显示「全部」或具体选项。</summary>
    public string InstanceLoaderLabel => InstanceLoader == LoaderOptionModel.AllName
        ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("common.all")
        : InstanceLoader;

    public string InstanceVersionLabel => InstanceVersion == VersionOptionModel.AllName
        ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("common.all")
        : InstanceVersion;

    public string InstanceSortLabel => InstanceSort switch
    {
        "名称" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("instances.sort.name"),
        "安装时间" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("instances.sort.created"),
        _ => NegiCraftLauncher.Core.Localization.Loc.Current.Get("instances.sort.recent"),
    };

    [RelayCommand]
    private void ToggleLoaderPop()
    {
        IsLoaderPopOpen = !IsLoaderPopOpen;
        IsVersionPopOpen = false;
        IsInstSortPopOpen = false;
        IsFolderPopOpen = false;
        IsAccPopOpen = false;
        IsInstPopOpen = false;
        IsDlPopOpen = false;
    }

    [RelayCommand]
    private void ToggleVersionPop()
    {
        IsVersionPopOpen = !IsVersionPopOpen;
        IsLoaderPopOpen = false;
        IsInstSortPopOpen = false;
        IsFolderPopOpen = false;
        IsAccPopOpen = false;
        IsInstPopOpen = false;
        IsDlPopOpen = false;
    }

    [RelayCommand]
    private void ToggleInstSortPop()
    {
        IsInstSortPopOpen = !IsInstSortPopOpen;
        IsLoaderPopOpen = false;
        IsVersionPopOpen = false;
        IsFolderPopOpen = false;
        IsAccPopOpen = false;
        IsInstPopOpen = false;
        IsDlPopOpen = false;
    }

    /// <summary>Drives the transparent overlay that closes a popover when the user clicks elsewhere.</summary>
    public bool HasOpenPopover =>
        IsAccPopOpen || IsInstPopOpen || IsDlPopOpen || IsLoaderPopOpen || IsVersionPopOpen || IsInstSortPopOpen || IsFolderPopOpen || IsGameSortPopOpen || IsResSortPopOpen || IsResFilterPopOpen;

    partial void OnIsAccPopOpenChanged(bool value) => OnPropertyChanged(nameof(HasOpenPopover));

    partial void OnIsInstPopOpenChanged(bool value)
    {
        EnsureInstPopFilterHooked();
        if (value)
        {
            InstPopSearch = "";
            ApplyInstPopFilter();
        }
        OnPropertyChanged(nameof(HasOpenPopover));
    }

    partial void OnIsDlPopOpenChanged(bool value) => OnPropertyChanged(nameof(HasOpenPopover));

    partial void OnIsLoaderPopOpenChanged(bool value) => OnPropertyChanged(nameof(HasOpenPopover));

    partial void OnIsVersionPopOpenChanged(bool value) => OnPropertyChanged(nameof(HasOpenPopover));

    partial void OnIsInstSortPopOpenChanged(bool value) => OnPropertyChanged(nameof(HasOpenPopover));

    partial void OnCurrentInstanceChanged(InstanceModel? value)
    {
        foreach (var i in Instances) i.IsCurrent = ReferenceEquals(i, value);
        OnPropertyChanged(nameof(CanLaunch));
        OnPropertyChanged(nameof(IsEditingCurrentInstance));
    }

    partial void OnInstanceSearchChanged(string value) => ApplyInstanceFilter();

    partial void OnInstanceLoaderChanged(string value)
    {
        ApplyInstanceFilter();
        OnPropertyChanged(nameof(InstanceLoaderLabel));
        MarkLoaderSelected();
    }

    partial void OnInstanceVersionChanged(string value)
    {
        ApplyInstanceFilter();
        OnPropertyChanged(nameof(InstanceVersionLabel));
        MarkVersionSelected();
    }

    private void MarkLoaderSelected()
    {
        foreach (var option in LoaderChoices) option.IsSelected = option.Name == InstanceLoader;
    }

    private void MarkVersionSelected()
    {
        foreach (var option in VersionChoices) option.IsSelected = option.Version == InstanceVersion;
    }

    partial void OnInstanceSortChanged(string value)
    {
        OnPropertyChanged(nameof(InstanceSortLabel));
        ApplyInstanceFilter();
    }

    /// <summary>
    /// 卡片本体点击 = 设为当前，但不跳页。
    /// 停靠浮层那条 <see cref="SelectInstance" /> 会顺手回首页（那里选完就是要启动），
    /// 实例页选完还要接着看列表，所以两条路分开。
    /// </summary>
    [RelayCommand]
    private void MakeCurrentInstance(InstanceModel instance)
    {
        CurrentInstance = instance;
        _launcher.SelectInstance(instance.Source);
    }

    /// <summary>卡片上的「启动」：先设成当前并跳回首页，再走启动流程。</summary>
    [RelayCommand]
    private async Task LaunchInstanceAsync(InstanceModel instance)
    {
        // 先判断再动状态：运行中直接回掉的话，当前实例被换、页面被跳，游戏却没动静。
        if (IsLaunching || IsGameRunning)
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.gameRunning"));
            return;
        }

        MakeCurrentInstance(instance);
        CurrentPage = "home";
        await LaunchGameAsync();
    }

    /// <summary>
    /// 存档文件夹。隔离实例就在实例目录里；没隔离的在公共根目录下。
    /// 没生成过存档时目录还不存在，那就开它上一层 —— 报错不如让人看见东西。
    /// </summary>
    [RelayCommand]
    private void OpenInstanceSaves(InstanceModel instance)
    {
        var root = _launcher.Instances.GameDirectoryFor(instance.Source);
        OpenFolder(Directory.Exists(Path.Combine(root, "saves")) ? Path.Combine(root, "saves") : root);
    }

    [RelayCommand]
    private void SelectInstanceLoader(string loader)
    {
        IsLoaderPopOpen = false;
        if (!string.IsNullOrEmpty(loader)) InstanceLoader = loader;
    }

    [RelayCommand]
    private void SelectInstanceVersion(string version)
    {
        IsVersionPopOpen = false;
        if (!string.IsNullOrEmpty(version)) InstanceVersion = version;
    }

    [RelayCommand]
    private void SelectInstanceSort(string sort)
    {
        IsInstSortPopOpen = false;
        if (!string.IsNullOrEmpty(sort)) InstanceSort = sort;
    }

    [RelayCommand]
    private void ToggleInstPop()
    {
        IsInstPopOpen = !IsInstPopOpen;
        IsAccPopOpen = false;
    }

    [RelayCommand]
    private void SelectInstance(InstanceModel instance)
    {
        CurrentInstance = instance;
        _launcher.SelectInstance(instance.Source);
        IsInstPopOpen = false;
        CurrentPage = "home";
    }

    [RelayCommand]
    private void CloseAllPopovers()
    {
        IsAccPopOpen = false;
        IsAccountInfoOpen = false;
        IsInstPopOpen = false;
        IsDlPopOpen = false;
        IsLoaderPopOpen = false;
        IsVersionPopOpen = false;
        IsInstSortPopOpen = false;
        IsFolderPopOpen = false;
        IsInstConfigOpen = false;
        IsVolumePopOpen = false;
        IsGameSortPopOpen = false;
        IsResSortPopOpen = false;
        IsResFilterPopOpen = false;
        IsInstallIconPickerOpen = false;
        IsInstallCatalogLoading = false;
        IsEditingInstallName = false;
        IsInstallSheetOpen = false;
    }

    // ==========================================================
    // 游戏目录（实例页顶上那颗胶囊）
    // ==========================================================

    /// <summary>启动器认下的所有 .minecraft 式目录；实例页只看其中一个。</summary>
    public ObservableCollection<GameFolderModel> Folders { get; } = new();

    [ObservableProperty]
    private bool _isFolderPopOpen;

    partial void OnIsFolderPopOpenChanged(bool value) => OnPropertyChanged(nameof(HasOpenPopover));

    public string ActiveFolderName => _launcher.ActiveFolder.Name;

    public string ActiveFolderPath => _launcher.ActiveFolder.Path;

    public bool HasMultipleFolders => Folders.Count > 1;

    public string GameFolderCountText =>
        string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("game.dir.count"), Folders.Count);

    [ObservableProperty]
    private bool _isGameFoldersOpen;

    public string GameFoldersChevronKind => IsGameFoldersOpen ? "ChevronUp" : "ChevronDown";

    partial void OnIsGameFoldersOpenChanged(bool value) =>
        OnPropertyChanged(nameof(GameFoldersChevronKind));

    public int MissingGameFolderCount => Folders.Count(f => !f.Exists);

    public bool HasMissingGameFolder => MissingGameFolderCount > 0;

    public string GameFoldersSummaryText
    {
        get
        {
            var loc = NegiCraftLauncher.Core.Localization.Loc.Current;
            var missing = MissingGameFolderCount;
            if (missing > 0)
                return $"{GameFolderCountText} · {string.Format(loc.Get("game.dir.missingWarn"), missing)}";
            return $"{GameFolderCountText} · {ActiveFolderName}";
        }
    }

    [RelayCommand]
    private void ToggleGameFolders() => IsGameFoldersOpen = !IsGameFoldersOpen;

    private CancellationTokenSource? _folderDetailScanCts;

    [ObservableProperty]
    private bool _isFolderDetailOpen;

    [ObservableProperty]
    private GameFolderModel? _selectedFolderDetail;

    [RelayCommand]
    private void CloseFolderDetail()
    {
        _folderDetailScanCts?.Cancel();
        _folderDetailScanCts?.Dispose();
        _folderDetailScanCts = null;
        if (SelectedFolderDetail is { } prev) prev.IsDetailsOpen = false;
        IsFolderDetailOpen = false;
    }

    [RelayCommand]
    private async Task ToggleFolderDetailsAsync(GameFolderModel? target)
    {
        if (target is null) return;

        _folderDetailScanCts?.Cancel();
        _folderDetailScanCts?.Dispose();
        _folderDetailScanCts = null;

        foreach (var f in Folders)
            f.IsDetailsOpen = false;

        target.Refresh();
        target.IsDetailsOpen = true;
        SelectedFolderDetail = target;
        IsFolderDetailOpen = true;
        var loc = NegiCraftLauncher.Core.Localization.Loc.Current;

        if (!target.Exists)
        {
            target.DetailsIsWarning = true;
            target.DetailsInstancesText = loc.Get("game.dir.unavailable");
            target.DetailsSizeText = loc.Get("game.dir.unavailable");
            target.DetailsStatusText = loc.Get("game.dir.statusMissing");
            OnPropertyChanged(nameof(MissingGameFolderCount));
            OnPropertyChanged(nameof(HasMissingGameFolder));
            OnPropertyChanged(nameof(GameFoldersSummaryText));
            return;
        }

        target.DetailsIsWarning = false;
        target.DetailsStatusText = target.IsOfficial
            ? loc.Get("game.dir.statusOfficial")
            : target.IsDefault
                ? loc.Get("game.dir.statusDefault")
                : loc.Get("game.dir.statusOk");
        target.DetailsInstancesText = loc.Get("game.dir.calculating");
        target.DetailsSizeText = loc.Get("game.dir.calculating");

        var cts = new CancellationTokenSource();
        _folderDetailScanCts = cts;
        var path = target.Path;
        try
        {
            var (instances, bytes) = await Task.Run(() =>
            {
                var count = _launcher.CountInstancesIn(path);
                var totalBytes = ComputeDirectorySizeBytes(path, cts.Token);
                return (count, totalBytes);
            }, cts.Token).ConfigureAwait(true);

            if (cts.IsCancellationRequested || !ReferenceEquals(SelectedFolderDetail, target)) return;
            target.DetailsInstancesText = string.Format(loc.Get("game.dir.instancesCount"), instances);
            target.DetailsSizeText = FormatBytesCompact(bytes);
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (cts.IsCancellationRequested || !ReferenceEquals(SelectedFolderDetail, target)) return;
            target.DetailsInstancesText = loc.Get("game.dir.unavailable");
            target.DetailsSizeText = loc.Get("game.dir.unavailable");
        }
        finally
        {
            if (ReferenceEquals(_folderDetailScanCts, cts))
                _folderDetailScanCts = null;
            cts.Dispose();
        }
    }

    private static long ComputeDirectorySizeBytes(string root, CancellationToken ct)
    {
        long total = 0;
        var pending = new Stack<string>();
        pending.Push(root);
        var opts = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*", opts))
                {
                    ct.ThrowIfCancellationRequested();
                    try { total += new FileInfo(file).Length; } catch { }
                }
                foreach (var sub in Directory.EnumerateDirectories(dir, "*", opts))
                {
                    ct.ThrowIfCancellationRequested();
                    pending.Push(sub);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return total;
    }

    private static string FormatBytesCompact(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(0, bytes);
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }
        return index == 0 ? $"{value:0} {units[index]}" : $"{value:0.##} {units[index]}";
    }

    [RelayCommand]
    private void ToggleFolderPop()
    {
        IsFolderPopOpen = !IsFolderPopOpen;
        IsAccPopOpen = false;
        IsInstPopOpen = false;
        IsDlPopOpen = false;
        IsLoaderPopOpen = false;
        IsVersionPopOpen = false;
        IsInstSortPopOpen = false;
    }

    private int _folderSwitchVersion;

    public event Action? InstancesFolderSwitched;

    /// <summary>切目录 = 换一份实例列表；后台扫描与图标预解码完成后再回 UI 线程刷新，避免切目录卡顿。</summary>
    [RelayCommand]
    private async Task SelectFolderAsync(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        IsFolderPopOpen = false;
        await SwitchFolderAsync(path, setDefault: false);
    }

    /// <summary>设置页里点击目录行：合并「设为当前」与「设为默认」。</summary>
    [RelayCommand]
    private async Task ActivateFolderAsync(string path)
    {
        if (string.IsNullOrEmpty(path)) return;

        var needsSwitch = !string.Equals(_launcher.ActiveFolder.Path, path, StringComparison.OrdinalIgnoreCase);
        var needsDefault = _launcher.Settings.FindFolder(path) is { IsDefault: false };
        if (!needsSwitch && !needsDefault) return;

        if (!needsSwitch)
        {
            if (_launcher.TrySetDefaultFolder(path)) RefreshFolders();
            return;
        }

        await SwitchFolderAsync(path, setDefault: needsDefault);
    }

    private async Task SwitchFolderAsync(string path, bool setDefault)
    {
        var normalised = NclPaths.NormaliseGameRoot(path);
        if (string.IsNullOrEmpty(normalised)) return;
        if (_launcher.Settings.FindFolder(normalised) is null) return;

        var version = ++_folderSwitchVersion;
        if (string.Equals(_launcher.ActiveFolder.Path, normalised, StringComparison.OrdinalIgnoreCase))
        {
            if (setDefault && _launcher.TrySetDefaultFolder(normalised)) RefreshFolders();
            return;
        }

        // 先即时更新选中态，后台扫完目录再切换实例列表。
        foreach (var f in Folders)
        {
            f.IsCurrent = string.Equals(f.Path, normalised, StringComparison.OrdinalIgnoreCase);
        }

        // 快照已知图标指纹，后台只解码新增或变动的自定义图标（避免多线程读写 _iconCache）。
        var knownStamps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in _iconCache) knownStamps[pair.Key] = pair.Value.Stamp;

        InstanceManager manager;
        Dictionary<string, (string Stamp, PixelBuffer Bitmap)> preloadedIcons;
        try
        {
            (manager, preloadedIcons) = await Task.Run(() =>
            {
                var mgr = _launcher.PrepareFolder(normalised);
                var icons = new Dictionary<string, (string Stamp, PixelBuffer Bitmap)>(StringComparer.OrdinalIgnoreCase);
                foreach (var inst in mgr.Instances)
                {
                    if (!string.IsNullOrEmpty(inst.IconPreset) || string.IsNullOrEmpty(inst.IconPath)) continue;
                    var stamp = InstanceManager.IconStamp(inst.IconPath);
                    if (stamp is null) continue;
                    if (knownStamps.TryGetValue(inst.IconPath, out var cachedStamp) && cachedStamp == stamp) continue;
                    try
                    {
                        icons[inst.IconPath] = (stamp, LoadIconFile(inst.IconPath));
                    }
                    catch
                    {
                        // 损坏或不可解码图标交回 IconFor 走默认回落链。
                    }
                }
                return (mgr, icons);
            });
        }
        catch
        {
            if (version == _folderSwitchVersion) RefreshFolders();
            return;
        }

        if (version != _folderSwitchVersion) return;

        foreach (var pair in preloadedIcons)
        {
            _iconCache[pair.Key] = pair.Value;
        }

        _launcher.ApplyPreparedFolder(normalised, manager, setDefault);
        RefreshInstances();
        InstancesFolderSwitched?.Invoke();
    }

    [RelayCommand]
    private async Task RenameFolderAsync(string path)
    {
        if (_launcher.Settings.FindFolder(path) is not { } folder) return;

        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        var name = await ShowDialogAsync(l.Get("dialog.renameFolder"), folder.Name, l.Get("dialog.displayName"), folder.Name, l.Get("dialog.save"));
        if (name is null || string.IsNullOrWhiteSpace(name)) return;

        _launcher.TryRenameFolder(path, name);
        RefreshFolders();
    }

    [RelayCommand]
    private void SetDefaultFolder(string path)
    {
        if (!_launcher.TrySetDefaultFolder(path)) return;

        IsFolderPopOpen = false;
        RefreshFolders();
        ShowBanner($"「{_launcher.Settings.FindFolder(path)?.Name}」现在是默认目录，新建与下载都会落在这里。");
    }

    [RelayCommand]
    private async Task RemoveFolderAsync(string path)
    {
        if (_launcher.Settings.FindFolder(path) is not { } folder) return;

        var ok = await ShowDialogAsync("移除目录",
            $"只是从启动器的列表里去掉「{folder.Name}」，硬盘上的文件一个都不动。确定吗？", null, null, "移除");
        if (ok is null) return;

        if (!_launcher.TryRemoveFolder(path, out var error))
        {
            ShowBanner(error);
            return;
        }

        // 移除的有可能正是眼前这一个，Settings.Save 已经把活动目录退回默认的，这里跟上。
        _launcher.SelectFolder(_launcher.ActiveFolder.Path);
        IsFolderPopOpen = false;
        RefreshInstances();
    }

    // ----------------------------------------------------------
    // 添加已有目录
    // ----------------------------------------------------------

    [ObservableProperty]
    private bool _isAddFolderOpen;

    [ObservableProperty]
    private string _newFolderPath = "";

    [ObservableProperty]
    private string _newFolderName = "";

    public string NewFolderSuggestedName
    {
        get
        {
            var path = NclPaths.NormaliseGameRoot(NewFolderPath);
            return path.Length > 0 ? Core.Settings.LauncherSettings.SuggestFolderName(path) : "";
        }
    }

    /// <summary>
    ///     那行校验提示：<b>真去数一遍 versions/ 里的实例</b>，不是摆个样子。
    ///     路径写错、盘没插、或者那是个空文件夹，都在这句话里说清楚，别等添加完了看空列表。
    /// </summary>
    public string NewFolderScanHint
    {
        get
        {
            var path = NclPaths.NormaliseGameRoot(NewFolderPath);
            if (path.Length == 0) return "请填写文件夹路径。";
            if (!Directory.Exists(path)) return "路径不存在或不是文件夹。";
            if (_launcher.Settings.FindFolder(path) is { } taken) return $"已添加为「{taken.Name}」。";

            var count = _launcher.CountInstancesIn(path);
            return count > 0
                ? $"找到 {count} 个实例。"
                : "目录里还没有实例，添加后安装的版本会显示在这里。";
        }
    }

    partial void OnNewFolderPathChanged(string value)
    {
        OnPropertyChanged(nameof(NewFolderScanHint));
        OnPropertyChanged(nameof(NewFolderSuggestedName));
        OnPropertyChanged(nameof(NewFolderLooksValid));
    }

    /// <summary>校验那句配哪个图标：路径在、又不重复，才算真通过 —— 警告句子挂个绿勾是骗人。</summary>
    public bool NewFolderLooksValid
    {
        get
        {
            var path = NclPaths.NormaliseGameRoot(NewFolderPath);
            return path.Length > 0 && Directory.Exists(path) && _launcher.Settings.FindFolder(path) is null;
        }
    }

    [RelayCommand]
    private void BeginAddFolder(string? suggestedPath = null)
    {
        NewFolderPath = suggestedPath ?? "";
        NewFolderName = "";
        IsFolderPopOpen = false;
        IsAddFolderOpen = true;
    }

    [RelayCommand]
    private void CloseAddFolder() => IsAddFolderOpen = false;

    [RelayCommand]
    private void ConfirmAddFolder()
    {
        var name = NewFolderName.Trim().Length > 0 ? NewFolderName.Trim() : NewFolderSuggestedName;

        if (!_launcher.TryAddFolder(NewFolderPath, name, out var added, out var error))
        {
            ShowBanner(error);
            return;
        }

        IsAddFolderOpen = false;

        // 添加完就切过去看成果，和实例页那颗胶囊的语义一致：胶囊说的就是"我现在在哪"。
        if (added is not null) _launcher.SelectFolder(added.Path);
        RefreshInstances();
    }

    /// <summary>用视图选回来的路径开对话框（两边的目录选择器 API 不同，选文件是视图的事）。</summary>
    public void OfferNewFolder(string path)
    {
        NewFolderPath = path;
        if (NewFolderName.Length == 0) NewFolderName = NewFolderSuggestedName;
        IsAddFolderOpen = true;
    }

    // ==========================================================
    // 导入整合包
    // ==========================================================

    [ObservableProperty]
    private bool _isPackImportOpen;

    [ObservableProperty]
    private string _packSourcePath = "";

    [ObservableProperty]
    private string _packInstanceName = "";

    [ObservableProperty]
    private string _packTargetFolder = "";

    [ObservableProperty]
    private bool _isPackTargetMenuOpen;

    public string PackTargetFolderPath =>
        PackTargetFolder.Length > 0 ? PackTargetFolder : ActiveFolderPath;

    public string PackTargetFolderName =>
        Folders.FirstOrDefault(f => string.Equals(f.Path, PackTargetFolderPath, StringComparison.OrdinalIgnoreCase))?.Name
        ?? ActiveFolderName;

    [RelayCommand]
    private void TogglePackTargetMenu() => IsPackTargetMenuOpen = !IsPackTargetMenuOpen;

    /// <summary>导入是长活（要下整份原版 + 一堆 mod），跑起来就不许再点一次。</summary>
    [ObservableProperty]
    private bool _isPackImportBusy;

    [ObservableProperty]
    private string _packStageText = "";

    [ObservableProperty]
    private double _packProgressValue;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPackSpeedText))]
    private string _packSpeedText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPackEtaText))]
    private string _packEtaText = "";

    public bool HasPackSpeedText => !string.IsNullOrEmpty(PackSpeedText);

    public bool HasPackEtaText => !string.IsNullOrEmpty(PackEtaText);

    /// <summary>把整合包拖进窗口时那层遮罩。视图管拖放事件，这里只管它该不该露出来。</summary>
    [ObservableProperty]
    private bool _isDropOverlayVisible;

    /// <summary>拖放遮罩上那句主文案：管理页里拖 .jar 是加模组，不是导整合包。</summary>
    [ObservableProperty]
    private string _dropOverlayText = "释放以导入整合包";

    /// <summary>遮罩第二行小字（装到哪）：只有导整合包时才有意义。</summary>
    [ObservableProperty]
    private string _dropOverlaySubtext = "";

    public string PackProgressText => IsPackImportBusy
        ? $"{PackProgressValue:0}%"
        : "";

    partial void OnPackStageTextChanged(string value) => OnPropertyChanged(nameof(PackProgressText));

    partial void OnPackProgressValueChanged(double value) => OnPropertyChanged(nameof(PackProgressText));

    partial void OnIsPackImportBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStartPackImport));
        OnPropertyChanged(nameof(PackProgressText));
    }

    [RelayCommand]
    private void BeginPackImport()
    {
        if (IsPackImportBusy)
        {
            IsPackImportOpen = true;
            return;
        }

        PackSourcePath = "";
        PackInstanceName = "";
        PackTargetFolder = ActiveFolderPath;
        MarkPackTargetSelected();
        OnPropertyChanged(nameof(PackTargetFolderPath));
        OnPropertyChanged(nameof(PackTargetFolderName));
        IsPackTargetMenuOpen = false;
        PackStageText = "";
        PackProgressValue = 0;
        PackSpeedText = "";
        PackEtaText = "";
        IsPackImportOpen = true;
    }

    public string PackSourceName => Path.GetFileName(PackSourcePath);

    public bool HasPackSource => PackSourcePath.Length > 0;

    public string PackSourceFormatLabel
    {
        get
        {
            var ext = Path.GetExtension(PackSourcePath).TrimStart('.');
            return ext.Length > 0 ? ext.ToUpperInvariant() : "";
        }
    }

    public string PackSourceSizeText
    {
        get
        {
            if (PackSourcePath.Length == 0) return "";
            try
            {
                var info = new FileInfo(PackSourcePath);
                return info.Exists ? FormatFileSize(info.Length) : "";
            }
            catch
            {
                return "";
            }
        }
    }

    /// <summary>拖拽区那一行大字：没选文件时是引导，选了就把文件名念回去，免得用户不确定到底挑了哪个。</summary>
    public string PackDropTitle => PackSourceName.Length > 0 ? PackSourceName : "拖入或选择整合包";

    public bool CanStartPackImport => PackSourcePath.Length > 0 && !IsPackImportBusy;

    partial void OnPackSourcePathChanged(string value)
    {
        OnPropertyChanged(nameof(PackSourceName));
        OnPropertyChanged(nameof(HasPackSource));
        OnPropertyChanged(nameof(PackSourceFormatLabel));
        OnPropertyChanged(nameof(PackSourceSizeText));
        OnPropertyChanged(nameof(PackDropTitle));
        OnPropertyChanged(nameof(CanStartPackImport));
    }

    [RelayCommand]
    private void ClearPackSource()
    {
        if (IsPackImportBusy) return;
        PackSourcePath = "";
        PackInstanceName = "";
    }

    /// <summary>拖进窗口或点了「浏览」之后由视图调这里：文件名先填进实例名，用户想改就改。</summary>
    public void OfferPackFile(string path)
    {
        if (IsPackImportBusy)
        {
            IsPackImportOpen = true;
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("pack.busy"));
            return;
        }

        if (!File.Exists(path))
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("pack.missingFile"));
            return;
        }

        // 只吃 zip 容器：rar / 7z 要额外的原生解压器，启动器里没有，拖进来也解不开。
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".zip" or ".mrpack"))
        {
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("pack.unsupportedExt"), extension));
            return;
        }

        PackSourcePath = path;
        PackInstanceName = Path.GetFileNameWithoutExtension(path);
        PackTargetFolder = ActiveFolderPath;
        MarkPackTargetSelected();
        OnPropertyChanged(nameof(PackTargetFolderPath));
        OnPropertyChanged(nameof(PackTargetFolderName));
        IsPackTargetMenuOpen = false;
        IsPackImportOpen = true;
    }

    [RelayCommand]
    private void ClosePackImport()
    {
        IsPackTargetMenuOpen = false;
        IsPackImportOpen = false;
    }

    [RelayCommand]
    private void SelectPackTargetFolder(string path)
    {
        if (!string.IsNullOrEmpty(path)) PackTargetFolder = path;
        IsPackTargetMenuOpen = false;
    }

    partial void OnPackTargetFolderChanged(string value)
    {
        MarkPackTargetSelected();
        OnPropertyChanged(nameof(PackTargetFolderPath));
        OnPropertyChanged(nameof(PackTargetFolderName));
    }

    /// <summary>对话框那排目录 chip 的选中态：和加载器下拉同一套做法，状态挂在每一项自己身上。</summary>
    private void MarkPackTargetSelected()
    {
        foreach (var folder in Folders)
        {
            folder.IsPackTarget = string.Equals(folder.Path, PackTargetFolder, StringComparison.OrdinalIgnoreCase);
        }
    }

    [RelayCommand]
    private async Task StartPackImportAsync()
    {
        if (!CanStartPackImport) return;
        if (!File.Exists(PackSourcePath))
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("pack.missingFile"));
            return;
        }

        var source = PackSourcePath;
        var target = PackTargetFolder.Length > 0 ? PackTargetFolder : ActiveFolderPath;
        var name = PackInstanceName.Trim();

        IsPackTargetMenuOpen = false;
        IsPackImportBusy = true;
        PackStageText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("pack.preparing");
        PackProgressValue = 0;
        PackSpeedText = "";
        PackEtaText = "";
        var task = BeginTask($"导入 {Path.GetFileName(source)}");

        // 同一份进度喂两个地方：任务列表那条行，和对话框里让人安心等着的那行字。
        var progress = new CallbackProgress<InstallProgress>(p => AppDispatcher.Current.Post(() =>
        {
            Apply(task, p);
            PackStageText = p.Stage;
            PackProgressValue = Math.Clamp(p.Fraction * 100, 0, 100);
            PackSpeedText = FormatSpeed(p.BytesPerSecond);
            PackEtaText = FormatEta(p.EstimatedSecondsRemaining);
        }));

        try
        {
            var result = await _launcher.ImportModpackAsync(
                source, target, name.Length == 0 ? null : name, progress, task.Cts!.Token);
            OnPropertyChanged(nameof(SourceHint));

            FinishTask(task, NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done"));
            PackSpeedText = "";
            PackEtaText = "";
            IsPackImportBusy = false;

            if (result.NewGameFolder is { } extracted)
            {
                // 一整份 .minecraft 那种包不当实例装：铺成新目录并切过去，版本/libraries/assets 都在包里。
                if (_launcher.TryAddFolder(extracted, result.Manifest.Name, out var added, out _))
                {
                    _launcher.SelectFolder(added!.Path);
                }
            }
            else if (string.Equals(target, ActiveFolderPath, StringComparison.OrdinalIgnoreCase))
            {
                _launcher.ReloadInstances();
            }

            RefreshInstances();
            ClosePackImport();
            ShowBanner(result.NewGameFolder is { } folder
                ? string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("pack.extractedFolder"), Path.GetFileName(folder))
                : string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("pack.importedReady"), result.Manifest.Name));
        }
        catch (Exception ex)
        {
            // 不给导入留「继续」：重试会再开一个实例目录（同名会带上 (2)），已下好的文件倒是都跳过。
            EndTask(task, ex);
            PackSpeedText = "";
            PackEtaText = "";
            IsPackImportBusy = false;
            if (task.TaskState != "paused")
            {
                AppendInstallLog($"导入整合包 {Path.GetFileName(source)}", ex);
                ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("pack.importFailed"), ex.Message));
            }
        }
    }

    // ==========================================================
    // 实例页的排法（卡片 / 列表）
    // ==========================================================

    /// <summary>"grid" 卡片墙，"list" 紧凑列表。看法而已，跟着设置落盘。</summary>
    [ObservableProperty]
    private string _instanceViewMode = "grid";

    public bool IsGridView => InstanceViewMode != "list";

    public bool IsListView => InstanceViewMode == "list";

    partial void OnInstanceViewModeChanged(string value)
    {
        OnPropertyChanged(nameof(IsGridView));
        OnPropertyChanged(nameof(IsListView));
        PersistSettings();
    }

    [RelayCommand]
    private void SelectInstanceView(string mode)
    {
        if (!string.IsNullOrEmpty(mode)) InstanceViewMode = mode;
    }

    private void RefreshFolders()
    {
        var active = _launcher.ActiveFolder.Path;
        var source = _launcher.Folders;

        var sameShape = Folders.Count == source.Count;
        if (sameShape)
        {
            for (var i = 0; i < source.Count; i++)
            {
                var existing = Folders[i];
                var next = source[i];
                if (!string.Equals(existing.Path, next.Path, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(existing.Name, next.Name, StringComparison.Ordinal) ||
                    existing.IsDefault != next.IsDefault ||
                    existing.IsOfficial != next.IsOfficial)
                {
                    sameShape = false;
                    break;
                }
            }
        }

        if (sameShape)
        {
            // 仅切换当前目录时就地更新选中态，避免重建整列触发所有目录的 Directory.Exists。
            foreach (var folder in Folders)
            {
                folder.IsCurrent = string.Equals(folder.Path, active, StringComparison.OrdinalIgnoreCase);
            }
        }
        else
        {
            Folders.Clear();
            foreach (GameFolder folder in source)
            {
                Folders.Add(new GameFolderModel(folder)
                {
                    IsCurrent = string.Equals(folder.Path, active, StringComparison.OrdinalIgnoreCase),
                });
            }
        }

        OnPropertyChanged(nameof(ActiveFolderName));
        OnPropertyChanged(nameof(ActiveFolderPath));
        OnPropertyChanged(nameof(HasMultipleFolders));
        OnPropertyChanged(nameof(GameFolderCountText));
        OnPropertyChanged(nameof(MissingGameFolderCount));
        OnPropertyChanged(nameof(HasMissingGameFolder));
        OnPropertyChanged(nameof(GameFoldersSummaryText));
        OnPropertyChanged(nameof(GameRoot));
        MarkPackTargetSelected();
    }

    // ==========================================================
    // Instance Management Page
    // ==========================================================

    [ObservableProperty]
    private bool _isInstConfigOpen;

    [ObservableProperty]
    private InstanceModel? _editingInstance;

    [ObservableProperty]
    private string _configInstName = "";

    [ObservableProperty]
    private bool _configInstIsolated = true;

    [ObservableProperty]
    private bool _configInstCustomJava;

    [ObservableProperty]
    private string? _configInstJavaPath;

    [ObservableProperty]
    private string _configInstJavaLabel = "跟随全局设置";

    [ObservableProperty]
    private bool _isInstJavaChooserOpen;

    [ObservableProperty]
    private bool _configInstCustomMemory;

    [ObservableProperty]
    private int _configInstMemoryGb = 4;

    /// <summary>实例那一行手写的 JVM 参数，原样存、按空白切开喂给启动命令。</summary>
    [ObservableProperty]
    private string _configInstExtraJvmArgs = "";

    /// <summary>预分配：<c>-Xms</c> 直接顶到 <c>-Xmx</c>。默认关 —— 那是拿物理内存换 GC 碎片。</summary>
    [ObservableProperty]
    private bool _configInstPreallocate;

    [ObservableProperty]
    private bool _configInstVerifyIntegrity = true;

    /// <summary>实例要不要自己定窗口大小。关着就跟随当前显示器分辨率。</summary>
    [ObservableProperty]
    private bool _configInstCustomResolution;

    public string DefaultResolutionHint
    {
        get
        {
            var screen = PrimaryScreenProvider?.Invoke();
            if (screen is { Width: > 0, Height: > 0 })
            {
                var (w, h) = GameWindowSize.DefaultFor(screen);
                return $"关闭后按当前显示器自动适配窗口大小（当前 {w}×{h}）";
            }

            return $"关闭后按当前显示器自动适配窗口大小（读取失败时 {GameWindowSize.DefaultWidth}×{GameWindowSize.DefaultHeight}）";
        }
    }

    /// <summary>
    /// 分辨率两个框里打的字。存字符串不存数字：打到一半的「192」、刚清空的框，都得原样显示得出来；
    /// 是不是个数留到落盘那一步再看（<c>SaveEditingInstanceInternal</c>）。
    /// </summary>
    [ObservableProperty]
    private string _configInstWidthText = "";

    [ObservableProperty]
    private string _configInstHeightText = "";

    /// <summary>装填字段 / 程序化回拨期间压住自动保存与隔离询问，免得自己触发自己。</summary>
    private bool _suppressInstAutosave;

    // 改动即存：字段落盘不再等「保存」按钮（按钮已经没了）。文本框和滑条在 XAML 侧
    // 用 Binding.Delay 挡住逐键 / 逐像素的写入，走到这里的就是停稳了的值。
    partial void OnConfigInstNameChanged(string value) => AutosaveInstance();
    partial void OnConfigInstExtraJvmArgsChanged(string value) => AutosaveInstance();
    partial void OnConfigInstMemoryGbChanged(int value)
    {
        NotifyMemoryVisuals();
        AutosaveInstance();
    }
    partial void OnConfigInstPreallocateChanged(bool value) => AutosaveInstance();
    partial void OnConfigInstVerifyIntegrityChanged(bool value) => AutosaveInstance();
    partial void OnConfigInstCustomMemoryChanged(bool value)
    {
        NotifyMemoryVisuals();
        AutosaveInstance();
    }
    partial void OnConfigInstJavaPathChanged(string? value) => AutosaveInstance();
    partial void OnConfigInstWidthTextChanged(string value) => AutosaveInstance();
    partial void OnConfigInstHeightTextChanged(string value) => AutosaveInstance();

    partial void OnConfigInstIsolatedChanged(bool value) => _ = HandleIsolatedToggleAsync(value);

    partial void OnConfigInstCustomResolutionChanged(bool value)
    {
        if (value && ConfigInstWidthText.Length == 0 && ConfigInstHeightText.Length == 0)
        {
            // 勾上了先给一对能用的数：按当前显示器分辨率填，不用写死 1920×1080。
            var (defaultW, defaultH) = GameWindowSize.DefaultFor(PrimaryScreenProvider?.Invoke());
            _suppressInstAutosave = true;
            ConfigInstWidthText = defaultW.ToString(CultureInfo.InvariantCulture);
            ConfigInstHeightText = defaultH.ToString(CultureInfo.InvariantCulture);
            _suppressInstAutosave = false;
        }

        AutosaveInstance();
    }

    partial void OnConfigInstCustomJavaChanged(bool value)
    {
        if (!value)
        {
            ConfigInstJavaLabel = "跟随全局设置";
        }

        AutosaveInstance();
    }

    /// <summary>滑条上限跟着物理内存走：8 GB 的机器不该能拉出 32 GB 的 -Xmx。</summary>
    public int MemorySliderMax => Math.Clamp(PhysicalMemoryGb, 2, 32);

    private static int _physicalMemoryGb = -1;

    private static int PhysicalMemoryGb
    {
        get
        {
            if (_physicalMemoryGb > 0) return _physicalMemoryGb;
            _physicalMemoryGb = 32;
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    var status = new MemoryStatusEx { Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemoryStatusEx>() };
                    if (GlobalMemoryStatusEx(ref status)) _physicalMemoryGb = (int)Math.Clamp(status.TotalPhys / (1024L * 1024 * 1024), 1, 32);
                }
                catch
                {
                    // 拿不到就按 32 上限走，跟老行为一致。
                }
            }
            return _physicalMemoryGb;
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    public ObservableCollection<JavaOptionModel> InstJavaOptions { get; } = new();

    public string GlobalMemoryGbSummary => $"{MaxMemoryGb} GB";
    public string GlobalJavaSummary => string.IsNullOrWhiteSpace(JavaLabel) ? "自动" : JavaLabel;

    /// <summary>管理页当前那一页：概览 / 模组 / 资源包 / 世界 / Java / 目录。</summary>
    [ObservableProperty]
    private string _configTab = "概览";

    /// <summary>概览统计卡：版本目录的创建日期。版本本体目录没了/读不到就写「—」。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditingHeroSubtitle))]
    private string _instanceCreatedText = "—";

    /// <summary>概览页是否正在就地重命名当前实例。</summary>
    [ObservableProperty]
    private bool _isRenamingInstance;

    /// <summary>概览头部副标题：名称已包含版本号时只显示加载器，否则显示「版本 · 加载器」。</summary>
    public string EditingHeroSubtitle
    {
        get
        {
            if (EditingInstance is not { } i) return "";
            var head = string.Equals(i.Name, i.VersionId, StringComparison.OrdinalIgnoreCase)
                ? i.Loader
                : i.MetaText;
            return $"{head} · 创建于 {InstanceCreatedText}";
        }
    }

    [RelayCommand]
    private void BeginRenameInstance()
    {
        if (EditingInstance is null) return;
        ConfigInstName = EditingInstance.Name;
        IsRenamingInstance = true;
    }

    [RelayCommand]
    private void CommitRenameInstance()
    {
        if (!IsRenamingInstance) return;
        IsRenamingInstance = false;
        RestoreInstanceNameIfCleared();
        SaveEditingInstanceInternal();
        OnPropertyChanged(nameof(EditingHeroSubtitle));
    }

    [RelayCommand]
    private void CancelRenameInstance()
    {
        if (!IsRenamingInstance) return;
        _suppressInstAutosave = true;
        ConfigInstName = EditingInstance?.Name ?? "";
        _suppressInstAutosave = false;
        IsRenamingInstance = false;
    }

    /// <summary>概览统计卡：版本本体目录的占用空间。大目录要慢慢扫，先写「统计中…」。</summary>
    [ObservableProperty]
    private string _instanceFolderSizeText = "统计中…";

    /// <summary>进管理页时把概览统计卡的两格填上。扫目录放后台，await 回到 UI 线程再写属性。</summary>
    private async Task RefreshInstanceStatsAsync()
    {
        if (EditingInstance is not { } instance) return;

        var versionDir = NclPaths.InstanceDirectory(_launcher.Instances.GameRoot, instance.Source.Id);
        try
        {
            InstanceCreatedText = Directory.GetCreationTime(versionDir).ToString("yyyy-MM-dd");
        }
        catch
        {
            InstanceCreatedText = "—";
        }

        // 只扫版本本体目录：非隔离实例的 GameDirectoryFor 是整个 .minecraft 根，
        // 统计它既慢又把别的实例都算进来，数字没法解释。
        InstanceFolderSizeText = "统计中…";
        try
        {
            var bytes = await Task.Run(() => DirectorySize(versionDir));
            InstanceFolderSizeText = FormatFileSize(bytes);
        }
        catch
        {
            InstanceFolderSizeText = "—";
        }
    }

    private static long DirectorySize(string root)
    {
        long total = 0;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
                {
                    if (Directory.Exists(entry)) pending.Push(entry);
                    else
                    {
                        try { total += new FileInfo(entry).Length; } catch { }
                    }
                }
            }
            catch
            {
                // 单个目录读不了（权限 / 正在被删）就跳过，估个数比报错强。
            }
        }
        return total;
    }

    [RelayCommand]
    private void SelectConfigTab(string tab)
    {
        // 切走「概览」时收起图标浮层与重命名输入框。
        if (!string.IsNullOrEmpty(tab))
        {
            IsIconPickerOpen = false;
            if (IsRenamingInstance) CommitRenameInstance();
        }
        if (!string.IsNullOrEmpty(tab)) ConfigTab = tab;
        if (tab == "服务器")
        {
            RefreshEditingServers();
            if (EditingServers.Count > 0) _ = PingAllServersAsync();
        }
    }

    /// <summary>正在管理的就是当前实例时，操作栏那颗「设为当前」不该出现。</summary>
    public bool IsEditingCurrentInstance => EditingInstance is not null && ReferenceEquals(EditingInstance, CurrentInstance);

    /// <summary>目录页那三行路径。没开隔离时"实例文件夹"就是公共游戏根目录，照实显示。</summary>
    public string EditingGameDirectory =>
        EditingInstance is { } i ? _launcher.Instances.GameDirectoryFor(i.Source) : "";

    public string EditingSavesDirectory =>
        EditingInstance is { } i ? Path.Combine(_launcher.Instances.GameDirectoryFor(i.Source), "saves") : "";

    public string EditingModsDirectory =>
        EditingInstance is { } i ? Path.Combine(_launcher.Instances.GameDirectoryFor(i.Source), "mods") : "";

    public string EditingResourcePacksDirectory =>
        EditingInstance is { } i ? Path.Combine(_launcher.Instances.GameDirectoryFor(i.Source), "resourcepacks") : "";

    /// <summary>头部那行小字：版本 · 加载器 · 所在目录。</summary>
    public string EditingVersionSummary =>
        EditingInstance is { } i ? $"{i.MetaText} · 所在目录：{ActiveFolderName}" : "";

    [ObservableProperty]
    private string _editingModCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.countFmt"), 0);

    [ObservableProperty]
    private string _editingResourcePackCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.rp.countFmt"), 0);

    [ObservableProperty]
    private string _editingWorldCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.worlds.countFmt"), 0);

    [ObservableProperty]
    private string _modSearch = "";

    partial void OnModSearchChanged(string value) => ApplyModFilter();

    [ObservableProperty]
    private string _resourcePackSearch = "";

    partial void OnResourcePackSearchChanged(string value) => ApplyResourcePackFilter();

    [ObservableProperty]
    private string _worldSearch = "";

    partial void OnWorldSearchChanged(string value) => ApplyWorldFilter();

    [ObservableProperty]
    private string _modStatusFilter = "全部";

    partial void OnModStatusFilterChanged(string value) => ApplyModFilter();

    [RelayCommand]
    private void SetModStatusFilter(string filter) => ModStatusFilter = filter;

    public BatchObservableCollection<ModItemModel> EditingMods { get; } = new();
    public BatchObservableCollection<ModItemModel> FilteredEditingMods { get; } = new();
    public ObservableCollection<ResourcePackItemModel> EditingResourcePacks { get; } = new();
    public BatchObservableCollection<ResourcePackItemModel> FilteredEditingResourcePacks { get; } = new();
    public ObservableCollection<WorldItemModel> EditingWorlds { get; } = new();
    public BatchObservableCollection<WorldItemModel> FilteredEditingWorlds { get; } = new();

    public bool HasEditingMods => EditingMods.Count > 0;
    public bool HasFilteredEditingMods => FilteredEditingMods.Count > 0;
    public bool HasEditingResourcePacks => EditingResourcePacks.Count > 0;
    public bool HasFilteredEditingResourcePacks => FilteredEditingResourcePacks.Count > 0;
    public bool HasEditingWorlds => EditingWorlds.Count > 0;
    public bool HasFilteredEditingWorlds => FilteredEditingWorlds.Count > 0;

    private ModItemModel? _lastSelectedMod;

    public int SelectedModCount => EditingMods.Count(m => m.IsSelected);
    public bool HasSelectedMods => SelectedModCount > 0;
    public string SelectedModCountText => string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.selectedCountFmt"), SelectedModCount);
    public string SelectAllModsButtonText =>
        NegiCraftLauncher.Core.Localization.Loc.Current.Get(
            FilteredEditingMods.Count > 0 && FilteredEditingMods.All(m => m.IsSelected)
                ? "instManage.mods.deselectAll"
                : "instManage.mods.selectAll");

    private void NotifyModSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedModCount));
        OnPropertyChanged(nameof(HasSelectedMods));
        OnPropertyChanged(nameof(SelectedModCountText));
        OnPropertyChanged(nameof(SelectAllModsButtonText));
    }

    public void ToggleModSelection(ModItemModel item, bool range)
    {
        if (range && _lastSelectedMod is not null)
        {
            var from = FilteredEditingMods.IndexOf(_lastSelectedMod);
            var to = FilteredEditingMods.IndexOf(item);
            if (from >= 0 && to >= 0)
            {
                var target = !item.IsSelected;
                var lo = Math.Min(from, to);
                var hi = Math.Max(from, to);
                for (var i = lo; i <= hi; i++) FilteredEditingMods[i].IsSelected = target;
                _lastSelectedMod = item;
                NotifyModSelectionChanged();
                return;
            }
        }

        item.IsSelected = !item.IsSelected;
        _lastSelectedMod = item;
        NotifyModSelectionChanged();
    }

    [RelayCommand]
    private void SelectAllFilteredMods()
    {
        if (FilteredEditingMods.Count == 0) return;
        var selectAll = !FilteredEditingMods.All(m => m.IsSelected);
        foreach (var mod in FilteredEditingMods) mod.IsSelected = selectAll;
        NotifyModSelectionChanged();
    }

    [RelayCommand]
    private void ClearModSelection()
    {
        foreach (var mod in EditingMods) mod.IsSelected = false;
        _lastSelectedMod = null;
        NotifyModSelectionChanged();
    }

    [RelayCommand]
    private void EnableSelectedMods()
    {
        foreach (var mod in EditingMods.Where(m => m.IsSelected && !m.IsEnabled).ToList())
            ToggleMod(mod);
    }

    [RelayCommand]
    private void DisableSelectedMods()
    {
        foreach (var mod in EditingMods.Where(m => m.IsSelected && m.IsEnabled).ToList())
            ToggleMod(mod);
    }

    [RelayCommand]
    private async Task DeleteSelectedModsAsync()
    {
        var targets = EditingMods.Where(m => m.IsSelected).ToList();
        if (targets.Count == 0) return;

        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        var ok = await ShowDialogAsync(
            l.Get("instManage.mods.deleteSelectedTitle"),
            string.Format(l.Get("instManage.mods.deleteSelectedMsg"), targets.Count),
            null,
            null,
            l.Get("common.delete"));
        if (ok is null) return;

        var failed = 0;
        foreach (var item in targets)
        {
            try
            {
                RecycleBin.Delete(item.FilePath);
                if (ReferenceEquals(SelectedModDetail, item)) IsModDetailOpen = false;
                EditingMods.Remove(item);
                FilteredEditingMods.Remove(item);
            }
            catch
            {
                failed++;
            }
        }

        _lastSelectedMod = null;
        var enabledCount = EditingMods.Count(m => m.IsEnabled);
        EditingModCountText = EditingMods.Count == enabledCount
            ? string.Format(l.Get("instManage.mods.countFmt"), EditingMods.Count)
            : string.Format(l.Get("instManage.mods.countEnabledFmt"), enabledCount, EditingMods.Count);
        OnPropertyChanged(nameof(EditingModCountText));
        OnPropertyChanged(nameof(HasEditingMods));
        OnPropertyChanged(nameof(HasFilteredEditingMods));
        NotifyModSelectionChanged();
        EditingInstance?.Refresh();
        if (failed > 0) ShowBanner(string.Format(l.Get("instManage.mods.deletePartialFail"), failed));
    }

    public event Action? RequestAddModFile;
    public event Action? RequestAddResourcePackFile;

    /// <summary>导出选中模组为 zip（先由视图弹保存框）。</summary>
    public event Action<string>? RequestExportSelectedMods;

    /// <summary>导出要先让视图弹保存框（两端的文件框 API 不同），拿到路径再回到 <see cref="ExportInstanceAsync"/>。</summary>
    public event Action<InstanceModel>? RequestExportInstance;

    [RelayCommand]
    private void ExportSelectedMods()
    {
        var targets = EditingMods.Where(m => m.IsSelected).ToList();
        if (targets.Count == 0) return;

        var instName = EditingInstance?.Name ?? "mods";
        var safeName = string.Join("_", instName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (safeName.Length == 0) safeName = "mods";
        RequestExportSelectedMods?.Invoke($"{safeName}-mods-{DateTime.Now:yyyyMMdd}.zip");
    }

    public async Task ExportSelectedModsToZipAsync(string zipPath)
    {
        var targets = EditingMods.Where(m => m.IsSelected && File.Exists(m.FilePath)).ToList();
        if (targets.Count == 0 || string.IsNullOrWhiteSpace(zipPath)) return;

        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        try
        {
            await Task.Run(() =>
            {
                var dir = Path.GetDirectoryName(zipPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (File.Exists(zipPath)) File.Delete(zipPath);

                using var stream = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None);
                using var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create);
                var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var mod in targets)
                {
                    var entryName = Path.GetFileName(mod.FilePath);
                    if (!usedNames.Add(entryName)) continue;
                    var entry = archive.CreateEntry(entryName, System.IO.Compression.CompressionLevel.Optimal);
                    using var entryStream = entry.Open();
                    using var srcStream = File.OpenRead(mod.FilePath);
                    srcStream.CopyTo(entryStream);
                }
            });

            ShowBanner(string.Format(l.Get("instManage.mods.exportDone"), targets.Count, Path.GetFileName(zipPath)));
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(l.Get("instManage.mods.exportFailed"), ex.Message));
        }
    }

    [RelayCommand]
    private void AddModFile() => RequestAddModFile?.Invoke();

    [RelayCommand]
    private void AddResourcePackFile() => RequestAddResourcePackFile?.Invoke();

    /// <summary>把 .jar 拖进管理页窗口 = 加进 mods。复制语义与「添加模组」按钮一致，静默完成。</summary>
    public void AddModFilesFromDrop(IEnumerable<string> files)
    {
        if (CopyIntoInstanceFolder(files, EditingModsDirectory, ".jar")) RefreshEditingMods();
    }

    /// <summary>资源包页里拖 .zip = 加进 resourcepacks。</summary>
    public void AddResourcePackFilesFromDrop(IEnumerable<string> files)
    {
        if (CopyIntoInstanceFolder(files, EditingResourcePacksDirectory, ".zip")) RefreshEditingResourcePacks();
    }

    private bool CopyIntoInstanceFolder(IEnumerable<string> files, string targetDir, string extension)
    {
        var copied = false;
        try
        {
            Directory.CreateDirectory(targetDir);
            foreach (var file in files)
            {
                if (!file.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) continue;
                File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), overwrite: true);
                copied = true;
            }
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.addFileFailed"), ex.Message));
        }
        return copied;
    }

    // ==========================================================
    // 实例图标
    // ==========================================================

    /// <summary>图标那行在空闲时显示的说明（出错时会被换成具体的错误话）。</summary>
    private static string IconHintIdle => NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.icon.hintIdle");

    /// <summary>这个实例有没有自定义图标 —— 决定「重置」那颗按钮显不显示。</summary>
    public bool HasCustomIcon =>
        EditingInstance is { } model &&
        (!string.IsNullOrEmpty(model.Source.IconPreset) ||
         (!string.IsNullOrEmpty(model.Source.IconPath) && File.Exists(model.Source.IconPath)));

    /// <summary>图标那行的小字：平时是说明，选图失败时换成错误原因。</summary>
    [ObservableProperty]
    private string _instanceIconHint = IconHintIdle;

    /// <summary>图标选择浮层开没开。</summary>
    [ObservableProperty]
    private bool _isIconPickerOpen;

    /// <summary>
    /// 图标预设，<b>一个集合混排</b>：先三只加载器标志（Fabric / Quilt / NeoForge），
    /// 再接 <see cref="BlockIconKeys"/> 整张方块表（含铁砧 —— 它只是不进「按 id 散列」那个池子，
    /// 用户自己挑它是正当的）。合计 3 + 18 = 21 项，浮层按 7 列排成整三行。
    ///
    /// <para><b>为什么标志和方块混在一排</b>：分开摆会多出一行只有三个格子的空排，浮层白白高一截；
    /// 21 = 7×3 刚好铺满，顺序上标志在前、方块在后，认得出来谁是谁。</para>
    ///
    /// <para><b>方块取 128 而不是原图</b>：格子只有 32 DIP（200% 缩放要 64 物理像素），
    /// 18 张 1024 全上就是 18 × 4 MB 的位图，为了几十像素的缩略图不值得。128 供 32~128 像素
    /// 的格子都够用，一整套加起来才 1 MB 出头。真正上屏的实例图标走 <see cref="BlockIcon"/>，
    /// 那边是 1024 原图。<b>标志用原图</b>（80×80）：格子按 200% 缩放要 68 物理像素，
    /// 80 够用，放大反而发软。</para>
    ///
    /// <para>第一次用到时才建：21 张解码 + 缩放要两百多毫秒，别在建 VM 的时候干。</para>
    /// </summary>
    public ObservableCollection<BlockIconModel> IconPresets { get; } = new();

    /// <summary>预设格子里那张缩略图的边长。</summary>
    private const int IconPresetThumbSize = 128;

    private readonly object _iconPresetsGate = new();
    private Task<List<BlockIconModel>>? _iconPresetsWarmTask;
    private List<BlockIconModel>? _builtIconPresets;

    private List<BlockIconModel> BuildIconPresetsList()
    {
        var list = new List<BlockIconModel>(LoaderPresetSources.Length + BlockIconKeys.Length);
        foreach (var (name, label) in LoaderPresetSources)
        {
            if (BuiltinIcons.Load(name) is not { } logo) continue;
            list.Add(new BlockIconModel(LoaderPresetPrefix + name, $"{label} 标志", logo));
        }

        foreach (var key in BlockIconKeys)
        {
            if (BlockAssets.Load(key, IconPresetThumbSize) is not { } thumb) continue;
            list.Add(new BlockIconModel(key, BlockDisplayName(key), thumb));
        }

        return list;
    }

    /// <summary>在进入实例管理页时后台预解码 21 张图标缩略图，避免点击图标按钮时主线程卡顿。</summary>
    private void PrewarmIconPresets()
    {
        if (IconPresets.Count > 0) return;

        Task<List<BlockIconModel>> task;
        lock (_iconPresetsGate)
        {
            if (_builtIconPresets is { Count: > 0 })
            {
                PopulateIconPresets(_builtIconPresets);
                return;
            }
            if (_iconPresetsWarmTask is { IsCompleted: false }) return;
            _iconPresetsWarmTask = task = Task.Run(BuildIconPresetsList);
        }

        _ = task.ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully) return;
            lock (_iconPresetsGate)
            {
                _builtIconPresets = t.Result;
            }
            AppDispatcher.Current.Post(() =>
            {
                PopulateIconPresets(t.Result);
                SyncIconPresetSelection();
            });
        }, TaskScheduler.Default);
    }

    private void PopulateIconPresets(IReadOnlyList<BlockIconModel> items)
    {
        if (IconPresets.Count > 0) return;
        foreach (var item in items) IconPresets.Add(item);
    }

    private void EnsureIconPresets()
    {
        if (IconPresets.Count > 0) return;

        List<BlockIconModel>? ready;
        Task<List<BlockIconModel>>? running;
        lock (_iconPresetsGate)
        {
            ready = _builtIconPresets;
            running = _iconPresetsWarmTask;
        }

        if (ready is not null)
        {
            PopulateIconPresets(ready);
            return;
        }

        var built = running is not null ? running.GetAwaiter().GetResult() : BuildIconPresetsList();
        lock (_iconPresetsGate)
        {
            _builtIconPresets = built;
        }
        PopulateIconPresets(built);
    }

    /// <summary>
    /// 打开图标选择浮层；打开时顺手把「当前选的是哪个」标出来。
    ///
    /// <para><b>为什么只负责「开」不负责「关」</b>：浮层是 <c>StaysOpen=False</c> 的 Popup，
    /// 点到外面它会自己关掉并把 <see cref="IsIconPickerOpen"/> 写回 <c>false</c>；点铅笔那颗按钮
    /// 本身也算「点到外面」，Popup 会先关、再执行这个命令 —— 如果这里还做 toggle，就会立刻
    /// 重新打开，表现成「点了关不掉」。所以关闭只有两条路：点外面、选中一个图标。</para>
    /// </summary>
    [RelayCommand]
    private void OpenIconPicker()
    {
        EnsureIconPresets();
        SyncIconPresetSelection();
        IsIconPickerOpen = true;
    }

    /// <summary>把当前实例用的图标（如果是预设）在格子上标出来。</summary>
    private void SyncIconPresetSelection()
    {
        var key = EditingInstance?.Source.IconPreset;
        foreach (var preset in IconPresets) preset.IsSelected = preset.Key == key;
    }

    /// <summary>
    /// 把选中的预设方块设成实例图标。
    ///
    /// <para>写进元数据的是<b>键</b>（<see cref="Instance.IconPreset"/>），不往实例目录落图片：
    /// 图标本体就在程序集里，复制一份到磁盘只会多占空间、多一次解码，换资源版本后还会留下
    /// 孤儿旧图。落盘这条路只留给历史数据 —— 老版本存过的 <c>icon.png</c> 仍然认，
    /// 一旦选了预设就会被清掉。</para>
    /// </summary>
    [RelayCommand]
    private void SetInstanceIconPreset(BlockIconModel? preset)
    {
        if (EditingInstance is not { } model || preset is null) return;

        if (!_launcher.Instances.SetIconPreset(model.Source, preset.Key))
        {
            InstanceIconHint = "写不进实例元数据，检查一下磁盘权限。";
            return;
        }

        _iconCache.Remove(_launcher.Instances.IconPathFor(model.Source));
        model.IconBitmap = IconFor(model.Source);
        if (CurrentInstance is { } current && !ReferenceEquals(current, model)) current.IconBitmap = IconFor(current.Source);

        IsIconPickerOpen = false;
        InstanceIconHint = IconHintIdle;
        OnPropertyChanged(nameof(HasCustomIcon));
        SyncIconPresetSelection();
    }

    /// <summary>把用户选择的自定义图片保存为实例目录下的 <c>icon.png</c>（与其他启动器通用）。</summary>
    [RelayCommand]
    private void SetInstanceCustomIconPng(byte[]? pngBytes)
    {
        if (EditingInstance is not { } model || pngBytes is not { Length: > 0 }) return;

        var iconPath = _launcher.Instances.IconPathFor(model.Source);
        if (!_launcher.Instances.SetCustomIconBytes(model.Source, pngBytes))
        {
            InstanceIconHint = "写不进实例 icon.png，检查一下磁盘权限。";
            ShowBanner("保存自定义图标失败，请检查磁盘权限。");
            return;
        }

        _iconCache.Remove(iconPath);
        model.IconBitmap = IconFor(model.Source);
        if (CurrentInstance is { } current && !ReferenceEquals(current, model))
        {
            current.IconBitmap = IconFor(current.Source);
        }

        IsIconPickerOpen = false;
        InstanceIconHint = IconHintIdle;
        OnPropertyChanged(nameof(HasCustomIcon));
        SyncIconPresetSelection();
    }

    /// <summary>重置图标：清掉预设 / 旧的 icon.png，图标回到「跟着加载器走」。</summary>
    [RelayCommand]
    private void ResetInstanceIcon()
    {
        if (EditingInstance is not { } model) return;

        if (!_launcher.Instances.ClearIcon(model.Source))
        {
            InstanceIconHint = "删不掉旧的图标文件，检查一下磁盘权限。";
            return;
        }

        _iconCache.Remove(_launcher.Instances.IconPathFor(model.Source));
        model.IconBitmap = IconFor(model.Source);
        if (CurrentInstance is { } current && !ReferenceEquals(current, model)) current.IconBitmap = IconFor(current.Source);

        IsIconPickerOpen = false;
        InstanceIconHint = IconHintIdle;
        OnPropertyChanged(nameof(HasCustomIcon));
        SyncIconPresetSelection();
    }

    // ==========================================================
    // 所在地区
    // ==========================================================

    /// <summary>设置页里这一项的名字。挡切页要用到，别在各处重新拼字符串。</summary>
    private const string RegionTab = "地区";

    /// <summary>
    /// 设置里「地区」那一页显不显示 —— 跟 <see cref="RegionFeature"/> 走，
    /// <b>Release 构建里恒为 false</b>。
    /// </summary>
    public bool IsRegionVisible => RegionFeature.Enabled;

    /// <summary>
    /// 调试通道强制出来的地区，<b>只在内存里</b>。真值永远是 <c>LauncherSettings.Region</c>；
    /// 这一份只为「手上没有对应出口 IP 也要看到别的地区长什么样」而存在。
    /// </summary>
    private DetectedRegion? _regionOverride;

    /// <summary>上一次探测整个失败了（不是"探到但认不出"）。界面要如实说，别拿旧结果冒充新的。</summary>
    private bool _regionFailed;

    private DetectedRegion? EffectiveRegion => _regionOverride ?? _launcher.Settings.Region;

    [ObservableProperty]
    private bool _isRegionChecking;

    partial void OnIsRegionCheckingChanged(bool value)
    {
        OnPropertyChanged(nameof(RegionLabel));
        OnPropertyChanged(nameof(RegionHint));
    }

    /// <summary>地区那行的大字：「中国大陆 · 天津」；没探到就是「未知」。</summary>
    public string RegionLabel
    {
        get
        {
            if (EffectiveRegion is not { } region) return IsRegionChecking ? "正在检测…" : "未知";

            var name = string.IsNullOrWhiteSpace(region.Name) ? region.Code : region.Name;
            if (string.IsNullOrWhiteSpace(name)) name = "未知";

            return string.IsNullOrWhiteSpace(region.City) ? name : $"{name} · {region.City}";
        }
    }

    /// <summary>地区那行的小字：什么时候、由谁探的，以及"它到底依据什么判断"。</summary>
    public string RegionHint
    {
        get
        {
            if (IsRegionChecking) return "正在探测出口 IP 的注册地…";

            if (EffectiveRegion is not { } region)
            {
                return _regionFailed
                    ? "这次没探到（接口都不通），先按「未知」处理。"
                    : "还没探测过。依据是出口 IP 的注册地 —— 不读设备信息，也不做定位。";
            }

            var via = region.Source switch
            {
                "ipip" => "ipip",
                "cloudflare" => "Cloudflare",
                "ipwho.is" => "ipwho.is",
                "debug" => "调试通道（不写盘）",
                _ => region.Source,
            };

            var when = region.CheckedAt.ToString("yyyy-MM-dd HH:mm");
            var hint = $"{when} 由 {via} 探测，依据是出口 IP 的注册地，换网络会跟着变。";

            return _regionFailed ? $"这次没探到，下面是上次的结果。{hint}" : hint;
        }
    }

    /// <summary>
    /// 出口 IP 在中国大陆。**这是后续"按地区给不给某些内容"的唯一判断依据** ——
    /// 港澳台按国内口径单独成区（HK / MO / TW），不算大陆。
    /// </summary>
    public bool IsMainlandChina => EffectiveRegion?.Code == "CN";

    /// <summary>重新探一次。探失败不清空上一次的结果，只在提示里说明。</summary>
    [RelayCommand]
    private async Task RefreshRegionAsync()
    {
#if DEBUG
        if (IsRegionChecking) return;

        IsRegionChecking = true;
        try
        {
            var detected = await RegionProbe.DetectAsync();

            if (detected is null)
            {
                _regionFailed = true;
                return;
            }

            _regionFailed = false;
            _regionOverride = null;
            _launcher.Settings.Region = new DetectedRegion
            {
                Code = detected.Code,
                Name = detected.Name,
                City = detected.City,
                CheckedAt = DateTime.Now,
                Source = detected.Source,
            };
            _launcher.Settings.Save();
        }
        finally
        {
            IsRegionChecking = false;
            OnPropertyChanged(nameof(RegionLabel));
            OnPropertyChanged(nameof(RegionHint));
            OnPropertyChanged(nameof(IsMainlandChina));
            if (IsMainlandChina && !_launcher.Settings.UserSelectedSources)
                ApplyAutoSelectedSource(SourceKind.Bmclapi);
        }
#else
        // Release 里这块功能整个关着（见 RegionFeature）。命令本身留着，免得 XAML 里的
        // 绑定报"找不到命令"；但一个字都不往网络上发。
        await Task.CompletedTask;
#endif
    }

    /// <summary>
    /// 启动时探一次：没存过、或者存的那次已经超过一周才动。地区只影响"按地区提供哪些内容"，
    /// 探不到也不影响启动，所以不 await、不挡路。
    ///
    /// <para><b>Release 里这个方法体是空的</b>：这块功能整个关着（<see cref="RegionFeature"/>），
    /// 发版不该因为一个还没开放的设置项偷偷请求第三方 IP 接口。用 <c>#if</c> 而不是
    /// <c>if (!RegionFeature.Enabled) return;</c>，是因为 const 折叠之后那句 return 在 Debug 里
    /// 永远到不了，编译器会报 CS0162「无法访问的代码」。</para>
    /// </summary>
    private void StartRegionProbe()
    {
#if DEBUG
        var saved = _launcher.Settings.Region;
        if (saved is null || DateTime.Now - saved.CheckedAt > TimeSpan.FromDays(7)) _ = RefreshRegionAsync();
#endif
    }

    /// <summary>
    /// 调试通道用：把地区强制成某个值（传空串恢复成真实探测结果）。<b>不写 settings.json</b> ——
    /// 它只是让手上这台机器也能看到「日本 / 美国 / 未知」这些分支，不改用户的真实记录。
    /// </summary>
    public string ForceRegionForDebug(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            _regionOverride = null;
        }
        else
        {
            var upper = code.Trim().ToUpperInvariant();
            _regionOverride = new DetectedRegion
            {
                Code = upper,
                Name = RegionProbe.NameOf(upper),
                City = null,
                CheckedAt = DateTime.Now,
                Source = "debug",
            };
        }

        _regionFailed = false;
        OnPropertyChanged(nameof(RegionLabel));
        OnPropertyChanged(nameof(RegionHint));
        OnPropertyChanged(nameof(IsMainlandChina));
        return RegionLabel;
    }

    partial void OnEditingInstanceChanged(InstanceModel? value)
    {
        OnPropertyChanged(nameof(IsEditingCurrentInstance));
        OnPropertyChanged(nameof(ConfigInstPinned));
        OnPropertyChanged(nameof(EditingPinActionText));
        EditingResourcePackCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.rp.countFmt"), EditingResourcePacks.Count);
        EditingWorldCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.worlds.countFmt"), EditingWorlds.Count);
        var enabledModCount = EditingMods.Count(m => m.IsEnabled);
        EditingModCountText = EditingMods.Count == enabledModCount
            ? string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.countFmt"), EditingMods.Count)
            : string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.countEnabledFmt"), enabledModCount, EditingMods.Count);
        OnPropertyChanged(nameof(EditingGameDirectory));
        OnPropertyChanged(nameof(EditingSavesDirectory));
        OnPropertyChanged(nameof(EditingModsDirectory));
        OnPropertyChanged(nameof(EditingResourcePacksDirectory));
        OnPropertyChanged(nameof(EditingShaderPacksDirectory));
        EditingShaderPackCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.sp.countFmt"), EditingShaderPacks.Count);
        NotifyInstanceCapabilityTabs();
        EnsureValidConfigTab();
        OnPropertyChanged(nameof(EditingVersionSummary));
        OnPropertyChanged(nameof(EditingHeroSubtitle));
        OnPropertyChanged(nameof(HasCustomIcon));
        InstanceIconHint = IconHintIdle;
        IsIconPickerOpen = false;
        IsRenamingInstance = false;
        SyncIconPresetSelection();
    }

    /// <summary>返回实例列表页。字段都是改动即存，这里只剩一件事：名称被清空时救回来。</summary>
    [RelayCommand]
    private void BackToInstances()
    {
        RestoreInstanceNameIfCleared();
        CurrentPage = "instances";
    }

    public bool ConfigInstPinned
    {
        get => EditingInstance?.IsPinned == true;
        set
        {
            if (EditingInstance is not { } instance || instance.IsPinned == value) return;
            SetInstancePinned(instance, value);
        }
    }

    public string EditingPinActionText => NegiCraftLauncher.Core.Localization.Loc.Current.Get(ConfigInstPinned ? "inst.unpin" : "inst.pin");

    [RelayCommand]
    private void TogglePinInstance(InstanceModel instance) =>
        SetInstancePinned(instance, !instance.IsPinned);

    [RelayCommand]
    private void TogglePinEditingInstance()
    {
        if (EditingInstance is not { } instance) return;
        SetInstancePinned(instance, !instance.IsPinned);
    }

    private void SetInstancePinned(InstanceModel instance, bool pinned)
    {
        if (!_launcher.Instances.SetPinned(instance.Id, pinned)) return;
        instance.Refresh();
        ApplyInstanceFilter();
        if (ReferenceEquals(EditingInstance, instance))
        {
            OnPropertyChanged(nameof(ConfigInstPinned));
            OnPropertyChanged(nameof(EditingPinActionText));
        EditingResourcePackCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.rp.countFmt"), EditingResourcePacks.Count);
        EditingWorldCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.worlds.countFmt"), EditingWorlds.Count);
        var enabledModCount = EditingMods.Count(m => m.IsEnabled);
        EditingModCountText = EditingMods.Count == enabledModCount
            ? string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.countFmt"), EditingMods.Count)
            : string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.countEnabledFmt"), enabledModCount, EditingMods.Count);
        }
    }

    /// <summary>设为当前实例。</summary>
    [RelayCommand]
    private void MakeEditingInstanceCurrent()
    {
        if (EditingInstance is not { } instance) return;

        MakeCurrentInstance(instance);
        OnPropertyChanged(nameof(IsEditingCurrentInstance));
    }

    /// <summary>从管理页启动当前正在编辑的实例，启动后返回首页。</summary>
    [RelayCommand]
    private async Task LaunchEditingInstanceAsync()
    {
        if (EditingInstance is not { } instance) return;

        RestoreInstanceNameIfCleared();
        await LaunchInstanceAsync(instance);
    }

    /// <summary>删除当前正在编辑的实例。确认之前不跳页 —— 取消的人不该被踢出编辑现场。</summary>
    [RelayCommand]
    private async Task DeleteEditingInstanceAsync()
    {
        if (EditingInstance is not { } instance) return;

        await DeleteInstanceAsync(instance);
        if (_launcher.Instances.Find(instance.Id) is null) CurrentPage = "instances";
    }

    [RelayCommand]
    private void OpenInstanceConfig(InstanceModel instance)
    {
        IsInstPopOpen = false;
        RefreshSystemMemory();

        // 装填字段期间别触发自动保存 —— 那只是把旧值原样写回去。
        _suppressInstAutosave = true;
        try
        {
            EditingInstance = instance;
            ConfigInstName = instance.Name;
            ConfigInstIsolated = instance.Isolated;
            ConfigInstJavaPath = instance.JavaPath;
            var javaMode = instance.Source.JavaMode
                ?? (!string.IsNullOrWhiteSpace(instance.JavaPath) ? "specific" : "global");
            SelectedInstJavaMode = InstJavaModeChoices.FirstOrDefault(c => c.Value == javaMode) ?? InstJavaModeChoices[0];
            ConfigInstCustomJava = javaMode == "specific";

            ConfigInstCustomMemory = instance.MaxMemoryMb.HasValue;
            ConfigInstMemoryGb = instance.MaxMemoryMb.HasValue
                ? Math.Clamp(instance.MaxMemoryMb.Value / 1024, 1, 32)
                : MaxMemoryGb;
            ConfigInstMemoryGb = Math.Clamp(ConfigInstMemoryGb, 1, Math.Max(1, SystemMemoryMaxSliderGb));

            ConfigInstExtraJvmArgs = instance.ExtraJvmArguments ?? "";
            ConfigInstExtraGameArgs = instance.Source.ExtraGameArguments ?? "";
            var gc = instance.Source.GcStrategy ?? "global";
            SelectedInstGcOption = InstGcChoices.FirstOrDefault(c => c.Value == gc) ?? InstGcChoices[0];
            ConfigInstPreLaunchCmd = instance.Source.PreLaunchCommand ?? "";
            ConfigInstPostExitCmd = instance.Source.PostExitCommand ?? "";
            ConfigInstPreallocate = instance.PreallocateMemory;
            ConfigInstVerifyIntegrity = instance.Source.VerifyIntegrity;
            var winMode = instance.Source.WindowMode
                ?? (instance.WindowWidth.HasValue || instance.WindowHeight.HasValue ? "custom" : "default");
            SelectedInstWindowMode = InstWindowModeChoices.FirstOrDefault(c => c.Value == winMode) ?? InstWindowModeChoices[0];
            ConfigInstCustomResolution = winMode == "custom";
            ConfigInstWidthText = instance.WindowWidth?.ToString(CultureInfo.InvariantCulture) ?? "";
            ConfigInstHeightText = instance.WindowHeight?.ToString(CultureInfo.InvariantCulture) ?? "";
            IsAdvancedInstSettingsOpen = false;
        }
        finally
        {
            _suppressInstAutosave = false;
        }

        NotifyMemoryVisuals();
        RefreshInstJavaOptions();
        OnPropertyChanged(nameof(DefaultResolutionHint));
        IsInstJavaChooserOpen = false;
        IsIconPickerOpen = false;
        InstanceIconHint = IconHintIdle;
        ConfigTab = "概览";
        ModSearch = "";
        ModStatusFilter = "全部";
        ResourcePackSearch = "";
        ShaderPackSearch = "";
        WorldSearch = "";
        PrewarmIconPresets();
        RefreshInstanceManageData();
        _ = RefreshInstanceStatsAsync();

        CurrentPage = "instance_manage";
    }

    /// <summary>
    /// 显式「保存配置」。WPF 端已改成改动即存、按钮撤掉；Avalonia 端还留着那两颗按钮，
    /// 命令因此保留 —— 走的还是同一条落盘路。
    /// </summary>
    [RelayCommand]
    private void SaveEditingInstance() => SaveEditingInstanceInternal();

    [RelayCommand]
    private void CloseInstanceConfig()
    {
        IsInstConfigOpen = false;
        CurrentPage = "instances";
    }

    /// <summary>
    /// 名称被清空时自动保存会整段跳过（空名存不进去），返回/启动前把旧名字填回去并补一次保存，
    /// 免得「名字没打完就点返回」把内存、Java 那些改动一起带走。
    /// </summary>
    private void RestoreInstanceNameIfCleared()
    {
        if (EditingInstance is not { } instance) return;
        if (!string.IsNullOrWhiteSpace(ConfigInstName)) return;

        _suppressInstAutosave = true;
        ConfigInstName = instance.Name;
        _suppressInstAutosave = false;
        SaveEditingInstanceInternal();
    }

    /// <summary>改动即存：管理页里任何字段变了就走这里，静默落盘，只在失败时开口。</summary>
    private void AutosaveInstance()
    {
        if (_suppressInstAutosave || EditingInstance is null) return;
        if (string.IsNullOrWhiteSpace(ConfigInstName)) return;   // 打字中间态，离开页面时会救回来

        SaveEditingInstanceInternal();

        // 「独立 Java」勾着但没选路径：存进去的是空 = 跟随全局。把勾选态同步回来，别让它撒谎。
        if (ConfigInstCustomJava && string.IsNullOrWhiteSpace(ConfigInstJavaPath))
        {
            _suppressInstAutosave = true;
            ConfigInstCustomJava = false;
            ConfigInstJavaLabel = "跟随全局设置";
            _suppressInstAutosave = false;
        }
    }

    /// <summary>切版本隔离前问一句：文件不搬家，存档和模组会「看起来没了」。</summary>
    private async Task HandleIsolatedToggleAsync(bool value)
    {
        if (_suppressInstAutosave || EditingInstance is not { } instance) return;
        if (value == instance.Isolated) return;   // 程序化回拨，不是用户的选择

        var oldDir = _launcher.Instances.GameDirectoryFor(instance.Source);
        if (!GameDirHasContent(oldDir))
        {
            // 两边都空，切了也没损失。
            AutosaveInstance();
            RefreshInstanceManageData();
            return;
        }

        var answer = await ShowDialogAsync("版本隔离",
            $"切换后，已有的存档与模组仍留在原来的目录，不会跟着移动。\n要把「{instance.Name}」切换为{(value ? "独立存放" : "共用目录")}吗？",
            null, null, "切换");
        if (answer is null)
        {
            _suppressInstAutosave = true;
            ConfigInstIsolated = instance.Isolated;
            _suppressInstAutosave = false;
            return;
        }

        AutosaveInstance();
        // 目录换了，模组 / 世界 / 资源包三张列表得跟着换，不然同一页里路径和内容互相矛盾。
        RefreshInstanceManageData();
    }

    private static bool GameDirHasContent(string dir)
    {
        foreach (var sub in new[] { "saves", "mods", "resourcepacks" })
        {
            var path = Path.Combine(dir, sub);
            try
            {
                if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any()) return true;
            }
            catch { }
        }
        return false;
    }

    private bool SaveEditingInstanceInternal()
    {
        if (EditingInstance is null) return false;

        var name = ConfigInstName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.instanceNameEmpty"));
            return false;
        }

        var javaMode = SelectedInstJavaMode.Value;
        var javaPath = javaMode == "specific" && !string.IsNullOrWhiteSpace(ConfigInstJavaPath)
            ? ConfigInstJavaPath
            : null;
        var maxMemoryMb = ConfigInstCustomMemory
            ? (int?)(Math.Clamp(ConfigInstMemoryGb, 1, Math.Max(1, SystemMemoryMaxSliderGb)) * 1024)
            : null;

        var windowMode = SelectedInstWindowMode.Value;
        var windowWidth = windowMode == "custom" ? ParseWindowEdge(ConfigInstWidthText) : null;
        var windowHeight = windowMode == "custom" ? ParseWindowEdge(ConfigInstHeightText) : null;

        _launcher.Instances.Update(
            EditingInstance.Id, name, ConfigInstIsolated, javaPath, maxMemoryMb,
            ConfigInstExtraJvmArgs, ConfigInstPreallocate, windowWidth, windowHeight,
            ConfigInstVerifyIntegrity,
            javaMode: javaMode,
            windowMode: windowMode,
            extraGameArguments: ConfigInstExtraGameArgs,
            gcStrategy: SelectedInstGcOption.Value,
            preLaunchCommand: ConfigInstPreLaunchCmd,
            postExitCommand: ConfigInstPostExitCmd);
        EditingInstance.Refresh();

        ApplyInstanceFilter();
        OnPropertyChanged(nameof(EditingHeroSubtitle));
        if (CurrentInstance?.Id == EditingInstance.Id)
        {
            CurrentInstance.Refresh();
        }

        return true;
    }

    /// <summary>分辨率框里的一边：纯数字才算，范围由 <see cref="GameWindowSize.Sanitise"/> 把关，不像话的都是 <c>null</c>。</summary>
    private static int? ParseWindowEdge(string text) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var edge)
            ? GameWindowSize.Sanitise(edge)
            : null;

    [RelayCommand]
    private void RefreshInstanceManageData()
    {
        RefreshEditingMods();
        RefreshEditingResourcePacks();
        RefreshEditingShaderPacks();
        RefreshEditingWorlds();
        RefreshEditingScreenshots();
        RefreshEditingServers();
        if (ConfigTab == "服务器" && EditingServers.Count > 0)
            _ = PingAllServersAsync();
        EditingInstance?.Refresh();
    }

    [RelayCommand]
    private void OpenEditingResourcePacks()
    {
        if (EditingInstance is null) return;
        var dir = EditingResourcePacksDirectory;
        try { Directory.CreateDirectory(dir); } catch { }
        OpenFolder(dir);
    }

    [RelayCommand]
    private void OpenEditingSaves()
    {
        if (EditingInstance is null) return;
        var dir = EditingSavesDirectory;
        try { Directory.CreateDirectory(dir); } catch { }
        OpenFolder(dir);
    }

    [RelayCommand]
    private void OpenWorldFolder(WorldItemModel item) => OpenFolder(item.FolderPath);

    [RelayCommand]
    private void OpenResourcePackLocation(ResourcePackItemModel item)
    {
        var path = item.FilePath;
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (item.IsDirectory)
            {
                OpenFolder(path);
                return;
            }
            if (OperatingSystem.IsWindows() && File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
                return;
            }
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir)) OpenFolder(dir);
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.openLocationFailed"), ex.Message));
        }
    }

    [ObservableProperty]
    private bool _isModDetailOpen;

    [ObservableProperty]
    private ModItemModel? _selectedModDetail;

    [RelayCommand]
    private void OpenModDetail(ModItemModel item)
    {
        SelectedModDetail = item;
        IsModDetailOpen = true;
    }

    [RelayCommand]
    private void CloseModDetail() => IsModDetailOpen = false;

    [RelayCommand]
    private void OpenModLocation(ModItemModel item)
    {
        var path = item.FilePath;
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (OperatingSystem.IsWindows() && File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
                return;
            }
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir)) OpenFolder(dir);
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.openLocationFailed"), ex.Message));
        }
    }

    [RelayCommand]
    private void ToggleMod(ModItemModel item)
    {
        try
        {
            var oldPath = item.FilePath;
            if (!File.Exists(oldPath)) return;

            // 先算目标路径、后改 UI 状态：改名一抛异常，勾选框不能停在和磁盘相反的那一格。
            var disabling = item.IsEnabled;
            string newPath = disabling
                ? oldPath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                    ? oldPath
                    : oldPath + ".disabled"
                : oldPath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                    ? oldPath[..^9]
                    : oldPath;

            if (!string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(newPath)) File.Delete(newPath);
                File.Move(oldPath, newPath);
                item.FilePath = newPath;
                item.FileName = Path.GetFileName(newPath);
            }

            item.IsEnabled = !disabling;

            var enabledCount = EditingMods.Count(m => m.IsEnabled);
            EditingModCountText = EditingMods.Count == enabledCount
                ? string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.countFmt"), EditingMods.Count)
                : string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.countEnabledFmt"), enabledCount, EditingMods.Count);
            OnPropertyChanged(nameof(EditingModCountText));
            if (ModStatusFilter != "全部")
            {
                if (item.IsSelected)
                {
                    item.IsSelected = false;
                    NotifyModSelectionChanged();
                }
                ApplyModFilter();
            }
            EditingInstance?.Refresh();
        }
        catch (Exception ex)
        {
            ShowBanner($"更改模组状态失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task DeleteModAsync(ModItemModel item)
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        var ok = await ShowDialogAsync(l.Get("dialog.deleteMod"), string.Format(l.Get("dialog.deleteModMsg"), item.DisplayName), null, null, l.Get("common.delete"));
        if (ok is null) return;

        try
        {
            RecycleBin.Delete(item.FilePath);
            if (ReferenceEquals(SelectedModDetail, item)) IsModDetailOpen = false;
            EditingMods.Remove(item);
            FilteredEditingMods.Remove(item);
            var enabledCount = EditingMods.Count(m => m.IsEnabled);
            EditingModCountText = EditingMods.Count == enabledCount
                ? string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.countFmt"), EditingMods.Count)
                : string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.countEnabledFmt"), enabledCount, EditingMods.Count);
            OnPropertyChanged(nameof(EditingModCountText));
            OnPropertyChanged(nameof(HasEditingMods));
            OnPropertyChanged(nameof(HasFilteredEditingMods));
            NotifyModSelectionChanged();
            EditingInstance?.Refresh();
        }
        catch (Exception ex)
        {
            ShowBanner($"删除模组失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task DeleteResourcePackAsync(ResourcePackItemModel item)
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        var ok = await ShowDialogAsync(l.Get("dialog.deleteRp"), string.Format(l.Get("dialog.deleteRpMsg"), item.Name), null, null, l.Get("common.delete"));
        if (ok is null) return;

        try
        {
            RecycleBin.Delete(item.FilePath);
            EditingResourcePacks.Remove(item);
            EditingResourcePackCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.rp.countFmt"), EditingResourcePacks.Count);
            OnPropertyChanged(nameof(EditingResourcePackCountText));
            OnPropertyChanged(nameof(HasEditingResourcePacks));
            ApplyResourcePackFilter();
        }
        catch (Exception ex)
        {
            ShowBanner($"删除资源包失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task DeleteWorldAsync(WorldItemModel item)
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        var ok = await ShowDialogAsync(l.Get("dialog.deleteWorld"), string.Format(l.Get("dialog.deleteWorldMsg"), item.Name), null, null, l.Get("common.delete"));
        if (ok is null) return;

        try
        {
            RecycleBin.Delete(item.FolderPath);
            EditingWorlds.Remove(item);
            EditingWorldCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.worlds.countFmt"), EditingWorlds.Count);
            OnPropertyChanged(nameof(EditingWorldCountText));
            OnPropertyChanged(nameof(HasEditingWorlds));
            ApplyWorldFilter();
        }
        catch (Exception ex)
        {
            ShowBanner($"删除世界失败：{ex.Message}");
        }
    }

    private void RefreshEditingMods()
    {
        _modScanCts?.Cancel();
        _modScanCts?.Dispose();
        _modScanCts = null;
        _lastSelectedMod = null;

        if (EditingInstance is null)
        {
            EditingMods.ReplaceAll([]);
            FilteredEditingMods.ReplaceAll([]);
            EditingModCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.countFmt"), 0);
            OnPropertyChanged(nameof(EditingModCountText));
            OnPropertyChanged(nameof(HasEditingMods));
            OnPropertyChanged(nameof(HasFilteredEditingMods));
            NotifyModSelectionChanged();
            return;
        }

        var dir = EditingModsDirectory;
        EditingMods.ReplaceAll([]);
        FilteredEditingMods.ReplaceAll([]);
        EditingModCountText = Directory.Exists(dir)
            ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.scanning")
            : string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.countFmt"), 0);
        OnPropertyChanged(nameof(EditingModCountText));
        OnPropertyChanged(nameof(HasEditingMods));
        OnPropertyChanged(nameof(HasFilteredEditingMods));
        NotifyModSelectionChanged();

        if (!Directory.Exists(dir)) return;

        var cts = new CancellationTokenSource();
        _modScanCts = cts;
        var ct = cts.Token;

        _ = Task.Run(() =>
        {
            var models = new List<ModItemModel>();
            var pending = new List<(ModItemModel Model, string Stamp, bool NeedMeta, bool NeedIcon, string CleanBase)>();

            try
            {
                var files = Directory.GetFiles(dir);
                Array.Sort(files, (a, b) => string.Compare(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase));

                foreach (var file in files)
                {
                    if (ct.IsCancellationRequested) return;
                    var ext = Path.GetExtension(file);
                    var name = Path.GetFileName(file);
                    var isJar = ext.Equals(".jar", StringComparison.OrdinalIgnoreCase);
                    var isDisabled = name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ||
                                     ext.Equals(".disabled", StringComparison.OrdinalIgnoreCase);
                    if (!isJar && !isDisabled) continue;

                    FileInfo fi;
                    try { fi = new FileInfo(file); }
                    catch { continue; }

                    var cleanName = isDisabled && name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                        ? name[..^9]
                        : name;
                    var cleanBase = Path.GetFileNameWithoutExtension(cleanName);
                    var stamp = $"{fi.Length}:{fi.LastWriteTimeUtc.Ticks}";

                    ModMeta? cachedMeta = null;
                    var hasMeta = false;
                    lock (_modMetaCache)
                    {
                        if (_modMetaCache.TryGetValue(file, out var m) && m.Stamp == stamp)
                        {
                            cachedMeta = m.Meta;
                            hasMeta = true;
                        }
                    }

                    PixelBuffer? cachedIcon = null;
                    var hasIcon = false;
                    lock (_itemIconCache)
                    {
                        if (_itemIconCache.TryGetValue(file, out var ic) && ic.Stamp == stamp)
                        {
                            cachedIcon = ic.Bitmap;
                            hasIcon = true;
                        }
                    }

                    var model = new ModItemModel(
                        hasMeta ? (cachedMeta?.Name ?? cleanBase) : cleanBase,
                        hasMeta ? cachedMeta?.Version : null)
                    {
                        FilePath = file,
                        FileName = name,
                        IsEnabled = !isDisabled,
                        FileSizeText = FormatFileSize(fi.Length),
                        ModifiedTimeText = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                        IconEntry = cachedMeta?.IconEntry,
                        IconBitmap = cachedIcon,
                    };
                    models.Add(model);
                    if (!hasMeta || !hasIcon) pending.Add((model, stamp, !hasMeta, !hasIcon, cleanBase));
                }
            }
            catch { }

            if (ct.IsCancellationRequested) return;

            AppDispatcher.Current.Post(() =>
            {
                if (ct.IsCancellationRequested) return;
                EditingMods.ReplaceAll(models);
                var enabledCount = models.Count(m => m.IsEnabled);
                EditingModCountText = models.Count == enabledCount
                    ? string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.countFmt"), models.Count)
                    : string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.countEnabledFmt"), enabledCount, models.Count);
                OnPropertyChanged(nameof(EditingModCountText));
                OnPropertyChanged(nameof(HasEditingMods));
                ApplyModFilter();
                NotifyModSelectionChanged();
                if (EditingInstance is { } editingInst)
                {
                    ApplyCachedModUpdatesToEditingMods(editingInst);
                    EnsureModUpdatesCheckedForEditingInstance(editingInst);
                }
            });

            if (pending.Count == 0) return;

            var batch = new List<(ModItemModel Model, ModMeta? Meta, bool ApplyMeta, PixelBuffer? Icon, bool ApplyIcon, string CleanBase)>(16);
            foreach (var entry in pending)
            {
                if (ct.IsCancellationRequested) return;

                var (meta, iconBytes) = ModMetaReader.ReadWithIcon(entry.Model.FilePath);
                PixelBuffer? icon = null;
                if (entry.NeedIcon && iconBytes is { Length: > 0 })
                {
                    try
                    {
                        icon = PixelBuffer.Downsample(PngCodec.Decode(iconBytes).ToPixelBuffer(), 128);
                    }
                    catch { }
                }

                if (entry.NeedMeta)
                {
                    lock (_modMetaCache) _modMetaCache[entry.Model.FilePath] = (entry.Stamp, meta);
                }
                if (entry.NeedIcon)
                {
                    lock (_itemIconCache) _itemIconCache[entry.Model.FilePath] = (entry.Stamp, icon);
                }

                batch.Add((entry.Model, meta, entry.NeedMeta, icon, entry.NeedIcon && icon is not null, entry.CleanBase));
                if (batch.Count >= 16)
                {
                    FlushModMetaBatch(batch, ct);
                    batch = new List<(ModItemModel, ModMeta?, bool, PixelBuffer?, bool, string)>(16);
                }
            }

            if (batch.Count > 0) FlushModMetaBatch(batch, ct);
        }, ct);
    }

    private void FlushModMetaBatch(
        List<(ModItemModel Model, ModMeta? Meta, bool ApplyMeta, PixelBuffer? Icon, bool ApplyIcon, string CleanBase)> batch,
        CancellationToken ct)
    {
        AppDispatcher.Current.Post(() =>
        {
            if (ct.IsCancellationRequested) return;
            var metaChanged = false;
            foreach (var item in batch)
            {
                if (item.ApplyMeta)
                {
                    item.Model.DisplayName = item.Meta?.Name ?? item.CleanBase;
                    item.Model.ModVersionText = item.Meta?.Version ?? "";
                    item.Model.IconEntry = item.Meta?.IconEntry;
                    item.Model.ModId = item.Meta?.Id ?? "";
                    item.Model.Description = item.Meta?.Description ?? "";
                    item.Model.AuthorsText = item.Meta?.Authors is { Count: > 0 } authors
                        ? string.Join(", ", authors)
                        : "";
                    item.Model.CategoryKey = ModCategorizer.KeyOf(ModCategorizer.Classify(
                        item.Meta?.Id,
                        item.Model.DisplayName,
                        item.Model.FileName,
                        item.Meta?.Description));
                    metaChanged = true;
                }
                if (item.ApplyIcon) item.Model.IconBitmap = item.Icon;
            }
            if (metaChanged && (!string.IsNullOrWhiteSpace(ModSearch) || ModCategoryFilter != "all")) ApplyModFilter();
        });
    }

    private void ApplyModFilter()
    {
        var q = ModSearch.Trim();
        IEnumerable<ModItemModel> matches = EditingMods;

        if (ModStatusFilter == "已启用")
            matches = matches.Where(m => m.IsEnabled);
        else if (ModStatusFilter == "已禁用")
            matches = matches.Where(m => !m.IsEnabled);

        if (!string.IsNullOrWhiteSpace(ModCategoryFilter) && ModCategoryFilter != "all")
            matches = matches.Where(m => string.Equals(m.CategoryKey, ModCategoryFilter, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrEmpty(q))
            matches = matches.Where(m =>
                m.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.FileName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.ModId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Description.Contains(q, StringComparison.OrdinalIgnoreCase));

        FilteredEditingMods.ReplaceAll(matches);
        OnPropertyChanged(nameof(HasFilteredEditingMods));
        OnPropertyChanged(nameof(SelectAllModsButtonText));
    }

    private void RefreshEditingResourcePacks()
    {
        EditingResourcePacks.Clear();
        if (EditingInstance is null)
        {
            FilteredEditingResourcePacks.Clear();
            EditingResourcePackCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.rp.countFmt"), 0);
            OnPropertyChanged(nameof(HasEditingResourcePacks));
            OnPropertyChanged(nameof(HasFilteredEditingResourcePacks));
            return;
        }

        var dir = EditingResourcePacksDirectory;
        if (Directory.Exists(dir))
        {
            try
            {
                foreach (var sub in Directory.GetDirectories(dir).OrderBy(d => Path.GetFileName(d)))
                {
                    var di = new DirectoryInfo(sub);
                    EditingResourcePacks.Add(new ResourcePackItemModel
                    {
                        FilePath = sub,
                        Name = di.Name,
                        IsDirectory = true,
                        SizeText = "",
                        ModifiedTimeText = di.LastWriteTime.ToString("yyyy-MM-dd HH:mm")
                    });
                }

                foreach (var file in Directory.GetFiles(dir, "*.zip").OrderBy(f => Path.GetFileName(f)))
                {
                    var fi = new FileInfo(file);
                    EditingResourcePacks.Add(new ResourcePackItemModel
                    {
                        FilePath = file,
                        Name = fi.Name,
                        IsDirectory = false,
                        SizeText = FormatFileSize(fi.Length),
                        ModifiedTimeText = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm")
                    });
                }
            }
            catch { }
        }

        EditingResourcePackCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.rp.countFmt"), EditingResourcePacks.Count);
        OnPropertyChanged(nameof(EditingResourcePackCountText));
        OnPropertyChanged(nameof(HasEditingResourcePacks));
        ApplyResourcePackFilter();
        QueueResourcePackIconsLoad(EditingResourcePacks.ToList());
    }

    private void ApplyResourcePackFilter()
    {
        var q = ResourcePackSearch.Trim();
        var matches = string.IsNullOrEmpty(q)
            ? EditingResourcePacks
            : EditingResourcePacks.Where(p =>
                p.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.Description.Contains(q, StringComparison.OrdinalIgnoreCase));

        FilteredEditingResourcePacks.ReplaceAll(matches);
        OnPropertyChanged(nameof(HasFilteredEditingResourcePacks));
    }

    private void RefreshEditingWorlds()
    {
        EditingWorlds.Clear();
        if (EditingInstance is null)
        {
            FilteredEditingWorlds.Clear();
            EditingWorldCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.worlds.countFmt"), 0);
            OnPropertyChanged(nameof(HasEditingWorlds));
            OnPropertyChanged(nameof(HasFilteredEditingWorlds));
            return;
        }

        var dir = EditingSavesDirectory;
        if (Directory.Exists(dir))
        {
            try
            {
                foreach (var sub in Directory.GetDirectories(dir).OrderByDescending(d => Directory.GetLastWriteTime(d)))
                {
                    var di = new DirectoryInfo(sub);
                    EditingWorlds.Add(new WorldItemModel
                    {
                        FolderPath = sub,
                        FolderName = di.Name,
                        Name = ModMetaReader.StripFormattingCodes(di.Name).Trim() is { Length: > 0 } clean ? clean : di.Name,
                        LastPlayedText = di.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                        SizeText = ""
                    });
                }
            }
            catch { }
        }

        EditingWorldCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.worlds.countFmt"), EditingWorlds.Count);
        OnPropertyChanged(nameof(EditingWorldCountText));
        OnPropertyChanged(nameof(HasEditingWorlds));
        ApplyWorldFilter();
        QueueWorldIconsLoad(EditingWorlds.ToList());
    }

    private void ApplyWorldFilter()
    {
        var q = WorldSearch.Trim();
        var matches = string.IsNullOrEmpty(q)
            ? EditingWorlds
            : EditingWorlds.Where(w =>
                w.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                w.FolderName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                w.GameModeText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                w.VersionText.Contains(q, StringComparison.OrdinalIgnoreCase));

        FilteredEditingWorlds.ReplaceAll(matches);
        OnPropertyChanged(nameof(HasFilteredEditingWorlds));
    }

    private void QueueResourcePackIconsLoad(IReadOnlyList<ResourcePackItemModel> items)
    {
        _rpIconCts?.Cancel();
        _rpIconCts?.Dispose();
        _rpIconCts = null;
        if (items.Count == 0) return;

        var cts = new CancellationTokenSource();
        _rpIconCts = cts;
        var ct = cts.Token;

        _ = Task.Run(() =>
        {
            var updates = new List<(ResourcePackItemModel Item, string? Description, string? DirSize, PixelBuffer? Bitmap)>();
            foreach (var item in items)
            {
                if (ct.IsCancellationRequested) return;
                var (desc, iconBytes) = ModMetaReader.ReadResourcePackInfo(item.FilePath);
                var bmp = DecodeOrCacheItemIcon(item.FilePath, item.IsDirectory, iconBytes);
                var dirSize = item.IsDirectory ? FormatFileSize(ModMetaReader.GetDirectorySize(item.FilePath)) : null;
                if (desc is not null || bmp is not null || dirSize is not null)
                {
                    updates.Add((item, desc, dirSize, bmp));
                }
            }
            if (updates.Count == 0 || ct.IsCancellationRequested) return;
            AppDispatcher.Current.Post(() =>
            {
                if (ct.IsCancellationRequested) return;
                var textChanged = false;
                foreach (var (item, desc, dirSize, bmp) in updates)
                {
                    if (desc is not null)
                    {
                        item.Description = desc;
                        textChanged = true;
                    }
                    if (dirSize is not null) item.SizeText = dirSize;
                    if (bmp is not null) item.IconBitmap = bmp;
                }
                if (textChanged && !string.IsNullOrWhiteSpace(ResourcePackSearch)) ApplyResourcePackFilter();
            });
        }, ct);
    }

    private void QueueWorldIconsLoad(IReadOnlyList<WorldItemModel> items)
    {
        _worldIconCts?.Cancel();
        _worldIconCts?.Dispose();
        _worldIconCts = null;
        if (items.Count == 0) return;

        var cts = new CancellationTokenSource();
        _worldIconCts = cts;
        var ct = cts.Token;

        _ = Task.Run(() =>
        {
            var updates = new List<(WorldItemModel Item, WorldMeta? Meta, string? SizeText, PixelBuffer? Bitmap)>();
            foreach (var item in items)
            {
                if (ct.IsCancellationRequested) return;
                var (meta, iconBytes) = ModMetaReader.ReadWorldInfo(item.FolderPath);
                var bmp = DecodeOrCacheItemIcon(item.FolderPath, isDir: true, iconBytes);
                var sizeText = FormatFileSize(ModMetaReader.GetDirectorySize(item.FolderPath));
                updates.Add((item, meta, sizeText, bmp));
            }
            if (updates.Count == 0 || ct.IsCancellationRequested) return;
            AppDispatcher.Current.Post(() =>
            {
                if (ct.IsCancellationRequested) return;
                var textChanged = false;
                foreach (var (item, meta, sizeText, bmp) in updates)
                {
                    if (meta is not null)
                    {
                        if (!string.IsNullOrWhiteSpace(meta.DisplayName))
                        {
                            item.Name = meta.DisplayName;
                            textChanged = true;
                        }
                        if (!string.IsNullOrWhiteSpace(meta.GameModeLabel))
                        {
                            item.GameModeText = LocalizeWorldMode(meta.GameModeLabel);
                            textChanged = true;
                        }
                        if (!string.IsNullOrWhiteSpace(meta.VersionName))
                        {
                            item.VersionText = meta.VersionName;
                            textChanged = true;
                        }
                        if (meta.LastPlayed is { } lp)
                        {
                            item.LastPlayedText = lp.ToString("yyyy-MM-dd HH:mm");
                        }
                        if (meta.Seed is { } seed)
                        {
                            item.SeedText = seed.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        }
                        if (!string.IsNullOrWhiteSpace(meta.DifficultyLabel))
                        {
                            item.DifficultyText = meta.DifficultyLabel;
                            textChanged = true;
                        }
                    }
                    if (!string.IsNullOrEmpty(sizeText)) item.SizeText = sizeText;
                    if (bmp is not null) item.IconBitmap = bmp;
                }
                if (textChanged && !string.IsNullOrWhiteSpace(WorldSearch)) ApplyWorldFilter();
            });
        }, ct);
    }

    private PixelBuffer? DecodeOrCacheItemIcon(string path, bool isDir, byte[]? rawBytes)
    {
        string stamp;
        try
        {
            stamp = isDir
                ? Directory.GetLastWriteTimeUtc(path).Ticks.ToString(CultureInfo.InvariantCulture)
                : $"{new FileInfo(path).Length}:{File.GetLastWriteTimeUtc(path).Ticks}";
        }
        catch
        {
            return null;
        }

        lock (_itemIconCache)
        {
            if (_itemIconCache.TryGetValue(path, out var cached) && cached.Stamp == stamp)
                return cached.Bitmap;
        }

        PixelBuffer? bitmap = null;
        try
        {
            if (rawBytes is { Length: > 0 })
            {
                var decoded = PngCodec.Decode(rawBytes).ToPixelBuffer();
                bitmap = PixelBuffer.Downsample(decoded, 128);
            }
        }
        catch { }

        lock (_itemIconCache)
        {
            _itemIconCache[path] = (stamp, bitmap);
        }
        return bitmap;
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F1} MB";
    }


    [RelayCommand]
    private void ToggleInstJavaChooser() => IsInstJavaChooserOpen = !IsInstJavaChooserOpen;

    [RelayCommand]
    private void SelectInstJava(JavaOptionModel option)
    {
        foreach (var o in InstJavaOptions) o.IsSelected = ReferenceEquals(o, option);
        // 挑了具体运行时就是「独立」；挑回「自动」则顺带把勾选摘掉，两边不能各说各话。
        ConfigInstCustomJava = option.Path is not null;
        ConfigInstJavaPath = option.Path;
        ConfigInstJavaLabel = option.Label;
        IsInstJavaChooserOpen = false;
    }

    [RelayCommand]
    public void SetInstJavaPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        var runtime = JavaRuntimeLocator.Probe(path, Path.GetFileName(Path.GetDirectoryName(path)!));
        if (runtime is null)
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.invalidJavaPath"));
            return;
        }

        ConfigInstJavaPath = runtime.ExecutablePath;
        SelectedInstJavaMode = InstJavaModeChoices.First(c => c.Value == "specific");
        ConfigInstCustomJava = true;
        RefreshInstJavaOptions();
        OnPropertyChanged(nameof(DefaultResolutionHint));
        IsInstJavaChooserOpen = false;
    }

    private int _javaScanSeq;

    private List<string> BuildJavaExtraRoots() => _launcher.Folders
        .SelectMany(f => new[] { f.Path, Path.GetDirectoryName(f.Path) ?? "" })
        .Where(p => !string.IsNullOrWhiteSpace(p))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    private void StartJavaScan(bool refresh, bool updateGlobal, bool updateInst, bool bannerOnComplete = false)
    {
        var seq = System.Threading.Interlocked.Increment(ref _javaScanSeq);
        var extraRoots = BuildJavaExtraRoots();
        if (updateGlobal && !JavaRuntimeLocator.HasCache)
        {
            JavaCountText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("java.scanning");
        }

        _ = Task.Run(() =>
        {
            IReadOnlyList<JavaRuntime> runtimes;
            try
            {
                runtimes = JavaRuntimeLocator.FindAll(refresh, extraRoots);
            }
            catch
            {
                runtimes = Array.Empty<JavaRuntime>();
            }

            AppDispatcher.Current.Post(() =>
            {
                if (seq != System.Threading.Volatile.Read(ref _javaScanSeq)) return;
                if (updateGlobal) ApplyGlobalJavaRuntimes(runtimes);
                if (updateInst) ApplyInstJavaRuntimes(runtimes);
                if (bannerOnComplete) ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.javaRefreshed"), JavaCountText));
            });
        });
    }

    private void RefreshInstJavaOptions(bool refresh = false)
    {
        if (refresh || !JavaRuntimeLocator.HasCache)
        {
            if (!JavaRuntimeLocator.HasCache)
            {
                ApplyInstJavaRuntimes(Array.Empty<JavaRuntime>());
            }
            StartJavaScan(refresh, updateGlobal: false, updateInst: true);
            return;
        }

        ApplyInstJavaRuntimes(JavaRuntimeLocator.FindAll(refresh: false, BuildJavaExtraRoots()));
    }

    private void ApplyInstJavaRuntimes(IReadOnlyList<JavaRuntime> runtimes)
    {
        _refreshingInstJavaOptions = true;
        try
        {
            InstJavaOptions.Clear();

            var followGlobal = new JavaOptionModel
            {
                Label = NegiCraftLauncher.Core.Localization.Loc.Current.Get("java.followGlobal"),
                Badge = NegiCraftLauncher.Core.Localization.Loc.Current.Get("java.globalBadge"),
                Path = null,
                IsSelected = string.IsNullOrEmpty(ConfigInstJavaPath)
            };
            InstJavaOptions.Add(followGlobal);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var runtime in runtimes)
            {
                if (!seen.Add(runtime.ExecutablePath)) continue;
                InstJavaOptions.Add(new JavaOptionModel
                {
                    Label = runtime.Label,
                    Badge = $"Java {runtime.MajorVersion}",
                    Path = runtime.ExecutablePath,
                    IsSelected = string.Equals(ConfigInstJavaPath, runtime.ExecutablePath, StringComparison.OrdinalIgnoreCase)
                });
            }

            if (!string.IsNullOrWhiteSpace(ConfigInstJavaPath) && !seen.Contains(ConfigInstJavaPath))
            {
                var probed = JavaRuntimeLocator.Probe(ConfigInstJavaPath, Path.GetFileName(Path.GetDirectoryName(ConfigInstJavaPath) ?? "Custom"));
                if (probed is not null && seen.Add(probed.ExecutablePath))
                {
                    InstJavaOptions.Add(new JavaOptionModel
                    {
                        Label = probed.Label,
                        Badge = $"Java {probed.MajorVersion}",
                        Path = probed.ExecutablePath,
                        IsCustom = true,
                        IsSelected = true
                    });
                }
            }

            var active = InstJavaOptions.FirstOrDefault(o => o.IsSelected) ?? followGlobal;
            SelectedInstJavaOption = active;
            ConfigInstJavaLabel = active.Label;
        }
        finally
        {
            _refreshingInstJavaOptions = false;
        }
    }

    /// <summary>
    /// The version browser already lists everything that can be installed, so "new" is a jump there
    /// rather than a second copy of the same list.
    /// </summary>
    [RelayCommand]
    private void NewInstance()
    {
        CurrentResCategory = "game";
        CurrentPage = "download";
    }

    [RelayCommand]
    private async Task RenameInstanceAsync(InstanceModel instance)
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        var name = await ShowDialogAsync(l.Get("dialog.renameInstance"), instance.Name, l.Get("dialog.newName"), instance.Name, l.Get("dialog.save"));
        if (name is null || string.IsNullOrWhiteSpace(name)) return;

        if (!_launcher.Instances.Rename(instance.Id, name)) return;

        // 原地刷新而不是整表重建：列表一长，改个名字不该把滚动条弹回顶部。
        instance.Refresh();
        if (InstanceSort == "名称") ApplyInstanceFilter();
    }

    /// <summary>右键与配置页共用：真正落盘前先由视图问「存到哪」。</summary>
    [RelayCommand]
    private void ExportInstance(InstanceModel? instance)
    {
        if (instance is null) return;
        RequestExportInstance?.Invoke(instance);
    }

    /// <summary>保存框选好路径之后从视图调进来。长活走任务列表，进度与取消都跟下载那套一致。</summary>
    public async Task ExportInstanceAsync(InstanceModel? instance, string targetPath)
    {
        if (instance is null || string.IsNullOrWhiteSpace(targetPath)) return;

        ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.exportingPack"));
        var task = BeginTask($"导出 {instance.Name}");

        try
        {
            var result = await _launcher.ExportInstanceAsync(
                instance.Source, targetPath, Track(task), task.Cts!.Token);

            FinishTask(task, NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done"));
            var message = result.IndexedFileCount > 0
                ? string.Format(
                    NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.exportedPackSmart"),
                    instance.ExportFileName,
                    result.FileCount,
                    result.IndexedFileCount,
                    FormatFileSize(result.SavedBytes))
                : string.Format(
                    NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.exportedPack"),
                    instance.ExportFileName,
                    result.FileCount,
                    FormatFileSize(result.TotalBytes));
            ShowBanner(message);
        }
        catch (Exception ex)
        {
            EndTask(task, ex);
            if (task.TaskState != "paused")
            {
                AppendInstallLog($"导出整合包 {instance.Name}", ex);
                ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.exportFailed"), ex.Message));
            }
        }
    }

    [RelayCommand]
    private async Task DeleteInstanceAsync(InstanceModel instance)
    {
        var message = instance.Isolated
            ? $"删除「{instance.Name}」？游戏目录、存档和模组会一起移入回收站。"
            : $"删除「{instance.Name}」？只删除版本本体（移入回收站），共用目录里的存档和模组不受影响。";
        var ok = await ShowDialogAsync(NegiCraftLauncher.Core.Localization.Loc.Current.Get("dialog.deleteInstance"), message, null, null, NegiCraftLauncher.Core.Localization.Loc.Current.Get("common.delete"));
        if (ok is null) return;

        if (CurrentInstance is { } current && current.Id == instance.Id)
        {
            _launcher.SelectInstance(null);
        }

        _launcher.Instances.Delete(instance.Id);
        RefreshInstances();
    }

    [RelayCommand]
    private void OpenInstanceFolder(InstanceModel instance) =>
        OpenFolder(_launcher.Instances.GameDirectoryFor(instance.Source));

    /// <summary>配置弹窗里的「打开模组目录」：目录还没生成过就先建出来，开一个不存在的路径只会报错。</summary>
    [RelayCommand]
    private void OpenEditingMods()
    {
        if (EditingInstance is not { } instance) return;

        var directory = Path.Combine(_launcher.Instances.GameDirectoryFor(instance.Source), "mods");
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception ex)
        {
            ShowBanner($"建不出 mods 目录：{ex.Message}");
            return;
        }

        OpenFolder(directory);
    }

    private void RefreshInstances()
    {
        var currentId = _launcher.CurrentInstance?.Id;

        Instances.Clear();
        foreach (var instance in _launcher.Instances.Instances)
        {
            Instances.Add(new InstanceModel(instance) { IconBitmap = IconFor(instance) });
        }

        CurrentInstance = Instances.FirstOrDefault(i => i.Id == currentId) ?? Instances.FirstOrDefault();

        // 下拉只列真出现过的加载器**种类**，并附带对应实例数。
        LoaderChoices.Clear();
        LoaderChoices.Add(new LoaderOptionModel(LoaderOptionModel.AllName, Instances.Count));
        foreach (var group in Instances.GroupBy(i => i.LoaderKind, StringComparer.Ordinal)
                     .Where(g => g.Key != LoaderOptionModel.AllName)
                     .OrderBy(g => g.Key, StringComparer.CurrentCulture))
        {
            LoaderChoices.Add(new LoaderOptionModel(group.Key, group.Count()));
        }
        if (InstanceLoader != LoaderOptionModel.AllName && LoaderChoices.All(c => c.Name != InstanceLoader))
        {
            InstanceLoader = LoaderOptionModel.AllName;
        }
        MarkLoaderSelected();

        // 版本筛选下拉按版本号倒序排列。
        VersionChoices.Clear();
        VersionChoices.Add(new VersionOptionModel(VersionOptionModel.AllName, Instances.Count));
        foreach (var group in Instances.GroupBy(i => i.VersionId, StringComparer.Ordinal)
                     .Where(g => !string.IsNullOrWhiteSpace(g.Key))
                     .OrderByDescending(g => g.Key, Comparer<string>.Create(CompareMcVersions)))
        {
            VersionChoices.Add(new VersionOptionModel(group.Key, group.Count()));
        }
        if (InstanceVersion != VersionOptionModel.AllName && VersionChoices.All(c => c.Version != InstanceVersion))
        {
            InstanceVersion = VersionOptionModel.AllName;
        }
        MarkVersionSelected();

        OnPropertyChanged(nameof(HasInstances));
        ApplyInstanceFilter();
        RefreshFolders();
    }

    private static int CompareMcVersions(string a, string b)
    {
        var pa = a.Split('.');
        var pb = b.Split('.');
        var len = Math.Max(pa.Length, pb.Length);
        for (var i = 0; i < len; i++)
        {
            var va = i < pa.Length && int.TryParse(pa[i], out var na) ? na : 0;
            var vb = i < pb.Length && int.TryParse(pb[i], out var nb) ? nb : 0;
            if (va != vb) return va.CompareTo(vb);
        }
        return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyInstanceFilter()
    {
        var query = InstanceSearch.Trim();

        var hits = Instances.Where(m =>
            (InstanceLoader == LoaderOptionModel.AllName || m.LoaderKind == InstanceLoader) &&
            (InstanceVersion == VersionOptionModel.AllName || m.VersionId == InstanceVersion) &&
            (query.Length == 0 ||
             m.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             m.MetaText.Contains(query, StringComparison.OrdinalIgnoreCase)));

        // 当前实例始终排在第一位，其次置顶、新安装（未启动）、其余按当前规则排序。
        var ordered = (InstanceSort switch
        {
            "名称" => hits.OrderByDescending(m => m.IsCurrent)
                .ThenByDescending(m => m.IsPinned)
                .ThenBy(m => m.Name, StringComparer.CurrentCulture),
            "安装时间" => hits.OrderByDescending(m => m.IsCurrent)
                .ThenByDescending(m => m.IsPinned)
                .ThenByDescending(m => m.Source.CreatedAt),
            _ => hits.OrderByDescending(m => m.IsCurrent)
                .ThenByDescending(m => m.IsPinned)
                .ThenByDescending(m => m.IsNew)
                .ThenByDescending(m => m.IsNew ? m.Source.CreatedAt : m.Source.LastPlayed ?? DateTime.MinValue),
        }).ToList();

        VisibleInstances = new ObservableCollection<InstanceModel>(ordered);
        RebuildVisibleInstanceGridRows();
        RebuildVisibleInstanceListEntries();

        OnPropertyChanged(nameof(HasInstanceFilter));
        OnPropertyChanged(nameof(HasNoInstanceMatches));
        OnPropertyChanged(nameof(InstanceEmptyHint));
    }

    private void RebuildVisibleInstanceGridRows()
    {
        var cols = Math.Max(1, InstanceColumns);
        var rows = new List<InstanceGridRow>();
        var items = VisibleInstances;
        for (var i = 0; i < items.Count; i += cols)
        {
            var count = Math.Min(cols, items.Count - i);
            var rowItems = new List<InstanceModel>(count);
            for (var j = 0; j < count; j++) rowItems.Add(items[i + j]);
            rows.Add(new InstanceGridRow(rowItems));
        }

        if (HasInstances)
        {
            rows.Add(new InstanceGridRow(Array.Empty<InstanceModel>(), isFooter: true));
        }

        VisibleInstanceGridRows = new ObservableCollection<InstanceGridRow>(rows);
    }

    private void RebuildVisibleInstanceListEntries()
    {
        var entries = new List<InstanceListEntry>(VisibleInstances.Count + 1);
        foreach (var item in VisibleInstances)
        {
            entries.Add(new InstanceListEntry(item));
        }

        if (HasInstances)
        {
            entries.Add(new InstanceListEntry(null, isFooter: true));
        }

        VisibleInstanceListEntries = new ObservableCollection<InstanceListEntry>(entries);
    }

    private PixelBuffer IconFor(Instance instance)
    {
        // 用户自己挑的预设最优先 —— 它压过加载器标志，也压过盘上可能残留的旧 icon.png。
        if (!string.IsNullOrEmpty(instance.IconPreset))
        {
            // 预设分两类：加载器标志（"loader:fabric"）和方块 key（"tnt"）。
            // 标志读不到（资源缺失）时不当成方块 key 去画 —— 那会画出一个认不出的立方体，
            // 不如继续往下走正常的兜底链。
            if (LoaderPresetIcon(instance.IconPreset) is { } presetLogo) return presetLogo;
            if (!instance.IconPreset.StartsWith(LoaderPresetPrefix, StringComparison.Ordinal))
            {
                return BlockIcon(instance.IconPreset);
            }
        }

        // 文件读不到指纹（没了 / 没权限）就当没有。指纹同时是缓存键：路径不变、内容换了的图标
        // 不会一直顶着旧图。
        if (!string.IsNullOrEmpty(instance.IconPath) && InstanceManager.IconStamp(instance.IconPath) is { } stamp)
        {
            if (_iconCache.TryGetValue(instance.IconPath, out var cached) && cached.Stamp == stamp) return cached.Bitmap;

            try
            {
                var loaded = LoadIconFile(instance.IconPath);
                _iconCache[instance.IconPath] = (stamp, loaded);
                return loaded;
            }
            catch
            {
                // A corrupt (or undecodable) icon falls through to the generated block below.
            }
        }

        // 装了加载器就挂那个加载器的标志 —— 和别的启动器一个道理：一眼能认出这个实例是
        // Forge 还是 Fabric，比给每个实例随机挑个方块有用得多。
        if (LoaderIconName(instance.Loader) is { } logo && BuiltinIcons.Load(logo) is { } bitmap)
        {
            return bitmap;
        }

        // Forge 不用内置标志，用游戏里的铁砧方块 —— 详见 ForgeBlockType 的注释。
        if (LoaderBlockType(instance.Loader) is { } loaderBlock)
        {
            return BlockIcon(loaderBlock);
        }

        // 原版（或标志读不到）：按 id 散列挑一个方块图标。
        // GetHashCode is randomised per process, so hash by hand to keep the icon stable.
        var hash = instance.Id.Aggregate(0, (acc, c) => acc * 31 + c);
        return BlockIcon(BlockIcons[Math.Abs(hash) % BlockIcons.Length]);
    }

    /// <summary>
    /// 盘上图标解出来之后的边长上限。它最大只在配置页画到 56 DIP（200% 缩放是 112 物理像素），
    /// 256 有两倍多余量；而整合包封面动辄 1024²（乌托邦那张 1.8 MB），原图一张就是 4 MB 像素
    /// 外加 4 MB 平台位图，还要乘上实例数。
    /// </summary>
    private const int IconFileMaxEdge = 256;

    /// <summary>
    /// 解一张盘上的图标并缩到 <see cref="IconFileMaxEdge"/>。
    ///
    /// <para><b>扩展名不作数</b>：外部图标文件实测可能有 JPEG 内容，所以能交给视图层解码器
    /// （按内容认格式，JPEG / GIF / WebP / 隔行 PNG 都读得了）就交给它。没注入解码器时
    /// （离屏探针、单测）退回共享层的 PNG 解码器 —— 它只认 PNG，别的格式在这里抛出去，
    /// 由 <see cref="IconFor"/> 接住、回落到默认链。</para>
    /// </summary>
    private PixelBuffer LoadIconFile(string path)
    {
        var full = Decoder is { } decoder
            ? decoder.Decode(path)
            : PngCodec.Decode(File.ReadAllBytes(path)).ToPixelBuffer();
        return PixelBuffer.Downsample(full, IconFileMaxEdge);
    }

    /// <summary>
    /// 取某个方块的图标：<b>直接用内嵌的 1024x1024 原图，不预缩</b>。
    ///
    /// <para>源的来历决定了「预缩」这一步只有坏处：内置那批 1024 图其实是 64x64 的渲染
    /// 最近邻放大 16 倍（实测 RGB/alpha 都是严格的 16 像素块），有效分辨率上限就是 64x64。
    /// 中间夹任何一次重采样都只是再插值一遍 —— 缩到 128 再缩到 80、或者直接 1024 一次缩到 80，
    /// 最终落在屏幕上的信息量是一样的，但多一次就是多一层软化。</para>
    ///
    /// <para>所以现在把 1024 原图直接交给 WPF，由它<b>一次</b>缩到设备像素。代价是解码慢一点
    /// （18 张全解约 0.5 秒，但只在真用到的那几块上发生，且有
    /// <see cref="EmbeddedImages"/> 缓存兜着），换来的是「用户要原图就真的是原图」。</para>
    ///
    /// <para>代价是解码慢一点、内存大一点：单张 1024 解码约 25 ms，缓存里每块占 4 MB
    /// （<see cref="EmbeddedImages"/> 一份 + 视图层位图一份）。实例数 × 不同方块的组合一般
    /// 在个位数，够用；**真要省就把这里改成 <c>BlockAssets.Load(type, 256)</c>** ——
    /// 256 对 40 DIP 的槽位仍是 3 倍余量，肉眼无差。</para>
    ///
    /// <para>取不到（资源没打进去 / 解码失败）就退回程序化画的立方体，不让图标开天窗。</para>
    /// </summary>
    private PixelBuffer BlockIcon(string type)
    {
        // Built-in block PNGs are 64x64 pixel art upscaled 16x to 1024x1024 (4 MB LOH each).
        // 128px keeps 2x sharpness at 64 DIP while staying under the 85 KB LOH threshold.
        if (BlockAssets.Load(type, BlockIconSize) is { } bitmap) return bitmap;

        return PixelArt.CreateBlockCube(type, BlockIconSize);
    }

    /// <summary>兜底程序化立方体的边长。真实图标走 1024 原图，这条只在资源缺失时出现。</summary>
    private const int BlockIconSize = 128;

    /// <summary>
    /// <see cref="Instance.Loader"/> 的第一段（<c>Fabric 0.16.10</c> → <c>Fabric</c>）
    /// 映射到<b>内置标志</b>的文件名 —— 装了谁的加载器就挂谁的标志，和别的启动器一个道理：
    /// 一眼能认出这个实例是 Forge 还是 Fabric，比给每个实例随机挑个方块有用得多。
    ///
    /// <para>Forge 不在这张表里：它改走 <see cref="ForgeBlockType"/>（游戏里的铁砧方块）。
    /// OptiFine 也没有 —— 它闭源，官方没有任何能当方形标志用的图。
    /// 这两家之外读不到标志时，回落到按 id 散列的方块。</para>
    /// </summary>
    private static string? LoaderIconName(string loader) =>
        loader.Split(' ')[0].ToLowerInvariant() switch
        {
            "fabric" => "fabric",
            "quilt" => "quilt",
            "optifine" => "optifine",
            "neoforge" => NeoForgeIcon,
            _ => null,
        };

    /// <summary>
    /// 有些加载器不用内置标志，而是指定一块<b>游戏里的方块</b>来当图标。
    /// 目前只有 Forge —— 它的官方标志是打在自己 jar 里的深蓝底白铁砧，
    /// 但那套深蓝跟界面不搭；玩家认知里 Forge 就是「铁砧」，直接用 <c>anvil</c> 方块渲染，
    /// 和其他实例的方块图标是同一套观感，也仍然是「谁的加载器就认得出是谁」。
    /// </summary>
    private static string? LoaderBlockType(string loader) =>
        loader.Split(' ')[0].ToLowerInvariant() switch
        {
            "forge" => ForgeBlockType,
            _ => null,
        };

    /// <summary>
    /// 预设图标里「加载器标志」那一类的前缀，写进 <see cref="Instance.IconPreset"/> 形如
    /// <c>loader:fabric</c>。方块 key 不带前缀，所以老数据（<c>"tnt"</c> / <c>"glowstone"</c>）
    /// 一个字节都不用改就能继续读。
    ///
    /// <para><b>为什么要有这个前缀</b>：标志和方块都存字符串，<c>"fabric"</c> 这个名字
    /// 将来完全可能被某块方块占用（方块 key 就是文件名），加前缀把两类彻底分开。</para>
    /// </summary>
    private const string LoaderPresetPrefix = "loader:";

    /// <summary>
    /// 预设里那三只加载器标志的来源，文件是 <c>Assets/icon_&lt;Name&gt;.png</c>。
    /// 它们排在 <see cref="IconPresets"/> 最前面，后面接方块。
    /// Forge 不在表里 —— 它是那块铁砧方块（见 <see cref="ForgeBlockType"/>），
    /// 在方块段里以「铁砧（Forge）」的名字出现。
    /// OptiFine 也没有：闭源，官方没有能当方形标志用的图。
    /// </summary>
    private static readonly (string Name, string Label)[] LoaderPresetSources =
    {
        ("fabric", "Fabric"),
        ("quilt", "Quilt"),
        ("optifine", "OptiFine"),
        (NeoForgeIcon, "NeoForge"),
    };

    /// <summary>预设字符串是加载器标志时取那张图，否则 <c>null</c>（交给方块那边处理）。</summary>
    private static PixelBuffer? LoaderPresetIcon(string preset) =>
        preset.StartsWith(LoaderPresetPrefix, StringComparison.Ordinal)
            ? BuiltinIcons.Load(preset[LoaderPresetPrefix.Length..])
            : null;

    /// <summary>
    /// Forge 实例的图标方块。<b>故意不进 <see cref="BlockIcons"/> 那个散列池</b>：
    /// 铁砧整体偏深，被随机散列到会得到一块近乎黑的图标；它只该出现在「确定是 Forge」的时候。
    ///
    /// <para>铁砧<b>不是完整方块</b>（基座 + 收腰 + 砧颈 + 砧面四段，腿间镂空），所以
    /// <c>block_anvil.png</c> 是单独一张按它自己造型画的等距图，不是拿立方体模板套出来的。
    /// 早先按 jar 里 <c>template_anvil.json</c> 的四段坐标现拼过，投影偏移差一点就整体畸形，
    /// 于是换成内嵌预渲染图。</para>
    /// </summary>
    private const string ForgeBlockType = "anvil";

    /// <summary>
    /// NeoForge 用哪张图 —— 两版都随程序走，改这一个字符串即可切换：
    ///
    /// <list type="bullet">
    /// <item><c>neoforge</c>（默认）：NeoForge 官方那只会点头的狐狸
    /// （<c>neoforged/.github</c> 的 <c>neoforged_icon_16x16.png</c>，Unlicense）。
    /// 默认用官方那张图，玩家一眼对得上号。</item>
    /// <item><c>neoforge_negi</c>：从本项目 <c>app.png</c> 裁出来的橙狐狸。
    /// NeoForge 自己也是狐狸，想统一成自家风格（跟停靠栏、桌宠一套）时换成这个。</item>
    /// </list>
    /// </summary>
    private const string NeoForgeIcon = "neoforge";

    private void OpenFolder(string path)
    {
        try
        {
            NclPaths.EnsureDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.openDirFailed"), ex.Message));
        }
    }

    // ==========================================================
    // Launch
    // ==========================================================

    [ObservableProperty]
    private bool _isLaunching;

    [ObservableProperty]
    private bool _isWaitingForWindow;

    [ObservableProperty]
    private bool _isGameRunning;

    [ObservableProperty]
    private string _launchBtnText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("home.launch");

    [ObservableProperty]
    private double _launchProgress;

    [ObservableProperty]
    private string _launchStepText = "";

    [ObservableProperty]
    private string _launchPctText = "0%";

    public bool CanLaunch => !IsLaunching && !IsGameRunning && CurrentInstance is not null;

    /// <summary>卡片 / 列表 / 管理页头上的启动入口：游戏在跑就压灰，而不是点了没动静。</summary>
    public bool CanQuickLaunch => !IsLaunching && !IsGameRunning;

    partial void OnIsLaunchingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanLaunch));
        OnPropertyChanged(nameof(CanQuickLaunch));
    }

    partial void OnIsGameRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(CanLaunch));
        OnPropertyChanged(nameof(CanQuickLaunch));
        LaunchBtnText = NegiCraftLauncher.Core.Localization.Loc.Current.Get(value ? "home.launch.running" : "home.launch");
    }

    [RelayCommand]
    private Task LaunchGameAsync() => LaunchGameCoreAsync(allowAutoJavaDownload: true);

    private async Task LaunchGameCoreAsync(bool allowAutoJavaDownload)
    {
        if (IsLaunching || IsGameRunning) return;

        if (CurrentInstance is not { } instance)
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.noInstanceLaunch"));
            return;
        }

        if (CurrentAccount is not { } account)
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.noAccountLaunch"));
            IsAccPopOpen = true;
            IsInstPopOpen = false;
            return;
        }

        IsLaunching = true;
        IsWaitingForWindow = false;
        CurrentPage = "home";
        LaunchProgress = 0;
        LaunchPctText = "0%";
        LaunchStepText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("home.launch.preparing");
        LaunchBtnText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("home.launch.launching");

        var hidden = false;
        MissingJavaException? missingJava = null;

        try
        {
            // 趁还在 UI 线程先把主屏大小问好：LaunchAsync 过了第一个 await 就在线程池上跑，那边问不了屏幕。
            _launcher.PrimaryScreen = PrimaryScreenProvider?.Invoke();

            var session = await _launcher.LaunchAsync(instance.Source, account.Source, TrackLaunchOnly(), quickPlayServer: _pendingQuickPlayServer);
            AttachGameSession(session, instance.Source);
            if (_launcher.Accounts.Current is { } refreshedAccount &&
                !ReferenceEquals(refreshedAccount, account.Source))
            {
                RefreshAccounts();
            }

            IsWaitingForWindow = true;
            LaunchStepText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("home.launch.waitingWindow");
            LaunchProgress = 100;
            LaunchPctText = "";
            LaunchBtnText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("home.launch.waitingBtn");

            var windowAppeared = await session.WaitForWindowAsync(TimeSpan.FromMinutes(5));
            IsWaitingForWindow = false;

            if (!windowAppeared && session.HasExited)
            {
                IsLaunching = false;
                IsGameRunning = false;

                var crashedCode = await session.WaitForExitAsync();
                var diagnosis = session.Diagnose();
                if (crashedCode != 0)
                {
                    ShowBanner(diagnosis is null
                        ? string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.gameCrashedShort"), crashedCode)
                        : string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.gameCrashed"), crashedCode, diagnosis));
                    PresentCrashDialog(session, instance.Source, crashedCode);
                }
                return;
            }

            IsLaunching = false;
            IsGameRunning = true;

            if (HideOnLaunch)
            {
                hidden = true;
                HideWindowRequested?.Invoke();
            }

            var exitCode = await session.WaitForExitAsync();
            if (exitCode != 0)
            {
                if (session.Diagnose() is { } exitDiagnosis)
                {
                    ShowBanner($"游戏异常退出（{exitCode}）：{exitDiagnosis}");
                }
                PresentCrashDialog(session, instance.Source, exitCode);
            }
        }
        catch (MissingJavaException missing) when (allowAutoJavaDownload)
        {
            missingJava = missing;
        }
        catch (Exception ex)
        {
            ShowBanner(ex is LaunchException ? ex.Message : string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.launchFailed"), ex.Message));
        }
        finally
        {
            IsWaitingForWindow = false;
            IsLaunching = false;
            IsGameRunning = _launcher.IsGameRunning;
            LaunchBtnText = NegiCraftLauncher.Core.Localization.Loc.Current.Get(IsGameRunning ? "home.launch.running" : "home.launch");
            if (hidden) ShowWindowRequested?.Invoke();
            RefreshInstances();
        }

        if (missingJava is not null)
        {
            var answer = await ShowDialogAsync(
                "缺少 Java 运行时",
                $"启动「{instance.Name}」需要 Java {missingJava.RequiredJavaMajor} 或更新版本。\n是否自动下载官方 Java {missingJava.RequiredJavaMajor} 并继续启动？",
                null, null, "下载并启动", "取消");
            if (answer is null) return;

            IsLaunching = true;
            IsWaitingForWindow = false;
            LaunchProgress = 0;
            LaunchPctText = "0%";
            LaunchStepText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("home.launch.downloadingJava"), missingJava.RequiredJavaMajor);
            LaunchBtnText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("home.launch.downloadingBtn");

            bool downloaded;
            try
            {
                downloaded = await DownloadJavaCoreAsync(
                    missingJava.RequiredJavaMajor, missingJava.Component, showBannerOnSuccess: false, mirrorToLaunch: true);
            }
            finally
            {
                IsLaunching = false;
                LaunchBtnText = NegiCraftLauncher.Core.Localization.Loc.Current.Get(_launcher.IsGameRunning ? "home.launch.running" : "home.launch");
            }

            if (downloaded)
            {
                await LaunchGameCoreAsync(allowAutoJavaDownload: false);
            }
        }
    }

    // ==========================================================
    // Download page — game versions
    // ==========================================================

    public BatchObservableCollection<GameVersionModel> GameVersions { get; } = new();

    /// <summary>
    /// 官方清单里愚人节版本仍是 snapshot —— 这个类型只存在于玩家口径里，所以按根 ID 认。
    /// 名单是历代官方愚人节快照（2015 起；更早的只是官网玩笑，没有可下载版本）。
    /// </summary>
    private static readonly HashSet<string> AprilFoolsIds = new(StringComparer.Ordinal)
    {
        "15w14a",
        "1.RV-Pre1",
        "3D Shareware v1.34",
        "20w14infinite",
        "22w13oneblockatatime",
        "23w13a_or_b",
        "24w14potato",
        "25w14craftmine",
        "26w14a",
    };

    private readonly List<GameVersionModel> _allGameVersions = new();
    private CancellationTokenSource? _gameSearchDebounce;
    private PixelBuffer? _gameIcon;
    private string? _gameLoadError;

    [ObservableProperty]
    private string _gameKind = "release";

    [ObservableProperty]
    private string _gameSort = "date";

    [ObservableProperty]
    private string _gameSearch = "";

    [ObservableProperty]
    private bool _isGameLoading;

    [ObservableProperty]
    private string _gameEmptyText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.loadingVersionList");

    [ObservableProperty]
    private bool _isGameSortPopOpen;

    public bool IsGameTab => CurrentResCategory == "game";

    public bool IsResTab => CurrentResCategory is "mod" or "pack" or "rp" or "shader" or "datapack";

    public bool IsModTab => CurrentResCategory == "mod";

    public bool IsDatapackTab => CurrentResCategory == "datapack";

    public bool IsRowResTab => CurrentResCategory is "mod" or "datapack";

    public bool IsPackTab => CurrentResCategory == "pack";

    public bool IsRpTab => CurrentResCategory == "rp";

    public bool IsShaderTab => CurrentResCategory == "shader";

    public bool IsDownloadPlaceholder => false;

    public bool HasGameVersions => GameVersions.Count > 0;

    public bool IsGameEmpty => !HasGameVersions && !IsGameLoading;

    public bool IsGameListVisible => IsGameTab && HasGameVersions;

    public bool IsGameEmptyVisible => IsGameTab && !HasGameVersions;

    public int GameRailCount => _allGameVersions.Count;

    public PixelBuffer GameTabIcon => _gameIcon ??= BlockAssets.Load("grass", 64)
                                                    ?? PixelArt.CreateBlockCube("grass", BlockIconSize);

    public string GameSortLabel => GameSort switch
    {
        "version" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.sort.version"),
        "name" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.sort.name"),
        _ => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.sort.newest"),
    };

    public string DownloadPlaceholderText => "这个分类还没接到新页面。";

    partial void OnGameKindChanged(string value)
    {
        _gameSearchDebounce?.Cancel();
        ApplyGameFilter();
    }

    partial void OnGameSortChanged(string value)
    {
        _gameSearchDebounce?.Cancel();
        OnPropertyChanged(nameof(GameSortLabel));
        ApplyGameFilter();
    }

    partial void OnGameSearchChanged(string value)
    {
        _gameSearchDebounce?.Cancel();
        if (string.IsNullOrWhiteSpace(value))
        {
            ApplyGameFilter();
            return;
        }

        var cts = new CancellationTokenSource();
        _gameSearchDebounce = cts;
        _ = ApplyGameFilterDebouncedAsync(cts.Token);
    }

    private async Task ApplyGameFilterDebouncedAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(120, ct).ConfigureAwait(true);
            if (!ct.IsCancellationRequested) ApplyGameFilter();
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer keystroke or filter change.
        }
    }

    partial void OnIsGameSortPopOpenChanged(bool value) => OnPropertyChanged(nameof(HasOpenPopover));

    [RelayCommand]
    private void SelectGameKind(string kind) => GameKind = kind;

    [RelayCommand]
    private void ToggleGameSortPop() => IsGameSortPopOpen = !IsGameSortPopOpen;

    [RelayCommand]
    private void SelectGameSort(string sort)
    {
        GameSort = sort;
        IsGameSortPopOpen = false;
    }

    [RelayCommand]
    private void RefreshGameVersions() => _ = LoadGameVersionsAsync(force: true);

    private void ApplyGameFilter()
    {
        var query = GameSearch.Trim();
        IEnumerable<GameVersionModel> items = GameKind == "other"
            ? _allGameVersions.Where(v => v.Kind is "old" or "april")
            : _allGameVersions.Where(v => v.Kind == GameKind);

        if (query.Length > 0)
        {
            items = items.Where(v => v.Id.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        items = GameSort switch
        {
            "name" => items.OrderBy(v => v.Id, StringComparer.OrdinalIgnoreCase),
            "version" => items.OrderBy(v => v.Id, Comparer<string>.Create(CompareVersionIds)).Reverse(),
            _ => items.OrderByDescending(v => v.ReleasedAt),
        };

        GameVersions.ReplaceAll(items);

        if (GameVersions.Count == 0)
        {
            GameEmptyText = _gameLoadError
                            ?? (query.Length > 0 ? $"没有和「{query}」匹配的版本" : "这个筛选下没有版本");
        }

        OnPropertyChanged(nameof(HasGameVersions));
        OnPropertyChanged(nameof(HasGameLoadError));
        OnPropertyChanged(nameof(IsGameEmpty));
        OnPropertyChanged(nameof(IsGameListVisible));
        OnPropertyChanged(nameof(IsGameEmptyVisible));
        WarmVisibleJavaVersions();
    }

    public bool HasGameLoadError => !IsGameLoading && _gameLoadError is not null;

    /// <summary>1.21.11 &gt; 1.21.2 &gt; 1.9 — plain string ordering puts 1.9 above 1.21.</summary>
    private static int CompareVersionIds(string? left, string? right)
    {
        var a = (left ?? "").AsSpan();
        var b = (right ?? "").AsSpan();
        int ai = 0, bi = 0;

        while (true)
        {
            var hasA = TryNextVersionSegment(a, ref ai, out var segA);
            var hasB = TryNextVersionSegment(b, ref bi, out var segB);
            if (!hasA && !hasB) return 0;
            if (!hasA) return -1;
            if (!hasB) return 1;

            var numericA = int.TryParse(segA, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numberA);
            var numericB = int.TryParse(segB, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numberB);

            var comparison = numericA && numericB
                ? numberA.CompareTo(numberB)
                : segA.CompareTo(segB, StringComparison.OrdinalIgnoreCase);

            if (comparison != 0) return comparison;
        }
    }

    private static bool TryNextVersionSegment(ReadOnlySpan<char> source, ref int index, out ReadOnlySpan<char> segment)
    {
        if (index > source.Length)
        {
            segment = default;
            return false;
        }

        var start = index;
        while (index < source.Length)
        {
            var ch = source[index];
            if (ch is '.' or '-' or '_' or ' ') break;
            index++;
        }

        segment = source[start..index];
        // Mirror string.Split: emit empty segments between/after delimiters until past the end.
        index = index < source.Length ? index + 1 : source.Length + 1;
        return true;
    }

    // ==========================================================
    // Install sheet
    // ==========================================================

    private sealed record LoaderDescriptor(string Kind, string Label, string NameSlug, string[] IncompatibleWith);

    private static readonly LoaderDescriptor[] LoaderDescriptors =
    {
        new("forge", "Forge", "Forge", new[] { "neoforge", "fabric", "fabricapi", "quilt", "qsl" }),
        new("neoforge", "NeoForge", "NeoForge", new[] { "forge", "optifine", "fabric", "fabricapi", "quilt", "qsl" }),
        new("optifine", "OptiFine", "OptiFine", new[] { "neoforge", "fabric", "fabricapi", "quilt", "qsl" }),
        new("fabric", "Fabric", "Fabric", new[] { "forge", "neoforge", "optifine", "quilt", "qsl" }),
        new("fabricapi", "Fabric API", "FabricAPI", new[] { "forge", "neoforge", "optifine", "quilt", "qsl" }),
        new("quilt", "Quilt", "Quilt", new[] { "forge", "neoforge", "optifine", "fabric", "fabricapi" }),
        new("qsl", "QSL/QFAPI", "QSL", new[] { "forge", "neoforge", "optifine", "fabric", "fabricapi" }),
    };

    private static readonly string[] PrimaryTileKinds = { "forge", "neoforge", "optifine", "fabric", "quilt" };
    private static readonly HashSet<string> PrimaryTileKindSet = new(PrimaryTileKinds, StringComparer.Ordinal);

    private static readonly Dictionary<string, LoaderDescriptor> LoaderDescriptorMap =
        LoaderDescriptors.ToDictionary(d => d.Kind, StringComparer.Ordinal);

    /// <summary>磁贴的固定排位（<see cref="LoaderDescriptors"/> 的下标）。谁先拿到数据不影响谁排在前面。</summary>
    private static readonly Dictionary<string, int> LoaderOrder =
        LoaderDescriptors.Select((d, i) => (d.Kind, i)).ToDictionary(t => t.Kind, t => t.i, StringComparer.Ordinal);

    public ObservableCollection<LoaderChoiceModel> InstallLoaders { get; } = new();
    public ObservableCollection<InstallVersionRowModel> InstallVersionRows { get; } = new();
    public ObservableCollection<InstallTagModel> InstallFooterTags { get; } = new();
    public ObservableCollection<BlockIconModel> InstallIconPresets { get; } = new();

    [ObservableProperty]
    private bool _isInstallSheetOpen;

    [ObservableProperty]
    private string _installName = "";

    [ObservableProperty]
    private string _installVersionId = "";

    [ObservableProperty]
    private PixelBuffer? _installIconBitmap;

    [ObservableProperty]
    private string? _installIconPreset;

    private byte[]? _installCustomIconPng;

    public bool HasInstallCustomIcon => _installCustomIconPng is { Length: > 0 };

    [ObservableProperty]
    private bool _isInstallIconPickerOpen;

    [ObservableProperty]
    private bool _isEditingInstallName;

    [ObservableProperty]
    private bool _isInstallCatalogLoading;

    [ObservableProperty]
    private string _installSummary = "";

    public bool HasAnySelectedLoader => _selectedLoaderBuilds.Count > 0 || _pendingSelectKinds.Count > 0;

    /// <summary>目录都拿到了、却一个加载器都列不出来 —— 这才是「这个版本没有加载器」。目录还没到的不算。</summary>
    public bool HasNoAvailableLoaders =>
        !IsInstallCatalogLoading && _loadingLoaderKinds.Count == 0 && _failedLoaderKinds.Count == 0 && InstallLoaders.Count <= 1;

    /// <summary>
    /// 一个加载器都列不出来，是因为目录压根没拿到（没网、超时），不是这个版本不支持 ——
    /// 两句话对用户的意思完全不同，得分开说。
    /// </summary>
    public bool HasInstallCatalogFailure =>
        _loadingLoaderKinds.Count == 0 && _failedLoaderKinds.Count > 0 && InstallLoaders.Count <= 1;

    /// <summary>部分加载器拿到、部分加载器失败时给出一行轻提示与重试按钮，不吞错。</summary>
    public bool HasPartialCatalogFailure =>
        _loadingLoaderKinds.Count == 0 && _failedLoaderKinds.Count > 0 && InstallLoaders.Count > 1;

    public string PartialCatalogFailureText
    {
        get
        {
            if (_failedLoaderKinds.Count == 0) return "";
            var labels = LoaderDescriptors
                .Where(d => _failedLoaderKinds.Contains(d.Kind) && PrimaryTileKindSet.Contains(d.Kind))
                .Select(d => d.Label)
                .ToArray();
            return labels.Length > 0
                ? $"未获取到 {string.Join(" / ", labels)}"
                : "部分伴生组件列表未获取到";
        }
    }

    public bool HasInstallVersionRows => InstallVersionRows.Count > 0;

    /// <summary>只要没有正在加载中的「已选中」加载器，就能立刻安装（不等待无关的慢端点）。</summary>
    public bool CanConfirmInstall => _pendingSelectKinds.Count == 0;

    partial void OnIsInstallCatalogLoadingChanged(bool value)
    {
        OnPropertyChanged(nameof(HasNoAvailableLoaders));
        OnPropertyChanged(nameof(HasInstallCatalogFailure));
        OnPropertyChanged(nameof(HasPartialCatalogFailure));
        OnPropertyChanged(nameof(PartialCatalogFailureText));
        OnPropertyChanged(nameof(CanConfirmInstall));
    }

    /// <summary>目录相关的状态位：还在拿吗、列不出来是不是因为没拿到。</summary>
    private void RefreshInstallCatalogFlags()
    {
        IsInstallCatalogLoading = _loadingLoaderKinds.Count > 0;
        OnPropertyChanged(nameof(HasNoAvailableLoaders));
        OnPropertyChanged(nameof(HasInstallCatalogFailure));
        OnPropertyChanged(nameof(HasPartialCatalogFailure));
        OnPropertyChanged(nameof(PartialCatalogFailureText));
        OnPropertyChanged(nameof(CanConfirmInstall));
    }

    private GameVersionModel? _installTarget;
    private CancellationTokenSource? _loaderSheetCts;
    private readonly Dictionary<string, IReadOnlyList<LoaderBuildEntry>> _availableLoaderBuilds =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _loadingLoaderKinds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failedLoaderKinds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pendingSelectKinds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _declinedApiKinds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LoaderBuildEntry> _selectedLoaderBuilds = new(StringComparer.Ordinal);
    private bool _suppressInlineVersionChange;
    private string _installNameBeforeEdit = "";
    private bool _hasCustomInstallName;

    private PixelBuffer GameBlockIcon =>
        _gameIcon ??= BlockAssets.Load("grass", 64) ?? PixelArt.CreateBlockCube("grass", BlockIconSize);

    private PixelBuffer IconForLoaderKind(string kind) => kind switch
    {
        "forge" => BlockAssets.Load(ForgeBlockType, IconPresetThumbSize) ?? GameBlockIcon,
        "neoforge" => BuiltinIcons.Load(NeoForgeIcon) ?? GameBlockIcon,
        "optifine" => BuiltinIcons.Load("optifine") ?? GameBlockIcon,
        "fabric" or "fabricapi" => BuiltinIcons.Load("fabric") ?? GameBlockIcon,
        "quilt" or "qsl" => BuiltinIcons.Load("quilt") ?? GameBlockIcon,
        _ => GameBlockIcon,
    };

    private void EnsureInstallIconPresets()
    {
        if (InstallIconPresets.Count > 0) return;

        EnsureIconPresets();
        foreach (var preset in IconPresets)
        {
            InstallIconPresets.Add(new BlockIconModel(preset.Key, preset.Name, preset.Bitmap));
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task OpenInstallSheetAsync(GameVersionModel? version)
    {
        if (version is null) return;

        _installTarget = version;
        InstallVersionId = version.Id;
        _hasCustomInstallName = false;
        InstallName = version.Id;
        _installNameBeforeEdit = version.Id;
        InstallIconPreset = null;
        _installCustomIconPng = null;
        OnPropertyChanged(nameof(HasInstallCustomIcon));
        _selectedLoaderBuilds.Clear();
        _availableLoaderBuilds.Clear();
        _loadingLoaderKinds.Clear();
        _failedLoaderKinds.Clear();
        _pendingSelectKinds.Clear();
        _declinedApiKinds.Clear();
        InstallVersionRows.Clear();
        IsGameSortPopOpen = false;
        IsInstallIconPickerOpen = false;
        IsEditingInstallName = false;
        IsInstallCatalogLoading = false;

        _loaderSheetCts?.Cancel();
        _loaderSheetCts = new CancellationTokenSource();
        var sheetToken = _loaderSheetCts.Token;

        InstallLoaders.Clear();
        InstallLoaders.Add(new LoaderChoiceModel
        {
            Kind = "vanilla",
            Label = "原版",
            Icon = GameBlockIcon,
            IsSelected = true,
            IsEnabled = true,
            SubText = version.Id,
        });

        // 目录就绪的种类现在就能定：有版本才有磁贴。还没就绪的（头一回运行、磁盘上也没缓存）先不放 ——
        // 放一块占位的「加载中」，等会儿发现这个版本没有它又得撤掉，那就是一闪。
        // 开软件时已经从磁盘读过一遍（见构造函数），所以这条「没就绪」的路基本只有首次运行会走。
        foreach (var desc in LoaderDescriptors)
        {
            if (!LoaderCatalog.CouldSupportMinecraftVersion(desc.Kind, version.Id, version.ReleasedAt))
            {
                continue;
            }

            if (LoaderCatalog.TryGetCachedEntries(desc.Kind, version.Id, out var cachedEntries))
            {
                if (cachedEntries.Count == 0) continue;

                _availableLoaderBuilds[desc.Kind] = cachedEntries;
                if (PrimaryTileKindSet.Contains(desc.Kind)) InsertLoaderTile(desc.Kind);
                continue;
            }

            _loadingLoaderKinds.Add(desc.Kind);
            // 预留该加载器的固定槽位（半透加载态），避免稍后返回时突然插入导致右侧磁贴集体右移。
            if (PrimaryTileKindSet.Contains(desc.Kind)) InsertLoaderTile(desc.Kind, isLoading: true);
        }

        RefreshInstallCatalogFlags();

        RefreshInstallTilesState();
        RebuildInstallVersionRows();
        UpdateInstallPreview();
        UpdateInstallFooterAndSummary();
        IsInstallSheetOpen = true;

        // 弹窗开着的时候后台刷新回来了（比如这个游戏版本刚出了 NeoForge）：按新目录再对一遍，补上该出现的磁贴。
        if (LoaderCatalog.CurrentRefresh is { } refresh)
        {
            _ = ReapplyCatalogAfterRefreshAsync(refresh, version.Id, sheetToken);
        }

        if (_loadingLoaderKinds.Count == 0) return;

        try
        {
            var source = _launcher.ResolveVersionListSource();
            if (sheetToken.IsCancellationRequested || !IsInstallSheetOpen || InstallVersionId != version.Id)
            {
                return;
            }

            // 缓存可能已过期：丢到后台条件刷新（304 很快），不阻塞当前弹窗显示。
            _ = LoaderCatalog.EnsureFreshAsync(source, NclHttp.Shared);

            var pendingKinds = _loadingLoaderKinds.ToArray();
            foreach (var kind in pendingKinds)
            {
                _ = ResolveInstallLoaderKindAsync(kind, version.Id, source, sheetToken, ignoreRetryCooldown: false);
            }
        }
        catch (OperationCanceledException)
        {
            // Sheet closed or switched to another version.
        }
        catch (Exception)
        {
            if (sheetToken.IsCancellationRequested || !IsInstallSheetOpen || InstallVersionId != version.Id) return;
            foreach (var kind in _loadingLoaderKinds)
            {
                _failedLoaderKinds.Add(kind);
                RemoveLoadingPlaceholderTile(kind);
            }
            _loadingLoaderKinds.Clear();
            RefreshInstallCatalogFlags();
            RefreshInstallTilesState();
        }
    }

    private void RemoveLoadingPlaceholderTile(string kind)
    {
        if (_availableLoaderBuilds.ContainsKey(kind)) return;
        var tile = InstallLoaders.FirstOrDefault(t => t.Kind == kind);
        if (tile is not null) InstallLoaders.Remove(tile);
    }

    [RelayCommand]
    private async Task RetryInstallCatalogAsync()
    {
        if (!IsInstallSheetOpen || _installTarget is not { } version || _failedLoaderKinds.Count == 0) return;

        var sheetToken = _loaderSheetCts?.Token ?? CancellationToken.None;
        var retryKinds = _failedLoaderKinds.ToArray();
        _failedLoaderKinds.Clear();
        foreach (var kind in retryKinds)
        {
            _loadingLoaderKinds.Add(kind);
            if (PrimaryTileKindSet.Contains(kind) && InstallLoaders.All(t => t.Kind != kind))
            {
                InsertLoaderTile(kind, isLoading: true);
            }
        }
        RefreshInstallCatalogFlags();
        RefreshInstallTilesState();

        try
        {
            var source = _launcher.ResolveVersionListSource();
            if (sheetToken.IsCancellationRequested || !IsInstallSheetOpen || InstallVersionId != version.Id) return;

            foreach (var kind in retryKinds)
            {
                _ = ResolveInstallLoaderKindAsync(kind, version.Id, source, sheetToken, ignoreRetryCooldown: true);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            if (sheetToken.IsCancellationRequested || !IsInstallSheetOpen || InstallVersionId != version.Id) return;
            foreach (var kind in retryKinds)
            {
                _loadingLoaderKinds.Remove(kind);
                _failedLoaderKinds.Add(kind);
                RemoveLoadingPlaceholderTile(kind);
            }
            RefreshInstallCatalogFlags();
            RefreshInstallTilesState();
        }
    }

    /// <summary>按固定排位把磁贴插进去（见 <see cref="LoaderOrder"/>），不管它是开弹窗时就有、还是预留加载位。</summary>
    private void InsertLoaderTile(string kind, bool isLoading = false)
    {
        var desc = LoaderDescriptorMap[kind];
        var order = LoaderOrder[kind];
        var index = 1;                                   // 0 是原版
        while (index < InstallLoaders.Count &&
               LoaderOrder.GetValueOrDefault(InstallLoaders[index].Kind, int.MaxValue) < order)
        {
            index++;
        }

        InstallLoaders.Insert(index, new LoaderChoiceModel
        {
            Kind = desc.Kind,
            Label = desc.Label,
            NameSlug = desc.NameSlug,
            Icon = IconForLoaderKind(desc.Kind),
            IsSelected = false,
            IsEnabled = true,
            IsLoading = isLoading,
            SubText = isLoading ? "加载中…" : "不安装",
        });
    }

    private async Task ResolveInstallLoaderKindAsync(
        string kind, string versionId, IDownloadSource source, CancellationToken ct, bool ignoreRetryCooldown)
    {
        var completed = false;
        try
        {
            var entries = await LoaderCatalog.ListEntriesAsync(
                kind, versionId, source, NclHttp.Shared, ct, ignoreRetryCooldown);
            if (ct.IsCancellationRequested || !IsInstallSheetOpen || InstallVersionId != versionId)
            {
                return;
            }

            completed = true;
            _loadingLoaderKinds.Remove(kind);
            // 没拿到（没网 / 超时）不等于这个版本没有它：记下来，界面才不会说成「没有可用的加载器」。
            if (!LoaderCatalog.IsKindReadyForVersion(kind, versionId)) _failedLoaderKinds.Add(kind);
            else _failedLoaderKinds.Remove(kind);

            if (!PrimaryTileKindSet.Contains(kind))
            {
                if (entries.Count > 0)
                {
                    _availableLoaderBuilds[kind] = entries;
                }

                RefreshInstallCatalogFlags();
                if (kind == "fabricapi" && TryAutoSelectLatestFabricApi())
                {
                    RefreshInstallStateAfterLoaderChange();
                }
                else if ((kind == "fabricapi" && (_selectedLoaderBuilds.ContainsKey("fabric") || _pendingSelectKinds.Contains("fabric"))) ||
                    (kind == "qsl" && (_selectedLoaderBuilds.ContainsKey("quilt") || _pendingSelectKinds.Contains("quilt"))))
                {
                    RebuildInstallVersionRows();
                }
                return;
            }

            if (entries.Count > 0)
            {
                _availableLoaderBuilds[kind] = entries;
                var tile = InstallLoaders.FirstOrDefault(t => t.Kind == kind);
                if (tile is null)
                {
                    InsertLoaderTile(kind);              // 开弹窗时目录还没到，当时没给它放磁贴
                }
                else
                {
                    tile.IsLoading = false;
                }

                if (_pendingSelectKinds.Remove(kind))
                {
                    _selectedLoaderBuilds[kind] = entries[0];
                    if (kind == "fabric") TryAutoSelectLatestFabricApi();
                }
            }
            else
            {
                _pendingSelectKinds.Remove(kind);
                var tile = InstallLoaders.FirstOrDefault(t => t.Kind == kind);
                if (tile is not null) InstallLoaders.Remove(tile);
            }

            RefreshInstallCatalogFlags();
            RefreshInstallStateAfterLoaderChange();
        }
        catch (OperationCanceledException)
        {
            // Sheet closed or switched to another version.
        }
        catch (Exception)
        {
            if (ct.IsCancellationRequested || !IsInstallSheetOpen || InstallVersionId != versionId) return;
            _loadingLoaderKinds.Remove(kind);
            _pendingSelectKinds.Remove(kind);
            _failedLoaderKinds.Add(kind);
            completed = true;
            RefreshInstallCatalogFlags();
        }
        finally
        {
            if (!completed && !ct.IsCancellationRequested && IsInstallSheetOpen && InstallVersionId == versionId)
            {
                _loadingLoaderKinds.Remove(kind);
                RefreshInstallCatalogFlags();
            }
        }
    }

    /// <summary>
    /// 弹窗打开时后台刷新还没回来：等它回来，按新目录再对一遍。只补不删 —— 已经列出来的磁贴不会消失，
    /// 用户刚点开的下拉也不会被重置（<see cref="RebuildInstallVersionRows"/> 按版本号认得原来的选择）。
    /// </summary>
    private async Task ReapplyCatalogAfterRefreshAsync(Task refresh, string versionId, CancellationToken ct)
    {
        try
        {
            await refresh;
        }
        catch (Exception)
        {
            return;
        }

        if (ct.IsCancellationRequested || !IsInstallSheetOpen || InstallVersionId != versionId) return;

        var touched = false;
        foreach (var desc in LoaderDescriptors)
        {
            if (!LoaderCatalog.CouldSupportMinecraftVersion(desc.Kind, versionId, _installTarget?.ReleasedAt) ||
                !LoaderCatalog.TryGetCachedEntries(desc.Kind, versionId, out var entries))
            {
                continue;
            }

            _availableLoaderBuilds[desc.Kind] = entries;
            if (_failedLoaderKinds.Remove(desc.Kind)) touched = true;
            if (entries.Count > 0 && PrimaryTileKindSet.Contains(desc.Kind) &&
                InstallLoaders.All(t => t.Kind != desc.Kind))
            {
                InsertLoaderTile(desc.Kind);
                touched = true;
            }
        }

        if (TryAutoSelectLatestFabricApi()) touched = true;
        RefreshInstallCatalogFlags();
        if (touched || HasAnySelectedLoader) RefreshInstallStateAfterLoaderChange();
    }

    [RelayCommand]
    private void CloseInstallSheet()
    {
        IsInstallSheetOpen = false;
        IsInstallIconPickerOpen = false;
        IsInstallCatalogLoading = false;
        IsEditingInstallName = false;
        _loadingLoaderKinds.Clear();
        _failedLoaderKinds.Clear();
        _pendingSelectKinds.Clear();
        _declinedApiKinds.Clear();
        _loaderSheetCts?.Cancel();
    }

    [RelayCommand]
    private void BeginEditInstallName()
    {
        _installNameBeforeEdit = InstallName;
        IsEditingInstallName = true;
    }

    [RelayCommand]
    private void CommitEditInstallName()
    {
        if (!IsEditingInstallName) return;
        var trimmed = InstallName.Trim();
        var autoName = ComputeAutoInstallName();
        if (trimmed.Length == 0 || string.Equals(trimmed, autoName, StringComparison.Ordinal))
        {
            InstallName = autoName;
            _hasCustomInstallName = false;
        }
        else
        {
            InstallName = trimmed;
            _hasCustomInstallName = true;
        }
        IsEditingInstallName = false;
    }

    [RelayCommand]
    private void CancelEditInstallName()
    {
        if (!IsEditingInstallName) return;
        InstallName = _installNameBeforeEdit.Length > 0 ? _installNameBeforeEdit : ComputeAutoInstallName();
        IsEditingInstallName = false;
    }

    [RelayCommand]
    private void OpenInstallIconPicker()
    {
        if (IsInstallIconPickerOpen)
        {
            IsInstallIconPickerOpen = false;
            return;
        }

        EnsureInstallIconPresets();
        var primaryKind = LoaderDescriptors.FirstOrDefault(d => _selectedLoaderBuilds.ContainsKey(d.Kind))?.Kind;
        var active = InstallIconPreset
                     ?? (primaryKind switch
                     {
                         "neoforge" => LoaderPresetPrefix + NeoForgeIcon,
                         "fabric" or "fabricapi" => LoaderPresetPrefix + "fabric",
                         "quilt" or "qsl" => LoaderPresetPrefix + "quilt",
                         "optifine" => LoaderPresetPrefix + "optifine",
                         "forge" => ForgeBlockType,
                         _ => null,
                     });

        foreach (var preset in InstallIconPresets)
        {
            preset.IsSelected = preset.Key == active;
        }

        IsInstallIconPickerOpen = true;
    }

    [RelayCommand]
    private void CloseInstallIconPicker() => IsInstallIconPickerOpen = false;

    [RelayCommand]
    private void SetInstallIconPreset(BlockIconModel? preset)
    {
        if (preset is null) return;

        InstallIconPreset = preset.Key;
        _installCustomIconPng = null;
        OnPropertyChanged(nameof(HasInstallCustomIcon));
        foreach (var item in InstallIconPresets) item.IsSelected = item.Key == preset.Key;
        IsInstallIconPickerOpen = false;
        UpdateInstallPreview();
    }

    [RelayCommand]
    private void SetInstallCustomIconPng(byte[]? pngBytes)
    {
        if (pngBytes is not { Length: > 0 }) return;
        try
        {
            var decoded = PngCodec.Decode(pngBytes).ToPixelBuffer();
            InstallIconBitmap = PixelBuffer.Downsample(decoded, IconFileMaxEdge);
        }
        catch (Exception ex)
        {
            ShowBanner($"无法解析图片：{ex.Message}");
            return;
        }

        _installCustomIconPng = pngBytes;
        InstallIconPreset = null;
        foreach (var item in InstallIconPresets) item.IsSelected = false;
        IsInstallIconPickerOpen = false;
        OnPropertyChanged(nameof(HasInstallCustomIcon));
    }

    [RelayCommand]
    private void ClearInstallCustomIcon()
    {
        _installCustomIconPng = null;
        InstallIconPreset = null;
        foreach (var item in InstallIconPresets) item.IsSelected = false;
        IsInstallIconPickerOpen = false;
        OnPropertyChanged(nameof(HasInstallCustomIcon));
        UpdateInstallPreview();
    }

    [RelayCommand]
    private void SelectInstallLoader(LoaderChoiceModel? loader)
    {
        if (loader is null || !loader.IsEnabled) return;

        if (loader.Kind == "vanilla")
        {
            if (HasAnySelectedLoader) ResetInstallLoaders();
            return;
        }

        if (_selectedLoaderBuilds.Remove(loader.Kind) || _pendingSelectKinds.Remove(loader.Kind))
        {
            ClearCompanionApiIfNeeded(loader.Kind);
            RefreshInstallStateAfterLoaderChange();
            return;
        }

        if (_availableLoaderBuilds.TryGetValue(loader.Kind, out var list) && list.Count > 0)
        {
            _selectedLoaderBuilds[loader.Kind] = list[0];
            if (loader.Kind == "fabric") TryAutoSelectLatestFabricApi();
        }
        else if (_loadingLoaderKinds.Contains(loader.Kind))
        {
            _pendingSelectKinds.Add(loader.Kind);
        }
        else
        {
            return;
        }

        RefreshInstallStateAfterLoaderChange();
    }

    [RelayCommand]
    private void ClearInstallLoader(LoaderChoiceModel? loader)
    {
        if (loader is null || loader.Kind == "vanilla") return;
        var changed = _selectedLoaderBuilds.Remove(loader.Kind) | _pendingSelectKinds.Remove(loader.Kind);
        if (changed)
        {
            ClearCompanionApiIfNeeded(loader.Kind);
            RefreshInstallStateAfterLoaderChange();
        }
    }

    [RelayCommand]
    private void ResetInstallLoaders()
    {
        if (!HasAnySelectedLoader) return;
        _selectedLoaderBuilds.Clear();
        _pendingSelectKinds.Clear();
        _declinedApiKinds.Clear();
        RefreshInstallStateAfterLoaderChange();
    }

    private void ClearCompanionApiIfNeeded(string loaderKind)
    {
        if (loaderKind == "fabric")
        {
            _selectedLoaderBuilds.Remove("fabricapi");
            _declinedApiKinds.Remove("fabricapi");
        }
        else if (loaderKind == "quilt") _selectedLoaderBuilds.Remove("qsl");
    }

    private bool TryAutoSelectLatestFabricApi()
    {
        if (!_selectedLoaderBuilds.ContainsKey("fabric") ||
            _declinedApiKinds.Contains("fabricapi") ||
            _selectedLoaderBuilds.ContainsKey("fabricapi") ||
            !_availableLoaderBuilds.TryGetValue("fabricapi", out var apiBuilds) ||
            apiBuilds.Count == 0)
        {
            return false;
        }

        _selectedLoaderBuilds["fabricapi"] = apiBuilds[0];
        return true;
    }

    private void RefreshInstallStateAfterLoaderChange()
    {
        SyncAutoInstallName();
        RefreshInstallTilesState();
        RebuildInstallVersionRows();
        UpdateInstallPreview();
        UpdateInstallFooterAndSummary();
    }

    private void RebuildInstallVersionRows()
    {
        _suppressInlineVersionChange = true;
        try
        {
            InstallVersionRows.Clear();

            var activePrimary = PrimaryTileKinds
                .Where(k => _selectedLoaderBuilds.ContainsKey(k) || _pendingSelectKinds.Contains(k))
                .ToArray();
            if (activePrimary.Length == 0) return;

            foreach (var kind in activePrimary)
            {
                var desc = LoaderDescriptorMap[kind];
                var row = new InstallVersionRowModel
                {
                    Kind = kind,
                    Label = activePrimary.Length == 1 ? "加载器版本" : $"{desc.Label} 版本",
                    IsOptionalApi = false,
                    Placeholder = "加载中…",
                    OnSelectionChanged = OnInlineVersionOptionChanged,
                };

                if (_loadingLoaderKinds.Contains(kind))
                {
                    row.IsLoading = true;
                }
                else if (_availableLoaderBuilds.TryGetValue(kind, out var entries) && entries.Count > 0)
                {
                    _selectedLoaderBuilds.TryGetValue(kind, out var current);
                    LoaderVersionModel? match = null;
                    for (var i = 0; i < entries.Count; i++)
                    {
                        var opt = new LoaderVersionModel
                        {
                            Version = entries[i].Version,
                            Build = entries[i],
                            IsLatest = i == 0,
                        };
                        row.Options.Add(opt);
                        if (current is not null && string.Equals(current.Version, entries[i].Version, StringComparison.Ordinal))
                        {
                            match = opt;
                        }
                    }

                    row.SelectedOption = match ?? row.Options[0];
                }

                InstallVersionRows.Add(row);
            }

            var hasFabric = activePrimary.Contains("fabric", StringComparer.Ordinal);
            var hasQuilt = activePrimary.Contains("quilt", StringComparer.Ordinal);
            if (hasFabric || hasQuilt)
            {
                var apiKind = hasFabric ? "fabricapi" : "qsl";
                var apiLabel = hasFabric ? "Fabric API 版本" : "QSL/QFAPI 版本";
                if (LoaderCatalog.CouldSupportMinecraftVersion(apiKind, InstallVersionId, _installTarget?.ReleasedAt))
                {
                    if (_loadingLoaderKinds.Contains(apiKind))
                    {
                        InstallVersionRows.Add(new InstallVersionRowModel
                        {
                            Kind = apiKind,
                            Label = apiLabel,
                            IsOptionalApi = true,
                            IsLoading = true,
                            Placeholder = "加载中…",
                            OnSelectionChanged = OnInlineVersionOptionChanged,
                        });
                    }
                    else if (_availableLoaderBuilds.TryGetValue(apiKind, out var apiBuilds) && apiBuilds.Count > 0)
                    {
                        var apiRow = new InstallVersionRowModel
                        {
                            Kind = apiKind,
                            Label = apiLabel,
                            IsOptionalApi = true,
                            IsLoading = false,
                            Placeholder = NegiCraftLauncher.Core.Localization.Loc.Current.Get("loader.notInstalled"),
                            OnSelectionChanged = OnInlineVersionOptionChanged,
                        };

                        var noneOpt = new LoaderVersionModel
                        {
                            Version = NegiCraftLauncher.Core.Localization.Loc.Current.Get("loader.notInstalled"),
                            Build = null,
                            IsLatest = false,
                        };
                        apiRow.Options.Add(noneOpt);

                        _selectedLoaderBuilds.TryGetValue(apiKind, out var activeApi);
                        LoaderVersionModel? matchApi = null;
                        for (var i = 0; i < apiBuilds.Count; i++)
                        {
                            var opt = new LoaderVersionModel
                            {
                                Version = apiBuilds[i].Version,
                                Build = apiBuilds[i],
                                IsLatest = i == 0,
                            };
                            apiRow.Options.Add(opt);
                            if (activeApi is not null && string.Equals(activeApi.Version, apiBuilds[i].Version, StringComparison.Ordinal))
                            {
                                matchApi = opt;
                            }
                        }

                        apiRow.SelectedOption = matchApi ?? noneOpt;
                        InstallVersionRows.Add(apiRow);
                    }
                }
            }
        }
        finally
        {
            _suppressInlineVersionChange = false;
            OnPropertyChanged(nameof(HasInstallVersionRows));
        }
    }

    private void OnInlineVersionOptionChanged(InstallVersionRowModel row, LoaderVersionModel? option)
    {
        if (_suppressInlineVersionChange || option is null) return;

        if (row.IsOptionalApi)
        {
            if (option.Build is null)
            {
                _selectedLoaderBuilds.Remove(row.Kind);
                _declinedApiKinds.Add(row.Kind);
            }
            else
            {
                _selectedLoaderBuilds[row.Kind] = option.Build;
                _declinedApiKinds.Remove(row.Kind);
            }
        }
        else if (option.Build is not null)
        {
            _selectedLoaderBuilds[row.Kind] = option.Build;
        }

        SyncAutoInstallName();
        RefreshInstallTilesState();
        UpdateInstallPreview();
        UpdateInstallFooterAndSummary();
    }

    private void RefreshInstallTilesState()
    {
        var anySelected = HasAnySelectedLoader;
        OnPropertyChanged(nameof(HasAnySelectedLoader));
        OnPropertyChanged(nameof(HasNoAvailableLoaders));
        OnPropertyChanged(nameof(CanConfirmInstall));

        foreach (var tile in InstallLoaders)
        {
            if (tile.Kind == "vanilla")
            {
                tile.IsSelected = !anySelected;
                tile.IsEnabled = true;
                tile.IsLoading = false;
                tile.SubText = InstallVersionId;
                continue;
            }

            if (_selectedLoaderBuilds.TryGetValue(tile.Kind, out var selectedBuild))
            {
                tile.IsSelected = true;
                tile.IsEnabled = true;
                tile.IsLoading = false;
                tile.SubText = selectedBuild.Version;
                continue;
            }

            if (_pendingSelectKinds.Contains(tile.Kind))
            {
                tile.IsSelected = true;
                tile.IsEnabled = true;
                tile.IsLoading = true;
                tile.SubText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("common.loading");
                continue;
            }

            tile.IsSelected = false;
            var conflict = FindConflictLabel(tile.Kind);
            if (conflict is not null)
            {
                tile.IsEnabled = false;
                tile.SubText = $"与{conflict}互斥";
            }
            else if (tile.IsLoading)
            {
                tile.IsEnabled = true;
                tile.SubText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("common.loading");
            }
            else
            {
                tile.IsEnabled = true;
                tile.SubText = NegiCraftLauncher.Core.Localization.Loc.Current.Get(anySelected ? "loader.stackable" : "loader.notInstalled");
            }
        }
    }

    private string? FindConflictLabel(string candidateKind)
    {
        if (!LoaderDescriptorMap.TryGetValue(candidateKind, out var desc)) return null;
        foreach (var active in LoaderDescriptors)
        {
            if ((!_selectedLoaderBuilds.ContainsKey(active.Kind) && !_pendingSelectKinds.Contains(active.Kind)) ||
                active.Kind == candidateKind)
            {
                continue;
            }

            if (desc.IncompatibleWith.Contains(active.Kind, StringComparer.Ordinal))
            {
                return active.Label;
            }
        }
        return null;
    }

    private string ComputeAutoInstallName()
    {
        if (_selectedLoaderBuilds.Count == 0) return InstallVersionId;
        var slugs = LoaderDescriptors
            .Where(d => _selectedLoaderBuilds.ContainsKey(d.Kind) &&
                        !(d.Kind == "fabricapi" && _selectedLoaderBuilds.ContainsKey("fabric")))
            .Select(d => d.NameSlug);
        return $"{InstallVersionId}-{string.Join("-", slugs)}";
    }

    private void SyncAutoInstallName()
    {
        if (!_hasCustomInstallName)
        {
            InstallName = ComputeAutoInstallName();
        }
    }

    private void UpdateInstallPreview()
    {
        if (_installCustomIconPng is { Length: > 0 }) return;

        if (InstallIconPreset is { Length: > 0 } preset)
        {
            InstallIconBitmap = preset.StartsWith(LoaderPresetPrefix, StringComparison.Ordinal)
                ? BuiltinIcons.Load(preset[LoaderPresetPrefix.Length..])
                : BlockAssets.Load(preset, IconPresetThumbSize);
            return;
        }

        var primaryKind = LoaderDescriptors.FirstOrDefault(d => _selectedLoaderBuilds.ContainsKey(d.Kind))?.Kind;
        InstallIconBitmap = primaryKind is not null ? IconForLoaderKind(primaryKind) : GameBlockIcon;
    }

    private void UpdateInstallFooterAndSummary()
    {
        InstallFooterTags.Clear();
        InstallFooterTags.Add(new InstallTagModel(InstallVersionId, "mc"));

        var parts = new List<string>();
        foreach (var desc in LoaderDescriptors)
        {
            if (!_selectedLoaderBuilds.TryGetValue(desc.Kind, out var build)) continue;
            InstallFooterTags.Add(new InstallTagModel(desc.Label, desc.Kind));
            InstallFooterTags.Add(new InstallTagModel(build.Version, "neutral"));
            parts.Add($"{desc.Label} {build.Version}");
        }

        var loaderText = parts.Count > 0 ? string.Join(" + ", parts) : "原版";
        InstallSummary = $"Minecraft {InstallVersionId} · {loaderText}";
    }

    [RelayCommand]
    private async Task ConfirmInstallAsync()
    {
        if (!IsInstallSheetOpen || _installTarget is not { } version || _pendingSelectKinds.Count > 0) return;

        var name = InstallName.Trim();
        if (name.Length == 0) name = ComputeAutoInstallName();

        var selections = new Dictionary<string, LoaderBuildEntry>(_selectedLoaderBuilds, StringComparer.Ordinal);
        var preset = InstallIconPreset;
        var customIconPng = _installCustomIconPng;

        IsEditingInstallName = false;
        IsInstallIconPickerOpen = false;
        IsInstallSheetOpen = false;

        var task = BeginTask($"安装 {name}");
        task.RetryPayloadJson = SerializeRetrySpec(new DownloadRetrySpec
        {
            Kind = "sheet_install",
            VersionId = version.Id,
            VersionKind = version.Kind,
            ReleasedAt = version.ReleasedAt,
            ManifestUrl = version.ManifestUrl,
            InstanceName = name,
            Selections = selections,
            IconPreset = preset,
            CustomIconBase64 = customIconPng is { Length: > 0 } ? Convert.ToBase64String(customIconPng) : null,
        });
        task.Retry = ct => RunSheetInstallAsync(version, name, selections, preset, customIconPng, task, ct);
        await RunSheetInstallAsync(version, name, selections, preset, customIconPng, task, task.Cts!.Token);
    }

    private async Task RunSheetInstallAsync(
        GameVersionModel version, string name, Dictionary<string, LoaderBuildEntry> selections,
        string? iconPreset, byte[]? customIconPng, DownloadTaskModel task, CancellationToken ct)
    {
        try
        {
            var primaryKind = new[] { "forge", "neoforge", "fabric", "quilt" }
                .FirstOrDefault(k => selections.ContainsKey(k));
            selections.TryGetValue("optifine", out var optifine);
            var companionKinds = new[] { "fabricapi", "qsl" }
                .Where(k => selections.ContainsKey(k))
                .ToList();

            Instance instance;
            if (primaryKind is null && optifine is null && companionKinds.Count == 0)
            {
                instance = await _launcher.CreateInstanceAsync(version.Id, name, Track(task), ct);
            }
            else
            {
                var source = await ResolveSourceWithHintAsync(ct);
                var installer = new VersionInstaller(_launcher.Instances.GameRoot, NclHttp.Shared, _launcher.Settings.DownloadThreads);

                // 所有加载器/独立 OptiFine 均生成 inheritsFrom 指向原版的 profile，因此先确保原版核心与资源就绪。
                await installer.InstallAsync(version.Id, source, WindowInstallProgress(task, 0.0, 0.72), ct);

                var existingIds = new HashSet<string>(
                    _launcher.Instances.Instances.Select(i => i.Id), StringComparer.OrdinalIgnoreCase);
                var loaderTag = BuildInstanceLoaderLabel(primaryKind, optifine, selections);
                instance = _launcher.Instances.Create(version.Id, name, loaderTag);
                instance.Isolated = _launcher.Settings.VersionIsolation;
                _launcher.Instances.Save();

                try
                {
                    if (primaryKind is not null)
                    {
                        var desc = LoaderDescriptorMap[primaryKind];
                        var build = selections[primaryKind];
                        task.Status = $"正在安装 {desc.Label}";
                        task.Detail = build.Version;
                        task.Progress = Math.Max(task.Progress, 72);
                        task.PercentText = $"{(int)task.Progress}%";
                        task.RecordStep($"安装 {desc.Label}", build.Version, 0);

                        await LoaderInstaller.InstallAsync(
                            installer.Repository, instance.Id, version.Id,
                            new LoaderRequirement(primaryKind, build.Version), source, NclHttp.Shared, ct,
                            _launcher.Settings.JavaPath, WindowInstallProgress(task, 0.72, 0.84));
                        await installer.InstallAsync(instance.Id, version.Id, source, WindowInstallProgress(task, 0.84, 0.92), ct);
                    }

                    var gameDir = _launcher.Instances.GameDirectoryFor(instance);
                    if (optifine is not null)
                    {
                        task.Status = "正在安装 OptiFine";
                        task.Detail = optifine.Version;
                        task.Progress = Math.Max(task.Progress, 93);
                        task.PercentText = $"{(int)task.Progress}%";
                        task.RecordStep("安装 OptiFine", optifine.Version, 0.1);

                        if (primaryKind == "forge")
                        {
                            await LoaderInstaller.InstallCompanionModAsync(gameDir, optifine, source, NclHttp.Shared, ct);
                        }
                        else
                        {
                            await LoaderInstaller.InstallOptiFineStandaloneAsync(
                                installer.Repository, instance.Id, version.Id, optifine,
                                _launcher.Settings.JavaPath, NclHttp.Shared, ct);
                        }

                        task.RecordStep("安装 OptiFine", optifine.Version, 1.0);
                    }

                    foreach (var modKind in companionKinds)
                    {
                        var desc = LoaderDescriptorMap[modKind];
                        var build = selections[modKind];
                        var stepTitle = $"下载 {desc.Label}";
                        task.Status = $"正在下载 {desc.Label}";
                        task.Detail = build.Version;
                        task.Progress = Math.Max(task.Progress, 96);
                        task.PercentText = $"{(int)task.Progress}%";
                        task.RecordStep(stepTitle, build.Version, 0.1);
                        await LoaderInstaller.InstallCompanionModAsync(gameDir, build, source, NclHttp.Shared, ct);
                        task.RecordStep(stepTitle, build.Version, 1.0);
                    }
                }
                catch
                {
                    // 安装半途失败时回收本次新建的空壳实例，避免列表里残留点不开的项。
                    if (!existingIds.Contains(instance.Id))
                    {
                        _launcher.Instances.Delete(instance.Id);
                        RefreshInstances();
                    }
                    throw;
                }

                _launcher.Instances.Load();
            }

            var installed = _launcher.Instances.Instances.FirstOrDefault(i => i.Id == instance.Id) ?? instance;
            if (customIconPng is { Length: > 0 })
            {
                _launcher.Instances.SetCustomIconBytes(installed, customIconPng);
            }
            else if (!string.IsNullOrEmpty(iconPreset))
            {
                _launcher.Instances.SetIconPreset(installed, iconPreset);
            }

            FinishTask(task, NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done"));
            _launcher.SelectInstance(installed);
            RefreshInstances();
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.installReady"), installed.DisplayName));
        }
        catch (Exception ex)
        {
            EndTask(task, ex);
            if (task.TaskState != "paused")
            {
                AppendInstallLog($"安装 {name} ({version.Id})", ex);
                ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.installVersionFailed"), version.Id, ex.Message));
            }
        }
    }

    private static void AppendInstallLog(string context, Exception ex)
    {
        try
        {
            NclPaths.EnsureDirectory(NclPaths.LogDirectory);
            var logPath = Path.Combine(NclPaths.LogDirectory, "install.log");
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context} 失败：{ex}\n\n";
            File.AppendAllText(logPath, line);
        }
        catch { }
    }

    private static string BuildInstanceLoaderLabel(
        string? primaryKind, LoaderBuildEntry? optifine, Dictionary<string, LoaderBuildEntry> selections)
    {
        if (primaryKind is not null && LoaderDescriptorMap.TryGetValue(primaryKind, out var desc))
        {
            return $"{desc.Label} {selections[primaryKind].Version}";
        }
        if (optifine is not null) return $"OptiFine {optifine.Version}";
        return "原版";
    }

    private static IProgress<InstallProgress> WindowInstallProgress(DownloadTaskModel task, double from, double to) =>
        new CallbackProgress<InstallProgress>(p => AppDispatcher.Current.Post(() =>
        {
            if (task.IsFinished) return;
            var pct = Math.Clamp((from + (to - from) * Math.Clamp(p.Fraction, 0, 1)) * 100.0, 0, 100);
            pct = Math.Max(task.Progress, pct);
            if (!string.Equals(p.Stage, "完成", StringComparison.Ordinal))
            {
                task.Status = p.Stage;
            }
            task.Progress = pct;
            task.PercentText = $"{(int)pct}%";
            task.SpeedText = FormatSpeed(p.BytesPerSecond);
            task.EtaText = FormatEta(p.EstimatedSecondsRemaining);
            if (!string.IsNullOrWhiteSpace(p.Detail)) task.Detail = p.Detail;
            task.RecordStep(p.Stage, p.Detail, p.StepFraction ?? p.Fraction);
        }));

    // ==========================================================
    // Downloads
    // ==========================================================

    public event Action<string>? CopyTextRequested;
    public event Action? ResScrollToTopRequested;

    public ObservableCollection<DownloadTaskModel> Downloads { get; } = new();

    public bool HasDownloads => Downloads.Count > 0;

    public bool HasCompletedDownloads => Downloads.Any(t => t.IsSucceeded);

    public string DownloadBadgeText => Downloads.Count.ToString();

    public int ActiveDownloadCount => Downloads.Count(t => t.IsRunning);

    public bool HasActiveDownloads => ActiveDownloadCount > 0;

    public string ActiveDownloadBadgeText => ActiveDownloadCount.ToString();

    public double ActiveDownloadProgress
    {
        get
        {
            var running = Downloads.Where(t => t.IsRunning).ToList();
            if (running.Count == 0) return 0;
            return Math.Clamp(running.Average(t => t.Progress), 0, 100);
        }
    }

    public void RefreshHasDownloads()
    {
        OnPropertyChanged(nameof(HasDownloads));
        OnPropertyChanged(nameof(HasCompletedDownloads));
        OnPropertyChanged(nameof(DownloadBadgeText));
        NotifyActiveDownloadState();
    }

    private void NotifyActiveDownloadState()
    {
        OnPropertyChanged(nameof(ActiveDownloadCount));
        OnPropertyChanged(nameof(HasActiveDownloads));
        OnPropertyChanged(nameof(ActiveDownloadBadgeText));
        OnPropertyChanged(nameof(ActiveDownloadProgress));
        OnPropertyChanged(nameof(HasCompletedDownloads));
    }

    private void OnDownloadsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (DownloadTaskModel task in e.OldItems)
                task.PropertyChanged -= OnDownloadTaskPropertyChanged;
        }
        if (e.NewItems is not null)
        {
            foreach (DownloadTaskModel task in e.NewItems)
                task.PropertyChanged += OnDownloadTaskPropertyChanged;
        }
        NotifyActiveDownloadState();
    }

    private void OnDownloadTaskPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DownloadTaskModel.Progress) or nameof(DownloadTaskModel.IsFinished) or nameof(DownloadTaskModel.Status))
        {
            NotifyActiveDownloadState();
        }
        if (e.PropertyName == nameof(DownloadTaskModel.IsFinished) && sender is DownloadTaskModel task && task.IsFinished && !_loadingDownloadHistory)
        {
            task.CompletedAt ??= DateTime.Now;
            SaveDownloadHistory();
        }
    }

    private const int MaxDownloadHistoryItems = 50;
    private static string DownloadHistoryFile => Path.Combine(NclPaths.LogDirectory, "download-history.json");
    private bool _loadingDownloadHistory;

    private sealed class DownloadHistoryRecord
    {
        public string Name { get; set; } = "";
        public string Status { get; set; } = "";
        public string? Outcome { get; set; }
        public double Progress { get; set; }
        public string PercentText { get; set; } = "";
        public string Detail { get; set; } = "";
        public string ErrorDetail { get; set; } = "";
        public string? RetryPayloadJson { get; set; }
        public DateTime CompletedAt { get; set; }
        public List<DownloadHistoryStepRecord> Steps { get; set; } = new();
    }

    private sealed class DownloadRetrySpec
    {
        public string Kind { get; set; } = "";
        public string? Title { get; set; }
        public string? Category { get; set; }
        public string? ProjectId { get; set; }
        public string? VersionId { get; set; }
        public string? VersionKind { get; set; }
        public DateTimeOffset? ReleasedAt { get; set; }
        public string? ManifestUrl { get; set; }
        public string? InstanceName { get; set; }
        public string? TargetFolder { get; set; }
        public string? TargetGameDirectory { get; set; }
        public string? TargetInstanceId { get; set; }
        public string? TargetLoader { get; set; }
        public string? TargetLoaderFacet { get; set; }
        public string? WorldFolderPath { get; set; }
        public string? WorldFolderName { get; set; }
        public string? WorldDisplayName { get; set; }
        public bool AutoDeps { get; set; }
        public string? IconUrl { get; set; }
        public string? IconPreset { get; set; }
        public string? CustomIconBase64 { get; set; }
        public int JavaMajor { get; set; }
        public string? JavaComponent { get; set; }
        public Dictionary<string, LoaderBuildEntry>? Selections { get; set; }
        public ModrinthVersion? ModrinthVersion { get; set; }
    }

    private static string? SerializeRetrySpec(DownloadRetrySpec spec)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Serialize(spec);
        }
        catch
        {
            return null;
        }
    }

    private Func<CancellationToken, Task>? BuildRetryAction(string? json, DownloadTaskModel task)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        DownloadRetrySpec? spec;
        try
        {
            spec = System.Text.Json.JsonSerializer.Deserialize<DownloadRetrySpec>(json);
        }
        catch
        {
            return null;
        }
        if (spec is null || string.IsNullOrWhiteSpace(spec.Kind)) return null;

        switch (spec.Kind)
        {
            case "sheet_install" when !string.IsNullOrWhiteSpace(spec.VersionId):
            {
                var ver = new GameVersionModel
                {
                    Id = spec.VersionId!,
                    Kind = string.IsNullOrWhiteSpace(spec.VersionKind) ? "release" : spec.VersionKind!,
                    ReleasedAt = spec.ReleasedAt ?? DateTimeOffset.UtcNow,
                    ReleaseText = "",
                    ManifestUrl = spec.ManifestUrl ?? "",
                    Icon = new PixelBuffer(1, 1),
                };
                var name = string.IsNullOrWhiteSpace(spec.InstanceName) ? spec.VersionId! : spec.InstanceName!;
                var selections = spec.Selections is null
                    ? new Dictionary<string, LoaderBuildEntry>(StringComparer.Ordinal)
                    : new Dictionary<string, LoaderBuildEntry>(spec.Selections, StringComparer.Ordinal);
                byte[]? iconBytes = null;
                if (!string.IsNullOrEmpty(spec.CustomIconBase64))
                {
                    try { iconBytes = Convert.FromBase64String(spec.CustomIconBase64); } catch { }
                }
                return ct => RunSheetInstallAsync(ver, name, selections, spec.IconPreset, iconBytes, task, ct);
            }
            case "modpack" when spec.ModrinthVersion is not null:
            {
                var title = spec.Title ?? spec.InstanceName ?? "Modpack";
                var targetFolder = spec.TargetFolder ?? ActiveFolderPath;
                var instanceName = string.IsNullOrWhiteSpace(spec.InstanceName) ? title : spec.InstanceName!;
                var version = spec.ModrinthVersion;
                return ct => RunModrinthPackInstallAsync(title, version, targetFolder, instanceName, task, ct);
            }
            case "datapack" when spec.ModrinthVersion is not null && !string.IsNullOrWhiteSpace(spec.TargetGameDirectory) && !string.IsNullOrWhiteSpace(spec.WorldFolderName):
            {
                var title = spec.Title ?? "Datapack";
                var version = spec.ModrinthVersion;
                var target = new ResTargetInstanceModel
                {
                    Id = spec.TargetInstanceId ?? "",
                    Name = spec.InstanceName ?? "",
                    VersionId = spec.VersionId ?? "",
                    Loader = spec.TargetLoader ?? "",
                    LoaderFacet = spec.TargetLoaderFacet ?? "",
                    GameDirectory = spec.TargetGameDirectory!,
                };
                var world = new ResTargetWorldModel
                {
                    FolderName = spec.WorldFolderName!,
                    DisplayName = spec.WorldDisplayName ?? spec.WorldFolderName!,
                    FolderPath = spec.WorldFolderPath ?? Path.Combine(spec.TargetGameDirectory!, "saves", spec.WorldFolderName!),
                    DatapacksPath = Path.Combine(spec.TargetGameDirectory!, "saves", spec.WorldFolderName!, "datapacks"),
                };
                return ct => RunModrinthDatapackInstallAsync(title, version, target, world, task, ct);
            }
            case "resource" when spec.ModrinthVersion is not null && !string.IsNullOrWhiteSpace(spec.TargetGameDirectory):
            {
                var title = spec.Title ?? "Resource";
                var category = string.IsNullOrWhiteSpace(spec.Category) ? "mod" : spec.Category!;
                var version = spec.ModrinthVersion;
                var target = new ResTargetInstanceModel
                {
                    Id = spec.TargetInstanceId ?? "",
                    Name = spec.InstanceName ?? "",
                    VersionId = spec.VersionId ?? "",
                    Loader = spec.TargetLoader ?? "",
                    LoaderFacet = spec.TargetLoaderFacet ?? "",
                    GameDirectory = spec.TargetGameDirectory!,
                };
                var autoDeps = spec.AutoDeps;
                var iconUrl = spec.IconUrl;
                var projectId = spec.ProjectId;
                return ct => RunModrinthResourceInstallAsync(title, category, version, target, autoDeps, task, ct, iconUrl, projectId);
            }
            case "version" when !string.IsNullOrWhiteSpace(spec.VersionId):
            {
                var verId = spec.VersionId!;
                var res = new ResourceModel
                {
                    Name = spec.InstanceName ?? verId,
                    VersionId = verId,
                };
                var name = string.IsNullOrWhiteSpace(spec.InstanceName) ? verId : spec.InstanceName!;
                return ct => RunVersionInstallAsync(res, name, task, ct);
            }
            case "quick_modrinth" when !string.IsNullOrWhiteSpace(spec.ProjectId):
            {
                var res = new ResourceModel
                {
                    Name = spec.Title ?? spec.ProjectId!,
                    ProjectId = spec.ProjectId!,
                    Category = string.IsNullOrWhiteSpace(spec.Category) ? "mod" : spec.Category!,
                };
                return ct => RunModrinthInstallAsync(res, task, ct);
            }
            case "java" when spec.JavaMajor > 0:
            {
                var major = spec.JavaMajor;
                var component = spec.JavaComponent;
                return ct => RunJavaDownloadAsync(task, major, component, showBannerOnSuccess: true, mirrorToLaunch: false, ct);
            }
            default:
                return null;
        }
    }

    private sealed class DownloadHistoryStepRecord
    {
        public string Title { get; set; } = "";
        public string Detail { get; set; } = "";
        public double Progress { get; set; }
        public string PercentText { get; set; } = "";
        public string State { get; set; } = "done";
    }

    private void LoadDownloadHistory()
    {
        var path = DownloadHistoryFile;
        if (!File.Exists(path)) return;
        _loadingDownloadHistory = true;
        try
        {
            var json = File.ReadAllText(path);
            var records = System.Text.Json.JsonSerializer.Deserialize<List<DownloadHistoryRecord>>(json);
            if (records is null || records.Count == 0) return;
            foreach (var rec in records.Take(MaxDownloadHistoryItems))
            {
                if (string.IsNullOrWhiteSpace(rec.Name)) continue;
                var task = new DownloadTaskModel
                {
                    Name = rec.Name,
                    Status = rec.Status,
                    Outcome = rec.Outcome,
                    Progress = rec.Progress,
                    PercentText = rec.PercentText,
                    Detail = rec.Detail,
                    ErrorDetail = rec.ErrorDetail,
                    RetryPayloadJson = rec.RetryPayloadJson,
                    CompletedAt = rec.CompletedAt == default ? null : rec.CompletedAt,
                    IsFinished = true,
                };
                task.Retry = BuildRetryAction(task.RetryPayloadJson, task);
                foreach (var s in rec.Steps)
                {
                    task.Steps.Add(new DownloadStepModel
                    {
                        Title = s.Title,
                        Detail = s.Detail,
                        Progress = s.Progress,
                        PercentText = s.PercentText,
                        State = s.State,
                    });
                }
                Downloads.Add(task);
            }
            RefreshHasDownloads();
        }
        catch { }
        finally
        {
            _loadingDownloadHistory = false;
        }
    }

    private void SaveDownloadHistory()
    {
        if (_loadingDownloadHistory) return;
        try
        {
            var records = Downloads
                .Where(t => t.IsFinished && !string.IsNullOrWhiteSpace(t.Name))
                .OrderByDescending(t => t.CompletedAt ?? DateTime.MinValue)
                .Take(MaxDownloadHistoryItems)
                .Select(t => new DownloadHistoryRecord
                {
                    Name = t.Name,
                    Status = t.Status,
                    Outcome = t.Outcome,
                    Progress = t.Progress,
                    PercentText = t.PercentText,
                    Detail = t.Detail,
                    ErrorDetail = t.ErrorDetail,
                    RetryPayloadJson = t.RetryPayloadJson,
                    CompletedAt = t.CompletedAt ?? DateTime.Now,
                    Steps = t.Steps.Select(s => new DownloadHistoryStepRecord
                    {
                        Title = s.Title,
                        Detail = s.Detail,
                        Progress = s.Progress,
                        PercentText = s.PercentText,
                        State = s.State,
                    }).ToList(),
                })
                .ToList();

            Directory.CreateDirectory(NclPaths.LogDirectory);
            File.WriteAllText(DownloadHistoryFile, System.Text.Json.JsonSerializer.Serialize(records, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    /// <summary>The task list hangs off the download page as a popover instead of owning a page.</summary>
    [ObservableProperty]
    private bool _isDlPopOpen;

    [RelayCommand]
    private void ToggleDlPop()
    {
        IsDlPopOpen = !IsDlPopOpen;
        IsAccPopOpen = false;
        IsInstPopOpen = false;
    }

    [RelayCommand]
    private void ClearDownloads()
    {
        foreach (var task in Downloads.Where(t => t.IsSucceeded).ToList())
        {
            task.Cts?.Dispose();
            Downloads.Remove(task);
        }
        RefreshHasDownloads();
        SaveDownloadHistory();
    }

    [RelayCommand]
    private void RemoveDownloadTask(DownloadTaskModel? task)
    {
        if (task is null || !task.IsFinished) return;
        task.Cts?.Dispose();
        Downloads.Remove(task);
        RefreshHasDownloads();
        SaveDownloadHistory();
    }

    [RelayCommand]
    private void OpenInstallLog()
    {
        var logPath = Path.Combine(NclPaths.LogDirectory, "install.log");
        if (File.Exists(logPath))
        {
            try
            {
                Process.Start(new ProcessStartInfo(logPath) { UseShellExecute = true });
                return;
            }
            catch { }
        }
        OpenFolder(NclPaths.LogDirectory);
    }

    [RelayCommand]
    private void CopyDownloadError(DownloadTaskModel? task)
    {
        if (task is null) return;
        var text = !string.IsNullOrWhiteSpace(task.ErrorDetail)
            ? $"[{task.Name}]\n{task.ErrorDetail}"
            : $"[{task.Name}]\n{task.Detail}";
        if (string.IsNullOrWhiteSpace(text)) return;
        CopyTextRequested?.Invoke(text);
        ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.copiedError"));
    }

    private DownloadTaskModel BeginTask(string name)
    {
        var task = new DownloadTaskModel { Name = name, Cts = new CancellationTokenSource() };
        Downloads.Insert(0, task);
        RefreshHasDownloads();
        return task;
    }

    private static void FinishTask(DownloadTaskModel task, string status)
    {
        task.CompleteSteps();
        task.Outcome = "done";
        task.Status = status;
        task.Progress = 100;
        task.PercentText = "100%";
        task.SpeedText = "";
        task.EtaText = "";
        task.Detail = "";
        task.IsFinished = true;
    }

    private static void FailTask(DownloadTaskModel task, Exception ex)
    {
        task.ErrorDetail = ex.ToString();
        task.FailCurrentStep(ex.Message);
        task.IsExpanded = true;
        task.Outcome = "failed";
        task.Status = NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.failed");
        task.SpeedText = "";
        task.EtaText = "";
        task.Detail = ex.Message;
        task.IsFinished = true;
    }

    /// <summary>An aborted run is not a failure: keep the row resumable instead of red.</summary>
    private static void EndTask(DownloadTaskModel task, Exception ex)
    {
        if (task.Cts?.IsCancellationRequested == true)
        {
            task.CancelCurrentStep(task.PauseRequested);
            task.Outcome = "paused";
            task.Status = NegiCraftLauncher.Core.Localization.Loc.Current.Get(task.PauseRequested ? "task.state.paused" : "task.state.cancelled");
            task.SpeedText = "";
            task.EtaText = "";
            task.Detail = task.PauseRequested ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.pauseDetail") : "";
            task.IsFinished = true;
            return;
        }

        FailTask(task, ex);
    }

    [RelayCommand]
    private void ToggleDownloadTaskExpanded(DownloadTaskModel task) => task.IsExpanded = !task.IsExpanded;

    [RelayCommand]
    private void PauseDownloadTask(DownloadTaskModel task)
    {
        task.PauseRequested = true;
        task.Cts?.Cancel();
    }

    [RelayCommand]
    private void CancelDownloadTask(DownloadTaskModel task)
    {
        task.PauseRequested = false;
        task.Cts?.Cancel();
    }

    [RelayCommand]
    private async Task ResumeDownloadTaskAsync(DownloadTaskModel task)
    {
        if (task.Retry is not { } retry) return;

        task.Cts?.Dispose();
        task.Cts = new CancellationTokenSource();
        task.PauseRequested = false;
        task.IsFinished = false;
        task.ClearSteps();
        task.Status = "等待中";
        task.SpeedText = "";
        task.EtaText = "";
        task.Detail = "";
        task.ErrorDetail = "";

        try
        {
            await retry(task.Cts.Token);
        }
        catch (Exception ex)
        {
            EndTask(task, ex);
        }
    }

    /// <summary>Progress reports arrive on downloader threads, so they are posted to the UI thread.</summary>
    private static IProgress<InstallProgress> Track(DownloadTaskModel task) =>
        new CallbackProgress<InstallProgress>(p => AppDispatcher.Current.Post(() => Apply(task, p)));

    /// <summary>Updates only the home launch progress bar without creating a download task entry.</summary>
    private IProgress<InstallProgress> TrackLaunchOnly() =>
        new CallbackProgress<InstallProgress>(p => AppDispatcher.Current.Post(() =>
        {
            if (IsWaitingForWindow) return;
            LaunchStepText = p.Stage;
            LaunchProgress = Math.Clamp(p.Fraction * 100, 0, 100);
            LaunchPctText = $"{(int)LaunchProgress}%";
        }));

    /// <summary>The launch button's progress card mirrors the same reports the download page shows.</summary>
    private IProgress<InstallProgress> TrackLaunch(DownloadTaskModel task) =>
        new CallbackProgress<InstallProgress>(p => AppDispatcher.Current.Post(() =>
        {
            if (IsWaitingForWindow || task.IsFinished) return;
            Apply(task, p);
            LaunchStepText = p.Stage;
            LaunchProgress = Math.Clamp(p.Fraction * 100, 0, 100);
            LaunchPctText = $"{(int)LaunchProgress}%";
        }));

    private static void Apply(DownloadTaskModel task, InstallProgress progress)
    {
        if (task.IsFinished) return;
        var pct = Math.Clamp(progress.Fraction * 100, 0, 100);
        if (!string.Equals(progress.Stage, "完成", StringComparison.Ordinal) || pct >= 100)
        {
            task.Status = progress.Stage;
        }
        task.Progress = pct;
        task.PercentText = $"{(int)pct}%";
        task.SpeedText = FormatSpeed(progress.BytesPerSecond);
        task.EtaText = FormatEta(progress.EstimatedSecondsRemaining);
        task.Detail = progress.Detail ?? "";
        task.RecordStep(progress.Stage, progress.Detail, progress.StepFraction ?? progress.Fraction);
    }

    private static string FormatSpeed(double bytesPerSecond)
    {
        if (double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond) || bytesPerSecond < 1024) return "";
        if (bytesPerSecond >= 1024 * 1024) return $"{bytesPerSecond / (1024 * 1024):0.0} MB/s";
        return $"{bytesPerSecond / 1024:0} KB/s";
    }

    private static string FormatEta(double? seconds)
    {
        if (seconds is not { } s || double.IsNaN(s) || double.IsInfinity(s) || s <= 0) return "";
        var total = (int)Math.Ceiling(s);
        if (total < 60) return $"剩余 {total}s";
        var minutes = total / 60;
        var rem = total % 60;
        if (minutes < 60) return rem == 0 ? $"剩余 {minutes}m" : $"剩余 {minutes}m {rem}s";
        return $"剩余 {minutes / 60}h {minutes % 60}m";
    }

    private async Task<IDownloadSource> ResolveSourceWithHintAsync(CancellationToken ct = default)
    {
        var source = await _launcher.ResolveSourceAsync(ct).ConfigureAwait(true);
        OnPropertyChanged(nameof(SourceHint));
        return source;
    }

    // ==========================================================
    // Resources
    // ==========================================================

    private sealed class ResTabState
    {
        public string Search = "";
        public string Source = "全部";
        public string Version = "全部";
        public string Loader = "全部";
        public string Type = "全部";
        public string Sort = "downloads";
        public string ViewMode;
        public int Page = 1;
        public int TotalHits;
        public bool Loaded;
        public bool LoadFailed;
        public string CacheKey = "";
        public readonly Dictionary<int, ModrinthSearchPage> PageCache = new();
        public readonly Dictionary<int, (int TotalHits, List<ResourceModel> Items)> BuiltCache = new();

        public ResTabState(string defaultViewMode = "list")
        {
            ViewMode = defaultViewMode;
        }

        public int PageSize => ResPageItemCount;

        public void EnsureCacheKey(string key)
        {
            if (string.Equals(CacheKey, key, StringComparison.Ordinal)) return;
            CacheKey = key;
            PageCache.Clear();
            BuiltCache.Clear();
        }
    }

    private const int ResGridRowsPerPage = 8;
    private const int ResGridColumns = 3;
    private const int ResPageItemCount = ResGridRowsPerPage * ResGridColumns;
    private const int ResPrefetchAheadPages = 2;
    private CancellationTokenSource? _resPrefetchCts;
    private readonly Dictionary<string, Task<ModrinthSearchPage>> _inFlightResPages = new();

    private readonly Dictionary<string, ResTabState> _resTabStates = new()
    {
        ["mod"] = new("list"),
        ["pack"] = new("grid"),
        ["rp"] = new("grid"),
        ["shader"] = new("grid"),
        ["datapack"] = new("list"),
    };

    private static readonly string[] ResSourceChoices = { "全部", "Modrinth", "CurseForge" };

    private static readonly Dictionary<string, (string Label, string Slug)[]> ResLoaderChoices = new()
    {
        ["mod"] = new[]
        {
            ("全部", ""),
            ("Fabric", "fabric"),
            ("NeoForge", "neoforge"),
            ("Forge", "forge"),
            ("Quilt", "quilt"),
        },
        ["pack"] = new[]
        {
            ("全部", ""),
            ("Fabric", "fabric"),
            ("NeoForge", "neoforge"),
            ("Forge", "forge"),
            ("Quilt", "quilt"),
        },
        ["shader"] = new[]
        {
            ("全部", ""),
            ("Iris", "iris"),
            ("OptiFine", "optifine"),
        },
    };

    private static readonly Dictionary<string, (string Label, string Slug)[]> ResTypeChoices = new()
    {
        ["mod"] = new[]
        {
            ("全部", ""),
            ("优化", "optimization"),
            ("前置库", "library"),
            ("实用", "utility"),
            ("装饰", "decoration"),
            ("冒险", "adventure"),
            ("科技", "technology"),
            ("食物", "food"),
        },
        ["pack"] = new[]
        {
            ("全部", ""),
            ("优化", "optimization"),
            ("冒险", "adventure"),
            ("科技", "technology"),
            ("魔法", "magic"),
            ("轻量", "lightweight"),
            ("生存", "challenging"),
        },
        ["rp"] = new[]
        {
            ("全部", ""),
            ("原版风格", "vanilla-like"),
            ("写实", "realistic"),
            ("简约", "simplistic"),
            ("界面", "gui"),
            ("实体", "entities"),
            ("方块", "tweaks"),
            ("汉化", "utility"),
        },
        ["shader"] = new[]
        {
            ("全部", ""),
            ("原版风格", "vanilla-like"),
            ("奇幻", "fantasy"),
            ("半写实", "semi-realistic"),
            ("卡通", "cartoon"),
        },
        ["datapack"] = new[]
        {
            ("全部", ""),
            ("冒险", "adventure"),
            ("游戏机制", "game-mechanics"),
            ("世界生成", "worldgen"),
            ("实用", "utility"),
            ("装备", "equipment"),
            ("食物", "food"),
            ("魔法", "magic"),
            ("优化", "optimization"),
        },
    };

    private static readonly (string Start, string End)[] PackCoverPalettes =
    {
        ("#2FB35A", "#2B6F63"),
        ("#8B46D6", "#7D2F5D"),
        ("#6B389D", "#4D2859"),
        ("#C25B2D", "#7D6721"),
        ("#2B83A8", "#3B4F91"),
        ("#95C033", "#3F7C27"),
        ("#B6472C", "#6D5521"),
        ("#32946D", "#2A5F72"),
    };

    private static readonly (string Start, string End)[] ShaderCoverPalettes =
    {
        ("#86CF28", "#16301B"),
        ("#E09C46", "#22172A"),
        ("#279FE6", "#0D1D40"),
        ("#C2D629", "#182B18"),
        ("#32A88A", "#122138"),
        ("#8B47C9", "#1F1436"),
    };

    [ObservableProperty]
    private string _currentResCategory = "game";

    public BatchObservableCollection<ResourceModel> FilteredResources { get; } = new();

    public BatchObservableCollection<ResourceCardRow> ResourceCardRows { get; } = new();

    public BatchObservableCollection<object> ResListEntries { get; } = new();

    public BatchObservableCollection<object> ResGridEntries { get; } = new();

    private static readonly ResPaginationFooter PaginationFooterMarker = new();

    public ObservableCollection<ResFilterOptionModel> ResFilterPopOptions { get; } = new();

    public BatchObservableCollection<ResPageButtonModel> ResPaginationItems { get; } = new();

    [ObservableProperty]
    private string _resourceSearch = "";

    [ObservableProperty]
    private bool _isLoadingResources;

    [ObservableProperty]
    private string _resourceEmptyText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.empty");

    [ObservableProperty]
    private bool _isResSortPopOpen;

    [ObservableProperty]
    private bool _isResFilterPopOpen;

    [ObservableProperty]
    private string _activeResFilterSlot = "";

    private bool _syncingResState;

    public bool HasResources => IsResTab && (ActiveResState.ViewMode == "grid" ? ResourceCardRows.Count > 0 : FilteredResources.Count > 0);

    public bool IsResListView => IsResTab && ActiveResState.ViewMode == "list";

    public bool IsResGridView => IsResTab && ActiveResState.ViewMode == "grid";

    public bool IsResListVisible => IsResTab && HasResources;

    public bool IsResEmptyVisible => IsResTab && !HasResources;

    private ResTabState ActiveResState =>
        _resTabStates.TryGetValue(CurrentResCategory, out var s) ? s : _resTabStates["mod"];

    public string ResSearchPlaceholder => CurrentResCategory switch
    {
        "pack" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.search.pack"),
        "rp" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.search.rp"),
        "shader" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.search.shader"),
        "datapack" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.search.datapack"),
        _ => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.search.mod"),
    };

    public string ResSourceFilter => ActiveResState.Source;

    public string ResSourceFilterLabel => LocalizeResAll(ActiveResState.Source);

    public string ResVersionFilter => ActiveResState.Version;

    public string ResVersionFilterLabel => LocalizeResAll(ActiveResState.Version);

    public string ResLoaderFilter => ActiveResState.Loader;

    public string ResLoaderFilterLabel => LocalizeResAll(ActiveResState.Loader);

    public bool HasResLoaderFilter => CurrentResCategory is "mod" or "pack" or "shader";

    public string ResTypeFilter => ActiveResState.Type;

    public string ResTypeFilterLabel => LocalizeResTypeLabel(CurrentResCategory, ActiveResState.Type);

    public string ResSort => ActiveResState.Sort;

    public string ResSortLabel => ActiveResState.Sort switch
    {
        "relevance" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.sort.relevance"),
        "follows" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.sort.follows"),
        "modified" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.sort.modified"),
        _ => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.sort.downloads"),
    };

    private static string LocalizeResAll(string value) =>
        value == "全部" ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("common.all") : value;

    private static string LocalizeResTypeLabel(string category, string rawLabel)
    {
        if (rawLabel == "全部") return NegiCraftLauncher.Core.Localization.Loc.Current.Get("common.all");
        if (rawLabel == "汉化") return NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.type.translation");
        var slug = LookupCategorySlug(category, rawLabel);
        if (string.IsNullOrEmpty(slug)) return rawLabel;
        var key = $"download.type.{slug}";
        var localized = NegiCraftLauncher.Core.Localization.Loc.Current.Get(key);
        return localized == key ? rawLabel : localized;
    }

    private void RefreshLocalizedMainUi()
    {
        // Home
        if (!IsLaunching)
            LaunchBtnText = NegiCraftLauncher.Core.Localization.Loc.Current.Get(IsGameRunning ? "home.launch.running" : "home.launch");

        // Accounts
        foreach (var acc in Accounts) acc.RefreshLocalized();
        OnPropertyChanged(nameof(AccountInfoName));
        OnPropertyChanged(nameof(AccountInfoType));
        OnPropertyChanged(nameof(AccountInfoTypeShort));
        OnPropertyChanged(nameof(AccountInfoHint));
        OnPropertyChanged(nameof(OfflineConfirmButtonText));
        OnPropertyChanged(nameof(OfflineInlineHintText));
        OnPropertyChanged(nameof(ExternalAuthConfirmText));

        // Instances, Backgrounds, Mods, ResourcePacks, Settings choices
        foreach (var inst in Instances) inst.RefreshLocalized();
        foreach (var bg in BackgroundLibrary) bg.RefreshLocalized();
        CurrentBackground?.RefreshLocalized();
        foreach (var mod in EditingMods) mod.RefreshLocalized();
        foreach (var rp in EditingResourcePacks) rp.RefreshLocalized();
        foreach (var gv in _allGameVersions) gv.RefreshLocalized();
        foreach (var tgt in ResTargetInstances) tgt.RefreshLocalized();
        RebuildInstSettingChoices();
        OnPropertyChanged(nameof(MemoryAllocatedLabel));
        OnPropertyChanged(nameof(InstMemoryAllocatedLabel));
        OnPropertyChanged(nameof(SelectedModCountText));
        OnPropertyChanged(nameof(SelectAllModsButtonText));
        OnPropertyChanged(nameof(EditingPinActionText));
        EditingResourcePackCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.rp.countFmt"), EditingResourcePacks.Count);
        EditingWorldCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.worlds.countFmt"), EditingWorlds.Count);
        var enabledModCount = EditingMods.Count(m => m.IsEnabled);
        EditingModCountText = EditingMods.Count == enabledModCount
            ? string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.countFmt"), EditingMods.Count)
            : string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.countEnabledFmt"), enabledModCount, EditingMods.Count);
        OnPropertyChanged(nameof(ResDetailInstallButtonText));
        OnPropertyChanged(nameof(ResDetailHintText));
        OnPropertyChanged(nameof(ResDetailHintActionText));
        if (IsResDetailOpen)
        {
            RebuildResDetailLinks();
            if (_allResDetailVersions.Count > 0)
            {
                PopulateResDetailFilterOptions(_allResDetailVersions);
                ApplyResDetailVersionFilters();
            }
            UpdateResTargetInstanceFit();
            ApplySelectedResTargetInstance(SelectedResTargetInstance());
            (ResDetailClientBadge, ResDetailClientSideKind) = FormatSideBadge(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.side.client"), _lastResClientSide);
            (ResDetailServerBadge, ResDetailServerSideKind) = FormatSideBadge(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.side.server"), _lastResServerSide);
        }

        // Instances
        OnPropertyChanged(nameof(InstanceSortLabel));
        OnPropertyChanged(nameof(InstanceLoaderLabel));
        OnPropertyChanged(nameof(InstanceVersionLabel));
        OnPropertyChanged(nameof(InstanceEmptyHint));
        foreach (var opt in LoaderChoices) opt.RefreshLabel();
        foreach (var opt in VersionChoices) opt.RefreshLabel();

        // Download
        OnPropertyChanged(nameof(GameSortLabel));
        OnPropertyChanged(nameof(ResSortLabel));
        OnPropertyChanged(nameof(ResSearchPlaceholder));
        OnPropertyChanged(nameof(ResSourceFilterLabel));
        OnPropertyChanged(nameof(ResVersionFilterLabel));
        OnPropertyChanged(nameof(ResLoaderFilterLabel));
        OnPropertyChanged(nameof(ResTypeFilterLabel));
        foreach (var st in _resTabStates.Values) st.BuiltCache.Clear();
        if (IsResTab && ActiveResState.PageCache.TryGetValue(ActiveResState.Page, out var cachedPage))
        {
            ApplyModrinthPage(CurrentResCategory, ActiveResState, ResourceSearch.Trim(), cachedPage, notify: true);
        }
        else if (!HasResources && !ActiveResState.LoadFailed)
        {
            ResourceEmptyText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.empty");
        }

        // Java
        if (JavaRuntimeLocator.HasCache)
        {
            var runtimes = JavaRuntimeLocator.FindAll(refresh: false, BuildJavaExtraRoots());
            ApplyGlobalJavaRuntimes(runtimes);
            ApplyInstJavaRuntimes(runtimes);
        }
        else
        {
            JavaCountText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("java.scanning");
        }
    }

    public bool IsResSourceActive => ActiveResState.Source != "全部";

    public bool IsResVersionActive => ActiveResState.Version != "全部";

    public bool IsResLoaderActive => HasResLoaderFilter && ActiveResState.Loader != "全部";

    public bool IsResTypeActive => ActiveResState.Type != "全部";

    public bool IsResLoadFailed => IsResTab && ActiveResState.LoadFailed;

    public bool HasActiveResFilter =>
        ResourceSearch.Trim().Length > 0 || IsResSourceActive || IsResVersionActive || IsResLoaderActive || IsResTypeActive;

    public int ResPage => ActiveResState.Page;

    public int ResPageSize => ActiveResState.PageSize;

    public int ResTotalPages => Math.Max(1, (int)Math.Ceiling(ActiveResState.TotalHits / (double)ResPageSize));

    public bool HasResPagination => IsResTab && HasResources && ResTotalPages > 1;

    partial void OnIsResSortPopOpenChanged(bool value) => OnPropertyChanged(nameof(HasOpenPopover));

    partial void OnIsResFilterPopOpenChanged(bool value) => OnPropertyChanged(nameof(HasOpenPopover));

    partial void OnCurrentResCategoryChanged(string value)
    {
        _resourceLoad?.Cancel();
        IsGameSortPopOpen = false;
        IsResSortPopOpen = false;
        IsResFilterPopOpen = false;

        ResTabState? nextState = null;
        if (_resTabStates.TryGetValue(value, out nextState))
        {
            _syncingResState = true;
            ResourceSearch = nextState.Search;
            _syncingResState = false;
        }

        // Prepare displayed items BEFORE flipping tab flags so the newly active ListBox
        // never transiently realizes containers from the previous tab's items.
        ModrinthSearchPage? cachedPage = null;
        (int TotalHits, List<ResourceModel> Items) cachedBuilt = default;
        string cacheKey = "";
        var query = ResourceSearch.Trim();
        var hasBuiltHit = false;
        var hasCachedHit = false;
        if (IsResTab && nextState is not null)
        {
            cacheKey = BuildResCacheKey(nextState);
            if (string.Equals(nextState.CacheKey, cacheKey, StringComparison.Ordinal))
            {
                if (nextState.BuiltCache.TryGetValue(nextState.Page, out cachedBuilt))
                {
                    hasBuiltHit = true;
                    hasCachedHit = true;
                    ApplyBuiltResourcePage(nextState, query, value, cachedBuilt.TotalHits, cachedBuilt.Items, notify: false);
                }
                else if (nextState.PageCache.TryGetValue(nextState.Page, out cachedPage))
                {
                    hasCachedHit = true;
                    ApplyModrinthPage(value, nextState, query, cachedPage, notify: false);
                }
                else
                {
                    ClearDisplayedResources();
                }
            }
            else
            {
                ClearDisplayedResources();
            }
        }

        NotifyResPropertiesChanged(rebuildPagination: hasCachedHit);

        if (IsResTab)
        {
            ResScrollToTopRequested?.Invoke();
            if ((hasBuiltHit || hasCachedHit) && nextState is not null)
            {
                StartResPrefetch(value, nextState, query, cacheKey, nextState.Page);
            }
            else
            {
                UpdateFilteredResources(delayMs: 0);
            }
        }
    }

    partial void OnResourceSearchChanged(string value)
    {
        if (_syncingResState) return;
        if (_resTabStates.TryGetValue(CurrentResCategory, out var tabState))
        {
            tabState.Search = value;
            tabState.Page = 1;
            OnPropertyChanged(nameof(HasActiveResFilter));
        }

        if (IsResTab)
        {
            ResScrollToTopRequested?.Invoke();
            UpdateFilteredResources(delayMs: 320);
        }
    }

    private void NotifyResPropertiesChanged(bool rebuildPagination = true)
    {
        OnPropertyChanged(nameof(IsGameTab));
        OnPropertyChanged(nameof(IsResTab));
        OnPropertyChanged(nameof(IsModTab));
        OnPropertyChanged(nameof(IsDatapackTab));
        OnPropertyChanged(nameof(IsRowResTab));
        OnPropertyChanged(nameof(IsPackTab));
        OnPropertyChanged(nameof(IsRpTab));
        OnPropertyChanged(nameof(IsShaderTab));
        OnPropertyChanged(nameof(IsResListView));
        OnPropertyChanged(nameof(IsResGridView));
        OnPropertyChanged(nameof(IsDownloadPlaceholder));
        OnPropertyChanged(nameof(IsGameListVisible));
        OnPropertyChanged(nameof(IsGameEmptyVisible));
        OnPropertyChanged(nameof(IsResListVisible));
        OnPropertyChanged(nameof(IsResEmptyVisible));
        OnPropertyChanged(nameof(DownloadPlaceholderText));
        OnPropertyChanged(nameof(ResSearchPlaceholder));
        OnPropertyChanged(nameof(ResSourceFilter));
        OnPropertyChanged(nameof(ResSourceFilterLabel));
        OnPropertyChanged(nameof(ResVersionFilter));
        OnPropertyChanged(nameof(ResVersionFilterLabel));
        OnPropertyChanged(nameof(ResLoaderFilter));
        OnPropertyChanged(nameof(ResLoaderFilterLabel));
        OnPropertyChanged(nameof(HasResLoaderFilter));
        OnPropertyChanged(nameof(ResTypeFilter));
        OnPropertyChanged(nameof(ResTypeFilterLabel));
        OnPropertyChanged(nameof(ResSort));
        OnPropertyChanged(nameof(ResSortLabel));
        OnPropertyChanged(nameof(IsResSourceActive));
        OnPropertyChanged(nameof(IsResVersionActive));
        OnPropertyChanged(nameof(IsResLoaderActive));
        OnPropertyChanged(nameof(IsResTypeActive));
        OnPropertyChanged(nameof(IsResLoadFailed));
        OnPropertyChanged(nameof(HasActiveResFilter));
        OnPropertyChanged(nameof(ResPage));
        OnPropertyChanged(nameof(ResTotalPages));
        OnPropertyChanged(nameof(HasResPagination));
        if (rebuildPagination) RebuildResPagination();
    }

    [RelayCommand]
    private void SelectResCategory(string category) => CurrentResCategory = category;

    [RelayCommand]
    private void SelectResViewMode(string mode)
    {
        if (!IsResTab) return;
        var normalized = mode == "grid" ? "grid" : "list";
        var st = ActiveResState;
        if (st.ViewMode == normalized) return;

        st.ViewMode = normalized;
        if (st.BuiltCache.TryGetValue(st.Page, out var built))
        {
            ApplyBuiltResourcePage(st, st.Search.Trim(), CurrentResCategory, built.TotalHits, built.Items, notify: false);
            NotifyResPropertiesChanged(rebuildPagination: true);
        }
        else if (st.PageCache.TryGetValue(st.Page, out var cachedPage))
        {
            ApplyModrinthPage(CurrentResCategory, st, st.Search.Trim(), cachedPage, notify: false);
            NotifyResPropertiesChanged(rebuildPagination: true);
        }
        else
        {
            ClearDisplayedResources();
            NotifyResPropertiesChanged(rebuildPagination: false);
            UpdateFilteredResources(delayMs: 0);
        }
        ResScrollToTopRequested?.Invoke();
    }

    [RelayCommand]
    private void RefreshDownloadHeader()
    {
        if (IsGameTab)
        {
            RefreshGameVersions();
        }
        else if (IsResTab)
        {
            _resPrefetchCts?.Cancel();
            ActiveResState.PageCache.Clear();
            UpdateFilteredResources(delayMs: 0);
        }
    }

    [RelayCommand]
    private void SearchResources()
    {
        if (!IsResTab) return;
        ActiveResState.Search = ResourceSearch;
        ActiveResState.Page = 1;
        ResScrollToTopRequested?.Invoke();
        UpdateFilteredResources(delayMs: 0);
    }

    [RelayCommand]
    private void RetryResources()
    {
        if (!IsResTab) return;
        ActiveResState.LoadFailed = false;
        ActiveResState.PageCache.Clear();
        UpdateFilteredResources(delayMs: 0);
    }

    [RelayCommand]
    private void ResetResFilters()
    {
        if (!IsResTab) return;
        var st = ActiveResState;
        st.Search = "";
        st.Source = "全部";
        st.Version = "全部";
        st.Loader = "全部";
        st.Type = "全部";
        st.Page = 1;
        st.LoadFailed = false;
        _syncingResState = true;
        ResourceSearch = "";
        _syncingResState = false;
        IsResFilterPopOpen = false;
        NotifyResPropertiesChanged();
        ResScrollToTopRequested?.Invoke();
        UpdateFilteredResources(delayMs: 0);
    }

    [RelayCommand]
    private void ToggleResSortPop()
    {
        var next = !IsResSortPopOpen;
        IsResFilterPopOpen = false;
        IsResSortPopOpen = next;
    }

    [RelayCommand]
    private void SelectResSort(string sort)
    {
        ActiveResState.Sort = sort;
        ActiveResState.Page = 1;
        IsResSortPopOpen = false;
        NotifyResPropertiesChanged();
        ResScrollToTopRequested?.Invoke();
        UpdateFilteredResources(delayMs: 0);
    }

    [RelayCommand]
    private void ToggleResFilterPop(string slot)
    {
        if (IsResFilterPopOpen && ActiveResFilterSlot == slot)
        {
            IsResFilterPopOpen = false;
            return;
        }

        IsResSortPopOpen = false;
        ActiveResFilterSlot = slot;
        ResFilterPopOptions.Clear();

        if (slot == "source")
        {
            foreach (var opt in ResSourceChoices)
                ResFilterPopOptions.Add(new ResFilterOptionModel(opt, LocalizeResAll(opt), opt == ActiveResState.Source));
        }
        else if (slot == "version")
        {
            ResFilterPopOptions.Add(new ResFilterOptionModel("全部", LocalizeResAll("全部"), ActiveResState.Version == "全部"));
            foreach (var ver in _allGameVersions
                         .Where(v => v.Kind == "release")
                         .Select(v => v.Id)
                         .Distinct(StringComparer.Ordinal)
                         .OrderByDescending(v => v, Comparer<string>.Create(CompareVersionIds)))
            {
                ResFilterPopOptions.Add(new ResFilterOptionModel(ver, ver, ver == ActiveResState.Version));
            }
        }
        else if (slot == "loader")
        {
            if (ResLoaderChoices.TryGetValue(CurrentResCategory, out var loaders))
            {
                foreach (var (label, _) in loaders)
                    ResFilterPopOptions.Add(new ResFilterOptionModel(label, LocalizeResAll(label), label == ActiveResState.Loader));
            }
        }
        else if (slot == "type")
        {
            if (ResTypeChoices.TryGetValue(CurrentResCategory, out var list))
            {
                foreach (var (label, _) in list)
                    ResFilterPopOptions.Add(new ResFilterOptionModel(label, LocalizeResTypeLabel(CurrentResCategory, label), label == ActiveResState.Type));
            }
        }

        IsResFilterPopOpen = true;
    }

    [RelayCommand]
    private void SelectResFilterOption(string value)
    {
        var st = ActiveResState;
        if (ActiveResFilterSlot == "source") st.Source = value;
        else if (ActiveResFilterSlot == "version") st.Version = value;
        else if (ActiveResFilterSlot == "loader") st.Loader = value;
        else if (ActiveResFilterSlot == "type") st.Type = value;
        st.Page = 1;
        IsResFilterPopOpen = false;
        NotifyResPropertiesChanged();
        ResScrollToTopRequested?.Invoke();
        UpdateFilteredResources(delayMs: 0);
    }

    [RelayCommand]
    private void GoResPage(int page)
    {
        if (!IsResTab) return;
        var clamped = Math.Clamp(page, 1, ResTotalPages);
        if (clamped == ActiveResState.Page) return;
        ActiveResState.Page = clamped;
        OnPropertyChanged(nameof(ResPage));
        ResScrollToTopRequested?.Invoke();
        UpdateFilteredResources(delayMs: 0);
    }

    [RelayCommand]
    private void OpenResItem(ResourceModel? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.ProjectId)) return;

        _resDetailCts?.Cancel();
        _resDetailCts?.Dispose();
        _resDetailCts = new CancellationTokenSource();
        var ct = _resDetailCts.Token;

        _userPickedResVersion = false;
        _autoExpandedResVersionOnce = false;
        _allResDetailVersions.Clear();
        ResDetailVersions.Clear();
        ResDetailVersionGroups.Clear();
        _expandedResVersionGroups.Clear();
        ResDetailTags.Clear();
        ResDetailLinks.Clear();
        ResDetailGallery.Clear();
        ResDetailGameVersionOptions.Clear();
        ResDetailLoaderOptions.Clear();
        ResTargetWorlds.Clear();

        ResDetailProjectId = item.ProjectId;
        ResDetailCategory = string.IsNullOrWhiteSpace(item.Category) ? CurrentResCategory : item.Category;
        ResDetailTitle = item.Name;
        ResDetailAuthor = item.Author;
        ResDetailSummary = item.Desc;
        ResDetailBodyMarkdown = "";
        ResDetailIconUrl = item.IconUrl;
        ResDetailInitial = item.Initial;
        // 头部的统计列自带图标和「下载」标签，这里只要数字
        ResDetailDownloadsText = item.DownloadsShortText;
        ResDetailFollowersText = "";
        ResDetailUpdatedText = item.ModifiedDateText;
        ResDetailLicenseText = "";
        ResDetailClientBadge = "";
        ResDetailServerBadge = "";
        ResDetailClientSideKind = "";
        ResDetailServerSideKind = "";
        _lastResClientSide = null;
        _lastResServerSide = null;
        _lastResDetailTitle = item.Name;
        _lastResDetailSlug = null;
        _lastResDetailProjectType = null;
        _lastResDetailWebsiteUrl = null;
        _lastResDetailSource = item.Source;
        _lastResDetailCategory = ResDetailCategory;
        ResDetailError = "";
        ResDetailTab = "versions";
        ResDetailChannelFilter = "all";
        ResDetailGameVersionFilter = AllGameVersionsFilter;
        ResDetailLoaderFilter = AllLoadersFilter;
        SelectedResDetailVersion = null;
        SelectedResGalleryImage = null;
        IsResTargetMenuOpen = false;
        IsResWorldMenuOpen = false;
        IsResPackTargetMenuOpen = false;
        IsResPackUpgradeMenuOpen = false;
        ResInstallAutoDeps = true;

        ResPackInstanceName = item.Name;
        ResPackTargetFolder = ActiveFolderPath;
        ResPackUpgradeTargetId = "";
        RebuildResPackUpgradeOptions(item.ProjectId);
        MarkResPackTargetSelected();
        BuildResTargetInstances(Array.Empty<string>());

        IsResDetailLoading = true;
        IsResDetailVersionsLoading = true;
        IsResDetailOpen = true;
        NotifyResDetailComputed();

        _ = LoadResDetailAsync(item.ProjectId, ResDetailCategory, ct);
    }

    // ==========================================================
    // Resource Detail & Install Modal
    // ==========================================================

    private CancellationTokenSource? _resDetailCts;
    private readonly List<ModrinthVersion> _allResDetailVersions = new();
    private bool _userPickedResVersion;
    private bool _autoExpandedResVersionOnce;
    private bool _suppressResFilterApply;
    private IReadOnlyList<string> _resDetailProjectGameVersions = Array.Empty<string>();

    [ObservableProperty]
    private bool _isResDetailOpen;

    [ObservableProperty]
    private bool _isResDetailLoading;

    [ObservableProperty]
    private bool _isResDetailVersionsLoading;

    [ObservableProperty]
    private string _resDetailError = "";

    // 默认停在「版本」页（排在前面），要读介绍再切到「详情」
    [ObservableProperty]
    private string _resDetailTab = "versions";

    [ObservableProperty]
    private string _resDetailCategory = "mod";

    [ObservableProperty]
    private string _resDetailProjectId = "";

    [ObservableProperty]
    private string _resDetailTitle = "";

    [ObservableProperty]
    private string _resDetailAuthor = "";

    [ObservableProperty]
    private string _resDetailSummary = "";

    [ObservableProperty]
    private string _resDetailBodyMarkdown = "";

    [ObservableProperty]
    private string? _resDetailIconUrl;

    [ObservableProperty]
    private string _resDetailInitial = "?";

    [ObservableProperty]
    private string _resDetailDownloadsText = "";

    [ObservableProperty]
    private string _resDetailFollowersText = "";

    [ObservableProperty]
    private string _resDetailUpdatedText = "";

    [ObservableProperty]
    private string _resDetailLicenseText = "";

    [ObservableProperty]
    private string _resDetailClientBadge = "";

    [ObservableProperty]
    private string _resDetailClientSideKind = "";

    [ObservableProperty]
    private string _resDetailServerBadge = "";

    private string? _lastResClientSide;
    private string? _lastResServerSide;
    private string? _lastResDetailTitle;
    private string? _lastResDetailSlug;
    private string? _lastResDetailProjectType;
    private string? _lastResDetailWebsiteUrl;
    private string _lastResDetailSource = "Modrinth";
    private string _lastResDetailCategory = "mod";

    private void RebuildResDetailLinks()
    {
        ResDetailLinks.Clear();
        if (_lastResDetailSource == "CurseForge")
        {
            if (!string.IsNullOrWhiteSpace(_lastResDetailWebsiteUrl))
            {
                ResDetailLinks.Add(new ResDetailLinkModel("CurseForge", _lastResDetailWebsiteUrl, "OpenInNew"));
            }
        }
        else if (!string.IsNullOrWhiteSpace(_lastResDetailSlug) && !string.IsNullOrWhiteSpace(_lastResDetailProjectType))
        {
            ResDetailLinks.Add(new ResDetailLinkModel("Modrinth", $"https://modrinth.com/{_lastResDetailProjectType}/{_lastResDetailSlug}", "OpenInNew"));
        }

        // MC百科仅中文模式且仅「模组」分类显示
        if (string.Equals(NegiCraftLauncher.Core.Localization.Loc.Current.CurrentCulture, NegiCraftLauncher.Core.Localization.Loc.ZhCn, StringComparison.Ordinal)
            && _lastResDetailCategory == "mod"
            && !string.IsNullOrWhiteSpace(_lastResDetailTitle))
        {
            ResDetailLinks.Add(new ResDetailLinkModel("MC百科", BuildMcWikiSearchUrl(_lastResDetailTitle), "OpenInNew"));
        }
    }

    [ObservableProperty]
    private string _resDetailServerSideKind = "";

    public ObservableCollection<ResDetailTagModel> ResDetailTags { get; } = new();

    public ObservableCollection<ResDetailLinkModel> ResDetailLinks { get; } = new();

    public ObservableCollection<ResDetailGalleryItemModel> ResDetailGallery { get; } = new();

    [ObservableProperty]
    private ResDetailGalleryItemModel? _selectedResGalleryImage;

    public BatchObservableCollection<ResDetailVersionModel> ResDetailVersions { get; } = new();

    // 版本页两个筛选下拉的「不过滤」项。带名字是为了让人一眼看出筛的是什么（全部版本 / 全部加载器）。
    private static string AllGameVersionsFilter => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.allGameVersions");
    private static string AllLoadersFilter => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.allLoaders");
    private static bool IsAllGameVersions(string? value) => string.IsNullOrEmpty(value) || value is "全部版本" or "All versions";
    private static bool IsAllLoaders(string? value) => string.IsNullOrEmpty(value) || value is "全部加载器" or "All loaders";
    private static string LocalizeWorldMode(string mode) => mode switch
    {
        "极限" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("world.mode.hardcore"),
        "生存" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("world.mode.survival"),
        "创造" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("world.mode.creative"),
        "冒险" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("world.mode.adventure"),
        "旁观" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("world.mode.spectator"),
        _ => mode,
    };

    // 版本页实际显示的列表：按「加载器 + 游戏版本」折叠分组（ResDetailVersions 是筛出来的平铺列表）
    public BatchObservableCollection<ResDetailVersionGroupModel> ResDetailVersionGroups { get; } = new();

    // 用户手动展开过的组 —— 换筛选条件重建分组时还要记得
    private readonly HashSet<string> _expandedResVersionGroups = new(StringComparer.Ordinal);

    public bool HasResDetailVersionGroups => ResDetailVersionGroups.Count > 0;

    [ObservableProperty]
    private string _resDetailChannelFilter = "all";

    public ObservableCollection<string> ResDetailGameVersionOptions { get; } = new();

    [ObservableProperty]
    private string _resDetailGameVersionFilter = "全部版本";

    public ObservableCollection<string> ResDetailLoaderOptions { get; } = new();

    [ObservableProperty]
    private string _resDetailLoaderFilter = "全部加载器";

    [ObservableProperty]
    private ResDetailVersionModel? _selectedResDetailVersion;

    public ObservableCollection<ResTargetInstanceModel> ResTargetInstances { get; } = new();

    [ObservableProperty]
    private string _resTargetInstanceId = "";

    [ObservableProperty]
    private string _resTargetInstanceName = "";

    [ObservableProperty]
    private string _resTargetInstanceSubtitle = "";

    [ObservableProperty]
    private string _resTargetInstancePickerSub = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResTargetInstanceIcon))]
    private PixelBuffer? _resTargetInstanceIconBitmap;

    public bool HasResTargetInstanceIcon => ResTargetInstanceIconBitmap is not null;

    [ObservableProperty]
    private bool _isResTargetMenuOpen;

    public ObservableCollection<ResTargetWorldModel> ResTargetWorlds { get; } = new();

    [ObservableProperty]
    private string _resTargetWorldFolder = "";

    [ObservableProperty]
    private string _resTargetWorldName = "";

    [ObservableProperty]
    private string _resTargetWorldSubtitle = "";

    [ObservableProperty]
    private bool _isResWorldMenuOpen;

    [ObservableProperty]
    private bool _resInstallAutoDeps = true;

    [ObservableProperty]
    private string _resPackTargetFolder = "";

    [ObservableProperty]
    private bool _isResPackTargetMenuOpen;

    [ObservableProperty]
    private string _resPackInstanceName = "";

    public ObservableCollection<ResPackTargetOptionModel> ResPackUpgradeOptions { get; } = new();

    [ObservableProperty]
    private string _resPackUpgradeTargetId = "";

    [ObservableProperty]
    private bool _isResPackUpgradeMenuOpen;

    public bool IsResPackUpgradeMode => !string.IsNullOrEmpty(ResPackUpgradeTargetId);
    public bool IsResPackNewMode => string.IsNullOrEmpty(ResPackUpgradeTargetId);
    public bool HasResPackUpgradeOptions => ResPackUpgradeOptions.Count > 1;

    public string ResPackUpgradeTargetName =>
        ResPackUpgradeOptions.FirstOrDefault(o => string.Equals(o.Id, ResPackUpgradeTargetId, StringComparison.OrdinalIgnoreCase))?.Name
        ?? NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.pack.newInstanceOption");

    partial void OnResPackUpgradeTargetIdChanged(string value)
    {
        foreach (var opt in ResPackUpgradeOptions)
        {
            opt.IsSelected = string.Equals(opt.Id, value, StringComparison.OrdinalIgnoreCase);
        }
        OnPropertyChanged(nameof(IsResPackUpgradeMode));
        OnPropertyChanged(nameof(IsResPackNewMode));
        OnPropertyChanged(nameof(ResPackUpgradeTargetName));
        NotifyResDetailComputed();
    }

    private void RebuildResPackUpgradeOptions(string projectId)
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        ResPackUpgradeOptions.Clear();
        ResPackUpgradeOptions.Add(new ResPackTargetOptionModel
        {
            Id = "",
            Name = l.Get("res.pack.newInstanceOption"),
            Subtitle = l.Get("res.pack.newInstanceSub"),
            IsSelected = true,
        });

        var ordered = Instances
            .OrderByDescending(i => !string.IsNullOrWhiteSpace(projectId) &&
                                    string.Equals(i.Source.ModpackProjectId, projectId, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(i => i.Source.LastPlayed ?? DateTime.MinValue)
            .ThenBy(i => i.Name, StringComparer.CurrentCulture);

        foreach (var inst in ordered)
        {
            var isSame = !string.IsNullOrWhiteSpace(projectId) &&
                         string.Equals(inst.Source.ModpackProjectId, projectId, StringComparison.OrdinalIgnoreCase);
            ResPackUpgradeOptions.Add(new ResPackTargetOptionModel
            {
                Id = inst.Source.Id,
                Name = inst.Name,
                Subtitle = string.Format(l.Get("res.pack.upgradeTargetSub"), inst.VersionId, inst.Loader),
                IconBitmap = inst.IconBitmap,
                IsSamePack = isSame,
                BadgeText = isSame ? l.Get("res.pack.upgradeCurrentBadge") : l.Get("res.pack.upgradeBadge"),
                IsSelected = false,
            });
        }

        OnPropertyChanged(nameof(HasResPackUpgradeOptions));
        OnPropertyChanged(nameof(ResPackUpgradeTargetName));
    }

    public bool HasResDetailError => !string.IsNullOrWhiteSpace(ResDetailError);

    public bool HasResDetailBody => !string.IsNullOrWhiteSpace(ResDetailBodyMarkdown);

    public bool HasResDetailLicense => !string.IsNullOrWhiteSpace(ResDetailLicenseText);

    public bool HasResDetailFollowers => !string.IsNullOrWhiteSpace(ResDetailFollowersText);

    public bool HasResDetailUpdated => !string.IsNullOrWhiteSpace(ResDetailUpdatedText);

    public bool HasResDetailClientBadge => !string.IsNullOrWhiteSpace(ResDetailClientBadge);

    public bool HasResDetailServerBadge => !string.IsNullOrWhiteSpace(ResDetailServerBadge);

    public bool HasResDetailTags => ResDetailTags.Count > 0;

    public bool HasResDetailLinks => ResDetailLinks.Count > 0;

    public bool HasResDetailGallery => ResDetailGallery.Count > 0;

    public bool IsResGalleryPreviewOpen => SelectedResGalleryImage is not null;

    public bool IsResDetailMod => ResDetailCategory == "mod";

    public bool IsResDetailShader => ResDetailCategory == "shader";

    public bool IsResDetailPack => ResDetailCategory == "pack";

    public bool IsResDetailDatapack => ResDetailCategory == "datapack";

    public bool IsResDetailNeedsInstance => ResDetailCategory != "pack";

    public bool ShowResDetailLoaderFilter => ResDetailCategory is "mod" or "pack" or "shader" && ResDetailLoaderOptions.Count > 1;

    public bool ShowResDetailAutoDeps => ResDetailCategory == "mod";

    public bool HasResDetailVersions => ResDetailVersions.Count > 0;

    public bool IsResDetailVersionsEmpty => !IsResDetailVersionsLoading && ResDetailVersions.Count == 0;

    public string ResDetailVersionsEmptyText =>
        _allResDetailVersions.Count == 0 ? "该项目暂无可用版本。" : "当前筛选下没有匹配的版本。";

    public bool HasResTargetInstances => ResTargetInstances.Count > 0;

    public bool HasResTargetWorlds => ResTargetWorlds.Count > 0;

    public bool HasSelectedResDetailVersion => SelectedResDetailVersion is not null;

    public string SelectedResDetailVersionLabel
    {
        get
        {
            if (SelectedResDetailVersion is not { } v) return IsResDetailVersionsLoading ? "正在读取版本…" : "未选择版本";
            var ver = string.IsNullOrWhiteSpace(v.VersionNumber) ? v.Name : v.VersionNumber;
            return v.HasLoaders ? $"{ver} · {v.LoadersText}" : ver;
        }
    }

    // 「自动安装依赖」后面的小数字 = 所选版本带的前置模组数
    public int SelectedResVersionDepCount => SelectedResDetailVersion?.RequiredDepCount ?? 0;

    public bool HasSelectedResVersionDeps => SelectedResVersionDepCount > 0;

    public string SelectedResVersionDepCountText => SelectedResVersionDepCount.ToString();

    // 「版本」页签上的数量角标
    public bool HasResDetailVersionCount => ResDetailVersions.Count > 0;

    public string ResDetailVersionCountText => ResDetailVersions.Count.ToString();

    public string ResPackTargetFolderPath => ResPackTargetFolder;

    public string ResPackTargetFolderName =>
        Folders.FirstOrDefault(f => string.Equals(f.Path, ResPackTargetFolder, StringComparison.OrdinalIgnoreCase))?.Name
        ?? Path.GetFileName(ResPackTargetFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

    public string ResDetailInstallButtonText => ResDetailCategory switch
    {
        "pack" => IsResPackUpgradeMode
            ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.install.packUpgrade")
            : NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.install.pack"),
        "datapack" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.install.datapack"),
        _ => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.install.action"),
    };

    // 底部提示 = 文案 + 语气（info 蓝 / warn 黄）+ 可选的一个动作：
    // "versions" 跳到版本页手选，"target" 换个实例
    private (string Text, string Tone, string Action) GetResDetailHint()
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        if (IsResDetailPack)
        {
            if (IsResPackUpgradeMode) return ("", "info", "");
            return (string.IsNullOrWhiteSpace(ResPackTargetFolder) ? l.Get("res.hint.selectFolder") : "", "warn", "");
        }
        if (!HasResTargetInstances)
        {
            return (l.Get("res.hint.noInstances"), "warn", "");
        }
        var target = SelectedResTargetInstance();
        if (IsResDetailDatapack && !HasResTargetWorlds)
        {
            return (l.Get("res.hint.noWorlds"), "warn", "");
        }
        if (SelectedResDetailVersion is null && !IsResDetailVersionsLoading)
        {
            return target is null
                ? (l.Get("res.hint.noVersions"), "warn", "")
                : (string.Format(l.Get("res.hint.noMatchedVersion"), target.VersionId), "info", "versions");
        }
        if (IsResDetailMod && target is not null && !SupportsModsForLoader(target.Loader))
        {
            return (l.Get("res.hint.vanillaMod"), "warn", "target");
        }
        if (IsResDetailShader && target is not null && !SupportsShadersForLoader(target.Loader))
        {
            return (l.Get("res.hint.vanillaShader"), "warn", "target");
        }
        return ("", "", "");
    }

    public string ResDetailHintText => GetResDetailHint().Text;

    public string ResDetailHintTone => GetResDetailHint().Tone;

    public string ResDetailHintActionText => GetResDetailHint().Action switch
    {
        "versions" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.hint.action.versions"),
        "target" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.hint.action.target"),
        _ => "",
    };

    public bool HasResDetailHintAction => ResDetailHintActionText.Length > 0;

    public bool HasResDetailHint => !string.IsNullOrWhiteSpace(ResDetailHintText);

    public bool CanConfirmResInstall
    {
        get
        {
            if (SelectedResDetailVersion is null) return false;
            if (IsResDetailPack) return IsResPackUpgradeMode || !string.IsNullOrWhiteSpace(ResPackTargetFolder);
            if (!HasResTargetInstances || string.IsNullOrEmpty(ResTargetInstanceId)) return false;
            if (IsResDetailDatapack) return HasResTargetWorlds && !string.IsNullOrEmpty(ResTargetWorldFolder);
            return true;
        }
    }

    partial void OnResDetailErrorChanged(string value) => OnPropertyChanged(nameof(HasResDetailError));
    partial void OnResDetailBodyMarkdownChanged(string value) => OnPropertyChanged(nameof(HasResDetailBody));
    partial void OnResDetailLicenseTextChanged(string value) => OnPropertyChanged(nameof(HasResDetailLicense));
    partial void OnResDetailFollowersTextChanged(string value) => OnPropertyChanged(nameof(HasResDetailFollowers));
    partial void OnResDetailUpdatedTextChanged(string value) => OnPropertyChanged(nameof(HasResDetailUpdated));
    partial void OnResDetailClientBadgeChanged(string value) => OnPropertyChanged(nameof(HasResDetailClientBadge));
    partial void OnResDetailServerBadgeChanged(string value) => OnPropertyChanged(nameof(HasResDetailServerBadge));
    partial void OnSelectedResGalleryImageChanged(ResDetailGalleryItemModel? value) => OnPropertyChanged(nameof(IsResGalleryPreviewOpen));
    partial void OnIsResDetailVersionsLoadingChanged(bool value) => NotifyResDetailComputed();
    partial void OnSelectedResDetailVersionChanged(ResDetailVersionModel? value)
    {
        NotifyResDetailComputed();
        ExpandResVersionGroupOf(value);
    }
    partial void OnResPackTargetFolderChanged(string value)
    {
        MarkResPackTargetSelected();
        OnPropertyChanged(nameof(ResPackTargetFolderPath));
        OnPropertyChanged(nameof(ResPackTargetFolderName));
        NotifyResDetailComputed();
    }

    partial void OnResDetailGameVersionFilterChanged(string value)
    {
        if (!_suppressResFilterApply && IsResDetailOpen && _allResDetailVersions.Count > 0) ApplyResDetailVersionFilters();
    }

    partial void OnResDetailLoaderFilterChanged(string value)
    {
        if (!_suppressResFilterApply && IsResDetailOpen && _allResDetailVersions.Count > 0) ApplyResDetailVersionFilters();
    }

    private void NotifyResDetailComputed()
    {
        OnPropertyChanged(nameof(IsResDetailMod));
        OnPropertyChanged(nameof(IsResDetailShader));
        OnPropertyChanged(nameof(IsResDetailPack));
        OnPropertyChanged(nameof(IsResDetailDatapack));
        OnPropertyChanged(nameof(IsResDetailNeedsInstance));
        OnPropertyChanged(nameof(ShowResDetailLoaderFilter));
        OnPropertyChanged(nameof(ShowResDetailAutoDeps));
        OnPropertyChanged(nameof(HasResDetailTags));
        OnPropertyChanged(nameof(HasResDetailLinks));
        OnPropertyChanged(nameof(HasResDetailGallery));
        OnPropertyChanged(nameof(HasResDetailVersions));
        OnPropertyChanged(nameof(IsResDetailVersionsEmpty));
        OnPropertyChanged(nameof(ResDetailVersionsEmptyText));
        OnPropertyChanged(nameof(HasResTargetInstances));
        OnPropertyChanged(nameof(HasResTargetWorlds));
        OnPropertyChanged(nameof(HasSelectedResDetailVersion));
        OnPropertyChanged(nameof(SelectedResDetailVersionLabel));
        OnPropertyChanged(nameof(HasResDetailVersionGroups));
        OnPropertyChanged(nameof(SelectedResVersionDepCount));
        OnPropertyChanged(nameof(HasSelectedResVersionDeps));
        OnPropertyChanged(nameof(SelectedResVersionDepCountText));
        OnPropertyChanged(nameof(HasResDetailVersionCount));
        OnPropertyChanged(nameof(ResDetailVersionCountText));
        OnPropertyChanged(nameof(ResDetailInstallButtonText));
        OnPropertyChanged(nameof(ResDetailHintText));
        OnPropertyChanged(nameof(ResDetailHintTone));
        OnPropertyChanged(nameof(ResDetailHintActionText));
        OnPropertyChanged(nameof(HasResDetailHintAction));
        OnPropertyChanged(nameof(HasResDetailHint));
        OnPropertyChanged(nameof(CanConfirmResInstall));
    }

    private ResTargetInstanceModel? SelectedResTargetInstance() =>
        ResTargetInstances.FirstOrDefault(i => i.Id == ResTargetInstanceId);

    private void MarkResPackTargetSelected()
    {
        foreach (var folder in Folders)
        {
            folder.IsResPackTarget = string.Equals(folder.Path, ResPackTargetFolder, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string NormalizeGameVersionForMatch(string? versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId)) return "";
        var s = versionId.Trim();
        foreach (var marker in new[] { "-neoforge", "-fabric", "-quilt", "-forge", "-optifine", "_optifine" })
        {
            var idx = s.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx > 0)
            {
                s = s[..idx].TrimEnd('-', '_', ' ');
                break;
            }
        }
        return s;
    }

    private static bool GameVersionMatches(ISet<string> supported, string? versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId)) return false;
        if (supported.Contains(versionId)) return true;
        var normalized = NormalizeGameVersionForMatch(versionId);
        return normalized.Length > 0 && supported.Contains(normalized);
    }

    private void BuildResTargetInstances(IReadOnlyList<string> supportedGameVersions)
    {
        var supported = supportedGameVersions.Count > 0
            ? new HashSet<string>(supportedGameVersions, StringComparer.OrdinalIgnoreCase)
            : null;
        var prevId = ResTargetInstanceId;

        ResTargetInstances.Clear();
        foreach (var inst in Instances)
        {
            var facet = LoaderFacet(inst.Source.Loader) ?? "";
            var matched = supported is null || GameVersionMatches(supported, inst.Source.VersionId);
            ResTargetInstances.Add(new ResTargetInstanceModel
            {
                Id = inst.Id,
                Name = inst.Name,
                VersionId = inst.Source.VersionId,
                Loader = inst.Source.Loader,
                LoaderFacet = facet,
                IconBitmap = IconFor(inst.Source),
                ModCount = inst.Source.ModCount,
                GameDirectory = _launcher.Instances.GameDirectoryFor(inst.Source),
                IsMatched = matched,
            });
        }

        UpdateResTargetInstanceFit();

        ResTargetInstanceModel? pick = null;
        if (!string.IsNullOrEmpty(prevId))
            pick = ResTargetInstances.FirstOrDefault(i => i.Id == prevId);
        if (pick is null && CurrentInstance is { } cur)
            pick = ResTargetInstances.FirstOrDefault(i => i.Id == cur.Id && i.FitTone == "ok");
        pick ??= ResTargetInstances.FirstOrDefault(i => i.FitTone == "ok");
        if (pick is null && CurrentInstance is { } curMatched)
            pick = ResTargetInstances.FirstOrDefault(i => i.Id == curMatched.Id && i.IsMatched);
        pick ??= ResTargetInstances.FirstOrDefault(i => i.IsMatched);
        pick ??= CurrentInstance is { } c ? ResTargetInstances.FirstOrDefault(i => i.Id == c.Id) : null;
        pick ??= ResTargetInstances.FirstOrDefault();

        ApplySelectedResTargetInstance(pick);
    }

    // 实例菜单每一项右侧的适配标签：模组与光影装到纯原版实例上都不会生效，单独标「原版」
    // （光影兼容 OptiFine 与各类模组加载器）；其余看游戏版本对不对得上，模组还要加载器也对得上。
    private void UpdateResTargetInstanceFit()
    {
        var loaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var versionGameVersions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasVersions = _allResDetailVersions.Count > 0;
        var anyVersionUnrestricted = false;
        foreach (var v in _allResDetailVersions)
        {
            foreach (var loader in v.Loaders ?? Array.Empty<string>())
            {
                if (LoaderFacet(loader) is { } facet) loaders.Add(facet);
            }
            if (v.GameVersions is null || v.GameVersions.Count == 0)
            {
                anyVersionUnrestricted = true;
            }
            else
            {
                foreach (var gv in v.GameVersions) versionGameVersions.Add(gv);
            }
        }

        foreach (var inst in ResTargetInstances)
        {
            var versionMatched = hasVersions
                ? anyVersionUnrestricted || GameVersionMatches(versionGameVersions, inst.VersionId)
                : inst.IsMatched;

            if (IsResDetailMod && !SupportsModsForLoader(inst.Loader))
            {
                (inst.FitTone, inst.FitLabel) = ("warn", NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.fit.vanilla"));
            }
            else if (IsResDetailShader && !SupportsShadersForLoader(inst.Loader))
            {
                (inst.FitTone, inst.FitLabel) = ("warn", NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.fit.vanilla"));
            }
            else if (!versionMatched || (IsResDetailMod && loaders.Count > 0 && !loaders.Contains(inst.LoaderFacet)))
            {
                (inst.FitTone, inst.FitLabel) = ("bad", NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.fit.mismatch"));
            }
            else
            {
                (inst.FitTone, inst.FitLabel) = ("ok", NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.fit.matched"));
            }
        }
    }

    private void EnsurePreferredResTargetInstance()
    {
        if (_userPickedResVersion) return;
        var current = SelectedResTargetInstance();
        if (current is not null && current.FitTone == "ok") return;

        ResTargetInstanceModel? pick = null;
        if (CurrentInstance is { } cur)
            pick = ResTargetInstances.FirstOrDefault(i => i.Id == cur.Id && i.FitTone == "ok");
        pick ??= ResTargetInstances.FirstOrDefault(i => i.FitTone == "ok");
        if (pick is not null && !ReferenceEquals(pick, current))
            ApplySelectedResTargetInstance(pick);
    }

    private void ApplySelectedResTargetInstance(ResTargetInstanceModel? pick)
    {
        foreach (var item in ResTargetInstances)
            item.IsSelected = pick is not null && item.Id == pick.Id;

        ResTargetInstanceId = pick?.Id ?? "";
        ResTargetInstanceName = pick?.Name ?? NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.noInstances");
        ResTargetInstanceSubtitle = pick?.Subtitle ?? "";
        // 选择器宽度有限：名字里已经带着版本号（「1.20.4」）就只标加载器
        ResTargetInstancePickerSub = pick is null
            ? ""
            : pick.Name.Contains(pick.VersionId, StringComparison.OrdinalIgnoreCase) ? pick.LoaderLabel : pick.Subtitle;
        ResTargetInstanceIconBitmap = pick?.IconBitmap;

        if (IsResDetailDatapack)
        {
            RefreshResTargetWorlds(pick?.GameDirectory);
        }
    }

    private void RefreshResTargetWorlds(string? gameDirectory)
    {
        var prevFolder = ResTargetWorldFolder;
        ResTargetWorlds.Clear();

        if (!string.IsNullOrWhiteSpace(gameDirectory))
        {
            var savesDir = Path.Combine(gameDirectory, "saves");
            if (Directory.Exists(savesDir))
            {
                try
                {
                    foreach (var dir in Directory.GetDirectories(savesDir).OrderByDescending(d => Directory.GetLastWriteTimeUtc(d)))
                    {
                        var folderName = Path.GetFileName(dir);
                        if (string.IsNullOrWhiteSpace(folderName)) continue;
                        var levelDat = Path.Combine(dir, "level.dat");
                        if (!File.Exists(levelDat)) continue;

                        string display = folderName;
                        string subtitle = folderName;
                        try
                        {
                            var (meta, _) = ModMetaReader.ReadWorldInfo(dir);
                            if (meta is not null && !string.IsNullOrWhiteSpace(meta.DisplayName))
                            {
                                display = meta.DisplayName;
                                var parts = new List<string>();
                                if (!string.Equals(meta.DisplayName, folderName, StringComparison.Ordinal))
                                    parts.Add(folderName);
                                if (!string.IsNullOrWhiteSpace(meta.GameModeLabel)) parts.Add(meta.GameModeLabel);
                                if (!string.IsNullOrWhiteSpace(meta.VersionName)) parts.Add(meta.VersionName);
                                subtitle = parts.Count > 0 ? string.Join(" · ", parts) : folderName;
                            }
                        }
                        catch { }

                        ResTargetWorlds.Add(new ResTargetWorldModel
                        {
                            FolderName = folderName,
                            DisplayName = display,
                            FolderPath = dir,
                            DatapacksPath = Path.Combine(dir, "datapacks"),
                            Subtitle = subtitle,
                        });
                    }
                }
                catch { }
            }
        }

        var pick = !string.IsNullOrEmpty(prevFolder)
            ? ResTargetWorlds.FirstOrDefault(w => string.Equals(w.FolderPath, prevFolder, StringComparison.OrdinalIgnoreCase))
            : null;
        pick ??= ResTargetWorlds.FirstOrDefault();

        ApplySelectedResTargetWorld(pick);
    }

    private void ApplySelectedResTargetWorld(ResTargetWorldModel? pick)
    {
        foreach (var w in ResTargetWorlds)
            w.IsSelected = pick is not null && string.Equals(w.FolderPath, pick.FolderPath, StringComparison.OrdinalIgnoreCase);

        ResTargetWorldFolder = pick?.FolderPath ?? "";
        ResTargetWorldName = pick?.DisplayName ?? "暂无世界";
        ResTargetWorldSubtitle = pick?.Subtitle ?? "";
    }

    private async Task LoadCurseForgeDetailAsync(int modId, string projectId, string category, CancellationToken ct)
    {
        try
        {
            var cf = new NegiCraftLauncher.Core.CurseForge.CurseForgeClient();
            var projectTask = cf.GetProjectAsync(modId, ct);
            var filesTask = cf.GetFilesAsync(modId, ct: ct);

            var project = await projectTask.ConfigureAwait(true);
            if (ct.IsCancellationRequested || !IsResDetailOpen || ResDetailProjectId != projectId) return;

            if (project is null)
            {
                ResDetailError = "未找到该 CurseForge 项目。";
            }
            else
            {
                ResDetailTitle = project.Name;
                ResDetailAuthor = project.Author;
                ResDetailSummary = project.Summary;
                ResDetailBodyMarkdown = project.Summary;
                if (!string.IsNullOrWhiteSpace(project.IconUrl)) ResDetailIconUrl = project.IconUrl;
                ResDetailDownloadsText = FormatShortDownloads((int)Math.Min(int.MaxValue, project.DownloadCount));
                ResDetailUpdatedText = project.DateModified?.ToLocalTime().ToString("yyyy-MM-dd") ?? "";

                ResDetailTags.Clear();
                foreach (var cat in project.Categories.Take(6))
                    ResDetailTags.Add(new ResDetailTagModel(cat, ""));

                _lastResDetailTitle = project.Name;
                _lastResDetailSlug = null;
                _lastResDetailProjectType = null;
                _lastResDetailWebsiteUrl = project.WebsiteUrl;
                _lastResDetailSource = "CurseForge";
                _lastResDetailCategory = category;
                RebuildResDetailLinks();
            }

            IsResDetailLoading = false;
            NotifyResDetailComputed();

            var files = await filesTask.ConfigureAwait(true);
            if (ct.IsCancellationRequested || !IsResDetailOpen || ResDetailProjectId != projectId) return;

            var mappedVersions = files
                .Where(f => !string.IsNullOrWhiteSpace(f.DownloadUrl))
                .Select(f => new ModrinthVersion(
                    Id: f.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Name: f.DisplayName,
                    Url: f.DownloadUrl!,
                    FileName: f.FileName,
                    Sha1: null,
                    Size: f.FileLength,
                    ProjectId: projectId,
                    VersionNumber: f.FileName,
                    VersionType: f.ReleaseType switch { 2 => "beta", 3 => "alpha", _ => "release" },
                    Changelog: null,
                    DatePublished: f.FileDate,
                    Downloads: f.DownloadCount,
                    GameVersions: f.GameVersions.Where(v => v.Length > 0 && char.IsDigit(v[0])).ToList(),
                    Loaders: f.GameVersions.Where(v => v.Equals("Fabric", StringComparison.OrdinalIgnoreCase)
                                                    || v.Equals("Forge", StringComparison.OrdinalIgnoreCase)
                                                    || v.Equals("NeoForge", StringComparison.OrdinalIgnoreCase)
                                                    || v.Equals("Quilt", StringComparison.OrdinalIgnoreCase))
                        .Select(v => v.ToLowerInvariant()).ToList(),
                    Files: new[] { new ModrinthVersionFile(f.DownloadUrl!, f.FileName, true, f.FileLength, null, null) },
                    Dependencies: Array.Empty<ModrinthDependency>()))
                .ToList();

            _allResDetailVersions.Clear();
            _allResDetailVersions.AddRange(mappedVersions.OrderByDescending(v => v.DatePublished ?? DateTimeOffset.MinValue));
            PopulateResDetailFilterOptions(mappedVersions);
            UpdateResTargetInstanceFit();
            EnsurePreferredResTargetInstance();
            ApplyResDetailVersionFilters();
            if (!_userPickedResVersion) AutoSelectResDetailVersion();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested || !IsResDetailOpen || ResDetailProjectId != projectId) return;
            ResDetailError = $"加载 CurseForge 详情失败：{ex.Message}";
        }
        finally
        {
            if (!ct.IsCancellationRequested && ResDetailProjectId == projectId)
            {
                IsResDetailLoading = false;
                IsResDetailVersionsLoading = false;
                NotifyResDetailComputed();
            }
        }
    }

    private async Task LoadResDetailAsync(string projectId, string category, CancellationToken ct)
    {
        if (projectId.StartsWith("cf:", StringComparison.Ordinal) &&
            int.TryParse(projectId[3..], out var cfModId))
        {
            await LoadCurseForgeDetailAsync(cfModId, projectId, category, ct).ConfigureAwait(true);
            return;
        }

        var versionLoader = category == "datapack" ? "datapack" : null;
        var detailTask = _modrinth.GetProjectAsync(projectId, ct);
        var versionsTask = _modrinth.ListVersionsAsync(projectId, gameVersion: null, loader: versionLoader, ct);

        try
        {
            var detail = await detailTask.ConfigureAwait(true);
            if (ct.IsCancellationRequested || !IsResDetailOpen || ResDetailProjectId != projectId) return;

            if (detail is null)
            {
                ResDetailError = "未找到该项目详情。";
            }
            else
            {
                ApplyResProjectDetail(detail, category);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            ResDetailError = $"详情加载失败：{ex.Message}";
        }
        finally
        {
            if (!ct.IsCancellationRequested && ResDetailProjectId == projectId)
            {
                IsResDetailLoading = false;
                NotifyResDetailComputed();
            }
        }

        try
        {
            var versions = await versionsTask.ConfigureAwait(true);
            if (ct.IsCancellationRequested || !IsResDetailOpen || ResDetailProjectId != projectId) return;

            _allResDetailVersions.Clear();
            _allResDetailVersions.AddRange(versions.OrderByDescending(v => v.DatePublished ?? DateTimeOffset.MinValue));

            PopulateResDetailFilterOptions(versions);
            UpdateResTargetInstanceFit();
            EnsurePreferredResTargetInstance();
            ApplyResDetailVersionFilters();
            if (!_userPickedResVersion) AutoSelectResDetailVersion();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            if (string.IsNullOrEmpty(ResDetailError))
                ResDetailError = $"版本列表加载失败：{ex.Message}";
        }
        finally
        {
            if (!ct.IsCancellationRequested && ResDetailProjectId == projectId)
            {
                IsResDetailVersionsLoading = false;
                NotifyResDetailComputed();
            }
        }
    }

    private void ApplyResProjectDetail(ModrinthProjectDetail detail, string category)
    {
        ResDetailTitle = detail.Title;
        ResDetailSummary = detail.Description;
        ResDetailBodyMarkdown = detail.Body ?? "";
        if (!string.IsNullOrWhiteSpace(detail.IconUrl)) ResDetailIconUrl = detail.IconUrl;
        ResDetailDownloadsText = FormatShortDownloads((int)Math.Min(int.MaxValue, detail.Downloads));
        ResDetailFollowersText = FormatShortDownloads((int)Math.Min(int.MaxValue, detail.Followers));
        ResDetailUpdatedText = detail.Updated?.ToLocalTime().ToString("yyyy-MM-dd") ?? "";
        ResDetailLicenseText = detail.License?.Name is { Length: > 0 } licName ? licName : (detail.License?.Id ?? "");

        _lastResClientSide = detail.ClientSide;
        _lastResServerSide = detail.ServerSide;
        _lastResDetailTitle = detail.Title;
        _lastResDetailSlug = detail.Slug;
        _lastResDetailProjectType = detail.ProjectType;
        _lastResDetailWebsiteUrl = null;
        _lastResDetailSource = "Modrinth";
        _lastResDetailCategory = category;
        (ResDetailClientBadge, ResDetailClientSideKind) = FormatSideBadge(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.side.client"), detail.ClientSide);
        (ResDetailServerBadge, ResDetailServerSideKind) = FormatSideBadge(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.side.server"), detail.ServerSide);

        ResDetailTags.Clear();
        foreach (var l in ExtractLoaders(detail.Loaders.Count > 0 ? detail.Loaders : detail.Categories))
            ResDetailTags.Add(new ResDetailTagModel(l, l.ToLowerInvariant()));
        foreach (var cat in detail.Categories.Concat(detail.AdditionalCategories)
                     .Select(TranslateCategory)
                     .Where(t => !string.IsNullOrEmpty(t))
                     .Distinct(StringComparer.Ordinal)
                     .Take(5))
        {
            ResDetailTags.Add(new ResDetailTagModel(cat, ""));
        }

        RebuildResDetailLinks();

        ResDetailGallery.Clear();
        foreach (var g in detail.Gallery.Where(x => !string.IsNullOrWhiteSpace(x.Url)).Take(12))
        {
            ResDetailGallery.Add(new ResDetailGalleryItemModel(
                g.Url,
                g.RawUrl ?? g.Url,
                g.Title ?? "",
                g.Description ?? "",
                g.Featured));
        }

        _resDetailProjectGameVersions = detail.GameVersions;
        if (IsResDetailNeedsInstance)
        {
            BuildResTargetInstances(detail.GameVersions);
        }

        NotifyResDetailComputed();
    }

    private static (string Label, string Kind) FormatSideBadge(string prefix, string? side) => (side ?? "").ToLowerInvariant() switch
    {
        "required" => (string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.side.required"), prefix), "required"),
        "optional" => (string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.side.optional"), prefix), "optional"),
        "unsupported" => (string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.side.unsupported"), prefix), "unsupported"),
        _ => ("", ""),
    };

    // MC百科没有稳定的项目页可对应，按项目名走站内搜索
    private static string BuildMcWikiSearchUrl(string title) =>
        $"https://search.mcmod.cn/s?key={Uri.EscapeDataString(title.Trim())}";

    private void PopulateResDetailFilterOptions(IReadOnlyList<ModrinthVersion> versions)
    {
        ResDetailGameVersionOptions.Clear();
        ResDetailGameVersionOptions.Add(AllGameVersionsFilter);
        // 选项与分组标题是同一套写法：正式版就是版本号，预发布版归并成「基准版本 预览版」。
        // 这样下拉里不会塞进一长串 -pre1 / -rc1，而且选中哪一项就等于只留哪一组。
        foreach (var gv in versions
                     .SelectMany(v => v.GameVersions ?? Array.Empty<string>())
                     .Where(v => !string.IsNullOrWhiteSpace(v))
                     .Select(GameVersionFilterLabel)
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderByDescending(v => PreviewBaseVersion(v), Comparer<string>.Create(CompareVersionIds))
                     .ThenBy(v => IsPreviewFilterLabel(v) ? 1 : 0))
        {
            ResDetailGameVersionOptions.Add(gv);
        }

        ResDetailLoaderOptions.Clear();
        ResDetailLoaderOptions.Add(AllLoadersFilter);
        foreach (var l in versions
                     .SelectMany(v => v.Loaders ?? Array.Empty<string>())
                     .Where(l => !string.IsNullOrWhiteSpace(l))
                     .Select(FormatLoaderLabel)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ResDetailLoaderOptions.Add(l);
        }

        // 选项集合刚被清空重建：Avalonia 的 ComboBox 这时会把选中文案弄丢，而 SelectedItem 的值没变就不会再刷新。
        // 先拨空再拨回「全部」，强制两边重新认一次选中项（拨动过程里不触发筛选）。
        _suppressResFilterApply = true;
        ResDetailGameVersionFilter = "";
        ResDetailLoaderFilter = "";
        ResDetailGameVersionFilter = AllGameVersionsFilter;
        ResDetailLoaderFilter = AllLoadersFilter;
        _suppressResFilterApply = false;
    }

    private static string FormatLoaderLabel(string loader) => loader.Trim().ToLowerInvariant() switch
    {
        "fabric" => "Fabric",
        "neoforge" => "NeoForge",
        "forge" => "Forge",
        "quilt" => "Quilt",
        "iris" => "Iris",
        "optifine" => "OptiFine",
        "minecraft" => "Minecraft",
        "datapack" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.tab.datapack"),
        var other => other.Length > 0 ? char.ToUpperInvariant(other[0]) + other[1..] : "",
    };

    // ---- 版本页的分组与「按版本筛选」----
    // 列表按「加载器 + 游戏版本」折叠：Fabric 26.4.1 / Fabric 26.4 / Fabric 26.4 预览版 …
    // 预发布版（-pre / -rc / 周目快照）单独一组，挂在去掉后缀的基准版本名下（26.4-rc1 → 「26.4 预览版」）。

    /// <summary>26.4-rc1 / 26.4-pre1 / 25w18a 这类不算正式版的游戏版本号。</summary>
    private static bool IsPreviewGameVersion(string id) =>
        id.Contains('-') || (id.Length > 3 && char.IsDigit(id[0]) && char.IsDigit(id[1]) && id[2] == 'w');

    /// <summary>预发布版所属的基准版本：去掉 -pre1 / -rc1 后缀；周目快照（25w18a）本身就是基准。</summary>
    private static string PreviewBaseVersion(string id)
    {
        var dash = id.IndexOf('-');
        return dash > 0 ? id[..dash] : id;
    }

    /// <summary>分组标题和筛选项共用的写法。</summary>
    private static string GameVersionFilterLabel(string id) =>
        IsPreviewGameVersion(id)
            ? string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.previewSuffix"), PreviewBaseVersion(id))
            : id;

    private static bool IsPreviewFilterLabel(string label) =>
        label.EndsWith(" 预览版", StringComparison.Ordinal) || label.EndsWith(" Preview", StringComparison.Ordinal);

    private static bool GameVersionMatchesFilter(string id, string filter)
    {
        if (IsPreviewFilterLabel(filter))
        {
            var baseId = filter.EndsWith(" Preview", StringComparison.Ordinal)
                ? filter[..^" Preview".Length]
                : filter[..^" 预览版".Length];
            return IsPreviewGameVersion(id) && string.Equals(PreviewBaseVersion(id), baseId, StringComparison.OrdinalIgnoreCase);
        }
        return !IsPreviewGameVersion(id) && string.Equals(id, filter, StringComparison.OrdinalIgnoreCase);
    }

    // 分组标题里的加载器顺序：NeoForge 排在 Fabric 前面
    private static int LoaderGroupOrder(string loader) => loader switch
    {
        "NeoForge" => 0,
        "Forge" => 1,
        "Fabric" => 2,
        "Quilt" => 3,
        _ => 9,
    };

    // 资源包 / 数据包的版本里加载器一栏是 minecraft / datapack，不该出现在标题里
    private static bool IsGroupLoader(string loader) =>
        loader != "Minecraft" && loader != "数据包" && loader != "Data packs";

    private const string OtherVersionsGroupKey = "\0other";

    // 一个文件支持几个游戏版本，就同时出现在那几组里 —— 展开某一版时能用的文件是全的。
    // 几组里放的是同一个模型对象，所以选中态（已选按钮、展开日志）天然是同步的。
    private void RebuildResDetailVersionGroups(IReadOnlyList<ResDetailVersionModel> models, string gvFilter)
    {
        var filtered = !IsAllGameVersions(gvFilter);
        var groups = new Dictionary<string, ResDetailVersionGroupModel>(StringComparer.OrdinalIgnoreCase);

        ResDetailVersionGroupModel Group(string key, string title, string sortId, bool preview, string loader)
        {
            if (!groups.TryGetValue(key, out var group))
            {
                group = new ResDetailVersionGroupModel { Key = key, Title = title, SortId = sortId, IsPreview = preview, Loader = loader };
                groups.Add(key, group);
            }
            return group;
        }

        foreach (var model in models)
        {
            var placed = false;
            var loader = model.Loaders.FirstOrDefault(IsGroupLoader) ?? "";
            foreach (var id in model.Version.GameVersions ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(id) || (filtered && !GameVersionMatchesFilter(id, gvFilter))) continue;
                var label = GameVersionFilterLabel(id);
                var group = Group($"{loader}|{label}", (loader.Length > 0 ? loader + " " : "") + label,
                    PreviewBaseVersion(id), IsPreviewGameVersion(id), loader);
                if (!group.Versions.Contains(model)) group.Versions.Add(model);
                placed = true;
            }
            if (!placed && !filtered)
            {
                // 没写支持哪些游戏版本的文件也得有地方放
                Group(OtherVersionsGroupKey, NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.otherVersions"), "", false, "").Versions.Add(model);
            }
        }

        var ordered = groups.Values
            .OrderByDescending(g => g.SortId, Comparer<string>.Create(CompareVersionIds))
            .ThenBy(g => g.IsPreview ? 1 : 0)
            .ThenBy(g => LoaderGroupOrder(g.Loader))
            .ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var selected = SelectedResDetailVersion;
        // 仅第一次点进弹窗时自动展开目标实例对应的那一组；切换筛选条件时不再自动展开。
        var autoExpand = !_autoExpandedResVersionOnce && selected is not null
            ? PickPreferredGroupForVersion(ordered, selected)
            : null;
        if (autoExpand is not null) _autoExpandedResVersionOnce = true;
        foreach (var group in ordered)
        {
            group.IsExpanded = _expandedResVersionGroups.Contains(group.Key)
                               || ReferenceEquals(group, autoExpand);
        }
        ResDetailVersionGroups.ReplaceAll(ordered);
    }

    // 一个文件可能同时兼容多个 MC 版本（如 1.20.3 和 1.20.4），自动展开时只挑最贴合目标实例的那一组，
    // 不要把其他兼容组也一并展开（否则目标实例是 1.20.4 时 1.20.3 也会被拉开）。
    private ResDetailVersionGroupModel? PickPreferredGroupForVersion(
        IReadOnlyList<ResDetailVersionGroupModel> groups,
        ResDetailVersionModel version)
    {
        ResDetailVersionGroupModel? first = null;
        ResDetailVersionGroupModel? mcMatch = null;
        var target = IsResDetailNeedsInstance ? SelectedResTargetInstance() : null;
        var targetVerLabel = target is not null && !string.IsNullOrWhiteSpace(target.VersionId)
            ? GameVersionFilterLabel(target.VersionId)
            : null;
        var targetLoader = target is not null && !string.IsNullOrEmpty(target.LoaderFacet)
            ? FormatLoaderLabel(target.LoaderFacet)
            : null;

        foreach (var group in groups)
        {
            if (!group.Versions.Contains(version)) continue;
            first ??= group;

            if (targetVerLabel is not null)
            {
                var matchesVersion = string.Equals(group.SortId, PreviewBaseVersion(target!.VersionId), StringComparison.OrdinalIgnoreCase)
                                     && group.IsPreview == IsPreviewGameVersion(target.VersionId);
                if (matchesVersion)
                {
                    if (targetLoader is not null && string.Equals(group.Loader, targetLoader, StringComparison.OrdinalIgnoreCase))
                        return group;
                    mcMatch ??= group;
                }
            }
        }

        return mcMatch ?? first;
    }

    [RelayCommand]
    private void ToggleResVersionGroup(ResDetailVersionGroupModel? group)
    {
        if (group is null) return;
        group.IsExpanded = !group.IsExpanded;
        if (group.IsExpanded) _expandedResVersionGroups.Add(group.Key);
        else _expandedResVersionGroups.Remove(group.Key);
    }

    // 选中版本所在的组自动展开：仅第一次打开弹窗时自动展开最贴合目标实例的那一个组，
    // 切换筛选条件或后续手动点选时不再强制自动展开。
    private void ExpandResVersionGroupOf(ResDetailVersionModel? version)
    {
        if (version is null || _autoExpandedResVersionOnce) return;
        if (PickPreferredGroupForVersion(ResDetailVersionGroups, version) is { } targetGroup)
        {
            targetGroup.IsExpanded = true;
            _autoExpandedResVersionOnce = true;
        }
    }

    private void ApplyResDetailVersionFilters()
    {
        var channel = ResDetailChannelFilter;
        var gvFilter = ResDetailGameVersionFilter;
        var loaderFilter = ResDetailLoaderFilter;
        var selectedId = SelectedResDetailVersion?.Id;

        var filtered = _allResDetailVersions.Where(v =>
        {
            var vt = (v.VersionType ?? "release").ToLowerInvariant();
            if (channel != "all" && vt != channel) return false;
            if (!IsAllGameVersions(gvFilter))
            {
                if (v.GameVersions is null || !v.GameVersions.Any(g => GameVersionMatchesFilter(g, gvFilter)))
                    return false;
            }
            if (!IsAllLoaders(loaderFilter))
            {
                if (v.Loaders is null || !v.Loaders.Any(l => string.Equals(FormatLoaderLabel(l), loaderFilter, StringComparison.OrdinalIgnoreCase)))
                    return false;
            }
            return true;
        });

        var models = filtered
            .OrderByDescending(v => v.DatePublished ?? DateTimeOffset.MinValue)
            .Select(v =>
        {
            var vt = (v.VersionType ?? "release").ToLowerInvariant();
            var loaders = (v.Loaders ?? Array.Empty<string>())
                .Select(FormatLoaderLabel)
                .Where(l => !string.IsNullOrEmpty(l))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var gvs = v.GameVersions ?? Array.Empty<string>();
            var gvText = gvs.Count switch
            {
                0 => "",
                <= 3 => string.Join(", ", gvs),
                _ => string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.gvMoreFmt"), gvs[0], gvs.Count),
            };
            var reqDeps = v.Dependencies?.Count(d => d.IsRequired) ?? 0;

            return new ResDetailVersionModel
            {
                Version = v,
                Name = string.IsNullOrWhiteSpace(v.Name) ? v.VersionNumber : v.Name,
                VersionNumber = v.VersionNumber,
                VersionType = vt,
                ChannelLabel = vt switch
                {
                    "beta" => "Beta",
                    "alpha" => "Alpha",
                    _ => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.channel.release"),
                },
                Changelog = StripMarkdownCompact(v.Changelog),
                PublishedText = v.DatePublished?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "",
                DownloadsText = string.Format(
                    NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.downloadsFmt"),
                    FormatShortDownloads((int)Math.Min(int.MaxValue, v.Downloads))),
                GameVersionsText = gvText,
                Loaders = loaders,
                LoadersText = string.Join(" · ", loaders),
                RequiredDepCount = reqDeps,
                IsSelected = selectedId is not null && v.Id == selectedId,
            };
        }).ToList();

        ResDetailVersions.ReplaceAll(models);
        RebuildResDetailVersionGroups(models, gvFilter);
        if (selectedId is not null && models.FirstOrDefault(m => m.Id == selectedId) is { } reselect)
        {
            SelectedResDetailVersion = reselect;
        }
        NotifyResDetailComputed();
    }

    private void AutoSelectResDetailVersion()
    {
        if (_allResDetailVersions.Count == 0)
        {
            SelectedResDetailVersion = null;
            return;
        }

        ModrinthVersion? match = null;
        if (IsResDetailPack)
        {
            match = _allResDetailVersions.FirstOrDefault(v => string.Equals(v.VersionType, "release", StringComparison.OrdinalIgnoreCase))
                    ?? _allResDetailVersions.FirstOrDefault();
        }
        else if (SelectedResTargetInstance() is { } target)
        {
            var needLoader = IsResDetailMod && !string.IsNullOrEmpty(target.LoaderFacet);
            bool Compatible(ModrinthVersion v, bool requireRelease)
            {
                if (requireRelease && !string.Equals(v.VersionType, "release", StringComparison.OrdinalIgnoreCase)) return false;
                var targetBaseVer = NormalizeGameVersionForMatch(target.VersionId);
                var gvOk = v.GameVersions is null || v.GameVersions.Count == 0 ||
                           v.GameVersions.Any(g => string.Equals(g, target.VersionId, StringComparison.OrdinalIgnoreCase)
                                                   || (targetBaseVer.Length > 0 && string.Equals(g, targetBaseVer, StringComparison.OrdinalIgnoreCase)));
                if (!gvOk) return false;
                if (needLoader && v.Loaders is not null && v.Loaders.Count > 0)
                {
                    if (!v.Loaders.Any(l => string.Equals(l, target.LoaderFacet, StringComparison.OrdinalIgnoreCase)))
                        return false;
                }
                return true;
            }

            match = _allResDetailVersions.FirstOrDefault(v => Compatible(v, true))
                    ?? _allResDetailVersions.FirstOrDefault(v => Compatible(v, false));
        }
        else
        {
            match = _allResDetailVersions.FirstOrDefault(v => string.Equals(v.VersionType, "release", StringComparison.OrdinalIgnoreCase))
                    ?? _allResDetailVersions.FirstOrDefault();
        }

        if (match is null)
        {
            foreach (var row in ResDetailVersions) row.IsSelected = false;
            SelectedResDetailVersion = null;
            return;
        }

        var rowModel = ResDetailVersions.FirstOrDefault(m => m.Id == match.Id)
                       ?? new ResDetailVersionModel
                       {
                           Version = match,
                           Name = string.IsNullOrWhiteSpace(match.Name) ? match.VersionNumber : match.Name,
                           VersionNumber = match.VersionNumber,
                           VersionType = (match.VersionType ?? "release").ToLowerInvariant(),
                           LoadersText = string.Join(" · ", (match.Loaders ?? Array.Empty<string>()).Select(FormatLoaderLabel)),
                       };

        foreach (var row in ResDetailVersions) row.IsSelected = row.Id == rowModel.Id;
        SelectedResDetailVersion = rowModel;
    }

    private static string StripMarkdownCompact(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "";
        var text = System.Net.WebUtility.HtmlDecode(markdown);
        text = text.Replace("\r\n", "\n");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"!\[[^\]]*\]\([^)]+\)", "");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\[([^\]]+)\]\([^)]+\)", "$1");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"(?m)^\s{0,3}#{1,6}\s+", "");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\*\*([^*]+)\*\*", "$1");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"__([^_]+)__", "$1");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"`([^`]+)`", "$1");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"<[^>]+>", "");
        return text.Trim();
    }

    [RelayCommand]
    private void CloseResDetail()
    {
        _resDetailCts?.Cancel();
        SelectedResGalleryImage = null;
        IsResTargetMenuOpen = false;
        IsResWorldMenuOpen = false;
        IsResPackTargetMenuOpen = false;
        IsResDetailOpen = false;
    }

    [RelayCommand]
    private void RetryResDetail()
    {
        if (!IsResDetailOpen || string.IsNullOrWhiteSpace(ResDetailProjectId)) return;
        _resDetailCts?.Cancel();
        _resDetailCts?.Dispose();
        _resDetailCts = new CancellationTokenSource();
        ResDetailError = "";
        IsResDetailLoading = true;
        IsResDetailVersionsLoading = true;
        _ = LoadResDetailAsync(ResDetailProjectId, ResDetailCategory, _resDetailCts.Token);
    }

    [RelayCommand]
    private void SelectResDetailTab(string tab) => ResDetailTab = tab;

    [RelayCommand]
    private void SelectResDetailChannel(string channel)
    {
        ResDetailChannelFilter = channel;
        ApplyResDetailVersionFilters();
    }

    [RelayCommand]
    private void SelectResDetailVersion(ResDetailVersionModel? version)
    {
        if (version is null) return;
        _userPickedResVersion = true;
        foreach (var row in ResDetailVersions) row.IsSelected = row.Id == version.Id;
        SelectedResDetailVersion = version;
    }

    [RelayCommand]
    private void ToggleResVersionChangelog(ResDetailVersionModel? version)
    {
        if (version is null) return;
        version.IsChangelogExpanded = !version.IsChangelogExpanded;
    }

    [RelayCommand]
    private void OpenResDetailLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.openLinkFailed"), ex.Message));
        }
    }

    [RelayCommand]
    private void OpenResGalleryImage(ResDetailGalleryItemModel? image)
    {
        if (image is null) return;
        SelectedResGalleryImage = image;
    }

    [RelayCommand]
    private void CloseResGalleryPreview() => SelectedResGalleryImage = null;

    [RelayCommand]
    private void ToggleResTargetMenu()
    {
        IsResWorldMenuOpen = false;
        IsResPackTargetMenuOpen = false;
        IsResTargetMenuOpen = !IsResTargetMenuOpen;
    }

    // 提示行右侧那个动作按钮：没适配版本 → 去版本页手选；原版实例 → 直接展开实例菜单换一个
    [RelayCommand]
    private void RunResDetailHintAction()
    {
        switch (GetResDetailHint().Action)
        {
            case "versions":
                ResDetailTab = "versions";
                break;
            case "target" when !IsResTargetMenuOpen:
                ToggleResTargetMenu();
                break;
        }
    }

    [RelayCommand]
    private void SelectResTargetInstance(string instanceId)
    {
        var pick = ResTargetInstances.FirstOrDefault(i => i.Id == instanceId);
        if (pick is not null)
        {
            ApplySelectedResTargetInstance(pick);
            if (!_userPickedResVersion) AutoSelectResDetailVersion();
            NotifyResDetailComputed();
        }
        IsResTargetMenuOpen = false;
    }

    [RelayCommand]
    private void ToggleResWorldMenu()
    {
        IsResTargetMenuOpen = false;
        IsResPackTargetMenuOpen = false;
        IsResWorldMenuOpen = !IsResWorldMenuOpen;
    }

    [RelayCommand]
    private void SelectResTargetWorld(string folderPath)
    {
        var pick = ResTargetWorlds.FirstOrDefault(w => string.Equals(w.FolderPath, folderPath, StringComparison.OrdinalIgnoreCase));
        if (pick is not null)
        {
            ApplySelectedResTargetWorld(pick);
            NotifyResDetailComputed();
        }
        IsResWorldMenuOpen = false;
    }

    [RelayCommand]
    private void ToggleResPackTargetMenu()
    {
        IsResTargetMenuOpen = false;
        IsResWorldMenuOpen = false;
        IsResPackUpgradeMenuOpen = false;
        IsResPackTargetMenuOpen = !IsResPackTargetMenuOpen;
    }

    [RelayCommand]
    private void SelectResPackTargetFolder(string path)
    {
        if (!string.IsNullOrEmpty(path)) ResPackTargetFolder = path;
        IsResPackTargetMenuOpen = false;
    }

    [RelayCommand]
    private void ToggleResPackUpgradeMenu()
    {
        IsResTargetMenuOpen = false;
        IsResWorldMenuOpen = false;
        IsResPackTargetMenuOpen = false;
        IsResPackUpgradeMenuOpen = !IsResPackUpgradeMenuOpen;
    }

    [RelayCommand]
    private void SelectResPackUpgradeTarget(string? instanceId)
    {
        ResPackUpgradeTargetId = instanceId ?? "";
        IsResPackUpgradeMenuOpen = false;
    }

    [RelayCommand]
    private async Task ConfirmResInstallAsync()
    {
        if (!CanConfirmResInstall || SelectedResDetailVersion is not { } versionModel) return;

        var title = ResDetailTitle;
        var category = ResDetailCategory;
        var version = versionModel.Version;

        if (category == "pack")
        {
            var packSource = string.Equals(_lastResDetailSource, "CurseForge", StringComparison.OrdinalIgnoreCase)
                ? "curseforge"
                : "modrinth";

            if (IsResPackUpgradeMode)
            {
                var targetInst = Instances.FirstOrDefault(i =>
                    string.Equals(i.Source.Id, ResPackUpgradeTargetId, StringComparison.OrdinalIgnoreCase));
                if (targetInst is null) return;

                var projId = string.IsNullOrWhiteSpace(ResDetailProjectId) ? version.ProjectId : ResDetailProjectId;
                CloseResDetail();
                var upTask = BeginTask($"下载整合包 {title}");
                try
                {
                    var dlSource = await ResolveSourceWithHintAsync(upTask.Cts!.Token);
                    var archivePath = await _modrinthInstaller.DownloadModpackAsync(
                        version,
                        dlSource,
                        new CallbackProgress<DownloadProgress>(p => AppDispatcher.Current.Post(() =>
                        {
                            if (upTask.IsFinished) return;
                            upTask.Status = "正在下载整合包";
                            upTask.Progress = Math.Clamp(p.Percent * 100.0, 0, 100);
                            upTask.PercentText = $"{(int)upTask.Progress}%";
                            upTask.SpeedText = FormatSpeed(p.BytesPerSecond);
                            upTask.EtaText = FormatEta(p.EstimatedSecondsRemaining);
                            upTask.Detail = p.CurrentItem ?? version.SafeFileName;
                        })),
                        upTask.Cts.Token);
                    FinishTask(upTask, NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done"));
                    await UpgradeInstanceModpackAsync(
                        targetInst,
                        archivePath,
                        packSource,
                        projId,
                        version.Id,
                        version.VersionNumber);
                }
                catch (Exception ex)
                {
                    EndTask(upTask, ex);
                    ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.upgradePack.failed"), ex.Message));
                }
                return;
            }

            var targetFolder = ResPackTargetFolder;
            var instanceName = ResPackInstanceName.Trim();
            if (instanceName.Length == 0) instanceName = title;
            CloseResDetail();

            var task = BeginTask($"安装整合包 {title}");
            task.RetryPayloadJson = SerializeRetrySpec(new DownloadRetrySpec
            {
                Kind = "modpack",
                Title = title,
                ModrinthVersion = version,
                TargetFolder = targetFolder,
                InstanceName = instanceName,
            });
            task.Retry = ct => RunModrinthPackInstallAsync(title, version, targetFolder, instanceName, task, ct, packSource);
            await RunModrinthPackInstallAsync(title, version, targetFolder, instanceName, task, task.Cts!.Token, packSource);
            return;
        }

        if (SelectedResTargetInstance() is not { } target) return;

        if (category == "datapack")
        {
            var world = ResTargetWorlds.FirstOrDefault(w =>
                string.Equals(w.FolderPath, ResTargetWorldFolder, StringComparison.OrdinalIgnoreCase));
            if (world is null) return;
            CloseResDetail();

            var task = BeginTask($"下载数据包 {title}");
            task.RetryPayloadJson = SerializeRetrySpec(new DownloadRetrySpec
            {
                Kind = "datapack",
                Title = title,
                ModrinthVersion = version,
                TargetInstanceId = target.Id,
                InstanceName = target.Name,
                VersionId = target.VersionId,
                TargetLoader = target.Loader,
                TargetLoaderFacet = target.LoaderFacet,
                TargetGameDirectory = target.GameDirectory,
                WorldFolderPath = world.FolderPath,
                WorldFolderName = world.FolderName,
                WorldDisplayName = world.DisplayName,
            });
            task.Retry = ct => RunModrinthDatapackInstallAsync(title, version, target, world, task, ct);
            await RunModrinthDatapackInstallAsync(title, version, target, world, task, task.Cts!.Token);
            return;
        }

        var autoDeps = category == "mod" && ResInstallAutoDeps;
        var shaderIconUrl = category == "shader" ? ResDetailIconUrl : null;
        var shaderProjectId = category == "shader" ? ResDetailProjectId : null;
        CloseResDetail();

        var resTask = BeginTask($"下载 {title}");
        resTask.RetryPayloadJson = SerializeRetrySpec(new DownloadRetrySpec
        {
            Kind = "resource",
            Title = title,
            Category = category,
            ProjectId = shaderProjectId,
            ModrinthVersion = version,
            TargetInstanceId = target.Id,
            InstanceName = target.Name,
            VersionId = target.VersionId,
            TargetLoader = target.Loader,
            TargetLoaderFacet = target.LoaderFacet,
            TargetGameDirectory = target.GameDirectory,
            AutoDeps = autoDeps,
            IconUrl = shaderIconUrl,
        });
        resTask.Retry = ct => RunModrinthResourceInstallAsync(title, category, version, target, autoDeps, resTask, ct, shaderIconUrl, shaderProjectId);
        await RunModrinthResourceInstallAsync(title, category, version, target, autoDeps, resTask, resTask.Cts!.Token, shaderIconUrl, shaderProjectId);
    }

    private async Task RunModrinthResourceInstallAsync(
        string title, string category, ModrinthVersion version,
        ResTargetInstanceModel target, bool autoDeps, DownloadTaskModel task, CancellationToken ct,
        string? iconUrl = null, string? projectId = null)
    {
        try
        {
            var source = await ResolveSourceWithHintAsync(ct);
            var loader = category == "mod" ? (string.IsNullOrEmpty(target.LoaderFacet) ? null : target.LoaderFacet) : null;
            var result = await _modrinthInstaller.InstallWithDependenciesAsync(
                version, target.GameDirectory, category, source,
                installDependencies: autoDeps,
                gameVersion: target.VersionId,
                loader: loader,
                progress: Track(task),
                ct: ct,
                client: _modrinth);

            if (category == "shader")
                RecordShaderPackMeta(Path.GetFileName(version.SafeFileName), iconUrl, projectId ?? version.ProjectId);

            FinishTask(task, NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done"));
            var depCount = result.Items.Count(i => i.IsDependency);
            var depHint = depCount > 0 ? $"（含 {depCount} 个前置依赖）" : "";
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.installSuccess"), title, target.Name, CategoryName(category), depHint));

            if (result.Warnings.Count > 0)
            {
                AppendInstallLog($"安装 {title} 提示", new InvalidOperationException(string.Join("\n", result.Warnings)));
                ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.depsPartialFail"), result.Warnings.Count));
            }
            else if (category == "mod" && string.IsNullOrEmpty(target.LoaderFacet))
            {
                ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.noModLoaderWarn"));
            }
        }
        catch (Exception ex)
        {
            EndTask(task, ex);
            if (task.TaskState != "paused")
            {
                AppendInstallLog($"安装资源 {title} ({category})", ex);
                ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.installFailed"), ex.Message));
            }
        }
    }

    private async Task RunModrinthDatapackInstallAsync(
        string title, ModrinthVersion version, ResTargetInstanceModel target,
        ResTargetWorldModel world, DownloadTaskModel task, CancellationToken ct)
    {
        try
        {
            var source = await ResolveSourceWithHintAsync(ct);
            var result = await _modrinthInstaller.InstallDatapackAsync(
                version, target.GameDirectory, world.FolderName, source,
                installDependencies: true,
                gameVersion: target.VersionId,
                progress: Track(task),
                ct: ct,
                client: _modrinth);

            FinishTask(task, NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done"));
            var depCount = result.Items.Count(i => i.IsDependency);
            var depHint = depCount > 0 ? $"（含 {depCount} 个前置依赖）" : "";
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.installWorldSuccess"), title, target.Name, world.DisplayName, depHint));
            if (result.Warnings.Count > 0)
            {
                AppendInstallLog($"安装数据包 {title} 提示", new InvalidOperationException(string.Join("\n", result.Warnings)));
                ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.depsPartialFail"), result.Warnings.Count));
            }
        }
        catch (Exception ex)
        {
            EndTask(task, ex);
            if (task.TaskState != "paused")
            {
                AppendInstallLog($"安装数据包 {title}", ex);
                ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.installFailed"), ex.Message));
            }
        }
    }

    private async Task RunModrinthPackInstallAsync(
        string title, ModrinthVersion version, string targetFolder,
        string instanceName, DownloadTaskModel task, CancellationToken ct, string packSource = "modrinth")
    {
        try
        {
            var source = await ResolveSourceWithHintAsync(ct);
            task.Status = "正在下载整合包";
            task.RecordStep("下载整合包", version.SafeFileName, 0);

            var mrpackPath = await _modrinthInstaller.DownloadModpackAsync(
                version, source,
                new CallbackProgress<DownloadProgress>(p => AppDispatcher.Current.Post(() =>
                {
                    if (task.IsFinished) return;
                    var pct = Math.Clamp(p.Percent * 35.0, 0, 35);
                    task.Status = "正在下载整合包";
                    task.Progress = Math.Max(task.Progress, pct);
                    task.PercentText = $"{(int)task.Progress}%";
                    task.SpeedText = FormatSpeed(p.BytesPerSecond);
                    task.EtaText = FormatEta(p.EstimatedSecondsRemaining);
                    task.Detail = p.CurrentItem ?? version.SafeFileName;
                    task.RecordStep("下载整合包", p.CurrentItem ?? version.SafeFileName, p.Percent);
                })), ct);

            task.RecordStep("下载整合包", version.SafeFileName, 1.0);
            var result = await _launcher.ImportModpackAsync(
                mrpackPath, targetFolder, instanceName, WindowInstallProgress(task, 0.35, 1.0), ct);
            OnPropertyChanged(nameof(SourceHint));

            FinishTask(task, NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done"));

            if (result.NewGameFolder is { } extracted)
            {
                if (_launcher.TryAddFolder(extracted, result.Manifest.Name, out var added, out _))
                {
                    _launcher.SelectFolder(added!.Path);
                }
            }
            else if (string.Equals(targetFolder, ActiveFolderPath, StringComparison.OrdinalIgnoreCase))
            {
                _launcher.ReloadInstances();
            }

            // 记录整合包来源与受管模组列表，后续升级可在线检查并保留自装模组。
            if (result.Instance is { } installedInst)
            {
                var tracked = _launcher.Instances.Find(installedInst.Id) ?? installedInst;
                tracked.ModpackSource = result.Manifest.Format == ModpackFormat.CurseForge ? "curseforge" : packSource;
                tracked.ModpackProjectId = version.ProjectId;
                tracked.ModpackVersionId = version.Id;
                tracked.ModpackVersionName = version.VersionNumber;
                tracked.ModpackManagedModFiles = result.Manifest.Files
                    .Where(f => f.RelativePath.StartsWith("mods/", StringComparison.OrdinalIgnoreCase))
                    .Select(f => Path.GetFileName(f.RelativePath))
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                _launcher.Instances.Save();
            }

            RefreshInstances();
            ShowBanner(result.NewGameFolder is { } folder
                ? $"整合包已解压为新目录：{Path.GetFileName(folder)}"
                : $"「{result.Manifest.Name}」安装完成，可以直接启动。");
        }
        catch (Exception ex)
        {
            EndTask(task, ex);
            if (task.TaskState != "paused")
            {
                AppendInstallLog($"安装整合包 {title}", ex);
                ShowBanner($"安装整合包失败：{ex.Message}");
            }
        }
    }

    private void RebuildResPagination()
    {
        if (!IsResTab || !HasResources || ResTotalPages <= 1)
        {
            if (ResPaginationItems.Count > 0) ResPaginationItems.Clear();
            return;
        }

        var next = new List<ResPageButtonModel>(9);
        var current = Math.Clamp(ActiveResState.Page, 1, ResTotalPages);
        next.Add(new ResPageButtonModel(current - 1, "‹", false, false, current > 1));

        if (ResTotalPages <= 7)
        {
            for (var p = 1; p <= ResTotalPages; p++)
                next.Add(new ResPageButtonModel(p, p.ToString(), p == current, false, true));
        }
        else
        {
            next.Add(new ResPageButtonModel(1, "1", current == 1, false, true));
            if (current > 3) next.Add(new ResPageButtonModel(0, "…", false, true, false));
            var start = Math.Max(2, current - 1);
            var end = Math.Min(ResTotalPages - 1, current + 1);
            for (var p = start; p <= end; p++)
                next.Add(new ResPageButtonModel(p, p.ToString(), p == current, false, true));
            if (current < ResTotalPages - 2) next.Add(new ResPageButtonModel(0, "…", false, true, false));
            next.Add(new ResPageButtonModel(ResTotalPages, ResTotalPages.ToString(), current == ResTotalPages, false, true));
        }

        next.Add(new ResPageButtonModel(current + 1, "›", false, false, current < ResTotalPages));

        if (ResPaginationItems.Count == next.Count)
        {
            var same = true;
            for (var i = 0; i < next.Count; i++)
            {
                if (ResPaginationItems[i] != next[i])
                {
                    same = false;
                    break;
                }
            }
            if (same) return;
        }

        ResPaginationItems.ReplaceAll(next);
    }

    private void UpdateFilteredResources(int delayMs = 0)
    {
        _resourceLoad?.Cancel();
        var token = (_resourceLoad = new CancellationTokenSource()).Token;

        if (CurrentResCategory == "game")
        {
            IsLoadingResources = false;
            ResourceEmptyText = _gameResources.Count == 0
            ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.loadingVersionList")
            : NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.noMatchVersions");
            FillFiltered(_gameResources);
            return;
        }

        _ = LoadModrinthAsync(CurrentResCategory, ResourceSearch.Trim(), delayMs, token);
    }

    private void FillFiltered(IEnumerable<ResourceModel> source)
    {
        var query = ResourceSearch.Trim();
        var filtered = CurrentResCategory == "game" && query.Length > 0
            ? source.Where(item => item.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            : source;

        FilteredResources.ReplaceAll(filtered);
        OnPropertyChanged(nameof(HasResources));
    }

    private async Task LoadGameVersionsAsync(bool force = false)
    {
        IsGameLoading = true;
        if (_allGameVersions.Count == 0) GameEmptyText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.loadingVersionList");

        try
        {
            var source = _launcher.ResolveVersionListSource();
            // 目录太旧就在后台刷新（带上次的验证头，没变只回 304）；够新就什么都不做。不等它。
            _ = LoaderCatalog.EnsureFreshAsync(source, NclHttp.Shared);
            var manifest = await _launcher.Manifests.GetAsync(source, force).ConfigureAwait(true);

            var grassIcon = _gameIcon ??= BlockAssets.Load("grass", 64)
                                         ?? PixelArt.CreateBlockCube("grass", BlockIconSize);
            var dirtIcon = BlockAssets.Load("dirt", 64) ?? grassIcon;
            var goldIcon = BlockAssets.Load("gold", 64) ?? grassIcon;
            var cobbleIcon = BlockAssets.Load("cobble", 64) ?? grassIcon;

            _gameDownloadSource = source;
            _gameLoadError = null;
            _allGameVersions.Clear();
            foreach (var version in manifest.Versions)
            {
                var kind = version.Type switch
                {
                    "release" => "release",
                    "snapshot" when AprilFoolsIds.Contains(version.Id) => "april",
                    "snapshot" => "snapshot",
                    _ => "old",
                };
                // 列表图标按版本类型区分：正式版草方块、快照泥土、愚人节金块、远古圆石。
                // 统一取 64px（32 DIP 在 200% 缩放下的物理尺寸，带缓存只解码一次）。
                var icon = kind switch
                {
                    "snapshot" => dirtIcon,
                    "april" => goldIcon,
                    "old" => cobbleIcon,
                    _ => grassIcon,
                };
                _allGameVersions.Add(new GameVersionModel
                {
                    Id = version.Id,
                    Kind = kind,
                    ReleasedAt = version.EffectiveDate,
                    ReleaseText = version.EffectiveDate.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                    ReleaseDateText = version.EffectiveDate.ToLocalTime().ToString("yyyy-MM-dd"),
                    ManifestUrl = version.Url,
                    JavaText = RequiredJavaText(version),
                    Icon = icon,
                    IsLatest = version.Id == manifest.Latest.Release,
                });
            }

            // NeoForge 全量 XML 在无代理国内网络下常不可达，这里低并发预热各正式版的 BMCLAPI 列表，
            // 让点开任意版本都直接秒出而不用点一次拉一次。
            if (!LoaderCatalog.IsKindReady("neoforge"))
            {
                var neoTargets = _allGameVersions
                    .Where(v => v.Kind == "release" &&
                                LoaderCatalog.CouldSupportMinecraftVersion("neoforge", v.Id, v.ReleasedAt))
                    .Select(v => v.Id)
                    .ToArray();
                _ = LoaderCatalog.PrewarmNeoForgeFromBmclapiAsync(neoTargets, NclHttp.Shared);
            }
        }
        catch (Exception ex)
        {
            _gameLoadError = $"版本列表加载失败：{ex.Message}";
        }

        IsGameLoading = false;
        ApplyGameFilter();
        OnPropertyChanged(nameof(GameRailCount));
    }

    private IDownloadSource? _gameDownloadSource;
    private readonly HashSet<string> _javaFetchInFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _javaFetchFailed = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _javaWarmCts;

    /// <summary>
    /// Prefers the real <c>javaVersion.majorVersion</c> cached from the version JSON; falls back to
    /// the instant local rule (including Java 25 for 26.x / 2025-12-16+) until fetched.
    /// </summary>
    private static string RequiredJavaText(VersionSummary version)
    {
        if (VersionJavaCache.TryGet(version.Id, out var cached))
            return $"Java {cached}";
        return $"Java {VersionJavaCache.FallbackMajor(version)}";
    }

    /// <summary>
    /// Lazily fetches real <c>javaVersion.majorVersion</c> values from each visible version's JSON
    /// (up to 40 uncached rows per filter view, max 4 concurrent) and updates row tags in place.
    /// </summary>
    private void WarmVisibleJavaVersions()
    {
        var source = _gameDownloadSource;
        if (source is null || GameVersions.Count == 0) return;

        var targets = new List<GameVersionModel>(40);
        foreach (var v in GameVersions)
        {
            if (targets.Count >= 40) break;
            if (string.IsNullOrWhiteSpace(v.ManifestUrl)) continue;
            if (VersionJavaCache.TryGet(v.Id, out var cached))
            {
                var label = $"Java {cached}";
                if (v.JavaText != label) v.JavaText = label;
                continue;
            }
            lock (_javaFetchInFlight)
            {
                if (_javaFetchInFlight.Contains(v.Id) || _javaFetchFailed.Contains(v.Id)) continue;
                _javaFetchInFlight.Add(v.Id);
            }
            targets.Add(v);
        }

        if (targets.Count == 0) return;

        _javaWarmCts?.Cancel();
        var cts = new CancellationTokenSource();
        _javaWarmCts = cts;
        var ct = cts.Token;

        _ = Task.Run(async () =>
        {
            using var gate = new SemaphoreSlim(4);
            var tasks = targets.Select(async model =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    var major = await VersionJavaCache.FetchMajorAsync(
                        model.Id, model.ManifestUrl, source, NclHttp.Shared, ct).ConfigureAwait(false);
                    if (major is { } resolved)
                    {
                        var text = $"Java {resolved}";
                        _ = AppDispatcher.Current.InvokeAsync(() =>
                        {
                            if (model.JavaText != text) model.JavaText = text;
                        });
                    }
                    else
                    {
                        lock (_javaFetchInFlight) _javaFetchFailed.Add(model.Id);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                }
                finally
                {
                    lock (_javaFetchInFlight) _javaFetchInFlight.Remove(model.Id);
                    gate.Release();
                }
            });
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }, ct);
    }

    private static string BuildResCacheKey(ResTabState st) =>
        $"{st.Search.Trim()}\0{st.Source}\0{st.Version}\0{st.Loader}\0{st.Type}\0{st.Sort}\0{st.PageSize}";

    private async Task LoadModrinthAsync(string category, string query, int delayMs, CancellationToken ct)
    {
        var tabState = _resTabStates[category];
        var cacheKey = BuildResCacheKey(tabState);
        tabState.EnsureCacheKey(cacheKey);
        tabState.LoadFailed = false;

        if (tabState.Source == "CurseForge")
        {
            if (!NegiCraftLauncher.Core.CurseForge.CurseForgeConfig.IsConfigured)
            {
                _resPrefetchCts?.Cancel();
                ClearDisplayedResources();
                tabState.TotalHits = 0;
                IsLoadingResources = false;
                ResourceEmptyText = string.Format(
                NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.curseforgeUnconfigured"),
                NegiCraftLauncher.Core.CurseForge.CurseForgeConfig.EnvVarName);
                NotifyResListChanged();
                return;
            }
        }

        // 命中已构建模型缓存或原始分页缓存时直接瞬切，不闪加载态，并继续向后预载 2 页。
        if (tabState.BuiltCache.TryGetValue(tabState.Page, out var cachedBuilt))
        {
            ApplyBuiltResourcePage(tabState, query, category, cachedBuilt.TotalHits, cachedBuilt.Items);
            StartResPrefetch(category, tabState, query, cacheKey, tabState.Page);
            return;
        }
        if (tabState.PageCache.TryGetValue(tabState.Page, out var cachedPage))
        {
            ApplyModrinthPage(category, tabState, query, cachedPage);
            StartResPrefetch(category, tabState, query, cacheKey, tabState.Page);
            return;
        }

        IsLoadingResources = true;
        ResourceEmptyText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.searching");
        ClearDisplayedResources();
        NotifyResListChanged();

        try
        {
            if (delayMs > 0) await Task.Delay(delayMs, ct).ConfigureAwait(true);

            var page = await FetchResPageSharedAsync(category, tabState, query, tabState.Page, cacheKey, ct)
                .ConfigureAwait(true);

            if (ct.IsCancellationRequested || CurrentResCategory != category) return;
            if (!string.Equals(tabState.CacheKey, cacheKey, StringComparison.Ordinal)) return;

            ApplyModrinthPage(category, tabState, query, page);
            StartResPrefetch(category, tabState, query, cacheKey, tabState.Page);
        }
        catch (OperationCanceledException)
        {
            // A newer search replaced this one.
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            tabState.TotalHits = 0;
            tabState.LoadFailed = true;
            ResourceEmptyText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.loadFailed"), ex.Message);
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                IsLoadingResources = false;
                NotifyResListChanged();
            }
        }
    }

    private async Task<ModrinthSearchPage> FetchResPageSharedAsync(
        string category,
        ResTabState tabState,
        string query,
        int targetPage,
        string cacheKey,
        CancellationToken ct)
    {
        if (tabState.PageCache.TryGetValue(targetPage, out var hit)) return hit;

        var flightKey = $"{category}\0{cacheKey}\0{targetPage}";
        if (!_inFlightResPages.TryGetValue(flightKey, out var task))
        {
            var projectType = category switch
            {
                "mod" => ModrinthClient.ProjectTypeMod,
                "pack" => ModrinthClient.ProjectTypeModpack,
                "rp" => ModrinthClient.ProjectTypeResourcePack,
                "shader" => ModrinthClient.ProjectTypeShader,
                "datapack" => ModrinthClient.ProjectTypeDatapack,
                _ => ModrinthClient.ProjectTypeMod,
            };

            var gameVersion = tabState.Version == "全部" ? null : tabState.Version;
            var loaderSlug = LookupLoaderSlug(category, tabState.Loader);
            var categorySlug = LookupCategorySlug(category, tabState.Type);
            var pageSize = tabState.PageSize;
            var offset = Math.Max(0, (targetPage - 1) * pageSize);
            var sort = tabState.Sort is "relevance" or "follows" or "modified" ? tabState.Sort : "downloads";

            if (tabState.Source == "CurseForge")
            {
                var classId = NegiCraftLauncher.Core.CurseForge.CurseForgeClient.ClassIdForCategory(category);
                task = SearchCurseForgeAsPageAsync(
                    classId,
                    category,
                    query,
                    pageSize,
                    offset,
                    gameVersion,
                    loaderSlug,
                    sort);
            }
            else if (tabState.Source == "全部" && NegiCraftLauncher.Core.CurseForge.CurseForgeConfig.IsConfigured)
            {
                task = SearchMergedAllSourcesAsync(
                    projectType,
                    category,
                    query,
                    pageSize,
                    targetPage,
                    gameVersion,
                    loaderSlug,
                    categorySlug,
                    sort);
            }
            else
            {
                task = _modrinth.SearchAsync(
                    projectType,
                    query,
                    pageSize,
                    offset,
                    gameVersion,
                    loader: loaderSlug,
                    category: categorySlug,
                    sort: sort,
                    ct: CancellationToken.None);
            }

            _inFlightResPages[flightKey] = task;
            _ = RemoveInFlightAsync(flightKey, task, tabState, cacheKey, targetPage);
        }

        return await task.WaitAsync(ct).ConfigureAwait(true);
    }

    private async Task<ModrinthSearchPage> SearchMergedAllSourcesAsync(
        string projectType,
        string category,
        string query,
        int pageSize,
        int targetPage,
        string? gameVersion,
        string? loaderSlug,
        string? categorySlug,
        string sort)
    {
        var modrinthLimit = pageSize / 2;
        var cfLimit = pageSize - modrinthLimit;
        var modrinthOffset = Math.Max(0, (targetPage - 1) * modrinthLimit);
        var cfOffset = Math.Max(0, (targetPage - 1) * cfLimit);
        var classId = NegiCraftLauncher.Core.CurseForge.CurseForgeClient.ClassIdForCategory(category);

        var modrinthTask = _modrinth.SearchAsync(
            projectType, query, modrinthLimit, modrinthOffset,
            gameVersion, loader: loaderSlug, category: categorySlug, sort: sort, ct: CancellationToken.None);
        var cfTask = SearchCurseForgeAsPageAsync(
            classId, category, query, cfLimit, cfOffset, gameVersion, loaderSlug, sort);

        ModrinthSearchPage? mPage = null;
        ModrinthSearchPage? cPage = null;
        try { mPage = await modrinthTask.ConfigureAwait(false); } catch { }
        try { cPage = await cfTask.ConfigureAwait(false); } catch { }

        if (mPage is null && cPage is null)
            return await _modrinth.SearchAsync(
                projectType, query, pageSize, Math.Max(0, (targetPage - 1) * pageSize),
                gameVersion, loader: loaderSlug, category: categorySlug, sort: sort, ct: CancellationToken.None)
                .ConfigureAwait(false);

        var merged = new List<ModrinthProject>(pageSize);
        if (mPage is not null) merged.AddRange(mPage.Hits);
        if (cPage is not null) merged.AddRange(cPage.Hits);

        if (sort == "downloads")
            merged.Sort((a, b) => b.Downloads.CompareTo(a.Downloads));
        else if (sort == "modified")
            merged.Sort((a, b) => (b.DateModified ?? DateTimeOffset.MinValue).CompareTo(a.DateModified ?? DateTimeOffset.MinValue));

        var total = (mPage?.TotalHits ?? 0) + (cPage?.TotalHits ?? 0);
        return new ModrinthSearchPage(merged, total);
    }

    private static async Task<ModrinthSearchPage> SearchCurseForgeAsPageAsync(
        int classId,
        string projectType,
        string query,
        int limit,
        int offset,
        string? gameVersion,
        string? loader,
        string sort)
    {
        var cf = new NegiCraftLauncher.Core.CurseForge.CurseForgeClient();
        var page = await cf.SearchAsync(classId, query, limit, offset, gameVersion, loader, sort, CancellationToken.None)
            .ConfigureAwait(false);
        var mapped = page.Projects.Select(p => new ModrinthProject(
                $"cf:{p.Id}",
                p.Name,
                p.Summary,
                (int)Math.Min(p.DownloadCount, int.MaxValue),
                projectType,
                p.Author,
                p.IconUrl,
                null,
                p.Categories,
                p.Categories.Take(3).ToList(),
                p.GameVersions,
                0,
                p.DateModified))
            .ToList();
        return new ModrinthSearchPage(mapped, page.TotalCount);
    }

    private async Task RemoveInFlightAsync(
        string flightKey,
        Task<ModrinthSearchPage> task,
        ResTabState tabState,
        string cacheKey,
        int targetPage)
    {
        try
        {
            var result = await task.ConfigureAwait(true);
            if (string.Equals(tabState.CacheKey, cacheKey, StringComparison.Ordinal))
            {
                tabState.PageCache[targetPage] = result;
            }
        }
        catch
        {
            // 调用方会自行处理前台异常，后台预载静默放弃。
        }
        finally
        {
            _inFlightResPages.Remove(flightKey);
        }
    }

    private void ClearDisplayedResources()
    {
        if (FilteredResources.Count > 0) FilteredResources.Clear();
        if (ResourceCardRows.Count > 0) ResourceCardRows.Clear();
        if (ResListEntries.Count > 0) ResListEntries.Clear();
        if (ResGridEntries.Count > 0) ResGridEntries.Clear();
    }

    private void PublishResourceItems(ResTabState tabState, IReadOnlyList<ResourceModel> items)
    {
        var hasPagination = items.Count > 0 && Math.Max(1, (int)Math.Ceiling(tabState.TotalHits / (double)tabState.PageSize)) > 1;
        if (tabState.ViewMode == "grid")
        {
            if (FilteredResources.Count > 0) FilteredResources.Clear();
            if (ResListEntries.Count > 0) ResListEntries.Clear();
            var rows = new List<ResourceCardRow>((items.Count + ResGridColumns - 1) / ResGridColumns);
            var entries = new List<object>(rows.Capacity + 1);
            for (var i = 0; i < items.Count; i += ResGridColumns)
            {
                var a = items[i];
                var b = i + 1 < items.Count ? items[i + 1] : null;
                var c = i + 2 < items.Count ? items[i + 2] : null;
                var row = new ResourceCardRow(a, b, c);
                rows.Add(row);
                entries.Add(row);
            }
            if (hasPagination) entries.Add(PaginationFooterMarker);
            ResourceCardRows.ReplaceAll(rows);
            ResGridEntries.ReplaceAll(entries);
        }
        else
        {
            if (ResourceCardRows.Count > 0) ResourceCardRows.Clear();
            if (ResGridEntries.Count > 0) ResGridEntries.Clear();
            var entries = new List<object>(items.Count + 1);
            for (var i = 0; i < items.Count; i++) entries.Add(items[i]);
            if (hasPagination) entries.Add(PaginationFooterMarker);
            FilteredResources.ReplaceAll(items);
            ResListEntries.ReplaceAll(entries);
        }
    }

    private void ApplyBuiltResourcePage(ResTabState tabState, string query, string category, int totalHits, List<ResourceModel> items, bool notify = true)
    {
        tabState.TotalHits = totalHits;
        tabState.Loaded = true;
        tabState.LoadFailed = false;
        PublishResourceItems(tabState, items);
        ResourceEmptyText = query.Length == 0
            ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.empty")
            : $"没有和「{query}」匹配的{ResDisplayName(category)}";
        IsLoadingResources = false;
        if (notify) NotifyResListChanged();
    }

    private void ApplyModrinthPage(string category, ResTabState tabState, string query, ModrinthSearchPage page, bool notify = true)
    {
        var categoryIcon = category switch
        {
            "mod" => "dirt",
            "pack" => "grass",
            "shader" => "log",
            _ => "stone",
        };
        var fallbackIcon = BlockAssets.Load(categoryIcon, 64) ?? PixelArt.CreateBlockCube(categoryIcon);

        var items = new List<ResourceModel>(page.Hits.Count);
        foreach (var hit in page.Hits) items.Add(BuildResourceModel(category, hit, fallbackIcon));
        tabState.BuiltCache[tabState.Page] = (page.TotalHits, items);

        ApplyBuiltResourcePage(tabState, query, category, page.TotalHits, items, notify);
    }

    private void NotifyResListChanged()
    {
        OnPropertyChanged(nameof(HasResources));
        OnPropertyChanged(nameof(IsResListView));
        OnPropertyChanged(nameof(IsResGridView));
        OnPropertyChanged(nameof(IsResListVisible));
        OnPropertyChanged(nameof(IsResEmptyVisible));
        OnPropertyChanged(nameof(IsResLoadFailed));
        OnPropertyChanged(nameof(ResTotalPages));
        OnPropertyChanged(nameof(HasResPagination));
        RebuildResPagination();
    }

    private void StartResPrefetch(string category, ResTabState tabState, string query, string cacheKey, int currentPage)
    {
        _resPrefetchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _resPrefetchCts = cts;
        var ct = cts.Token;

        var totalPages = Math.Max(1, (int)Math.Ceiling(tabState.TotalHits / (double)tabState.PageSize));
        _ = PrefetchLoopAsync(category, tabState, query, cacheKey, currentPage, totalPages, ct);
    }

    private async Task PrefetchLoopAsync(
        string category,
        ResTabState tabState,
        string query,
        string cacheKey,
        int currentPage,
        int totalPages,
        CancellationToken ct)
    {
        try
        {
            for (var step = 1; step <= ResPrefetchAheadPages; step++)
            {
                var nextPage = currentPage + step;
                if (nextPage > totalPages) break;
                if (ct.IsCancellationRequested || !string.Equals(tabState.CacheKey, cacheKey, StringComparison.Ordinal))
                    return;
                if (tabState.PageCache.ContainsKey(nextPage)) continue;

                await FetchResPageSharedAsync(category, tabState, query, nextPage, cacheKey, ct)
                    .ConfigureAwait(true);
            }
        }
        catch
        {
            // 预载仅用于加速换页，失败或取消时静默跳过。
        }
    }

    private static string? LookupLoaderSlug(string category, string loaderLabel)
    {
        if (string.IsNullOrWhiteSpace(loaderLabel) || loaderLabel == "全部") return null;
        if (!ResLoaderChoices.TryGetValue(category, out var list)) return null;
        foreach (var (label, slug) in list)
        {
            if (label == loaderLabel) return string.IsNullOrEmpty(slug) ? null : slug;
        }
        return null;
    }

    private static string? LookupCategorySlug(string category, string typeLabel)
    {
        if (string.IsNullOrWhiteSpace(typeLabel) || typeLabel == "全部") return null;
        if (!ResTypeChoices.TryGetValue(category, out var list)) return null;
        foreach (var (label, slug) in list)
        {
            if (label == typeLabel) return string.IsNullOrEmpty(slug) ? null : slug;
        }
        return null;
    }

    private static ResourceModel BuildResourceModel(string category, ModrinthProject hit, PixelBuffer fallbackIcon)
    {
        var allCats = hit.Categories ?? Array.Empty<string>();
        var dispCats = hit.DisplayCategories is { Count: > 0 } ? hit.DisplayCategories : allCats;
        var loaders = ExtractLoaders(allCats);
        var hash = Math.Abs(StringComparer.Ordinal.GetHashCode(hit.Id));
        var (startHex, endHex) = category == "shader"
            ? ShaderCoverPalettes[hash % ShaderCoverPalettes.Length]
            : PackCoverPalettes[hash % PackCoverPalettes.Length];

        var tags = new List<ResourceTagModel>();
        if (category is "mod" or "pack")
        {
            foreach (var t in dispCats.Select(TranslateCategory).Where(t => !string.IsNullOrEmpty(t)).Distinct(StringComparer.Ordinal).Take(3))
                tags.Add(new ResourceTagModel(t, ""));
        }
        else if (category == "datapack")
        {
            tags.Add(new ResourceTagModel(NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.tab.datapack"), ""));
            foreach (var t in dispCats.Select(TranslateCategory).Where(t => !string.IsNullOrEmpty(t)).Distinct(StringComparer.Ordinal).Take(2))
                tags.Add(new ResourceTagModel(t, ""));
        }
        else if (category == "rp")
        {
            var rpRes = allCats.FirstOrDefault(c => c is "8x-" or "16x" or "32x" or "48x" or "64x" or "128x" or "256x" or "512x+");
            if (!string.IsNullOrEmpty(rpRes))
                tags.Add(new ResourceTagModel(rpRes == "8x-" ? "8x" : rpRes, ""));
            foreach (var t in dispCats.Select(TranslateCategory).Where(t => !string.IsNullOrEmpty(t)).Distinct(StringComparer.Ordinal).Take(2))
                tags.Add(new ResourceTagModel(t, ""));
        }
        else if (category == "shader")
        {
            foreach (var t in dispCats.Select(TranslateCategory).Where(t => !string.IsNullOrEmpty(t)).Distinct(StringComparer.Ordinal).Take(3))
                tags.Add(new ResourceTagModel(t, ""));
        }

        var mcVer = hit.Versions?.LastOrDefault(v => v.StartsWith("1.", StringComparison.Ordinal) || v.StartsWith("26.", StringComparison.Ordinal))
                    ?? hit.Versions?.LastOrDefault()
                    ?? "";

        var resolution = allCats.FirstOrDefault(c => c is "8x-" or "16x" or "32x" or "48x" or "64x" or "128x" or "256x" or "512x+")
                         ?? "";
        if (resolution == "8x-") resolution = "8x";

        var shaderCompat = new List<string>();
        if (allCats.Any(c => c.Equals("iris", StringComparison.OrdinalIgnoreCase))) shaderCompat.Add("Iris");
        if (allCats.Any(c => c.Equals("optifine", StringComparison.OrdinalIgnoreCase))) shaderCompat.Add("OptiFine");
        var compatBadge = shaderCompat.Count > 0 ? string.Join(" · ", shaderCompat) : "Iris · OptiFine";

        var (loadLevel, loadLabel) = allCats switch
        {
            _ when allCats.Contains("high") || allCats.Contains("screenshot") => (3, NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.shader.high")),
            _ when allCats.Contains("potato") || allCats.Contains("low") => (1, NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.shader.low")),
            _ => (2, NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.shader.medium")),
        };

        var cleanTitle = hit.Title.Trim();
        var initial = cleanTitle.Length > 0 ? char.ToUpperInvariant(cleanTitle[0]).ToString() : "?";

        return new ResourceModel
        {
            Name = hit.Title,
            Desc = hit.Description,
            Stat = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.res.downloadsFmt"), FormatCount(hit.Downloads)),
            DownloadsShortText = FormatShortDownloads(hit.Downloads),
            ModifiedDateText = hit.DateModified?.ToLocalTime().ToString("yyyy-MM-dd") ?? "",
            Category = category,
            Source = hit.Id.StartsWith("cf:", StringComparison.Ordinal) ? "CurseForge" : "Modrinth",
            ProjectId = hit.Id,
            Author = string.IsNullOrWhiteSpace(hit.Author) ? "Modrinth" : hit.Author,
            IconUrl = hit.IconUrl,
            CoverUrl = hit.CoverUrl ?? hit.IconUrl,
            CoverStartHex = startHex,
            CoverEndHex = endHex,
            PrimaryLoader = loaders.FirstOrDefault() ?? "",
            McVersionBadge = mcVer,
            ResolutionBadge = resolution,
            CompatBadge = compatBadge,
            LoadLevel = loadLevel,
            LoadLabel = loadLabel,
            Initial = initial,
            Tags = tags,
            IconBitmap = fallbackIcon,
        };
    }

    private static List<string> ExtractLoaders(IReadOnlyList<string> categories)
    {
        var list = new List<string>();
        foreach (var c in categories)
        {
            var label = c.ToLowerInvariant() switch
            {
                "fabric" => "Fabric",
                "neoforge" => "NeoForge",
                "forge" => "Forge",
                "quilt" => "Quilt",
                _ => null,
            };
            if (label is not null && !list.Contains(label)) list.Add(label);
        }
        return list;
    }

    private static string TranslateCategory(string slug)
    {
        var raw = slug.Trim().ToLowerInvariant();
        var mapped = raw switch
        {
            "api and library" or "library" or "libraries" => "library",
            "utility & qol" or "server utility" or "map and information" or "player transport"
                or "storage" or "twitch integration" or "performance" or "bug fixes" =>
                raw == "performance" ? "optimization" : "utility",
            "cosmetic" or "decoration" or "miscellaneous" => "decoration",
            "world gen" or "biomes" or "structures" or "dimensions" or "ores and resources" => "worldgen",
            "adventure and rpg" or "combat / pvp" or "exploration" or "quests" or "hardcore" => "adventure",
            "armor, weapons, and tools" or "equipment" => "equipment",
            "vanilla+" or "vanilla-like" => "vanilla-like",
            "photo realistic" or "realistic" => "realistic",
            "magic" => "magic",
            "food" => "food",
            "technology" or "applied energistics 2" or "create" or "energy" or "automation" => "technology",
            "sci-fi" or "fantasy" => "fantasy",
            "lightweight" => "lightweight",
            "multiplayer" or "challenging" => "challenging",
            "gui" or "hud" or "fonts" => "gui",
            "simplistic" => "simplistic",
            "traditional" => "vanilla-like",
            "cartoon" or "themed" => "cartoon",
            "tweaks" => "tweaks",
            "game mechanics" or "game-mechanics" or "redstone" => "game-mechanics",
            "mobs" or "entities" => "entities",
            _ => raw,
        };
        var key = $"download.type.{mapped}";
        var localized = NegiCraftLauncher.Core.Localization.Loc.Current.Get(key);
        return localized == key ? "" : localized;
    }

    private static string FormatShortDownloads(int downloads) => downloads switch
    {
        >= 1_000_000 => $"{downloads / 1_000_000.0:0.#}M",
        >= 1_000 => $"{downloads / 1_000.0:0}K",
        _ => downloads.ToString(),
    };

    /// <summary>Only mods care which loader the instance uses; packs and shaders do not.</summary>
    private static string? LoaderFacet(string? loader)
    {
        if (string.IsNullOrWhiteSpace(loader)) return null;
        var lower = loader.ToLowerInvariant();
        if (lower.Contains("neoforge", StringComparison.Ordinal)) return "neoforge";
        if (lower.Contains("fabric", StringComparison.Ordinal)) return "fabric";
        if (lower.Contains("quilt", StringComparison.Ordinal)) return "quilt";
        if (lower.Contains("forge", StringComparison.Ordinal)) return "forge";
        return null;
    }

    private static string FormatCount(int downloads) =>
        string.Equals(NegiCraftLauncher.Core.Localization.Loc.Current.CurrentCulture, NegiCraftLauncher.Core.Localization.Loc.EnUs, StringComparison.Ordinal)
            ? FormatShortDownloads(downloads)
            : downloads switch
            {
                >= 100_000_000 => $"{downloads / 100_000_000.0:0.#}亿",
                >= 10_000 => $"{downloads / 10_000.0:0.#}万",
                _ => downloads.ToString(),
            };

    [RelayCommand]
    private async Task InstallResourceAsync(ResourceModel resource)
    {
        if (resource.Category == "game")
        {
            await InstallVersionAsync(resource);
        }
        else
        {
            await InstallModrinthAsync(resource);
        }
    }

    private async Task InstallVersionAsync(ResourceModel resource)
    {
        var versionId = resource.VersionId!;

        var name = await ShowDialogAsync("新建实例", $"将安装 Minecraft {versionId}。", "实例名称", versionId, "安装");
        if (name is null) return;

        var task = BeginTask($"安装 {versionId}");
        task.RetryPayloadJson = SerializeRetrySpec(new DownloadRetrySpec
        {
            Kind = "version",
            VersionId = versionId,
            InstanceName = name,
        });
        task.Retry = ct => RunVersionInstallAsync(resource, name, task, ct);
        await RunVersionInstallAsync(resource, name, task, task.Cts!.Token);
    }

    private async Task RunVersionInstallAsync(ResourceModel resource, string name, DownloadTaskModel task, CancellationToken ct)
    {
        var versionId = resource.VersionId!;

        resource.IsActionEnabled = false;
        resource.ActionText = "安装中";

        try
        {
            var instance = await _launcher.CreateInstanceAsync(versionId, name, Track(task), ct);

            FinishTask(task, NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done"));
            resource.ActionText = "已安装";
            _launcher.SelectInstance(instance);
            RefreshInstances();
            ShowBanner($"「{instance.DisplayName}」已经可以启动了。");
        }
        catch (Exception ex)
        {
            EndTask(task, ex);
            resource.ActionText = "重试";
            resource.IsActionEnabled = true;
            if (task.TaskState != "paused") ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.installVersionFailed"), versionId, ex.Message));
        }
    }

    private async Task InstallModrinthAsync(ResourceModel resource)
    {
        if (CurrentInstance is null)
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.pickInstanceFirst"));
            return;
        }

        var task = BeginTask($"下载 {resource.Name}");
        task.RetryPayloadJson = SerializeRetrySpec(new DownloadRetrySpec
        {
            Kind = "quick_modrinth",
            ProjectId = resource.ProjectId,
            Title = resource.Name,
            Category = resource.Category,
        });
        task.Retry = ct => RunModrinthInstallAsync(resource, task, ct);
        await RunModrinthInstallAsync(resource, task, task.Cts!.Token);
    }

    private async Task RunModrinthInstallAsync(ResourceModel resource, DownloadTaskModel task, CancellationToken ct)
    {
        if (resource.ProjectId is not { } projectId) return;

        if (CurrentInstance is not { } instance)
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.pickInstanceFirst"));
            return;
        }

        resource.IsActionEnabled = false;
        resource.ActionText = "下载中";

        try
        {
            var source = await ResolveSourceWithHintAsync(ct);
            var loader = resource.Category == "mod" ? LoaderFacet(instance.Source.Loader) : null;
            var version = await _modrinth.FindVersionAsync(projectId, instance.Source.VersionId, loader, ct);

            if (version is null)
            {
                throw new InvalidOperationException($"没有适配 {instance.Source.VersionId} 的文件");
            }

            var gameDirectory = _launcher.Instances.GameDirectoryFor(instance.Source);
            await _modrinthInstaller.InstallAsync(version, gameDirectory, resource.Category, source,
                new CallbackProgress<DownloadProgress>(p => AppDispatcher.Current.Post(() =>
                {
                    if (task.IsFinished) return;
                    task.Status = "下载中";
                    task.Progress = Math.Clamp(p.Percent * 100, 0, 100);
                    task.PercentText = $"{(int)task.Progress}%";
                    task.SpeedText = FormatSpeed(p.BytesPerSecond);
                    task.EtaText = FormatEta(p.EstimatedSecondsRemaining);
                    task.Detail = p.CurrentItem ?? "";
                    task.RecordStep("下载中", p.CurrentItem, p.Percent);
                })), ct);

            if (resource.Category == "shader")
                RecordShaderPackMeta(Path.GetFileName(version.SafeFileName), resource.IconUrl, projectId);

            FinishTask(task, NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done"));
            resource.ActionText = "已安装";
            ShowBanner($"「{resource.Name}」已放进 {instance.Name} 的{CategoryName(resource.Category)}。");

            if (resource.Category == "mod" && instance.Source.Loader == "原版")
            {
                ShowBanner("这个实例没有安装 Mod 加载器，Mod 不会生效。");
            }
        }
        catch (Exception ex)
        {
            EndTask(task, ex);
            resource.ActionText = "重试";
            resource.IsActionEnabled = true;
            if (task.TaskState != "paused")
            {
                AppendInstallLog($"下载资源 {resource.Name}", ex);
                ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.downloadFailed"), ex.Message));
            }
        }
    }

    private static string ResDisplayName(string category) => category switch
    {
        "mod" => "模组",
        "pack" => "整合包",
        "rp" => "资源包",
        "shader" => "光影",
        "datapack" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.tab.datapack"),
        _ => "资源",
    };

    private static string CategoryName(string category) => category switch
    {
        "mod" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.category.modsFolder"),
        "rp" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.category.rpFolder"),
        "shader" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.category.shaderFolder"),
        "datapack" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.category.datapackFolder"),
        _ => NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.category.gameDir"),
    };

    // ==========================================================
    // Settings
    // ==========================================================

    [ObservableProperty]
    private string _currentSettingsTab = "常规";

    [ObservableProperty]
    private int _maxMemoryGb = 6;

    [ObservableProperty]
    private bool _versionIsolation = true;

    [ObservableProperty]
    private bool _hideOnLaunch;

    /// <summary>"ask" | "tray" | "exit" — see <c>LauncherSettings.CloseWindowBehavior</c>.</summary>
    [ObservableProperty]
    private string _closeWindowBehavior = "ask";

    [ObservableProperty]
    private string _versionListSource = "镜像源";

    [ObservableProperty]
    private string _downloadSource = "镜像源";

    [ObservableProperty]
    private int _downloadThreads = 16;

    [ObservableProperty]
    private bool _isDark = true;

    /// <summary>
    /// 性能模式：不透明窗 + GPU 合成，代价是外框圆角/投影改为近似。主窗口只在启动时读它，
    /// 所以改了要重启；这里只负责落盘和询问。
    /// </summary>
    [ObservableProperty]
    private bool _performanceMode;

    /// <summary>本轮启动时实际读到的值。改回它就不必再问重启。</summary>
    private bool _performanceModeInEffect;

    /// <summary>
    /// 界面动画的开法。见 <see cref="MotionPreference"/>。
    ///
    /// <para>存的是枚举，落到 settings.json 时转成字符串（见
    /// <c>LauncherSettings.MotionPreference</c>）。</para>
    /// </summary>
    [ObservableProperty]
    private MotionPreference _motionPreference = MotionPreference.System;

    /// <summary>设置页那行"游戏目录"：报的是实例页正在看的这一个，跟着那颗胶囊走。</summary>
    public string GameRoot => _launcher.ActiveFolder.Path;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProbeDownloadSourceButtonText))]
    private bool _isProbingDownloadSource;

    public string ProbeDownloadSourceButtonText => IsProbingDownloadSource
        ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("dl.source.probing")
        : NegiCraftLauncher.Core.Localization.Loc.Current.Get("dl.source.probe");

    public string VersionListSourceHint => VersionListSource == "官方源"
        ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("dl.versionSource.hint.official")
        : NegiCraftLauncher.Core.Localization.Loc.Current.Get("dl.versionSource.hint.mirror");

    public string SourceHint => DownloadSource == "官方源"
        ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("dl.source.hint.official")
        : NegiCraftLauncher.Core.Localization.Loc.Current.Get("dl.source.hint.mirror");

    private static string? BuildProbeSummary()
    {
        var results = AutoDownloadSource.Current.LastProbeResults;
        if (results.Count == 0) return null;
        return string.Join(" · ", results.Select(r =>
            r.LatencyMs is { } ms
                ? $"{r.Name} {ms} ms"
                : string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("dl.probe.unreachable"), r.Name)));
    }

    [RelayCommand]
    private async Task TestDownloadSourceAsync()
    {
        if (IsProbingDownloadSource) return;
        IsProbingDownloadSource = true;
        try
        {
            var best = await _launcher.ReprobeSourceAsync().ConfigureAwait(true);
            OnPropertyChanged(nameof(SourceHint));
            var summary = BuildProbeSummary() ?? best.DisplayName;
            var l = NegiCraftLauncher.Core.Localization.Loc.Current;
            ShowBanner(DownloadSource == "自动"
                ? string.Format(l.Get("dl.probe.doneAuto"), summary, best.DisplayName)
                : string.Format(l.Get("dl.probe.doneManual"), summary, best.DisplayName));
        }
        catch (Exception ex)
        {
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.speedTestFailed"), ex.Message));
        }
        finally
        {
            IsProbingDownloadSource = false;
        }
    }

    [RelayCommand]
    private void SelectSettingsTab(string tab) => CurrentSettingsTab = tab;

    partial void OnCurrentSettingsTabChanged(string value)
    {
        if (value == RegionTab)
        {
            CurrentSettingsTab = "常规";
            return;
        }

        if (value == "常规") RefreshImageCacheStats();
        if (value == "游戏") RefreshSystemMemory();
        if (value == "Java") RefreshJavaOptions(refresh: false);
        if (value == "日志") { LoadCrashHistory(); LoadLaunchLogs(); }
    }

    partial void OnMaxMemoryGbChanged(int value)
    {
        var maxGb = SystemMemoryMaxSliderGb;
        if (value > maxGb && !_applyingSettings)
        {
            MaxMemoryGb = maxGb;
            return;
        }
        OnPropertyChanged(nameof(GlobalMemoryGbSummary));
        NotifyMemoryVisuals();
        PersistSettings();
    }

    partial void OnVersionIsolationChanged(bool value) => PersistSettings();

    partial void OnHideOnLaunchChanged(bool value) => PersistSettings();

    partial void OnPerformanceModeChanged(bool value)
    {
        if (_applyingSettings)
        {
            _performanceModeInEffect = value;
            return;
        }

        PersistSettings();
        if (value == _performanceModeInEffect) return;

        _ = AskPerformanceModeRestartAsync();
    }

    private async Task AskPerformanceModeRestartAsync()
    {
        var answer = await ShowDialogAsync("性能模式",
            "性能模式要在重启启动器后生效。现在重启吗？",
            null, null, "立即重启", "稍后");

        if (answer is null) return;
        RestartApplicationRequested?.Invoke();
    }

    partial void OnCloseWindowBehaviorChanged(string value)
    {
        OnPropertyChanged(nameof(SelectedCloseBehaviorChoice));
        PersistSettings();
    }

    /// <summary>
    /// Raised when the window has to actually leave: the tray menu's exit item and the close
    /// prompt's "直接退出". Hiding is <see cref="HideWindowRequested"/>; this one is the real shutdown.
    /// </summary>
    public event Action? ExitApplicationRequested;

    /// <summary>
    /// 用户点了「立即重启」：视图负责拉起新进程，再走正常退出流程。
    /// </summary>
    public event Action? RestartApplicationRequested;

    [ObservableProperty]
    private bool _isClosePromptOpen;

    [ObservableProperty]
    private bool _closePromptRemember;

    /// <summary>
    /// Every way of leaving the window — the ✕ button, Alt+F4, the taskbar's close item — funnels
    /// through here so one policy covers all three.
    /// </summary>
    public void RequestClose()
    {
        switch (CloseWindowBehavior)
        {
            case "tray":
                HideWindowRequested?.Invoke();
                break;
            case "exit":
                ExitApplicationRequested?.Invoke();
                break;
            default:
                // 桌宠没在跑就不必问：这个询问窗存在的唯一理由是"直接退出会连同桌宠一起结束"
                // （弹窗文案原话），没有桌宠时那句话是空话 —— 直接退出即可。
                // 桌宠在跑才让用户在「收进托盘 / 直接退出」之间选。
                if (!IsPetActive)
                {
                    ExitApplicationRequested?.Invoke();
                    break;
                }
                ClosePromptRemember = false;
                IsClosePromptOpen = true;
                break;
        }
    }

    /// <summary>
    /// One command for both buttons of the prompt; the parameter says which one was pressed.
    /// Ticking 不再询问 promotes this choice into the setting, so the next close skips the dialog.
    /// </summary>
    [RelayCommand]
    private void AnswerClose(string action)
    {
        if (ClosePromptRemember) CloseWindowBehavior = action;

        IsClosePromptOpen = false;
        ClosePromptRemember = false;

        if (action == "tray") HideWindowRequested?.Invoke();
        else ExitApplicationRequested?.Invoke();
    }

    [RelayCommand]
    private void CancelClose()
    {
        IsClosePromptOpen = false;
        ClosePromptRemember = false;
    }

    [RelayCommand]
    private void SetCloseWindowBehavior(string code) => CloseWindowBehavior = code;

    partial void OnDownloadThreadsChanged(int value)
    {
        if (_applyingSettings) return;

        // Both downloaders cap connections by this count; rebuild so the next task picks it up.
        _launcher.Settings.DownloadThreads = value;
        _modrinthInstaller = new ModrinthInstaller(concurrency: value);
        PersistSettings();
    }

    partial void OnVersionListSourceChanged(string value)
    {
        OnPropertyChanged(nameof(VersionListSourceHint));
        OnPropertyChanged(nameof(SelectedVersionListSourceChoice));
        if (_applyingSettings) return;

        _launcher.Settings.VersionListSource = ParseSource(value);
        _launcher.Settings.UserSelectedSources = true;
        _launcher.SyncMirrorFlags();
        PersistSettings();
    }

    partial void OnDownloadSourceChanged(string value)
    {
        OnPropertyChanged(nameof(SourceHint));
        OnPropertyChanged(nameof(SelectedDownloadSourceChoice));
        if (_applyingSettings) return;

        _launcher.Settings.DownloadSource = ParseSource(value);
        _launcher.Settings.UserSelectedSources = true;
        _launcher.SyncMirrorFlags();
        _launcher.InvalidateSource();
        PersistSettings();
    }

    [RelayCommand]
    private void SetDownloadSource(string source) => DownloadSource = source;

    [RelayCommand]
    private void ToggleTheme()
    {
        IsDark = true;
        ApplyTheme();
        PersistSettings();
    }

    private void ApplyTheme() => ThemeChanged?.Invoke(IsDark);

    /// <summary>在"跟随系统 / 总是开 / 总是关"之间轮换。</summary>
    [RelayCommand]
    private void CycleMotionPreference()
    {
        MotionPreference = MotionPreference switch
        {
            MotionPreference.System => MotionPreference.AlwaysOn,
            MotionPreference.AlwaysOn => MotionPreference.AlwaysOff,
            _ => MotionPreference.System,
        };
    }

    /// <summary>直接定到某一档（设置页那颗按钮循环用不到时给外部用）。</summary>
    [RelayCommand]
    private void SetMotionPreference(MotionPreference preference) => MotionPreference = preference;

    partial void OnMotionPreferenceChanged(MotionPreference value)
    {
        OnPropertyChanged(nameof(MotionPreferenceLabel));
        OnPropertyChanged(nameof(SelectedMotionPreferenceChoice));
        MotionPreferenceChanged?.Invoke(value);
        PersistSettings();
    }

    /// <summary>设置页那颗按钮上显示的字（"跟随系统" / "总是开" / "总是关"）。</summary>
    public string MotionPreferenceLabel => MotionPreference.Label();

    [RelayCommand]
    private void OpenGameRoot() => OpenFolder(GameRoot);

    [RelayCommand]
    private void OpenGameFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        OpenFolder(path);
    }

    // ---- Java ----

    public ObservableCollection<JavaOptionModel> JavaOptions { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GlobalJavaSummary))]
    private string _javaLabel = "自动";

    [ObservableProperty]
    private bool _isJavaChooserOpen;

    [RelayCommand]
    private void ToggleJavaChooser() => IsJavaChooserOpen = !IsJavaChooserOpen;

    private readonly HashSet<int> _downloadingJavaMajors = new();

    private async Task<bool> DownloadJavaCoreAsync(
        int major, string? preferredComponent, bool showBannerOnSuccess, bool mirrorToLaunch)
    {
        if (!_downloadingJavaMajors.Add(major))
        {
            ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.javaDownloading"), major));
            return false;
        }

        if (mirrorToLaunch)
        {
            try
            {
                return await RunJavaDownloadAsync(null, major, preferredComponent, showBannerOnSuccess, mirrorToLaunch: true, CancellationToken.None);
            }
            finally
            {
                _downloadingJavaMajors.Remove(major);
            }
        }

        var task = BeginTask($"下载 Java {major}");
        task.RetryPayloadJson = SerializeRetrySpec(new DownloadRetrySpec
        {
            Kind = "java",
            JavaMajor = major,
            JavaComponent = preferredComponent,
        });
        task.Retry = ct => RunJavaDownloadAsync(task, major, preferredComponent, showBannerOnSuccess: true, mirrorToLaunch: false, ct);

        try
        {
            return await RunJavaDownloadAsync(task, major, preferredComponent, showBannerOnSuccess, mirrorToLaunch, task.Cts!.Token);
        }
        finally
        {
            _downloadingJavaMajors.Remove(major);
        }
    }

    private async Task<bool> RunJavaDownloadAsync(
        DownloadTaskModel? task, int major, string? preferredComponent, bool showBannerOnSuccess, bool mirrorToLaunch, CancellationToken ct)
    {
        try
        {
            var source = await ResolveSourceWithHintAsync(ct);
            var installer = new JavaRuntimeInstaller(NclHttp.Shared, _launcher.Settings.DownloadThreads);
            var progress = mirrorToLaunch || task is null ? TrackLaunchOnly() : Track(task);
            var runtime = await installer.InstallForMajorAsync(major, preferredComponent, source, progress, ct);

            if (task is not null)
                FinishTask(task, NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done"));
            StartJavaScan(refresh: true, updateGlobal: true, updateInst: true);
            if (showBannerOnSuccess)
            {
                ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.javaDownloaded"), runtime.MajorVersion));
            }
            return true;
        }
        catch (Exception ex)
        {
            if (task is not null) EndTask(task, ex);
            if (task?.TaskState != "paused")
            {
                AppendInstallLog($"下载 Java {major}", ex);
                ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.javaDownloadFailed"), major, ex.Message));
            }
            return false;
        }
    }

    private void RefreshJavaOptions(bool refresh = false)
    {
        if (refresh || !JavaRuntimeLocator.HasCache)
        {
            if (!JavaRuntimeLocator.HasCache)
            {
                ApplyGlobalJavaRuntimes(Array.Empty<JavaRuntime>());
                JavaCountText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("java.scanning");
            }
            StartJavaScan(refresh, updateGlobal: true, updateInst: false);
            return;
        }

        ApplyGlobalJavaRuntimes(JavaRuntimeLocator.FindAll(refresh: false, BuildJavaExtraRoots()));
    }

    private void ApplyGlobalJavaRuntimes(IReadOnlyList<JavaRuntime> runtimes)
    {
        _refreshingJavaOptions = true;
        try
        {
            var selected = _launcher.Settings.JavaPath;
            var customSet = new HashSet<string>(_launcher.Settings.CustomJavaPaths, StringComparer.OrdinalIgnoreCase);

            JavaOptions.Clear();
            DetectedJavaList.Clear();

            var autoOption = new JavaOptionModel
            {
                Label = NegiCraftLauncher.Core.Localization.Loc.Current.Get("java.auto.label"),
                Badge = NegiCraftLauncher.Core.Localization.Loc.Current.Get("java.auto.badge"),
                Path = null,
                IsCustom = false,
                IsSelected = selected is null,
            };
            JavaOptions.Add(autoOption);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var detectedCount = 0;

            foreach (var runtime in runtimes)
            {
                if (!seen.Add(runtime.ExecutablePath)) continue;
                detectedCount++;
                var model = new JavaOptionModel
                {
                    Label = runtime.Label,
                    Badge = $"Java {runtime.MajorVersion}",
                    Path = runtime.ExecutablePath,
                    IsCustom = customSet.Contains(runtime.ExecutablePath),
                    IsSelected = string.Equals(selected, runtime.ExecutablePath, StringComparison.OrdinalIgnoreCase),
                };
                JavaOptions.Add(model);
                DetectedJavaList.Add(model);
            }

            foreach (var customPath in _launcher.Settings.CustomJavaPaths)
            {
                if (seen.Contains(customPath)) continue;
                var probed = JavaRuntimeLocator.Probe(customPath, Path.GetFileName(Path.GetDirectoryName(customPath) ?? "Custom"));
                if (probed is null || !seen.Add(probed.ExecutablePath)) continue;
                detectedCount++;
                var model = new JavaOptionModel
                {
                    Label = probed.Label,
                    Badge = $"Java {probed.MajorVersion}",
                    Path = probed.ExecutablePath,
                    IsCustom = true,
                    IsSelected = string.Equals(selected, probed.ExecutablePath, StringComparison.OrdinalIgnoreCase),
                };
                JavaOptions.Add(model);
                DetectedJavaList.Add(model);
            }

            JavaCountText = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("java.count"), detectedCount);
            var active = JavaOptions.FirstOrDefault(o => o.IsSelected) ?? autoOption;
            SelectedJavaOption = active;
            JavaLabel = active.Label;
        }
        finally
        {
            _refreshingJavaOptions = false;
        }
    }

    [RelayCommand]
    private void SelectJava(JavaOptionModel option)
    {
        foreach (var o in JavaOptions) o.IsSelected = ReferenceEquals(o, option);

        _launcher.Settings.JavaPath = option.Path;
        JavaLabel = option.Label;
        IsJavaChooserOpen = false;
        PersistSettings();
    }

    [RelayCommand]
    private void SetJavaPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        var runtime = JavaRuntimeLocator.Probe(path, Path.GetFileName(Path.GetDirectoryName(path)!));
        if (runtime is null)
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.invalidJavaFile"));
            return;
        }

        if (!_launcher.Settings.CustomJavaPaths.Any(p =>
                string.Equals(p, runtime.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
        {
            _launcher.Settings.CustomJavaPaths.Add(runtime.ExecutablePath);
        }

        _launcher.Settings.JavaPath = runtime.ExecutablePath;
        RefreshJavaOptions();
        IsJavaChooserOpen = false;
        PersistSettings();
        ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.addedJava"), runtime.MajorVersion));
    }

    // ---- persistence ----

    private void ApplySettingsToUi(Core.Settings.LauncherSettings settings)
    {
        // ⚠️ 这里每一个 VM 属性赋值都会触发它自己的 PersistSettings。**必须全部落在
        // _applyingSettings 守卫内**，否则 PersistSettings 会拿"还没读回来的默认值"把
        // settings 里的真值覆盖掉。
        //
        // 曾经的排布是把 CustomBackgroundPath / BgBlur / BgBrightness 放在 finally 之后：
        // 一有自定义背景图，CustomBackgroundPath 的 setter 就先跑一次 PersistSettings，
        // 那一刻 BgBlur/BgBrightness 还是默认 0 ⇒ 把 settings 的亮度/模糊清零，
        // 紧接着的两行"读回"读到的自然也是 0。症状 = 调好的亮度/模糊每次启动被重置。
        _applyingSettings = true;
        try
        {
            RestoreBackgroundLibrary(settings);
            AutoMemory = settings.AutoMemory;
            MaxMemoryGb = Math.Clamp(settings.MaxMemoryMb / 1024, 1, 64);
            ProcessPriority = settings.ProcessPriority;
            GcStrategy = settings.GcStrategy;
            GlobalJvmArguments = settings.GlobalJvmArguments;
            GlobalGameArguments = settings.GlobalGameArguments;
            GlobalPreLaunchCommand = settings.GlobalPreLaunchCommand;
            VersionIsolation = settings.VersionIsolation;
            SmartDetectModAndShaderSupport = settings.SmartDetectModAndShaderSupport;
            HideOnLaunch = settings.HideOnLaunch;
            LogWindowUseWallpaper = settings.LogWindowUseWallpaper;
            AutoBackupWorldsOnLaunch = settings.AutoBackupWorldsOnLaunch;
            AutoBackupWorldsOnExit = settings.AutoBackupWorldsOnExit;
            AutoBackupMaxCount = settings.AutoBackupMaxCount;
            AutoBackupMaxSizeMb = settings.AutoBackupMaxSizeMb;
            CloseWindowBehavior = settings.CloseWindowBehavior;
            InstanceViewMode = settings.InstanceViewMode;
            DownloadThreads = settings.DownloadThreads;
            DownloadSpeedLimitMb = settings.DownloadSpeedLimitMb;
            ImageCacheMaxMb = settings.ImageCacheMaxMb;
            Language = settings.Language;
            NegiCraftLauncher.Core.Localization.Loc.Current.SetLanguage(Language);
            RefreshImageCacheStats();
            ProxyEnabled = settings.ProxyEnabled;
            ProxyUrl = settings.ProxyUrl;
            RefreshSystemMemory();
            _modrinthInstaller = new ModrinthInstaller(concurrency: settings.DownloadThreads);
            VersionListSource = settings.VersionListSource == SourceKind.Official ? "官方源" : "镜像源";
            DownloadSource = settings.DownloadSource == SourceKind.Official ? "官方源" : "镜像源";
            _launcher.SyncMirrorFlags();
            IsDark = true;
            PerformanceMode = settings.PerformanceMode;
            MotionPreference = MotionPreferenceExtensions.Parse(settings.MotionPreference);

            if (!string.IsNullOrEmpty(settings.CustomBackgroundPath) &&
                File.Exists(settings.CustomBackgroundPath))
            {
                CustomBackgroundPath = settings.CustomBackgroundPath;
            }

            // 视频排在图片后面读：两个 setter 的互斥是"后写的赢"，这样设置里万一两个都有，
            // 结果稳定地按视频算（见 LauncherSettings.VideoBackgroundPath）。
            if (!string.IsNullOrEmpty(settings.VideoBackgroundPath) &&
                File.Exists(settings.VideoBackgroundPath))
            {
                VideoBackgroundPath = settings.VideoBackgroundPath;
            }

            BgBlur = settings.BackgroundBlur;
            BgBrightness = settings.BackgroundBrightness;
            BgPanX = settings.BackgroundPanX;
            BgPanY = settings.BackgroundPanY;
            BgZoom = settings.BackgroundZoom;
            BgContrast = settings.BackgroundContrast;
            BgSaturation = settings.BackgroundSaturation;
            BgHue = settings.BackgroundHue;
            BgTuningLeft = settings.BackgroundTuningLeft;
            BgTuningX = settings.BackgroundTuningX;
            BgTuningY = settings.BackgroundTuningY;
            HomeSkinModelVisible = settings.HomeSkinModelVisible;
            ExperimentalMultiplayerEnabled = settings.ExperimentalMultiplayerEnabled;
            Multiplayer.CustomNodesText = settings.MultiplayerCustomNodes;
            HomeSkinModelX = settings.HomeSkinModelX;
            HomeSkinModelY = settings.HomeSkinModelY;
            // 老配置里"静音"是一个独立布尔（默认 false）。第一次读进来要照它的意思把音量压成 0，
            // 否则更新完第一次放背景视频就是满音量糊脸。存回去时两个字段自洽，之后就恒等了。
            var storedVolume = Math.Clamp(settings.VideoBackgroundVolume, 0, 100);
            if (storedVolume > 0) _lastAudibleVolume = storedVolume;
            VideoBackgroundVolume = settings.VideoBackgroundSound ? storedVolume : 0;
            VideoBackgroundPaused = false;
        }
        finally
        {
            _applyingSettings = false;
        }

        ApplyTheme();
        OnPropertyChanged(nameof(VersionListSourceHint));
        OnPropertyChanged(nameof(SourceHint));
        JavaLabel = settings.JavaPath is null ? "自动" : Path.GetFileName(settings.JavaPath);
    }

    private static SourceKind ParseSource(string label) => label switch
    {
        "官方" or "官方源" => SourceKind.Official,
        _ => SourceKind.Bmclapi,
    };

    /// <summary>
    /// 未手动选过源时：简体中文或检测到中国大陆 IP 直接优先镜像源；
    /// 否则并发测延迟，哪边低优先哪边（不可达时回退镜像源）。
    /// </summary>
    private async Task ApplySmartDefaultSourcesAsync()
    {
        if (_launcher.Settings.UserSelectedSources) return;

        var isZhCn = string.Equals(NegiCraftLauncher.Core.Localization.Loc.Current.CurrentCulture,
            NegiCraftLauncher.Core.Localization.Loc.ZhCn, StringComparison.OrdinalIgnoreCase);

        if (isZhCn || IsMainlandChina)
        {
            ApplyAutoSelectedSource(SourceKind.Bmclapi);
            return;
        }

        try
        {
            var best = await _launcher.ReprobeSourceAsync().ConfigureAwait(true);
            if (_launcher.Settings.UserSelectedSources) return;
            ApplyAutoSelectedSource(best is OfficialDownloadSource ? SourceKind.Official : SourceKind.Bmclapi);
        }
        catch
        {
            // 探测失败保持镜像源兜底，不影响启动。
        }
    }

    private void ApplyAutoSelectedSource(SourceKind kind)
    {
        var label = kind == SourceKind.Official ? "官方源" : "镜像源";
        var prev = _applyingSettings;
        _applyingSettings = true;
        try
        {
            VersionListSource = label;
            DownloadSource = label;
            _launcher.Settings.VersionListSource = kind;
            _launcher.Settings.DownloadSource = kind;
            _launcher.SyncMirrorFlags();
            _launcher.InvalidateSource();
        }
        finally
        {
            _applyingSettings = prev;
        }
        OnPropertyChanged(nameof(VersionListSourceHint));
        OnPropertyChanged(nameof(SourceHint));
    }

    private void PersistSettings()
    {
        if (_applyingSettings) return;

        var settings = _launcher.Settings;
        settings.AutoMemory = AutoMemory;
        settings.MaxMemoryMb = MaxMemoryGb * 1024;
        settings.ProcessPriority = ProcessPriority;
        settings.GcStrategy = GcStrategy;
        settings.GlobalJvmArguments = GlobalJvmArguments?.Trim() ?? "";
        settings.GlobalGameArguments = GlobalGameArguments?.Trim() ?? "";
        settings.GlobalPreLaunchCommand = GlobalPreLaunchCommand?.Trim() ?? "";
        settings.VersionIsolation = VersionIsolation;
        settings.VersionListSource = ParseSource(VersionListSource);
        settings.DownloadSource = ParseSource(DownloadSource);
        settings.SmartDetectModAndShaderSupport = SmartDetectModAndShaderSupport;
        settings.HideOnLaunch = HideOnLaunch;
        settings.LogWindowUseWallpaper = LogWindowUseWallpaper;
        settings.AutoBackupWorldsOnLaunch = AutoBackupWorldsOnLaunch;
        settings.AutoBackupWorldsOnExit = AutoBackupWorldsOnExit;
        settings.AutoBackupMaxCount = AutoBackupMaxCount;
        settings.AutoBackupMaxSizeMb = AutoBackupMaxSizeMb;
        settings.CloseWindowBehavior = CloseWindowBehavior;
        settings.InstanceViewMode = InstanceViewMode;
        settings.DownloadThreads = DownloadThreads;
        settings.DownloadSpeedLimitMb = DownloadSpeedLimitMb;
        settings.ImageCacheMaxMb = ImageCacheMaxMb;
        settings.Language = Language;
        settings.ProxyEnabled = ProxyEnabled;
        settings.ProxyUrl = ProxyUrl?.Trim() ?? "";
        settings.IsDark = IsDark;
        settings.PerformanceMode = PerformanceMode;
        settings.MotionPreference = MotionPreference.ToStorage();
        settings.CustomBackgroundPath = CustomBackgroundPath;
        settings.BackgroundLibrary = BackgroundLibrary.Select(item =>
            new NegiCraftLauncher.Core.Settings.BackgroundAsset { Path = item.Path, IsVideo = item.IsVideo }).ToList();
        settings.BackgroundVideoQuality = BackgroundVideoQuality;
        settings.VideoBackgroundPath = VideoBackgroundPath;
        settings.BackgroundBlur = BgBlur;
        settings.BackgroundBrightness = BgBrightness;
        settings.BackgroundPanX = BgPanX;
        settings.BackgroundPanY = BgPanY;
        settings.BackgroundZoom = BgZoom;
        settings.BackgroundContrast = BgContrast;
        settings.BackgroundSaturation = BgSaturation;
        settings.BackgroundHue = BgHue;
        settings.BackgroundTuningLeft = BgTuningLeft;
        settings.BackgroundTuningX = BgTuningX;
        settings.BackgroundTuningY = BgTuningY;
        settings.HomeSkinModelVisible = HomeSkinModelVisible;
        settings.ExperimentalMultiplayerEnabled = ExperimentalMultiplayerEnabled;
        settings.MultiplayerCustomNodes = Multiplayer.CustomNodesText?.Trim() ?? "";
        settings.HomeSkinModelX = HomeSkinModelX;
        settings.HomeSkinModelY = HomeSkinModelY;
        // 这个布尔现在只是"音量 > 0"的别名：留着写是为了让旧版本读到的还是对的意思，
        // 也是新配置第一次读入时那个"照它压一次音量"的迁移依据。
        settings.VideoBackgroundSound = VideoBackgroundSound;
        settings.VideoBackgroundVolume = VideoBackgroundVolume;
        settings.VideoBackgroundPaused = false;

        // Sliders fire on every tick; write once they settle.
        _saveDebounce?.Cancel();
        var debounce = new CancellationTokenSource();
        _saveDebounce = debounce;
        _ = SaveAfterDelayAsync(debounce.Token);
    }

    private async Task SaveAfterDelayAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(400, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _launcher.SaveSettings();
    }

    // ==========================================================
    // Dialog & banner
    // ==========================================================

    [ObservableProperty]
    private bool _isDialogOpen;

    [ObservableProperty]
    private string _dialogTitle = "";

    [ObservableProperty]
    private string _dialogMessage = "";

    [ObservableProperty]
    private string _dialogInput = "";

    [ObservableProperty]
    private string _dialogPlaceholder = "";

    [ObservableProperty]
    private string _dialogConfirmText = "确定";

    [ObservableProperty]
    private string _dialogCancelText = "取消";

    [ObservableProperty]
    private bool _dialogHasInput;

    [ObservableProperty]
    private bool _isDialogDanger;

    public bool HasDialogMessage => DialogMessage.Length > 0;

    partial void OnDialogMessageChanged(string value) => OnPropertyChanged(nameof(HasDialogMessage));

    /// <summary>
    /// Shows the in-window prompt. Returns the entered text, or "" for a confirm-only dialog, or
    /// null when the user cancelled.
    /// </summary>
    private Task<string?> ShowDialogAsync(string title, string message, string? placeholder,
        string? initial, string confirmText, string cancelText = "取消", bool isDanger = false)
    {
        _dialogTcs?.TrySetResult(null);

        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dialogTcs = tcs;

        DialogTitle = title;
        DialogMessage = message;
        DialogHasInput = placeholder is not null;
        DialogPlaceholder = placeholder ?? "";
        DialogInput = initial ?? "";
        DialogConfirmText = confirmText;
        DialogCancelText = cancelText;
        IsDialogDanger = isDanger;
        IsDialogOpen = true;

        return tcs.Task;
    }

    [RelayCommand]
    private void ConfirmDialog()
    {
        var tcs = _dialogTcs;
        _dialogTcs = null;
        IsDialogOpen = false;
        tcs?.TrySetResult(DialogHasInput ? DialogInput : "");
    }

    [RelayCommand]
    private void CancelDialog()
    {
        var tcs = _dialogTcs;
        _dialogTcs = null;
        IsDialogOpen = false;
        tcs?.TrySetResult(null);
    }

    [ObservableProperty]
    private string _bannerText = "";

    [ObservableProperty]
    private bool _isBannerOpen;

    public void ShowBanner(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        BannerText = text;
        IsBannerOpen = true;

        _bannerTimer?.Cancel();
        var timer = new CancellationTokenSource();
        _bannerTimer = timer;
        _ = DismissBannerAsync(timer.Token);
    }

    /// <summary>
    /// 视频后端出问题时由视图回调进来。<b>VM 里没有播放器</b>（<c>MediaPlayer</c> 是 WPF 类型，
    /// 本工程被 Avalonia 共用），所以"能不能播"只有视图知道。
    /// 这里顺手把视频清掉，让背景回落到生成图 —— 否则会留一块一直不动的空背景。
    /// </summary>
    public void ReportVideoBackgroundFailure(string message)
    {
        VideoBackgroundPath = null;
        ShowBanner(message);
    }

    private async Task DismissBannerAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(5000, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // 只关弹窗、不立即清空文案，避免关闭动画播放期间闪出空白横幅。
        IsBannerOpen = false;
    }

    [RelayCommand]
    private void DismissBanner()
    {
        _bannerTimer?.Cancel();
        IsBannerOpen = false;
    }
}
