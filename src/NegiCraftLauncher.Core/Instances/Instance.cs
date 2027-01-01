using System;
using System.Text.Json.Serialization;

namespace NegiCraftLauncher.Core.Instances;

/// <summary>
/// One playable installation, backed by a folder under <c>versions/</c>. The folder name is the
/// immutable id; everything else is launcher-side metadata that can be renamed freely.
/// </summary>
public sealed class Instance
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";

    /// <summary>The Minecraft version this instance was created from.</summary>
    public string VersionId { get; set; } = "";

    /// <summary>原版 / Fabric / Forge / NeoForge / OptiFine — display only for now.</summary>
    public string Loader { get; set; } = "原版";

    /// <summary>Per-instance overrides; null falls back to the global setting.</summary>
    public bool Isolated { get; set; } = true;

    /// <summary>
    ///     盘上拿来当图标的那个文件：实例目录下的 <c>icon.png</c> 优先，没有才是外部启动器
    ///     只读图标文件。<b>不落盘</b>，每次 <c>Load()</c> 按盘上的情况重算
    ///     （见 <c>InstanceManager.AttachIconPath</c>）。
    /// </summary>
    public string? IconPath { get; set; }

    /// <summary>
    ///     用户对外部只读图标点过「恢复默认」时，记下那个文件当时的指纹
    ///     （<c>InstanceManager.IconStamp</c>：长度 + 修改时间）。
    ///
    ///     <para>为什么要记：<c>icon.png</c> 恢复默认就是删掉，文件没了状态就干净了；
    ///     外部只读图标不是我们的文件，删不得，只能在自己这边
    ///     记一笔「这一份不要了」。之后外部文件被换图，指纹对不上，新图标自然重新出现。</para>
    /// </summary>
    public string? DismissedIcon { get; set; }

    /// <summary>
    ///     用户从预设里挑的那个图标，两种写法：
    ///     <list type="bullet">
    ///       <item>方块 —— <c>grass</c> / <c>stone</c> / <c>tnt</c> …，对应 <c>Raster/Assets/block_*.png</c> 的文件名；</item>
    ///       <item>加载器标志 —— <c>loader:fabric</c> / <c>loader:quilt</c> / <c>loader:neoforge</c>，
    ///             对应 <c>icon_*.png</c>。加前缀是因为标志名将来会被方块 key 占用（key 就是文件名）。</item>
    ///     </list>
    ///     <c>null</c> 表示没挑过，图标回落到加载器标志 / 按 id 散列的方块。
    ///
    ///     <para>存的是<b>键而不是图片</b>：图标本体在程序集里，写一份 <c>icon.png</c> 到实例目录
    ///     只是把同一张图复制一份（还多一次解码），换资源版本后还会留下孤儿旧图。</para>
    /// </summary>
    public string? IconPreset { get; set; }
    public string? JavaPath { get; set; }

    /// <summary>Java 选择模式：<c>null</c>/<c>"global"</c> 跟随全局、<c>"auto"</c> 自动选择、<c>"specific"</c> 使用指定 Java。</summary>
    public string? JavaMode { get; set; }

    public int? MaxMemoryMb { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? LastPlayed { get; set; }
    public int LaunchCount { get; set; }
    public long TotalPlaySeconds { get; set; }
    public bool Pinned { get; set; }

    /// <summary>用户自定义的轻量分组标签（如：整合包、生电、建筑、服务器、测试）。</summary>
    public string? GroupTag { get; set; }

    /// <summary>整合包来源元数据（由下载页安装时写入，用于在线检测与安全升级）。</summary>
    public string? ModpackSource { get; set; }
    public string? ModpackProjectId { get; set; }
    public string? ModpackVersionId { get; set; }
    public string? ModpackVersionName { get; set; }
    public List<string> ModpackManagedModFiles { get; set; } = new();

    /// <summary>
    ///     实例自己的一套 JVM 附加参数；空则跟随全局设置。
    /// </summary>
    public string? ExtraJvmArguments { get; set; }

    /// <summary>实例自己的一套游戏参数；空则跟随全局设置。</summary>
    public string? ExtraGameArguments { get; set; }

    /// <summary>实例 GC 策略：<c>null</c> 跟随全局、<c>"default"</c>/<c>"g1gc"</c>/<c>"zgc"</c>。</summary>
    public string? GcStrategy { get; set; }

    /// <summary>窗口大小模式：<c>null</c>/<c>"default"</c> 默认、<c>"fullscreen"</c> 全屏、<c>"maximized"</c> 最大化、<c>"custom"</c> 自定义尺寸。</summary>
    public string? WindowMode { get; set; }

    /// <summary>启动前执行的命令（非空时在启动 JVM 前运行，非零退出码会中止启动）。</summary>
    public string? PreLaunchCommand { get; set; }

    /// <summary>游戏退出后执行的命令（异步触发，失败不影响主流程）。</summary>
    public string? PostExitCommand { get; set; }

    /// <summary>附加环境变量，每行一条 <c>KEY=VALUE</c>（支持 <c>#</c> 注释行）。</summary>
    public string? EnvironmentVariables { get; set; }

    /// <summary>
    ///     要不要 <c>-Xms</c> 直接申请到最大堆。<b>默认 false</b> —— 预分配省的是运行时的 GC
    ///     碎片，代价是启动就占住那么多物理内存，这该由用户决定而不是顺手替他开。
    /// </summary>
    public bool PreallocateMemory { get; set; }

    /// <summary>启动前是否校验游戏核心与库/资源完整性。关闭后仅在缺失主元数据或主 jar 时补全。</summary>
    public bool VerifyIntegrity { get; set; } = true;

    /// <summary>
    ///     实例自己定的游戏窗口大小，启动时变成 <c>--width</c> / <c>--height</c>。
    ///     <c>null</c> ＝ 没设，按当前显示器分辨率的 2/3 取默认窗口大小（见 <c>GameWindowSize</c>）。
    /// </summary>
    public int? WindowWidth { get; set; }
    public int? WindowHeight { get; set; }

    /// <summary>
    ///     启动器有没有按系统语言给这个实例定过语言（见 <c>GameLauncher.SeedLanguage</c>）。
    ///
    ///     <para><c>options.txt</c> 里的 <c>lang:en_us</c> 有两种来历：游戏第一次启动时自己写的默认值，
    ///     和用户在游戏里选的英语 —— 文件上分不出来，只有这里知道启动器插没插过手。</para>
    /// </summary>
    public bool LanguageSeeded { get; set; }

    /// <summary>
    ///     mods/ 里现在有几个模组，只给卡片的「N 模组」标签用。
    ///     <b>每次扫描现算，不落盘</b> —— 用户会直接往 mods 里丢文件，存进元数据就是存一份会过期的谎。
    /// </summary>
    [JsonIgnore]
    public int ModCount { get; set; }

    public string MetaText => $"{VersionId} · {Loader}";
}
