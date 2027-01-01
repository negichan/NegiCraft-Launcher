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

public partial class MainWindowViewModel
{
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
        _ = AddModFilesFromDropAsync(files.ToList());
    }

    private async Task AddModFilesFromDropAsync(List<string> files)
    {
        var jars = files.Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)).ToList();
        if (jars.Count == 0) return;

        var targetDir = EditingModsDirectory;
        var duplicates = jars.Where(f => File.Exists(Path.Combine(targetDir, Path.GetFileName(f)))).ToList();
        var overwrite = true;
        if (duplicates.Count > 0)
        {
            var l = NegiCraftLauncher.Core.Localization.Loc.Current;
            var answer = await ShowDialogAsync(
                l.Get("instManage.mods.dupTitle"),
                string.Format(l.Get("instManage.mods.dupMsg"), duplicates.Count, Path.GetFileName(duplicates[0])),
                null, null,
                l.Get("instManage.mods.dupReplace"),
                l.Get("instManage.mods.dupSkip"));
            overwrite = answer is not null;
        }

        if (CopyIntoInstanceFolder(jars, targetDir, ".jar", overwrite))
            RefreshEditingMods();
    }

    /// <summary>资源包页里拖 .zip = 加进 resourcepacks。</summary>
    public void AddResourcePackFilesFromDrop(IEnumerable<string> files)
    {
        if (CopyIntoInstanceFolder(files, EditingResourcePacksDirectory, ".zip")) RefreshEditingResourcePacks();
    }

    private bool CopyIntoInstanceFolder(IEnumerable<string> files, string targetDir, string extension, bool overwrite = true)
    {
        var copied = false;
        try
        {
            Directory.CreateDirectory(targetDir);
            foreach (var file in files)
            {
                if (!file.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) continue;
                var dest = Path.Combine(targetDir, Path.GetFileName(file));
                if (!overwrite && File.Exists(dest)) continue;
                File.Copy(file, dest, overwrite: true);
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

}
