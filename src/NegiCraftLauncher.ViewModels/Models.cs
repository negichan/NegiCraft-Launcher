using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NegiCraftLauncher.Core.Auth;
using NegiCraftLauncher.Core.Instances;
using NegiCraftLauncher.Core.Settings;
using NegiCraftLauncher.Raster;

namespace NegiCraftLauncher.ViewModels;

/// <summary>A card on the instances page and in the dock selector, backed by a real instance.</summary>
public sealed class InstanceGridRow
{
    public InstanceGridRow(IReadOnlyList<InstanceModel> items, bool isFooter = false)
    {
        Items = items;
        IsFooter = isFooter;
    }

    public IReadOnlyList<InstanceModel> Items { get; }
    public bool IsFooter { get; }
    public bool IsDataRow => !IsFooter;
}

public sealed class InstanceListEntry
{
    public InstanceListEntry(InstanceModel? instance, bool isFooter = false)
    {
        Instance = instance;
        IsFooter = isFooter;
    }

    public InstanceModel? Instance { get; }
    public bool IsFooter { get; }
    public bool IsDataRow => !IsFooter;
}

public partial class InstanceModel : ObservableObject
{
    public InstanceModel(Instance source) => Source = source;

    public Instance Source { get; }

    public string Id => Source.Id;

    public bool HasGroupTag => !string.IsNullOrWhiteSpace(GroupTag);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGroupTag))]
    private string _groupTag = "";

    public string Name => Source.DisplayName;

    public string MetaText => string.IsNullOrWhiteSpace(Source.Loader) || Source.Loader == "原版"
        ? $"{VersionId} · {NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.vanilla")}"
        : Source.MetaText;

    public string VersionId => Source.VersionId;

    /// <summary>加载器名（原版 / Fabric / Forge / NeoForge / Quilt / OptiFine …）。卡片的 tag 与筛选都吃它。</summary>
    public string Loader => Source.Loader;

    /// <summary>
    ///     tag 上写的是「Fabric 0.16.10」这样带版本的一整串，筛选下拉只按种类分组，
    ///     不然装了五个 Fabric 就是五个选项，撑爆工具条。
    /// </summary>
    public string LoaderKind => Loader.Split(' ')[0];

    /// <summary>加载器版本号部分（从首个空格后提取）；原版或无版本号时为空串。</summary>
    public string LoaderVersionText
    {
        get
        {
            var idx = Loader.IndexOf(' ');
            return idx >= 0 && idx + 1 < Loader.Length ? Loader[(idx + 1)..].Trim() : "";
        }
    }

    /// <summary>原版实例不展示加载器 tag，避免冗余提醒。</summary>
    public bool ShowLoaderTag => !string.Equals(LoaderKind, "原版", StringComparison.Ordinal) && LoaderKind.Length > 0;

    public bool HasLoaderVersion => ShowLoaderTag && LoaderVersionText.Length > 0;

    public string LoaderColorKey => LoaderKind.ToLowerInvariant();

    public bool IsForgeLoader => LoaderColorKey == "forge";
    public bool IsNeoForgeLoader => LoaderColorKey == "neoforge";
    public bool IsFabricLoader => LoaderColorKey == "fabric";
    public bool IsQuiltLoader => LoaderColorKey == "quilt";
    public bool IsOptiFineLoader => LoaderColorKey == "optifine";

    /// <summary>列表/卡片那颗「Mods xxx」tag；没装模组就不摆，空 tag 是噪声。</summary>
    public bool HasMods => Source.ModCount > 0;

    public string ModCountText => $"Mods {Source.ModCount}";

    public bool Isolated => Source.Isolated;

    public bool IsPinned => Source.Pinned;

    public string PinActionText => NegiCraftLauncher.Core.Localization.Loc.Current.Get(IsPinned ? "inst.unpin" : "inst.pin");

    /// <summary>导出时保存框默认的文件名；名字里 Windows 不认的字符会被剔掉。</summary>
    public string ExportFileName
    {
        get
        {
            var name = InstanceManager.SanitizeId(Source.DisplayName);
            return (name.Length == 0 ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("inst.exportDefaultName") : name) + ".mrpack";
        }
    }

    public string? JavaPath => Source.JavaPath;

    public int? MaxMemoryMb => Source.MaxMemoryMb;

    public string? ExtraJvmArguments => Source.ExtraJvmArguments;

    public bool PreallocateMemory => Source.PreallocateMemory;

    /// <summary>实例自己定的窗口大小；<c>null</c> ＝ 没设，启动时跟随当前显示器分辨率。</summary>
    public int? WindowWidth => Source.WindowWidth;

    public int? WindowHeight => Source.WindowHeight;

    /// <summary>
    /// 卡片底行那句「最近游玩 2 小时前」。启动时 <c>GameLauncher</c> 会 <c>Touch()</c> 写下
    /// <see cref="Instance.LastPlayed" />，所以这边只读不写。
    ///
    /// <para>从没启动过时只说「未启动过」，不加"最近游玩"前缀 ——「最近游玩 未启动过」读着像坏了。</para>
    /// </summary>
    public string LastPlayedShortText => Source.LastPlayed is { } played
        ? RelativeTime(played)
        : NegiCraftLauncher.Core.Localization.Loc.Current.Get("inst.lastPlayed.never");

    public string LastPlayedText => Source.LastPlayed is { } played
        ? string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("inst.lastPlayed.prefix"), RelativeTime(played))
        : NegiCraftLauncher.Core.Localization.Loc.Current.Get("inst.lastPlayed.never");

    public string LastPlayedTooltip => Source.LastPlayed is { } played
        ? string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("inst.lastPlayed.tooltip"), $"{played:yyyy-MM-dd HH:mm}")
        : NegiCraftLauncher.Core.Localization.Loc.Current.Get("inst.lastPlayed.tooltipNever");

    public string PlayStatsText
    {
        get
        {
            var l = NegiCraftLauncher.Core.Localization.Loc.Current;
            var playtime = FormatPlaytime(Source.TotalPlaySeconds);
            return string.Format(l.Get("instManage.stat.playSummary"), playtime, Source.LaunchCount);
        }
    }

    public string PlayStatsShortText
    {
        get
        {
            var l = NegiCraftLauncher.Core.Localization.Loc.Current;
            var playtime = FormatPlaytimeShort(Source.TotalPlaySeconds);
            return string.Format(l.Get("inst.stat.playShort"), playtime, Source.LaunchCount);
        }
    }

    public bool HasPlayStats => Source.LaunchCount > 0 || Source.TotalPlaySeconds > 0;

    private static string FormatPlaytimeShort(long totalSeconds)
    {
        if (totalSeconds <= 0) return "0m";
        if (totalSeconds < 60) return "<1m";
        var totalMinutes = totalSeconds / 60;
        var hours = totalMinutes / 60;
        var minutes = totalMinutes % 60;
        if (hours == 0) return $"{minutes}m";
        if (minutes == 0) return $"{hours}h";
        return $"{hours}h{minutes}m";
    }

    private static string FormatPlaytime(long totalSeconds)
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        if (totalSeconds <= 0) return l.Get("instManage.stat.playNone");
        if (totalSeconds < 60) return l.Get("instManage.stat.playLessMin");
        var totalMinutes = totalSeconds / 60;
        var hours = totalMinutes / 60;
        var minutes = totalMinutes % 60;
        if (hours == 0) return string.Format(l.Get("instManage.stat.playMinutes"), minutes);
        if (minutes == 0) return string.Format(l.Get("instManage.stat.playHours"), hours);
        return string.Format(l.Get("instManage.stat.playHoursMinutes"), hours, minutes);
    }

    /// <summary>按自然日对齐的相对时间。</summary>
    private static string RelativeTime(DateTime when)
    {
        var l = NegiCraftLauncher.Core.Localization.Loc.Current;
        var span = DateTime.Now - when;
        if (span.TotalMinutes < 1) return l.Get("time.justNow");
        if (span.TotalHours < 1) return string.Format(l.Get("time.minutesAgo"), (int)span.TotalMinutes);
        var days = (DateTime.Today - when.Date).Days;
        if (days <= 0) return string.Format(l.Get("time.hoursAgo"), Math.Max(1, (int)span.TotalHours));
        if (days == 1) return l.Get("time.yesterday");
        if (days == 2) return l.Get("time.dayBeforeYesterday");
        if (days < 30) return string.Format(l.Get("time.daysAgo"), days);
        if (days < 365) return string.Format(l.Get("time.monthsAgo"), days / 30);
        return string.Format(l.Get("time.yearsAgo"), days / 365);
    }

    public void RefreshLocalized()
    {
        OnPropertyChanged(nameof(MetaText));
        OnPropertyChanged(nameof(PinActionText));
        OnPropertyChanged(nameof(LastPlayedShortText));
        OnPropertyChanged(nameof(LastPlayedText));
        OnPropertyChanged(nameof(LastPlayedTooltip));
        OnPropertyChanged(nameof(PlayStatsText));
        OnPropertyChanged(nameof(PlayStatsShortText));
        OnPropertyChanged(nameof(HasPlayStats));
    }

    /// <summary>平台中立像素；由视图层转成自己的 Bitmap。</summary>
    [ObservableProperty]
    private PixelBuffer? _iconBitmap;

    [ObservableProperty]
    private bool _isCurrent;

    [ObservableProperty]
    private bool _isRunning;

    /// <summary>3 天内新安装/创建且尚未启动过的实例，显示「新」角标并排在置顶实例之后。</summary>
    public bool IsNew => !Source.LastPlayed.HasValue && (DateTime.Now - Source.CreatedAt).TotalDays <= 3;

    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(MetaText));
        OnPropertyChanged(nameof(VersionId));
        OnPropertyChanged(nameof(Loader));
        OnPropertyChanged(nameof(LoaderKind));
        OnPropertyChanged(nameof(LoaderVersionText));
        OnPropertyChanged(nameof(ShowLoaderTag));
        OnPropertyChanged(nameof(HasLoaderVersion));
        OnPropertyChanged(nameof(LoaderColorKey));
        OnPropertyChanged(nameof(IsForgeLoader));
        OnPropertyChanged(nameof(IsNeoForgeLoader));
        OnPropertyChanged(nameof(IsFabricLoader));
        OnPropertyChanged(nameof(IsQuiltLoader));
        OnPropertyChanged(nameof(IsOptiFineLoader));
        OnPropertyChanged(nameof(HasMods));
        OnPropertyChanged(nameof(ModCountText));
        OnPropertyChanged(nameof(LastPlayedShortText));
        OnPropertyChanged(nameof(LastPlayedText));
        OnPropertyChanged(nameof(LastPlayedTooltip));
        OnPropertyChanged(nameof(PlayStatsText));
        OnPropertyChanged(nameof(PlayStatsShortText));
        OnPropertyChanged(nameof(HasPlayStats));
        OnPropertyChanged(nameof(Isolated));
        OnPropertyChanged(nameof(IsPinned));
        OnPropertyChanged(nameof(IsNew));
        OnPropertyChanged(nameof(PinActionText));
        OnPropertyChanged(nameof(ExportFileName));
        OnPropertyChanged(nameof(JavaPath));
        OnPropertyChanged(nameof(MaxMemoryMb));
        OnPropertyChanged(nameof(ExtraJvmArguments));
        OnPropertyChanged(nameof(PreallocateMemory));
    }
}

/// <summary>
///     实例页顶上那颗胶囊与它展开的目录列表里的一行。<b>路径就是身份</b>（命令都按路径下发），
///     名字只是显示用的别名，所以重命名不会动到盘上的任何东西。
/// </summary>
public partial class GameFolderModel : ObservableObject
{
    public GameFolderModel(GameFolder source) => Source = source;

    public GameFolder Source { get; }

    public string Path => Source.Path;

    public string Name => Source.Name;

    public bool IsDefault => Source.IsDefault;

    /// <summary>官方启动器目录（开机自动挂进来的）：由启动器托管，列表里不给「移除」。</summary>
    public bool IsOfficial => Source.IsOfficial;

    /// <summary>目录不在了（挪了盘、拔了移动硬盘）：列表里直说，不然空列表看着像实例被删了。</summary>
    public bool Exists => Core.NclPaths.NormaliseGameRoot(Path).Length > 0 && System.IO.Directory.Exists(Path);

    [ObservableProperty]
    private bool _isCurrent;

    /// <summary>导入对话框里"装到哪个目录"选中的那一个。XAML 比不了"这一行 == 当前选择"，只能把状态挂在行上。</summary>
    [ObservableProperty]
    private bool _isPackTarget;

    /// <summary>资源详情弹窗里安装整合包时选中的目标目录。</summary>
    [ObservableProperty]
    private bool _isResPackTarget;

    [ObservableProperty]
    private bool _isDetailsOpen;

    [ObservableProperty]
    private string _detailsInstancesText = "—";

    [ObservableProperty]
    private string _detailsSizeText = "—";

    [ObservableProperty]
    private string _detailsStatusText = "";

    [ObservableProperty]
    private bool _detailsIsWarning;

    public bool IsMissing => !Exists;

    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(IsDefault));
        OnPropertyChanged(nameof(Exists));
        OnPropertyChanged(nameof(IsMissing));
    }
}

/// <summary>
/// 加载器筛选下拉里的一项。选中态单独挂出来，是因为 XAML 里"这一项 == 当前筛选"
/// 没有便宜的写法（DataTrigger 只能比一个绑定，ConverterParameter 又不能绑）。
/// </summary>
public partial class LoaderOptionModel : ObservableObject
{
    public const string AllName = "全部";

    public LoaderOptionModel(string name, int count = 0)
    {
        Name = name;
        Count = count;
    }

    public string Name { get; }

    public int Count { get; }

    /// <summary>「全部」在下拉里写成「全部加载器」，光一个"全部"看着像没选东西。</summary>
    public string Label => Name == AllName ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("instances.allLoaders") : Name;

    public void RefreshLabel() => OnPropertyChanged(nameof(Label));

    public string CountText => $"{Count}";

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>游戏版本筛选下拉里的一项（如「全部版本」「1.20.6」）。</summary>
public partial class VersionOptionModel : ObservableObject
{
    public const string AllName = "全部";

    public VersionOptionModel(string version, int count = 0)
    {
        Version = version;
        Count = count;
    }

    public string Version { get; }

    public int Count { get; }

    public string Label => Version == AllName ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("instances.allVersions") : Version;

    public void RefreshLabel() => OnPropertyChanged(nameof(Label));

    public string CountText => $"{Count}";

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>
///     「实例图标」里可选的一块预设方块 —— 键 + 中文名 + 已经解码好的位图。
///
///     <para>位图是<b>共享实例</b>（<c>BlockAssets</c> 的缓存），所以 18 个预设不会各解一份；
///     显示层再按引用缓存一次位图，整排方块就只占一份内存。</para>
/// </summary>
public partial class BlockIconModel : ObservableObject
{
    public BlockIconModel(string key, string name, PixelBuffer bitmap)
    {
        Key = key;
        Name = name;
        Bitmap = bitmap;
    }

    /// <summary>对应 <c>Assets/block_&lt;key&gt;.png</c>，也是写进 <c>Instance.IconPreset</c> 的值。</summary>
    public string Key { get; }

    public string Name { get; }

    public PixelBuffer Bitmap { get; }

    /// <summary>这个方块就是当前实例正在用的那块 —— 那排图标上给它描一圈高亮。</summary>
    [ObservableProperty]
    private bool _isSelected;
}

public partial class AccountModel : ObservableObject
{
    public AccountModel(GameAccount source) => Source = source;

    public GameAccount Source { get; }

    public string Id => Source.Id;

    public string Name => Source.Name;

    public string Type => Source.Type switch
    {
        GameAccountType.Microsoft when Source.IsExpired => NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.type.microsoftExpired"),
        GameAccountType.Microsoft => NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.type.microsoft"),
        GameAccountType.External => NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.type.external"),
        _ => NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.type.offline"),
    };

    public string TypeShort => Source.Type switch
    {
        GameAccountType.Microsoft => NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.typeShort.microsoft"),
        GameAccountType.External => NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.typeShort.external"),
        _ => NegiCraftLauncher.Core.Localization.Loc.Current.Get("acc.typeShort.offline"),
    };

    public void RefreshLocalized()
    {
        OnPropertyChanged(nameof(Type));
        OnPropertyChanged(nameof(TypeShort));
    }

    public bool IsMicrosoft => Source.Type == GameAccountType.Microsoft;

    public bool IsExpired => Source.IsExpired;

    [ObservableProperty]
    private PixelBuffer? _avatarBitmap;

    [ObservableProperty]
    private bool _isCurrent;
}

/// <summary>One row on the resources page: either a game version or a Modrinth project.</summary>
public partial class ResourceModel : ObservableObject
{
    public string Name { get; init; } = "";

    public string Desc { get; init; } = "";

    public string Stat { get; init; } = "";

    /// <summary>Tab id: game, mod, pack, rp or shader.</summary>
    public string Category { get; init; } = "";

    public string Source { get; init; } = "Modrinth";

    public bool IsCurseForgeSource => Source == "CurseForge";

    public string AuthorWithSource => string.IsNullOrWhiteSpace(Author) ? Source : $"{Author} · {Source}";

    public PixelBuffer? IconBitmap { get; init; }

    /// <summary>Set on the game tab.</summary>
    public string? VersionId { get; init; }

    /// <summary>Modrinth project id, set on the mod / modpack / resource pack / shader tabs.</summary>
    public string? ProjectId { get; init; }

    public string Author { get; init; } = "";

    public string? IconUrl { get; init; }

    public string? CoverUrl { get; init; }

    public string CoverStartHex { get; init; } = "#3C4355";

    public string CoverEndHex { get; init; } = "#1D222C";

    public string DownloadsShortText { get; init; } = "";

    public string ModifiedDateText { get; init; } = "";

    public string PrimaryLoader { get; init; } = "";

    public string McVersionBadge { get; init; } = "";

    public string ResolutionBadge { get; init; } = "";

    public string CompatBadge { get; init; } = "";

    public int LoadLevel { get; init; } = 2;

    public string LoadLabel { get; init; } = "";

    public string Initial { get; init; } = "?";

    public IReadOnlyList<ResourceTagModel> Tags { get; init; } = Array.Empty<ResourceTagModel>();

    public ResourceTagModel? Tag1 => Tags.Count > 0 ? Tags[0] : null;

    public ResourceTagModel? Tag2 => Tags.Count > 1 ? Tags[1] : null;

    public ResourceTagModel? Tag3 => Tags.Count > 2 ? Tags[2] : null;

    public bool HasPrimaryLoader => PrimaryLoader.Length > 0;

    public bool HasMcVersionBadge => McVersionBadge.Length > 0;

    public bool HasResolutionBadge => ResolutionBadge.Length > 0;

    public bool HasCompatBadge => CompatBadge.Length > 0;

    public bool HasDesc => Desc.Length > 0;

    /// <summary>相对于下载页所选目标实例的安装状态：<c>""</c> / <c>"installed"</c> / <c>"update"</c> / <c>"disabled"</c>。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInstallState))]
    [NotifyPropertyChangedFor(nameof(InstallStateLabel))]
    private string _installState = "";

    public bool HasInstallState => InstallState.Length > 0;

    public string InstallStateLabel => InstallState switch
    {
        "installed" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("dl.state.installed"),
        "update" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("dl.state.update"),
        "disabled" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("dl.state.disabled"),
        _ => "",
    };

    public bool IsPackCategory => Category == "pack";

    public bool IsRpCategory => Category == "rp";

    public bool IsShaderCategory => Category == "shader";

    public bool LoadBar2On => LoadLevel >= 2;

    public bool LoadBar3On => LoadLevel >= 3;

    [ObservableProperty]
    private string _actionText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("common.install");

    [ObservableProperty]
    private bool _isActionEnabled = true;
}

public sealed record ResourceCardRow(ResourceModel? Item1, ResourceModel? Item2, ResourceModel? Item3);

public sealed record ResPaginationFooter;

public sealed record ResourceTagModel(string Text, string Kind);

public sealed record ResFilterOptionModel(string Value, string Label, bool IsSelected);

public sealed record ResPageButtonModel(int Page, string Label, bool IsCurrent, bool IsEllipsis, bool IsEnabled)
{
    public bool IsPrev => Label == "‹";

    public bool IsNext => Label == "›";

    public bool IsNumber => !IsEllipsis && !IsPrev && !IsNext;
}

public sealed record ResDetailLinkModel(string Label, string Url, string IconKind);

public sealed record ResDetailGalleryItemModel(string Url, string RawUrl, string Title, string Description, bool Featured)
{
    public bool HasTitle => !string.IsNullOrWhiteSpace(Title);
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    public string DisplayUrl => !string.IsNullOrWhiteSpace(RawUrl) ? RawUrl : Url;
}

public sealed record ResDetailTagModel(string Text, string Kind);

public partial class ResDetailVersionModel : ObservableObject
{
    public NegiCraftLauncher.Core.Modrinth.ModrinthVersion Version { get; init; } = null!;

    public string Id => Version.Id;

    public string Name { get; init; } = "";

    public string VersionNumber { get; init; } = "";

    /// <summary>"release" | "beta" | "alpha"</summary>
    public string VersionType { get; init; } = "release";

    public string ChannelLabel { get; init; } = NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.channel.release");

    public string Changelog { get; init; } = "";

    public bool HasChangelog => !string.IsNullOrWhiteSpace(Changelog);

    public string PublishedText { get; init; } = "";

    public string DownloadsText { get; init; } = "";

    public string GameVersionsText { get; init; } = "";

    public IReadOnlyList<string> Loaders { get; init; } = Array.Empty<string>();

    public string LoadersText { get; init; } = "";

    public bool HasLoaders => LoadersText.Length > 0;

    public int RequiredDepCount { get; init; }

    public string DepBadgeText => RequiredDepCount > 0
        ? string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.depBadgeFmt"), RequiredDepCount)
        : "";

    public bool HasRequiredDeps => RequiredDepCount > 0;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isChangelogExpanded;
}

/// <summary>
/// 版本页里的一组：同一个加载器 + 同一个游戏版本（预发布版单独一组，标题带「预览版」）。
/// 一个文件支持几个游戏版本就同时出现在那几组里，所以不同组里的 <see cref="ResDetailVersionModel"/> 可能是同一个对象。
/// </summary>
public partial class ResDetailVersionGroupModel : ObservableObject
{
    public string Key { get; init; } = "";

    public string Title { get; init; } = "";

    /// <summary>排序用的游戏版本号：预发布版取基准版本，这样紧跟在它所属的正式版后面。</summary>
    public string SortId { get; init; } = "";

    public bool IsPreview { get; init; }

    public string Loader { get; init; } = "";

    public List<ResDetailVersionModel> Versions { get; } = new();

    [ObservableProperty]
    private bool _isExpanded;
}

public partial class ResPackTargetOptionModel : ObservableObject
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public PixelBuffer? IconBitmap { get; init; }
    public bool IsNewInstance => Id.Length == 0;
    public bool IsSamePack { get; init; }
    public string BadgeText { get; init; } = "";
    public bool HasBadge => BadgeText.Length > 0;

    [ObservableProperty]
    private bool _isSelected;
}

public partial class ResTargetInstanceModel : ObservableObject
{
    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    public string VersionId { get; init; } = "";

    public string Loader { get; init; } = "";

    public string LoaderFacet { get; init; } = "";

    public string LoaderLabel => string.IsNullOrWhiteSpace(Loader) || Loader == "原版"
        ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.vanilla")
        : Loader;

    public PixelBuffer? IconBitmap { get; init; }

    public int ModCount { get; init; }

    public string Subtitle => $"{VersionId} · {LoaderLabel}";

    /// <summary>实例菜单每一项的第二行：游戏版本 · 加载器 · 模组数。</summary>
    public string MenuSubtitle => ModCount > 0
        ? string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("res.target.modCountFmt"), Subtitle, ModCount)
        : Subtitle;

    public string GameDirectory { get; init; } = "";

    public void RefreshLocalized()
    {
        OnPropertyChanged(nameof(LoaderLabel));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(MenuSubtitle));
    }

    public bool IsMatched { get; init; }

    /// <summary>菜单里适配标签的语气："ok" 适配 / "warn" 原版 / "bad" 不匹配。</summary>
    [ObservableProperty]
    private string _fitTone = "";

    [ObservableProperty]
    private string _fitLabel = "";

    [ObservableProperty]
    private bool _isSelected;
}

public partial class ResTargetWorldModel : ObservableObject
{
    public string FolderName { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string FolderPath { get; init; } = "";

    public string DatapacksPath { get; init; } = "";

    public string Subtitle { get; init; } = "";

    public PixelBuffer? IconBitmap { get; init; }

    public bool HasIcon => IconBitmap is not null;

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>下载任务里的单个步骤记录，展示独立进度条与状态徽章。</summary>
public partial class DownloadStepModel : ObservableObject
{
    public string Title { get; init; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetail))]
    [NotifyPropertyChangedFor(nameof(ShowDetail))]
    private string _detail = "";

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private string _percentText = "";

    /// <summary>"running" | "done" | "failed" | "cancelled"</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDetail))]
    private string _state = "running";

    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);

    /// <summary>只在「进行中」或「失败」时展示明细，已完成步骤保持清爽易扫读。</summary>
    public bool ShowDetail => HasDetail && State is "running" or "failed";
}

/// <summary>A row on the download page. Install and launch work both report into it.</summary>
public partial class DownloadTaskModel : ObservableObject
{
    public string Name { get; init; } = "";

    public ObservableCollection<DownloadStepModel> Steps { get; } = new();

    [ObservableProperty]
    private bool _isExpanded;

    public bool HasSteps => Steps.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPause))]
    [NotifyPropertyChangedFor(nameof(CanResume))]
    [NotifyPropertyChangedFor(nameof(IsSucceeded))]
    [NotifyPropertyChangedFor(nameof(IsFailed))]
    [NotifyPropertyChangedFor(nameof(TaskState))]
    private string _status = NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.waiting");

    /// <summary>语言无关的状态码："done" / "failed" / "paused" / null（未设时按文案兜底）。</summary>
    public string? Outcome { get; set; }

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private string _percentText = "0%";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSpeedText))]
    private string _speedText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEtaText))]
    private string _etaText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetail))]
    private string _detail = "";

    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);

    public bool HasSpeedText => !string.IsNullOrEmpty(SpeedText);

    public bool HasEtaText => !string.IsNullOrEmpty(EtaText);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    [NotifyPropertyChangedFor(nameof(CanPause))]
    [NotifyPropertyChangedFor(nameof(CanResume))]
    [NotifyPropertyChangedFor(nameof(IsSucceeded))]
    [NotifyPropertyChangedFor(nameof(IsFailed))]
    [NotifyPropertyChangedFor(nameof(TaskState))]
    private bool _isFinished;

    /// <summary>"running" | "done" | "failed" | "paused"</summary>
    public string TaskState
    {
        get
        {
            if (!IsFinished) return "running";
            if (!string.IsNullOrEmpty(Outcome)) return Outcome;
            if (Status is "已完成" or "已启动" or "已退出" or "Done" or "Launched" or "Exited") return "done";
            if (Status is "失败" or "Failed") return "failed";
            return "paused";
        }
    }

    /// <summary>Aborts the run in flight; a resume creates a fresh one.</summary>
    public CancellationTokenSource? Cts { get; set; }

    private Func<CancellationToken, Task>? _retry;

    /// <summary>Re-runs the whole operation; finished files are skipped, so it resumes in effect.</summary>
    public Func<CancellationToken, Task>? Retry
    {
        get => _retry;
        set
        {
            if (ReferenceEquals(_retry, value)) return;
            _retry = value;
            OnPropertyChanged(nameof(CanPause));
            OnPropertyChanged(nameof(CanResume));
        }
    }

    public string ErrorDetail { get; set; } = "";

    /// <summary>可序列化的重试参数 JSON，重启后据此重建 <see cref="Retry"/>。</summary>
    public string? RetryPayloadJson { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCompletedAt))]
    [NotifyPropertyChangedFor(nameof(CompletedAtText))]
    private DateTime? _completedAt;

    public bool HasCompletedAt => CompletedAt.HasValue;

    public string CompletedAtText => CompletedAt is { } dt
        ? (dt.Date == DateTime.Today ? dt.ToString("HH:mm") : dt.ToString("MM-dd HH:mm"))
        : "";

    public bool PauseRequested { get; set; }

    public bool IsRunning => !IsFinished;

    public bool CanPause => IsRunning && Retry is not null;

    public bool CanResume => IsFinished && Retry is not null && TaskState != "done";

    public bool IsSucceeded => IsFinished && TaskState == "done";

    public bool IsFailed => IsFinished && TaskState == "failed";

    public void RecordStep(string stage, string? detail = null, double? stepFraction = null)
    {
        if (string.IsNullOrWhiteSpace(stage)) return;

        if (string.Equals(stage, "完成", StringComparison.Ordinal))
        {
            CompleteSteps();
            return;
        }

        var pct = stepFraction is { } f ? Math.Clamp(f * 100.0, 0, 100) : (double?)null;

        if (Steps.Count > 0 && string.Equals(Steps[^1].Title, stage, StringComparison.Ordinal))
        {
            var cur = Steps[^1];
            if (!string.IsNullOrWhiteSpace(detail)) cur.Detail = detail!;
            if (pct is { } p)
            {
                cur.Progress = Math.Max(cur.Progress, p);
                cur.PercentText = $"{(int)cur.Progress}%";
            }
            cur.State = "running";
            return;
        }

        foreach (var step in Steps)
        {
            if (step.State == "running")
            {
                step.State = "done";
                step.Progress = 100;
                step.PercentText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done");
            }
        }

        var initPct = pct ?? 0;
        Steps.Add(new DownloadStepModel
        {
            Title = stage,
            Detail = detail ?? "",
            Progress = initPct,
            PercentText = pct is not null ? $"{(int)initPct}%" : NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.running"),
            State = "running",
        });
        OnPropertyChanged(nameof(HasSteps));
    }

    public void CompleteSteps()
    {
        foreach (var step in Steps)
        {
            if (step.State == "running")
            {
                step.State = "done";
                step.Progress = 100;
                step.PercentText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.done");
            }
        }
    }

    public void FailCurrentStep(string? reason)
    {
        var failedText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.failed");
        if (Steps.Count == 0)
        {
            Steps.Add(new DownloadStepModel
            {
                Title = string.IsNullOrWhiteSpace(Status) ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("task.state.defaultTitle") : Status,
                Detail = reason ?? "",
                Progress = Math.Clamp(Progress, 0, 100),
                PercentText = failedText,
                State = "failed",
            });
            OnPropertyChanged(nameof(HasSteps));
            return;
        }

        var last = Steps[^1];
        last.State = "failed";
        last.PercentText = failedText;
        if (!string.IsNullOrWhiteSpace(reason)) last.Detail = reason!;
    }

    public void CancelCurrentStep(bool paused)
    {
        if (Steps.Count == 0) return;
        var last = Steps[^1];
        if (last.State == "running")
        {
            var text = NegiCraftLauncher.Core.Localization.Loc.Current.Get(paused ? "task.state.paused" : "task.state.cancelled");
            last.State = "cancelled";
            last.PercentText = text;
            last.Detail = text;
        }
    }

    public void ClearSteps()
    {
        Steps.Clear();
        OnPropertyChanged(nameof(HasSteps));
    }
}

/// <summary>A row in the Java runtime chooser. A null path means "pick automatically".</summary>
public partial class JavaOptionModel : ObservableObject
{
    public string Label { get; init; } = "";

    public string Badge { get; init; } = "";

    public string? Path { get; init; }

    public string DisplayPath => string.IsNullOrEmpty(Path)
        ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("java.auto.desc")
        : Path;

    public string ComboDisplayText => string.IsNullOrEmpty(Path)
        ? Label
        : $"{Badge} · {Label}";

    public bool IsCustom { get; init; }

    [ObservableProperty]
    private bool _isSelected;

    public override string ToString() => ComboDisplayText;
}

/// <summary>实例管理页「模组」标签里的一行。</summary>
public partial class ModItemModel : ObservableObject
{
    public ModItemModel()
    {
    }

    public ModItemModel(string displayName, string? modVersion)
    {
        DisplayName = displayName;
        ModVersionText = modVersion ?? "";
    }

    public string FilePath { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayFileName))]
    private string _fileName = "";

    /// <summary>去掉 <c>.disabled</c> 和 <c>.jar</c> 后缀后的文件名，给副标题展示用。</summary>
    public string DisplayFileName
    {
        get
        {
            var name = FileName;
            if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) name = name[..^9];
            if (name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            return name;
        }
    }

    /// <summary>给人看的名字：优先是 jar 清单里解析出的模组名，解析不到就是去掉后缀的文件名。</summary>
    [ObservableProperty]
    private string _displayName = "";

    [ObservableProperty]
    private string _modId = "";

    [ObservableProperty]
    private string _description = "";

    [ObservableProperty]
    private string _authorsText = "";

    public IReadOnlyList<string> Depends { get; set; } = Array.Empty<string>();

    [ObservableProperty]
    private string _categoryKey = "other";

    public string CategoryLabel => CategoryKey switch
    {
        "performance" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("modCat.performance"),
        "library" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("modCat.library"),
        "shader" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("modCat.shader"),
        "map" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("modCat.map"),
        "ui" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("modCat.ui"),
        "gameplay" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("modCat.gameplay"),
        _ => NegiCraftLauncher.Core.Localization.Loc.Current.Get("modCat.other"),
    };

    partial void OnCategoryKeyChanged(string value) => OnPropertyChanged(nameof(CategoryLabel));

    /// <summary>jar 清单里声明的版本（fabric.mod.json / mods.toml …）。空串 = 没解析到。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasModVersion))]
    private string _modVersionText = "";

    public bool HasModVersion => ModVersionText.Length > 0;

    /// <summary>检查更新后发现的可用新版本（仅提示，绝不自动下载/替换 jar）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(UpdateBadgeText))]
    private string _latestUpdateVersion = "";

    [ObservableProperty]
    private string _updateTooltip = "";

    public string UpdateProjectId { get; set; } = "";

    public NegiCraftLauncher.Core.Modrinth.ModUpdateCandidate? UpdateCandidate { get; set; }

    public bool HasUpdate => LatestUpdateVersion.Length > 0;

    public string UpdateBadgeText => HasUpdate
        ? string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("mod.updateBadge"), LatestUpdateVersion)
        : "";

    [ObservableProperty]
    private string _fileSizeText = "";

    public long FileSizeBytes { get; set; }

    public DateTime ModifiedTimeUtc { get; set; }

    [ObservableProperty]
    private string _modifiedTimeText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleActionText), nameof(StatusText))]
    private bool _isEnabled = true;

    public string ToggleActionText => NegiCraftLauncher.Core.Localization.Loc.Current.Get(IsEnabled ? "mod.disable" : "mod.enable");
    public string StatusText => NegiCraftLauncher.Core.Localization.Loc.Current.Get(IsEnabled ? "mod.enabled" : "mod.disabled");

    public void RefreshLocalized()
    {
        OnPropertyChanged(nameof(ToggleActionText));
        OnPropertyChanged(nameof(StatusText));
    }

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>jar 内清单解析出的图标路径（用于后台异步读取，避免重读清单）。</summary>
    public string? IconEntry { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    private PixelBuffer? _iconBitmap;

    public bool HasIcon => IconBitmap is not null;
}

/// <summary>实例管理页「资源包」标签里的一行。</summary>
public partial class ResourcePackItemModel : ObservableObject
{
    public string FilePath { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    private string _name = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MetaSummary))]
    private string _sizeText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MetaSummary))]
    private string _modifiedTimeText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDescription))]
    private string _description = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    [NotifyPropertyChangedFor(nameof(KindLabel))]
    private bool _isDirectory;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    private PixelBuffer? _iconBitmap;

    public bool HasIcon => IconBitmap is not null;

    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

    public string DisplayName
    {
        get
        {
            var raw = !IsDirectory && Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                ? Name[..^4]
                : Name;
            var cleaned = NegiCraftLauncher.Core.ModMetaReader.StripFormattingCodes(raw).Trim();
            return cleaned.Length > 0 ? cleaned : raw;
        }
    }

    public string KindLabel => IsDirectory ? NegiCraftLauncher.Core.Localization.Loc.Current.Get("rp.folder") : "ZIP";

    public void RefreshLocalized() => OnPropertyChanged(nameof(KindLabel));

    public string MetaSummary
    {
        get
        {
            if (string.IsNullOrEmpty(SizeText) || SizeText == "文件夹") return ModifiedTimeText;
            return string.IsNullOrEmpty(ModifiedTimeText) ? SizeText : $"{SizeText} · {ModifiedTimeText}";
        }
    }
}

/// <summary>实例管理页「世界」标签里的一行。</summary>
public partial class WorldItemModel : ObservableObject
{
    public string FolderPath { get; set; } = "";

    public string FolderName { get; set; } = "";

    [ObservableProperty]
    private string _name = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGameMode))]
    [NotifyPropertyChangedFor(nameof(DetailSubtitle))]
    private string _gameModeText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MetaSummary))]
    [NotifyPropertyChangedFor(nameof(HasMetaSummary))]
    [NotifyPropertyChangedFor(nameof(DetailSubtitle))]
    private string _versionText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastPlayed))]
    private string _lastPlayedText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MetaSummary))]
    [NotifyPropertyChangedFor(nameof(HasMetaSummary))]
    [NotifyPropertyChangedFor(nameof(DetailSubtitle))]
    private string _sizeText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    private PixelBuffer? _iconBitmap;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSeed))]
    private string _seedText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MetaSummary))]
    [NotifyPropertyChangedFor(nameof(HasMetaSummary))]
    [NotifyPropertyChangedFor(nameof(DetailDifficultyText))]
    [NotifyPropertyChangedFor(nameof(HasDetailDifficulty))]
    private string _difficultyText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailDifficultyText))]
    private bool _difficultyLocked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSpawn))]
    private string _spawnText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AllowCommandsText))]
    [NotifyPropertyChangedFor(nameof(HasAllowCommands))]
    private bool? _allowCommands;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GeneratorTypeText))]
    [NotifyPropertyChangedFor(nameof(HasGeneratorType))]
    private string _generatorType = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayTimeText))]
    [NotifyPropertyChangedFor(nameof(HasPlayTime))]
    private long? _timeTicks;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DatapacksCountText))]
    [NotifyPropertyChangedFor(nameof(HasDatapacksCount))]
    private int? _enabledDatapacksCount;

    public bool HasSeed => !string.IsNullOrEmpty(SeedText);

    public bool HasIcon => IconBitmap is not null;

    public bool HasGameMode => !string.IsNullOrEmpty(GameModeText);

    public bool HasLastPlayed => !string.IsNullOrEmpty(LastPlayedText);

    public bool HasSpawn => !string.IsNullOrEmpty(SpawnText);

    public bool HasAllowCommands => AllowCommands.HasValue;

    public bool HasGeneratorType => !string.IsNullOrEmpty(GeneratorType);

    public bool HasPlayTime => TimeTicks is >= 0;

    public bool HasDatapacksCount => EnabledDatapacksCount is >= 0;

    public bool HasDetailDifficulty => !string.IsNullOrEmpty(DifficultyText);

    public string DetailDifficultyText
    {
        get
        {
            if (string.IsNullOrEmpty(DifficultyText)) return "";
            return DifficultyLocked
                ? string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("worldDetail.difficultyLocked"), DifficultyText)
                : DifficultyText;
        }
    }

    public string AllowCommandsText => AllowCommands switch
    {
        true => NegiCraftLauncher.Core.Localization.Loc.Current.Get("worldDetail.allowCommands.yes"),
        false => NegiCraftLauncher.Core.Localization.Loc.Current.Get("worldDetail.allowCommands.no"),
        _ => "",
    };

    public string GeneratorTypeText => GeneratorType switch
    {
        "minecraft:noise" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("worldDetail.generator.noise"),
        "minecraft:flat" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("worldDetail.generator.flat"),
        "minecraft:debug" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("worldDetail.generator.debug"),
        { Length: > 0 } raw => raw.StartsWith("minecraft:", StringComparison.Ordinal) ? raw["minecraft:".Length..] : raw,
        _ => "",
    };

    public string PlayTimeText
    {
        get
        {
            if (TimeTicks is not >= 0) return "";
            var day = (TimeTicks.Value / 24000L) + 1L;
            return string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("worldDetail.playTimeFmt"), day);
        }
    }

    public string DatapacksCountText => EnabledDatapacksCount is >= 0
        ? string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("worldDetail.datapacksFmt"), EnabledDatapacksCount.Value)
        : "";

    public string DetailSubtitle
    {
        get
        {
            var size = SizeText == "世界存档" ? "" : SizeText;
            var parts = new List<string>(3);
            if (!string.IsNullOrEmpty(GameModeText)) parts.Add(GameModeText);
            if (!string.IsNullOrEmpty(VersionText)) parts.Add(VersionText);
            if (!string.IsNullOrEmpty(size)) parts.Add(size);
            return string.Join(" · ", parts);
        }
    }

    public string MetaSummary
    {
        get
        {
            var size = SizeText == "世界存档" ? "" : SizeText;
            var parts = new List<string>(3);
            if (!string.IsNullOrEmpty(VersionText)) parts.Add(VersionText);
            if (!string.IsNullOrEmpty(DifficultyText)) parts.Add(DifficultyText);
            if (!string.IsNullOrEmpty(size)) parts.Add(size);
            return string.Join(" · ", parts);
        }
    }

    public bool HasMetaSummary => !string.IsNullOrEmpty(MetaSummary);
}

/// <summary>下载页「游戏版本」列表里的一行，数据直接来自 Mojang 版本清单。</summary>
public sealed partial class GameVersionModel : ObservableObject
{
    public required string Id { get; init; }

    /// <summary>release / snapshot / old / april —— 页面的类型筛选与 tag 都吃这个值。</summary>
    public required string Kind { get; init; }

    public string KindLabel => Kind switch
    {
        "release" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.game.release"),
        "snapshot" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.game.snapshot"),
        "april" => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.game.april"),
        _ => NegiCraftLauncher.Core.Localization.Loc.Current.Get("download.game.old"),
    };

    public void RefreshLocalized() => OnPropertyChanged(nameof(KindLabel));

    public required DateTimeOffset ReleasedAt { get; init; }

    /// <summary>精确到秒的发布时间。</summary>
    public required string ReleaseText { get; init; }

    /// <summary>日期短文本（列表右侧展示，完整时间放 ToolTip）。</summary>
    public string ReleaseDateText { get; init; } = "";

    /// <summary>版本清单 JSON 地址，用于按需读取真实的 javaVersion.majorVersion。</summary>
    public string ManifestUrl { get; init; } = "";

    /// <summary>启动这个版本需要的 Java 主版本；旧版本或认不出来时为空。</summary>
    [ObservableProperty]
    private string _javaText = "";

    partial void OnJavaTextChanged(string value) => OnPropertyChanged(nameof(ShowJava));

    public required PixelBuffer Icon { get; init; }

    public bool IsLatest { get; init; }

    public bool ShowLatest => IsLatest;

    public bool ShowKindTag => Kind != "release";

    public bool ShowJava => JavaText.Length > 0;
}

/// <summary>安装弹窗的加载器磁贴。</summary>
public partial class LoaderChoiceModel : ObservableObject
{
    public required string Kind { get; init; }

    public required string Label { get; init; }

    public string NameSlug { get; init; } = "";

    public required PixelBuffer Icon { get; init; }

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isEnabled = true;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _subText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("loader.notInstalled");

    public bool CanClear => Kind != "vanilla" && IsSelected;

    partial void OnIsSelectedChanged(bool value) => OnPropertyChanged(nameof(CanClear));
}

/// <summary>下拉可选的一个加载器 / 伴生 API 版本项。</summary>
public partial class LoaderVersionModel : ObservableObject
{
    public required string Version { get; init; }

    public NegiCraftLauncher.Core.Modpacks.LoaderBuildEntry? Build { get; init; }

    public bool IsLatest { get; init; }

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>加载器网格下方的一行内联版本选择器（含加载器版本与 Fabric API / QSL 版本）。</summary>
public partial class InstallVersionRowModel : ObservableObject
{
    public required string Kind { get; init; }

    public required string Label { get; init; }

    public bool IsOptionalApi { get; init; }

    public string Placeholder { get; init; } = NegiCraftLauncher.Core.Localization.Loc.Current.Get("common.loading");

    public System.Collections.ObjectModel.ObservableCollection<LoaderVersionModel> Options { get; } = new();

    [ObservableProperty]
    private LoaderVersionModel? _selectedOption;

    [ObservableProperty]
    private bool _isLoading;

    public bool IsSelectable => !IsLoading && Options.Count > 0;

    public Action<InstallVersionRowModel, LoaderVersionModel?>? OnSelectionChanged { get; init; }

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(IsSelectable));

    partial void OnSelectedOptionChanged(LoaderVersionModel? value) => OnSelectionChanged?.Invoke(this, value);
}

/// <summary>安装弹窗底部汇总栏的一枚实心 Tag。</summary>
public sealed record InstallTagModel(string Text, string ColorKey);


public partial class WorldDatapackItemModel : ObservableObject
{
    public WorldDatapackItemModel(WorldDatapackEntry entry)
    {
        Entry = entry;
        FileName = entry.FileName;
        FilePath = entry.FilePath;
        SizeText = FormatSize(entry.SizeBytes);
        _isEnabled = entry.IsEnabled;
        IsDirectory = entry.IsDirectory;
    }

    public WorldDatapackEntry Entry { get; private set; }
    public string FileName { get; }
    public string FilePath { get; private set; }
    public string SizeText { get; }
    public bool IsDirectory { get; }

    [ObservableProperty]
    private bool _isEnabled;

    public void UpdateLocation(string newPath, bool enabled)
    {
        FilePath = newPath;
        IsEnabled = enabled;
        Entry = Entry with { FilePath = newPath, IsEnabled = enabled };
    }

    private static string FormatSize(long bytes) =>
        bytes < 1024 ? $"{bytes} B"
        : bytes < 1024 * 1024 ? $"{bytes / 1024.0:F1} KB"
        : $"{bytes / (1024.0 * 1024.0):F1} MB";
}

public partial class ScreenshotItemModel : ObservableObject
{
    public string FilePath { get; init; } = "";
    public string FileName { get; init; } = "";
    public string SizeText { get; init; } = "";
    public string TakenAtText { get; init; } = "";
    public DateTime TakenAt { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasThumbnail))]
    private PixelBuffer? _thumbnailBitmap;

    [ObservableProperty]
    private bool _isTopRightLight;

    [ObservableProperty]
    private bool _isBottomLeftLight;

    [ObservableProperty]
    private bool _isBottomRightLight;

    public bool HasThumbnail => ThumbnailBitmap is not null;
}

public partial class SavedServerItemModel : ObservableObject
{
    public string Name { get; init; } = "";
    public string Address { get; init; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    private PixelBuffer? _iconBitmap;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusText))]
    private string _motd = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusText))]
    private string _playersText = "";

    [ObservableProperty]
    private double _playersPercent;

    [ObservableProperty]
    private string _playersRatioText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLatencyTag))]
    private string _latencyText = "";

    /// <summary>good / warn / bad / offline / pinging / none</summary>
    [ObservableProperty]
    private string _latencyTone = "none";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVersionInfo))]
    private string _versionName = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVersionInfo))]
    private string _protocolText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlayerSamples))]
    private IReadOnlyList<string> _playerSamples = Array.Empty<string>();

    [ObservableProperty]
    private IReadOnlyList<NegiCraftLauncher.Core.Multiplayer.MotdSpan> _motdSpans =
        Array.Empty<NegiCraftLauncher.Core.Multiplayer.MotdSpan>();

    [ObservableProperty]
    private bool _hasPinged;

    [ObservableProperty]
    private bool _isOnline;

    [ObservableProperty]
    private bool _isPinging;

    public bool HasIcon => IconBitmap is not null;
    public bool HasStatusText => !string.IsNullOrEmpty(Motd) || !string.IsNullOrEmpty(PlayersText);
    public bool HasLatencyTag => !string.IsNullOrEmpty(LatencyText);
    public bool HasVersionInfo => !string.IsNullOrEmpty(VersionName) || !string.IsNullOrEmpty(ProtocolText);
    public bool HasPlayerSamples => PlayerSamples.Count > 0;
}

public partial class ShaderPackItemModel : ObservableObject
{
    public string FilePath { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsDirectory { get; init; }
    public string SizeText { get; init; } = "";
    public string ModifiedTimeText { get; init; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIconBitmap))]
    [NotifyPropertyChangedFor(nameof(HasAnyIcon))]
    [NotifyPropertyChangedFor(nameof(ShowRemoteIcon))]
    private PixelBuffer? _iconBitmap;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIconUrl))]
    [NotifyPropertyChangedFor(nameof(HasAnyIcon))]
    [NotifyPropertyChangedFor(nameof(ShowRemoteIcon))]
    private string _iconUrl = "";

    public bool HasIconBitmap => IconBitmap is not null;
    public bool HasIconUrl => !string.IsNullOrWhiteSpace(IconUrl);
    public bool HasAnyIcon => HasIconBitmap || HasIconUrl;
    public bool ShowRemoteIcon => HasIconUrl && !HasIconBitmap;

    public string DisplayName => !IsDirectory && Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
        ? Name[..^4]
        : Name;

    public string KindLabel => NegiCraftLauncher.Core.Localization.Loc.Current.Get(
        IsDirectory ? "instManage.sp.folder" : "instManage.sp.zip");

    public string MetaSummary => IsDirectory || string.IsNullOrEmpty(SizeText)
        ? ModifiedTimeText
        : $"{SizeText} · {ModifiedTimeText}";
}
