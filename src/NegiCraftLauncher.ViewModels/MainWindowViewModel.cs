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
    private bool _modMetaDiskLoaded;

    private void EnsureModMetaDiskCacheLoaded()
    {
        lock (_modMetaCache)
        {
            if (_modMetaDiskLoaded) return;
            _modMetaDiskLoaded = true;
            foreach (var (path, entry) in NegiCraftLauncher.Core.Settings.ModMetaDiskCache.Load())
            {
                _modMetaCache[path] = entry;
            }
        }
    }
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
        SkinRepository.ConfigureHttpClient(NclHttp.Shared);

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

    /// <summary>实例分组筛选选项：「全部」+ 任意实例用过的自定义分组标签。</summary>
    public ObservableCollection<string> GroupChoices { get; } = new();

    [ObservableProperty]
    private string _selectedInstanceGroup = "";

    public bool HasGroupChoices => GroupChoices.Count > 1;

    private string AllGroupLabel => NegiCraftLauncher.Core.Localization.Loc.Current.Get("instances.group.all");

    partial void OnSelectedInstanceGroupChanged(string value) => ApplyInstanceFilter();

    [RelayCommand]
    private void SelectInstanceGroup(string? group)
    {
        SelectedInstanceGroup = string.IsNullOrWhiteSpace(group) ? AllGroupLabel : group;
    }

    [RelayCommand]
    private async Task EditInstanceGroupAsync(InstanceModel? instance)
    {
        if (instance is null) return;
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        var result = await ShowDialogAsync(
            l.Get("instances.group.dialogTitle"),
            string.Format(l.Get("instances.group.dialogMsg"), instance.Name),
            l.Get("instances.group.placeholder"),
            instance.GroupTag,
            l.Get("common.save"));
        if (result is null) return;
        if (!_launcher.Instances.SetGroupTag(instance.Source.Id, result)) return;
        instance.GroupTag = string.IsNullOrWhiteSpace(result) ? "" : result.Trim();
        RebuildGroupChoices();
        ApplyInstanceFilter();
    }

    private void RebuildGroupChoices()
    {
        var all = AllGroupLabel;
        var tags = Instances
            .Select(m => m.GroupTag?.Trim())
            .Where(t => !string.IsNullOrEmpty(t))
            .Select(t => t!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        GroupChoices.Clear();
        GroupChoices.Add(all);
        foreach (var tag in tags) GroupChoices.Add(tag);

        if (string.IsNullOrEmpty(SelectedInstanceGroup) ||
            !GroupChoices.Any(g => string.Equals(g, SelectedInstanceGroup, StringComparison.OrdinalIgnoreCase)))
        {
            SelectedInstanceGroup = all;
        }
        OnPropertyChanged(nameof(HasGroupChoices));
    }

    [RelayCommand]
    private void RefreshCurrentPage()
    {
        switch (CurrentPage)
        {
            case "instances":
                RefreshInstances();
                break;
            case "instance_manage":
                if (ConfigTab == "模组") RefreshEditingMods();
                else if (ConfigTab == "资源包") RefreshEditingResourcePacks();
                else if (ConfigTab == "光影") RefreshEditingShaderPacks();
                else if (ConfigTab == "世界") RefreshEditingWorlds();
                else if (ConfigTab == "截图") RefreshEditingScreenshots();
                else if (ConfigTab == "服务器") RefreshEditingServers();
                break;
            case "download":
                SearchResources();
                break;
        }
    }

    /// <summary>有没有条件在筛（决定空状态说哪句话）。</summary>
    public bool HasInstanceFilter =>
        InstanceSearch.Trim().Length > 0 ||
        InstanceLoader != LoaderOptionModel.AllName ||
        InstanceVersion != VersionOptionModel.AllName ||
        (!string.IsNullOrEmpty(SelectedInstanceGroup) && SelectedInstanceGroup != AllGroupLabel);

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
        SelectedInstanceGroup = AllGroupLabel;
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
        IsDownloadTargetPopOpen = false;
        IsDownloadTargetWorldPopOpen = false;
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
        IsDownloadTargetPopOpen = false;
        IsDownloadTargetWorldPopOpen = false;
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
        IsDownloadTargetPopOpen = false;
        IsDownloadTargetWorldPopOpen = false;
        IsAccPopOpen = false;
        IsInstPopOpen = false;
        IsDlPopOpen = false;
    }

    /// <summary>Drives the transparent overlay that closes a popover when the user clicks elsewhere.</summary>
    public bool HasOpenPopover =>
        IsAccPopOpen || IsInstPopOpen || IsDlPopOpen || IsLoaderPopOpen || IsVersionPopOpen || IsInstSortPopOpen || IsFolderPopOpen || IsGameSortPopOpen || IsResSortPopOpen || IsResFilterPopOpen || IsDownloadTargetPopOpen || IsDownloadTargetWorldPopOpen;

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
        UpdateOtherRunningInstances();
        UpdateLaunchButtonState();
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
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task LaunchInstanceAsync(InstanceModel instance)
    {
        // 先判断再动状态：正在准备启动或该实例已在运行中时直接提示返回。
        if (IsLaunching)
        {
            ShowBanner("正在准备启动另一个实例，请稍候。");
            return;
        }
        if (instance.IsRunning)
        {
            ShowBanner($"「{instance.Name}」已经在运行中。");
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
        IsDownloadTargetPopOpen = false;
        IsDownloadTargetWorldPopOpen = false;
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
        IsDownloadTargetPopOpen = false;
        IsDownloadTargetWorldPopOpen = false;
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
        IsDownloadTargetPopOpen = false;
        IsDownloadTargetWorldPopOpen = false;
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
        IsDownloadTargetPopOpen = false;
        IsDownloadTargetWorldPopOpen = false;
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
        IsDownloadTargetPopOpen = false;
        IsDownloadTargetWorldPopOpen = false;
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
    [RelayCommand(AllowConcurrentExecutions = true)]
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

    public sealed record ModDependencyTag(string Id, string Label, bool IsInstalled, string ProjectId);

    public ObservableCollection<ModDependencyTag> SelectedModDepends { get; } = new();

    public ObservableCollection<ModDependencyTag> SelectedModDependents { get; } = new();

    public bool HasSelectedModDepends => SelectedModDepends.Count > 0;

    public bool HasSelectedModDependents => SelectedModDependents.Count > 0;

    private static readonly HashSet<string> BuiltinModDepIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "minecraft", "java", "forge", "neoforge", "fabricloader", "quilt_loader", "fmlonly", "mixinextras",
    };

    [RelayCommand]
    private void OpenModDetail(ModItemModel item)
    {
        SelectedModDetail = item;
        var byId = new Dictionary<string, ModItemModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in EditingMods)
        {
            if (!string.IsNullOrWhiteSpace(m.ModId) && !byId.ContainsKey(m.ModId))
                byId[m.ModId] = m;
        }

        SelectedModDepends.Clear();
        var depSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var depId in item.Depends)
        {
            if (string.IsNullOrWhiteSpace(depId) || BuiltinModDepIds.Contains(depId)) continue;
            if (!depSeen.Add(depId)) continue;
            if (byId.TryGetValue(depId, out var found))
                SelectedModDepends.Add(new ModDependencyTag(depId, found.DisplayName, true, found.UpdateProjectId));
            else
                SelectedModDepends.Add(new ModDependencyTag(depId, depId, false, ""));
        }

        SelectedModDependents.Clear();
        if (!string.IsNullOrWhiteSpace(item.ModId))
        {
            foreach (var other in EditingMods)
            {
                if (ReferenceEquals(other, item)) continue;
                if (other.Depends.Any(d => string.Equals(d, item.ModId, StringComparison.OrdinalIgnoreCase)))
                    SelectedModDependents.Add(new ModDependencyTag(other.ModId, other.DisplayName, true, other.UpdateProjectId));
            }
        }

        OnPropertyChanged(nameof(HasSelectedModDepends));
        OnPropertyChanged(nameof(HasSelectedModDependents));
        IsModDetailOpen = true;
    }

    [RelayCommand]
    private async Task OpenModDependencyDetailAsync(ModDependencyTag? tag)
    {
        if (tag is null) return;
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        try
        {
            if (!string.IsNullOrWhiteSpace(tag.ProjectId))
            {
                var detail = await _modrinth.GetProjectAsync(tag.ProjectId);
                if (detail is not null)
                {
                    OpenResItemCommand.Execute(new ResourceModel
                    {
                        ProjectId = detail.Id,
                        Name = detail.Title,
                        Author = "",
                        Desc = detail.Description,
                        IconUrl = detail.IconUrl ?? "",
                        Category = "mod",
                        Source = "Modrinth",
                    });
                    return;
                }
            }

            var queries = new[] { tag.Id, tag.Label }
                .Where(q => !string.IsNullOrWhiteSpace(q))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var cf = new NegiCraftLauncher.Core.CurseForge.CurseForgeClient();
            var useCf = cf.HasApiKey;
            var modClassId = NegiCraftLauncher.Core.CurseForge.CurseForgeClient.ClassIdForCategory("mod");

            foreach (var q in queries)
            {
                var mrTask = _modrinth.SearchAsync("mod", query: q, limit: 6, sort: "relevance");
                var cfTask = useCf
                    ? cf.SearchAsync(modClassId, q, limit: 6, sort: "relevance")
                    : null;

                var mrHits = (await mrTask).Hits;
                var cfHits = cfTask is not null ? (await cfTask).Projects : Array.Empty<NegiCraftLauncher.Core.CurseForge.CurseForgeProject>();

                bool IsExact(string title, string id) =>
                    string.Equals(title, tag.Label, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(title, tag.Id, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(id, tag.Id, StringComparison.OrdinalIgnoreCase);

                var mrExact = mrHits.FirstOrDefault(p => IsExact(p.Title, p.Id));
                if (mrExact is not null)
                {
                    OpenResItemCommand.Execute(new ResourceModel
                    {
                        ProjectId = mrExact.Id,
                        Name = mrExact.Title,
                        Author = mrExact.Author,
                        Desc = mrExact.Description,
                        IconUrl = mrExact.IconUrl ?? "",
                        Category = "mod",
                        Source = "Modrinth",
                    });
                    return;
                }

                var cfExact = cfHits.FirstOrDefault(p => IsExact(p.Name, p.Id.ToString()));
                if (cfExact is not null)
                {
                    OpenResItemCommand.Execute(new ResourceModel
                    {
                        ProjectId = $"cf:{cfExact.Id}",
                        Name = cfExact.Name,
                        Author = cfExact.Author,
                        Desc = cfExact.Summary,
                        IconUrl = cfExact.IconUrl ?? "",
                        Category = "mod",
                        Source = "CurseForge",
                    });
                    return;
                }

                if (mrHits.Count > 0)
                {
                    var hit = mrHits[0];
                    OpenResItemCommand.Execute(new ResourceModel
                    {
                        ProjectId = hit.Id,
                        Name = hit.Title,
                        Author = hit.Author,
                        Desc = hit.Description,
                        IconUrl = hit.IconUrl ?? "",
                        Category = "mod",
                        Source = "Modrinth",
                    });
                    return;
                }

                if (cfHits.Count > 0)
                {
                    var hit = cfHits[0];
                    OpenResItemCommand.Execute(new ResourceModel
                    {
                        ProjectId = $"cf:{hit.Id}",
                        Name = hit.Name,
                        Author = hit.Author,
                        Desc = hit.Summary,
                        IconUrl = hit.IconUrl ?? "",
                        Category = "mod",
                        Source = "CurseForge",
                    });
                    return;
                }
            }

            ShowBanner(string.Format(l.Get("modDetail.depNotFound"), tag.Label));
        }
        catch
        {
            ShowBanner(string.Format(l.Get("modDetail.depNotFound"), tag.Label));
        }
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
            if (ReferenceEquals(SelectedWorldDetail, item))
            {
                IsWorldDetailOpen = false;
                SelectedWorldDetail = null;
            }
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

                    EnsureModMetaDiskCacheLoaded();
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
                        FileSizeBytes = fi.Length,
                        ModifiedTimeUtc = fi.LastWriteTimeUtc,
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

            EnsureModMetaDiskCacheLoaded();
            var diskUpdates = new List<KeyValuePair<string, (string Stamp, ModMeta? Meta)>>();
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
                    lock (_modMetaCache)
                    {
                        if (_modMetaCache.Count >= 3000) _modMetaCache.Clear();
                        _modMetaCache[entry.Model.FilePath] = (entry.Stamp, meta);
                    }
                    diskUpdates.Add(new KeyValuePair<string, (string, ModMeta?)>(entry.Model.FilePath, (entry.Stamp, meta)));
                }
                if (entry.NeedIcon)
                {
                    lock (_itemIconCache)
                    {
                        if (_itemIconCache.Count >= 600) _itemIconCache.Clear();
                        _itemIconCache[entry.Model.FilePath] = (entry.Stamp, icon);
                    }
                }

                batch.Add((entry.Model, meta, entry.NeedMeta, icon, entry.NeedIcon && icon is not null, entry.CleanBase));
                if (batch.Count >= 16)
                {
                    FlushModMetaBatch(batch, ct);
                    batch = new List<(ModItemModel, ModMeta?, bool, PixelBuffer?, bool, string)>(16);
                }
            }

            if (batch.Count > 0) FlushModMetaBatch(batch, ct);
            if (diskUpdates.Count > 0)
            {
                NegiCraftLauncher.Core.Settings.ModMetaDiskCache.MergeAndSave(diskUpdates);
            }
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
                    item.Model.Depends = item.Meta?.Depends ?? Array.Empty<string>();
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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModSortLabel))]
    private string _modSortMode = "name";

    public string ModSortLabel => ModSortMode switch
    {
        "size" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.sortSize"),
        "modified" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.sortTime"),
        _ => NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.sortName"),
    };

    partial void OnModSortModeChanged(string value) => ApplyModFilter();

    [RelayCommand]
    private void CycleModSort()
    {
        ModSortMode = ModSortMode switch
        {
            "name" => "size",
            "size" => "modified",
            _ => "name",
        };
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

        matches = ModSortMode switch
        {
            "size" => matches.OrderByDescending(m => m.FileSizeBytes).ThenBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            "modified" => matches.OrderByDescending(m => m.ModifiedTimeUtc).ThenBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            _ => matches.OrderBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase),
        };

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
                        if (meta.DifficultyLocked.HasValue)
                        {
                            item.DifficultyLocked = meta.DifficultyLocked.Value;
                        }
                        if (!string.IsNullOrWhiteSpace(meta.SpawnText))
                        {
                            item.SpawnText = meta.SpawnText;
                        }
                        if (meta.AllowCommands.HasValue)
                        {
                            item.AllowCommands = meta.AllowCommands.Value;
                        }
                        if (!string.IsNullOrWhiteSpace(meta.GeneratorType))
                        {
                            item.GeneratorType = meta.GeneratorType;
                        }
                        if (meta.TimeTicks.HasValue)
                        {
                            item.TimeTicks = meta.TimeTicks.Value;
                        }
                        if (meta.EnabledDatapacksCount.HasValue)
                        {
                            item.EnabledDatapacksCount = meta.EnabledDatapacksCount.Value;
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
            if (_itemIconCache.Count >= 600) _itemIconCache.Clear();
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
            Instances.Add(new InstanceModel(instance)
            {
                IconBitmap = IconFor(instance),
                GroupTag = instance.GroupTag ?? "",
            });
        }

        CurrentInstance = Instances.FirstOrDefault(i => i.Id == currentId) ?? Instances.FirstOrDefault();
        SyncRunningInstanceFlags();
        RebuildGroupChoices();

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

        SyncRunningInstanceFlags();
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

        var allGroup = AllGroupLabel;
        var hits = Instances.Where(m =>
            (InstanceLoader == LoaderOptionModel.AllName || m.LoaderKind == InstanceLoader) &&
            (InstanceVersion == VersionOptionModel.AllName || m.VersionId == InstanceVersion) &&
            (string.IsNullOrEmpty(SelectedInstanceGroup) || SelectedInstanceGroup == allGroup ||
             string.Equals(m.GroupTag, SelectedInstanceGroup, StringComparison.OrdinalIgnoreCase)) &&
            (query.Length == 0 ||
             m.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             m.MetaText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             m.GroupTag.Contains(query, StringComparison.OrdinalIgnoreCase)));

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

    private readonly HashSet<string> _runningInstanceIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _runningLaunchOrder = [];
    private CancellationTokenSource? _launchCts;

    private void MarkInstanceRunning(string instanceId)
    {
        _runningInstanceIds.Add(instanceId);
        if (!_runningLaunchOrder.Any(id => string.Equals(id, instanceId, StringComparison.OrdinalIgnoreCase)))
        {
            _runningLaunchOrder.Add(instanceId);
        }
    }

    private InstanceModel? MarkInstanceStoppedAndGetNext(string instanceId)
    {
        var wasCurrent = CurrentInstance is not null &&
                         string.Equals(CurrentInstance.Source.Id, instanceId, StringComparison.OrdinalIgnoreCase);
        InstanceModel? next = null;

        if (wasCurrent && _runningLaunchOrder.Count > 1)
        {
            var idx = _runningLaunchOrder.FindIndex(id => string.Equals(id, instanceId, StringComparison.OrdinalIgnoreCase));
            var count = _runningLaunchOrder.Count;
            for (var offset = 1; offset < count; offset++)
            {
                var candidateId = idx >= 0
                    ? _runningLaunchOrder[(idx + offset) % count]
                    : _runningLaunchOrder[offset - 1];
                if (string.Equals(candidateId, instanceId, StringComparison.OrdinalIgnoreCase)) continue;
                if (!_runningInstanceIds.Contains(candidateId)) continue;
                var match = Instances.FirstOrDefault(i => string.Equals(i.Source.Id, candidateId, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                {
                    next = match;
                    break;
                }
            }
        }

        _runningInstanceIds.Remove(instanceId);
        _runningLaunchOrder.RemoveAll(id => string.Equals(id, instanceId, StringComparison.OrdinalIgnoreCase));
        return next;
    }

    private void ApplyStoppedNextSelection(InstanceModel? next)
    {
        if (next is null) return;
        CurrentInstance = next;
        _launcher.SelectInstance(next.Source);
    }
    private int _activeLaunchCount;
    private int _waitingWindowCount;

    public bool ShowLaunchStopBtn => IsLaunching || CurrentInstance is { IsRunning: true };

    [RelayCommand]
    private void CancelLaunch()
    {
        try
        {
            _launchCts?.Cancel();
        }
        catch { }
    }

    public ObservableCollection<InstanceModel> OtherRunningInstances { get; } = new();

    public bool HasOtherRunningInstances => OtherRunningInstances.Count > 0;

    private void SyncRunningInstanceFlags()
    {
        foreach (var inst in Instances)
        {
            inst.IsRunning = _runningInstanceIds.Contains(inst.Source.Id);
        }
        UpdateOtherRunningInstances();
        UpdateLaunchButtonState();
    }

    private void UpdateOtherRunningInstances()
    {
        var currentId = CurrentInstance?.Source.Id;
        OtherRunningInstances.Clear();
        foreach (var inst in Instances)
        {
            if (inst.IsRunning &&
                (string.IsNullOrEmpty(currentId) || !string.Equals(inst.Source.Id, currentId, StringComparison.OrdinalIgnoreCase)))
            {
                OtherRunningInstances.Add(inst);
            }
        }
        OnPropertyChanged(nameof(HasOtherRunningInstances));
    }

    private void UpdateLaunchButtonState()
    {
        OnPropertyChanged(nameof(CanLaunch));
        OnPropertyChanged(nameof(CanQuickLaunch));
        OnPropertyChanged(nameof(ShowLaunchStopBtn));
        if (!IsLaunching)
        {
            var currentRunning = CurrentInstance is { IsRunning: true };
            LaunchBtnText = NegiCraftLauncher.Core.Localization.Loc.Current.Get(currentRunning ? "home.launch.running" : "home.launch");
        }
    }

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

    public bool CanLaunch => !IsLaunching && CurrentInstance is { IsRunning: false };

    /// <summary>卡片 / 列表 / 管理页头上的启动入口：允许不同实例同时启动，仅在启动准备期禁用。</summary>
    public bool CanQuickLaunch => !IsLaunching;

    partial void OnIsLaunchingChanged(bool value) => UpdateLaunchButtonState();

    partial void OnIsGameRunningChanged(bool value) => UpdateLaunchButtonState();

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task LaunchGameAsync() => LaunchGameCoreAsync(allowAutoJavaDownload: true);

    private async Task LaunchGameCoreAsync(bool allowAutoJavaDownload)
    {
        if (IsLaunching) return;

        if (CurrentInstance is not { } instance)
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.noInstanceLaunch"));
            return;
        }

        if (instance.IsRunning)
        {
            ShowBanner($"「{instance.Name}」已经在运行中。");
            return;
        }

#if DEBUG
        if (IsDebugFakeLaunchMode)
        {
            using var fakeCts = new CancellationTokenSource();
            _launchCts = fakeCts;
            try
            {
                await RunFakeLaunchAsync(instance, fakeCts.Token);
            }
            finally
            {
                if (ReferenceEquals(_launchCts, fakeCts)) _launchCts = null;
            }
            return;
        }
#endif

        if (CurrentAccount is not { } account)
        {
            ShowBanner(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.noAccountLaunch"));
            IsAccPopOpen = true;
            IsInstPopOpen = false;
            return;
        }

        _activeLaunchCount++;
        IsLaunching = true;
        IsWaitingForWindow = false;
        CurrentPage = "home";
        LaunchProgress = 0;
        LaunchPctText = "0%";
        LaunchStepText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("home.launch.preparing");
        LaunchBtnText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("home.launch.launching");

        var hidden = false;
        var startedThisCall = false;
        var launchGateReleased = false;
        MissingJavaException? missingJava = null;

        void ReleaseLaunchGate()
        {
            if (launchGateReleased) return;
            launchGateReleased = true;
            if (_activeLaunchCount > 0) _activeLaunchCount--;
            IsWaitingForWindow = _waitingWindowCount > 0;
            IsLaunching = _activeLaunchCount > 0;
        }

        using var launchCts = new CancellationTokenSource();
        _launchCts = launchCts;
        try
        {
            // 趁还在 UI 线程先把主屏大小问好：LaunchAsync 过了第一个 await 就在线程池上跑，那边问不了屏幕。
            _launcher.PrimaryScreen = PrimaryScreenProvider?.Invoke();

            var session = await _launcher.LaunchAsync(instance.Source, account.Source, TrackLaunchOnly(), ct: launchCts.Token, quickPlayServer: _pendingQuickPlayServer);
            startedThisCall = true;
            MarkInstanceRunning(instance.Source.Id);
            IsGameRunning = true;
            // 进程拉起后立即释放启动门控，避免等待 499 模组窗口期间把实例页其他卡片全部压灰。
            ReleaseLaunchGate();
            SyncRunningInstanceFlags();

            AttachGameSession(session, instance.Source);
            if (_launcher.Accounts.Current is { } refreshedAccount &&
                !ReferenceEquals(refreshedAccount, account.Source))
            {
                RefreshAccounts();
            }

            _waitingWindowCount++;
            IsWaitingForWindow = true;
            LaunchStepText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("home.launch.waitingWindow");
            LaunchProgress = 100;
            LaunchPctText = "";

            var windowAppeared = await session.WaitForWindowAsync(TimeSpan.FromMinutes(5));
            if (_waitingWindowCount > 0) _waitingWindowCount--;
            IsWaitingForWindow = _waitingWindowCount > 0;

            if (!windowAppeared && session.HasExited)
            {
                var nextRunning = MarkInstanceStoppedAndGetNext(instance.Source.Id);
                SyncRunningInstanceFlags();
                ApplyStoppedNextSelection(nextRunning);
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

            if (HideOnLaunch)
            {
                hidden = true;
                HideWindowRequested?.Invoke();
            }

            var exitCode = await session.WaitForExitAsync();
            if (exitCode == 0)
            {
                if (AutoCloseLogWindowOnCleanExit && !_launcher.IsGameRunning)
                    RequestCloseGameLogWindow?.Invoke();
            }
            else
            {
                if (session.Diagnose() is { } exitDiagnosis)
                {
                    ShowBanner($"游戏异常退出（{exitCode}）：{exitDiagnosis}");
                }
                PresentCrashDialog(session, instance.Source, exitCode);
            }
        }
        catch (OperationCanceledException)
        {
            ShowBanner("已取消启动");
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
            if (ReferenceEquals(_launchCts, launchCts)) _launchCts = null;
            ReleaseLaunchGate();
            InstanceModel? nextRunning = null;
            if (startedThisCall && !_launcher.IsInstanceRunning(instance.Source.Id))
            {
#if DEBUG
                if (!_debugFakeRunningIds.Contains(instance.Source.Id))
#endif
                nextRunning = MarkInstanceStoppedAndGetNext(instance.Source.Id);
            }
#if DEBUG
            foreach (var fakeId in _debugFakeRunningIds)
            {
                MarkInstanceRunning(fakeId);
            }
#endif
            IsGameRunning = _launcher.IsGameRunning || _runningInstanceIds.Count > 0;
            if (hidden && RestoreWindowOnExit && !_launcher.IsGameRunning) ShowWindowRequested?.Invoke();
            RefreshInstances();
            if (nextRunning is not null &&
                Instances.FirstOrDefault(i => string.Equals(i.Source.Id, nextRunning.Source.Id, StringComparison.OrdinalIgnoreCase)) is { } refreshedNext)
            {
                ApplyStoppedNextSelection(refreshedNext);
            }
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
                IsLaunching = _activeLaunchCount > 0;
                UpdateLaunchButtonState();
            }

            if (downloaded)
            {
                await LaunchGameCoreAsync(allowAutoJavaDownload: false);
            }
        }
    }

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

    [ObservableProperty]
    private bool _restoreWindowOnExit = true;

    [ObservableProperty]
    private bool _autoCloseLogWindowOnCleanExit;

    [ObservableProperty]
    private bool _pauseVideoWhileGameRunning = true;

    public event Action? RequestCloseGameLogWindow;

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
    partial void OnRestoreWindowOnExitChanged(bool value) => PersistSettings();
    partial void OnAutoCloseLogWindowOnCleanExitChanged(bool value) => PersistSettings();
    partial void OnPauseVideoWhileGameRunningChanged(bool value) => PersistSettings();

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
            RestoreWindowOnExit = settings.RestoreWindowOnExit;
            AutoCloseLogWindowOnCleanExit = settings.AutoCloseLogWindowOnCleanExit;
            PauseVideoWhileGameRunning = settings.PauseVideoWhileGameRunning;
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
        settings.RestoreWindowOnExit = RestoreWindowOnExit;
        settings.AutoCloseLogWindowOnCleanExit = AutoCloseLogWindowOnCleanExit;
        settings.PauseVideoWhileGameRunning = PauseVideoWhileGameRunning;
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
