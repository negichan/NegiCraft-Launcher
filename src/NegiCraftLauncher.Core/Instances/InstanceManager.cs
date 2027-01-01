using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NegiCraftLauncher.Core.Launch;
using NegiCraftLauncher.Core.Versions;

namespace NegiCraftLauncher.Core.Instances;

/// <summary>
/// Instances are folders under <c>versions/</c>. Metadata that cannot live in the version JSON
/// (display name, per-instance overrides) is kept beside the launcher's settings, so a folder created
/// by another launcher is still picked up.
///
/// <para>One manager per game root — the launcher can watch several <c>.minecraft</c> trees at once.
/// Metadata is scoped by that root inside <c>instances.json</c>, so two folders holding the same
/// version id are two different instances, and a folder the launcher never saw still gets a card.</para>
/// </summary>
public sealed class InstanceManager
{
    private static readonly char[] InvalidIdCharacters = Path.GetInvalidFileNameChars();

    /// <summary>mods/ 里算"一个模组"的后缀；禁用的模组常被改名成 <c>.jar.disabled</c>，那不算。</summary>
    private static readonly string[] ModFileExtensions = { ".jar", ".zip", ".litemod" };

    private readonly string _gameRoot;
    private readonly string _metadataPath;
    private readonly List<Instance> _instances = new();
    private readonly VersionRepository _repository;

    public IReadOnlyList<Instance> Instances => _instances;

    public InstanceManager(string gameRoot, string? metadataPath = null)
    {
        _gameRoot = NclPaths.NormaliseGameRoot(gameRoot);
        _metadataPath = metadataPath ?? NclPaths.InstancesFile;
        _repository = new VersionRepository(_gameRoot);
    }

    public string GameRoot => _gameRoot;
    public VersionRepository Repository => _repository;

    public void Load()
    {
        _instances.Clear();

        var saved = ReadMetadata();

        foreach (var id in ScanFolders())
        {
            var existing = saved.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
            var instance = existing ?? Describe(id);
            if (existing is not null)
            {
                RefreshStaleVersionTags(existing);
            }

            // 图标路径是「盘上有哪个图标文件」推出来的，不进 instances.json —— 所以已经存过的
            // 实例每次启动都得重算一遍。只在 Describe 里设的话，图标会永远停在实例第一次入库时
            // 的样子：后来换的图标不显示，删掉的图标也还挂着。
            AttachIconPath(instance);

            _instances.Add(instance);
        }

        _instances.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCulture));

        var modCountCache = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var instance in _instances)
        {
            var gameDir = GameDirectoryFor(instance);
            if (!modCountCache.TryGetValue(gameDir, out var count))
            {
                count = CountMods(gameDir);
                modCountCache[gameDir] = count;
            }
            instance.ModCount = count;
        }
    }

    public void Save()
    {
        var document = ReadDocument();

        var scoped = document.Folders.FirstOrDefault(f =>
            string.Equals(NclPaths.NormaliseGameRoot(f.Path), _gameRoot, StringComparison.OrdinalIgnoreCase));

        if (scoped is null)
        {
            scoped = new FolderMetadata { Path = _gameRoot };
            document.Folders.Add(scoped);
        }

        scoped.Instances = _instances.ToList();

        Directory.CreateDirectory(Path.GetDirectoryName(_metadataPath)!);
        File.WriteAllText(_metadataPath, NclJson.Serialize(document));
    }

    /// <summary>
    ///     目录列表之前，<c>instances.json</c> 是一整份不分目录的元数据。第一次带多目录的运行把它整份挂到
    ///     <paramref name="gameRoot"/> 之下，之后就只按目录读写 —— 老文件里的自定义名字一个都不丢。
    /// </summary>
    public static void AdoptLegacyMetadata(string gameRoot, string? metadataPath = null)
    {
        metadataPath ??= NclPaths.InstancesFile;
        if (!File.Exists(metadataPath)) return;

        MetadataDocument? document;
        try
        {
            document = NclJson.Deserialize<MetadataDocument>(File.ReadAllText(metadataPath));
        }
        catch (Exception)
        {
            return;
        }

        if (document is null || document.Folders.Count > 0 || document.Instances.Count == 0) return;

        File.WriteAllText(metadataPath, NclJson.Serialize(new MetadataDocument
        {
            Folders =
            {
                new FolderMetadata
                {
                    Path = NclPaths.NormaliseGameRoot(gameRoot),
                    Instances = document.Instances,
                },
            },
        }));
    }

    public Instance? Find(string? id) =>
        string.IsNullOrEmpty(id) ? null : _instances.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Registers an instance folder. Files are not downloaded here — see
    /// <see cref="VersionInstaller.InstallAsync"/>.
    /// </summary>
    /// <remarks>
    /// Without a display name the folder is the version id, so asking for the same version twice
    /// returns the same instance. A name makes the folder its own, which is what lets two instances
    /// run the same version with different saves.
    /// </remarks>
    public Instance Create(string versionId, string? displayName = null, string loader = "原版")
    {
        if (SanitizeId(versionId).Length == 0) throw new ArgumentException("版本 ID 不合法", nameof(versionId));

        if (string.IsNullOrWhiteSpace(displayName))
        {
            return Find(versionId) ?? Add(versionId, versionId, versionId, loader);
        }

        var name = displayName.Trim();
        var id = SanitizeId(name);
        if (id.Length == 0) id = versionId;

        return Add(UniqueId(id), name, versionId, loader);
    }

    private Instance Add(string id, string displayName, string versionId, string loader)
    {
        var instance = new Instance
        {
            Id = id,
            DisplayName = displayName,
            VersionId = versionId,
            Loader = loader,
            CreatedAt = DateTime.Now,
        };

        _instances.Add(instance);
        Save();
        return instance;
    }

    private string UniqueId(string id)
    {
        if (Find(id) is null && !_repository.ProfileExists(id)) return id;

        for (var n = 2; ; n++)
        {
            var candidate = $"{id} ({n})";
            if (Find(candidate) is null && !_repository.ProfileExists(candidate)) return candidate;
        }
    }

    public bool Rename(string id, string displayName)
    {
        var instance = Find(id);
        if (instance is null || string.IsNullOrWhiteSpace(displayName)) return false;

        instance.DisplayName = displayName.Trim();
        Save();
        return true;
    }

    public bool Update(string id, string displayName, bool isolated, string? javaPath, int? maxMemoryMb,
        string? extraJvmArguments, bool preallocateMemory, int? windowWidth = null, int? windowHeight = null,
        bool verifyIntegrity = true, string? javaMode = null, string? windowMode = null,
        string? extraGameArguments = null, string? gcStrategy = null,
        string? preLaunchCommand = null, string? postExitCommand = null)
    {
        var instance = Find(id);
        if (instance is null || string.IsNullOrWhiteSpace(displayName)) return false;

        instance.DisplayName = displayName.Trim();
        instance.Isolated = isolated;
        instance.JavaPath = string.IsNullOrWhiteSpace(javaPath) ? null : javaPath.Trim();
        instance.JavaMode = string.IsNullOrWhiteSpace(javaMode) || javaMode == "global" ? null : javaMode.Trim();
        instance.MaxMemoryMb = maxMemoryMb;
        instance.ExtraJvmArguments = string.IsNullOrWhiteSpace(extraJvmArguments) ? null : extraJvmArguments.Trim();
        instance.ExtraGameArguments = string.IsNullOrWhiteSpace(extraGameArguments) ? null : extraGameArguments.Trim();
        instance.GcStrategy = string.IsNullOrWhiteSpace(gcStrategy) || gcStrategy == "global" ? null : gcStrategy.Trim();
        instance.PreLaunchCommand = string.IsNullOrWhiteSpace(preLaunchCommand) ? null : preLaunchCommand.Trim();
        instance.PostExitCommand = string.IsNullOrWhiteSpace(postExitCommand) ? null : postExitCommand.Trim();
        instance.PreallocateMemory = preallocateMemory;
        instance.VerifyIntegrity = verifyIntegrity;
        instance.WindowMode = string.IsNullOrWhiteSpace(windowMode) || windowMode == "default" ? null : windowMode.Trim();
        instance.WindowWidth = GameWindowSize.Sanitise(windowWidth);
        instance.WindowHeight = GameWindowSize.Sanitise(windowHeight);
        Save();
        return true;
    }

    public bool SetPinned(string id, bool pinned)
    {
        var instance = Find(id);
        if (instance is null || instance.Pinned == pinned) return false;

        instance.Pinned = pinned;
        Save();
        return true;
    }

    public bool SetGroupTag(string id, string? tag)
    {
        var instance = Find(id);
        if (instance is null) return false;

        var normalized = string.IsNullOrWhiteSpace(tag) ? null : tag.Trim();
        if (string.Equals(instance.GroupTag, normalized, StringComparison.Ordinal)) return false;

        instance.GroupTag = normalized;
        Save();
        return true;
    }

    public bool Delete(string id)
    {
        var instance = Find(id);
        if (instance is null) return false;

        _instances.Remove(instance);
        Save();

        var directory = _repository.DirectoryOf(id);
        // 版本本体进回收站：整个目录可能几百 MB，但同盘移动只是改名，不复制数据。
        RecycleBin.Delete(directory);

        return true;
    }

    /// <summary>
    /// 复制一个实例到新的 <c>versions/&lt;id&gt;/</c> 目录，并同步改写版本 JSON 的 <c>id</c>。
    /// 默认不复制 <c>saves/</c>，避免大型存档成倍占用磁盘。
    /// </summary>
    public Instance Clone(Instance source, string? newDisplayName = null, bool includeSaves = false)
    {
        ArgumentNullException.ThrowIfNull(source);

        var name = string.IsNullOrWhiteSpace(newDisplayName)
            ? $"{source.DisplayName} - 副本"
            : newDisplayName.Trim();

        var sanitized = SanitizeId(name);
        if (sanitized.Length == 0) sanitized = SanitizeId(source.Id);
        if (sanitized.Length == 0) sanitized = SanitizeId(source.VersionId);
        var newId = UniqueId(sanitized);

        var sourceDir = _repository.DirectoryOf(source.Id);
        var destDir = _repository.DirectoryOf(newId);

        if (Directory.Exists(sourceDir))
        {
            CopyDirectoryRecursive(sourceDir, destDir, sourceRoot: sourceDir, skipTopLevelDir: includeSaves ? null : "saves");

            var oldJson = Path.Combine(destDir, $"{source.Id}.json");
            var newJson = Path.Combine(destDir, $"{newId}.json");
            if (File.Exists(oldJson) && !string.Equals(oldJson, newJson, StringComparison.OrdinalIgnoreCase))
            {
                File.Move(oldJson, newJson, overwrite: true);
                RewriteVersionJsonId(newJson, newId);
            }
            else if (File.Exists(newJson))
            {
                RewriteVersionJsonId(newJson, newId);
            }

            var oldJar = Path.Combine(destDir, $"{source.Id}.jar");
            var newJar = Path.Combine(destDir, $"{newId}.jar");
            if (File.Exists(oldJar) && !string.Equals(oldJar, newJar, StringComparison.OrdinalIgnoreCase))
            {
                File.Move(oldJar, newJar, overwrite: true);
            }
        }
        else
        {
            Directory.CreateDirectory(destDir);
        }

        var clone = new Instance
        {
            Id = newId,
            DisplayName = name,
            VersionId = source.VersionId,
            Loader = source.Loader,
            Isolated = source.Isolated,
            IconPreset = source.IconPreset,
            JavaPath = source.JavaPath,
            JavaMode = source.JavaMode,
            MaxMemoryMb = source.MaxMemoryMb,
            CreatedAt = DateTime.Now,
            LastPlayed = null,
            LaunchCount = 0,
            TotalPlaySeconds = 0,
            Pinned = false,
            ModpackSource = source.ModpackSource,
            ModpackProjectId = source.ModpackProjectId,
            ModpackVersionId = source.ModpackVersionId,
            ModpackVersionName = source.ModpackVersionName,
            ModpackManagedModFiles = source.ModpackManagedModFiles.ToList(),
            ExtraJvmArguments = source.ExtraJvmArguments,
            ExtraGameArguments = source.ExtraGameArguments,
            GcStrategy = source.GcStrategy,
            WindowMode = source.WindowMode,
            PreLaunchCommand = source.PreLaunchCommand,
            PostExitCommand = source.PostExitCommand,
            EnvironmentVariables = source.EnvironmentVariables,
            PreallocateMemory = source.PreallocateMemory,
            VerifyIntegrity = source.VerifyIntegrity,
            WindowWidth = source.WindowWidth,
            WindowHeight = source.WindowHeight,
            LanguageSeeded = source.LanguageSeeded,
        };

        AttachIconPath(clone);
        clone.ModCount = CountMods(GameDirectoryFor(clone));

        _instances.Add(clone);
        _instances.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCulture));
        Save();
        return clone;
    }

    private static void CopyDirectoryRecursive(string src, string dst, string sourceRoot, string? skipTopLevelDir)
    {
        Directory.CreateDirectory(dst);

        foreach (var file in Directory.EnumerateFiles(src))
        {
            var targetFile = Path.Combine(dst, Path.GetFileName(file));
            File.Copy(file, targetFile, overwrite: true);
        }

        foreach (var sub in Directory.EnumerateDirectories(src))
        {
            var name = Path.GetFileName(sub);
            if (skipTopLevelDir is not null &&
                string.Equals(src, sourceRoot, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(name, skipTopLevelDir, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            CopyDirectoryRecursive(sub, Path.Combine(dst, name), sourceRoot, skipTopLevelDir);
        }
    }

    private static void RewriteVersionJsonId(string jsonPath, string newId)
    {
        try
        {
            var text = File.ReadAllText(jsonPath);
            var node = System.Text.Json.Nodes.JsonNode.Parse(text);
            if (node is System.Text.Json.Nodes.JsonObject obj)
            {
                obj["id"] = newId;
                File.WriteAllText(jsonPath, obj.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = false }));
            }
        }
        catch { }
    }

    public void Touch(Instance instance)
    {
        instance.LastPlayed = DateTime.Now;
        instance.LaunchCount++;
        Save();
    }

    public void RecordPlaytime(Instance instance, TimeSpan elapsed)
    {
        var seconds = (long)Math.Round(elapsed.TotalSeconds);
        if (seconds <= 0) return;
        instance.TotalPlaySeconds += seconds;
        Save();
    }

    /// <summary>Where the game reads and writes saves/mods/config for this instance.</summary>
    public string GameDirectoryFor(Instance instance) =>
        instance.Isolated ? _repository.DirectoryOf(instance.Id) : _gameRoot;

    /// <summary>
    /// 我们自己的图标位置 —— 实例自己目录下的 <c>icon.png</c>（不是游戏数据目录：
    /// 没开隔离时后者是整个根目录，把图标放那儿就成了所有实例共用一张）。
    ///
    /// <para>显示时它压过 <see cref="PclLogoPathFor"/>；删得掉的也只有它，所以「恢复默认」
    /// 动的是这个文件。</para>
    /// </summary>
    public string IconPathFor(Instance instance) =>
        Path.Combine(_repository.DirectoryOf(instance.Id), "icon.png");

    /// <summary>
    /// 外部启动器存的实例图标（只读兜底）。
    /// <b>只读</b> —— 我们不写不删，所以 <c>icon.png</c> 不在时才轮到它。
    /// </summary>
    public string PclLogoPathFor(Instance instance) =>
        Path.Combine(_repository.DirectoryOf(instance.Id), "PCL", "Logo.png");

    /// <summary>
    /// 文件指纹：长度 + 修改时间。用来认「还是不是刚才那一份」—— 别的启动器换了图，指纹就变了。
    /// 读不到（刚好被删、没权限）返回 <c>null</c>：调用方最多因此多显示一次图标，不该因此出错。
    /// </summary>
    public static string? IconStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return $"{info.Length}:{info.LastWriteTimeUtc.Ticks}";
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 把预设方块设成实例图标，顺手清掉旧的 <c>icon.png</c> —— 两种来源只留一个，
    /// 免得「选过预设之后老的自选图还压在下面」。
    ///
    /// <para>写的是<b>键</b>（方块 <c>grass</c> / <c>anvil</c> …，或加载器标志 <c>loader:fabric</c>）不是图片：
    /// 图标本体在程序集里，复制一份到实例目录只是多占一份空间、多一次解码。</para>
    ///
    /// <para><paramref name="key"/> 传 <c>null</c> / 空白等于「恢复默认」。</para>
    /// </summary>
    public bool SetIconPreset(Instance instance, string? key)
    {
        var trimmed = string.IsNullOrWhiteSpace(key) ? null : key.Trim();
        if (trimmed is null) return ClearIcon(instance);

        try
        {
            DeleteIconFile(instance);
        }
        catch (Exception)
        {
            // 旧文件删不掉（被占用）不算失败：图标读的是 IconPreset，文件留着也不影响显示。
        }

        instance.IconPath = null;
        instance.IconPreset = trimmed;
        Save();
        return true;
    }

    /// <summary>
    /// 把用户自选的图片以标准 <c>icon.png</c> 写入实例目录（<c>versions/&lt;id&gt;/icon.png</c>），
    /// 与其他启动器通用。写盘采用临时文件原子替换，并清掉预设与屏蔽指纹。
    /// </summary>
    public bool SetCustomIconBytes(Instance instance, byte[] pngBytes)
    {
        if (pngBytes.Length == 0) return false;
        var target = IconPathFor(instance);
        var temp = target + ".tmp";
        try
        {
            NclPaths.EnsureDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(temp, pngBytes);
            File.Move(temp, target, overwrite: true);
        }
        catch (Exception)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            return false;
        }

        instance.IconPreset = null;
        instance.DismissedIcon = null;
        AttachIconPath(instance);
        Save();
        return true;
    }

    /// <summary>
    /// 清掉实例图标，回落到加载器标志 / 方块。<c>icon.png</c> 删掉；外部只读图标删不得，
    /// 改成记下它现在的指纹（见 <see cref="Instance.DismissedIcon"/>）。本来就没有也算成功。
    /// </summary>
    public bool ClearIcon(Instance instance)
    {
        try
        {
            DeleteIconFile(instance);
        }
        catch (Exception)
        {
            return false;
        }

        instance.IconPreset = null;

        var pclLogo = PclLogoPathFor(instance);
        instance.DismissedIcon = File.Exists(pclLogo) ? IconStamp(pclLogo) : null;

        AttachIconPath(instance);
        Save();
        return true;
    }

    private void DeleteIconFile(Instance instance)
    {
        var path = IconPathFor(instance);
        if (File.Exists(path)) File.Delete(path);
    }

    public static bool IsValidId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && SanitizeId(id!) == id;

    public static string SanitizeId(string raw)
    {
        var cleaned = new string(raw.Trim().Where(c => !InvalidIdCharacters.Contains(c)).ToArray());
        return cleaned.TrimEnd('.', ' ');
    }

    private IEnumerable<string> ScanFolders()
    {
        var versionsRoot = NclPaths.VersionsDirectory(_gameRoot);
        if (!Directory.Exists(versionsRoot)) yield break;

        foreach (var directory in Directory.GetDirectories(versionsRoot))
        {
            var id = Path.GetFileName(directory);
            // A folder only counts as an instance once its version JSON has landed.
            if (_repository.ProfileExists(id)) yield return id;
        }
    }

    private Instance Describe(string id)
    {
        var instance = new Instance { Id = id, DisplayName = id, VersionId = id, CreatedAt = DirectoryCreationTime(id) };

        try
        {
            var raw = File.ReadAllText(_repository.ProfilePathOf(id));
            instance.Loader = DetectLoader(id, raw);

            var resolved = _repository.Load(id);
            instance.VersionId = VersionMetadataHelper.ResolveMinecraftVersion(resolved, id);
            instance.Loader = WithLoaderVersion(instance.Loader, resolved, instance.VersionId);
        }
        catch (Exception)
        {
            // A half-written JSON still deserves a card so the user can delete it.
        }

        return instance;
    }

    /// <summary>
    ///     老版本扫描落盘的整合包实例可能把实例目录名写进了 <see cref="Instance.VersionId"/>，
    ///     或在 <see cref="Instance.Loader"/> 里带上了 MC 版本号前缀（如 <c>Forge 1.16.5-36.2.20</c>）。
    ///     启动时从版本 JSON 重算一次，不覆盖用户改过的名字或配置。
    /// </summary>
    private void RefreshStaleVersionTags(Instance existing)
    {
        var versionLooksLikeId = string.Equals(existing.VersionId, existing.Id, StringComparison.OrdinalIgnoreCase);
        var loaderHasPrefixedVersion =
            (!string.IsNullOrWhiteSpace(existing.VersionId) &&
             existing.Loader.Contains(" " + existing.VersionId + "-", StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(existing.Id) &&
             existing.Loader.Contains(" " + existing.Id + "-", StringComparison.OrdinalIgnoreCase));
        if (!versionLooksLikeId && !loaderHasPrefixedVersion) return;

        try
        {
            var resolved = _repository.Load(existing.Id);
            var mcVersion = VersionMetadataHelper.ResolveMinecraftVersion(resolved, existing.VersionId);

            if (string.Equals(existing.VersionId, existing.Id, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(mcVersion) &&
                !string.Equals(mcVersion, existing.VersionId, StringComparison.OrdinalIgnoreCase))
            {
                existing.VersionId = mcVersion;
            }

            if (VersionMetadataHelper.FindLoader(resolved) is { Version.Length: > 0 } detected)
            {
                var kind = existing.Loader.Split(' ')[0];
                if (!string.IsNullOrWhiteSpace(kind) && kind != "原版")
                {
                    existing.Loader = WithLoaderVersion(kind, resolved, existing.VersionId);
                }
            }
        }
        catch (Exception)
        {
            // 版本 JSON 缺损时保留已存元数据。
        }
    }

    /// <summary>
    ///     把盘上的图标文件挂到实例上；没有（或那一份正是用户「恢复默认」掉的）就清空，让界面回落到
    ///     加载器标志 / 方块。文件是唯一状态，所以这里每次都按盘上的情况重算，不做缓存。
    /// </summary>
    private void AttachIconPath(Instance instance) => instance.IconPath = ResolveIconPath(instance);

    /// <summary>
    ///     盘上该当图标的那个文件：<c>icon.png</c> 优先，没有才是外部只读图标。
    ///     都没有、或者找到的那一份已被「恢复默认」掉，返回 <c>null</c>。
    /// </summary>
    private string? ResolveIconPath(Instance instance)
    {
        var icon = IconPathFor(instance);
        if (!File.Exists(icon)) icon = PclLogoPathFor(instance);
        if (!File.Exists(icon)) return null;

        // 指纹只会是外部只读图标那份的（见 ClearIcon）；icon.png 恢复默认就被删了，重生的是新文件。
        var current = IconStamp(icon);
        return current is not null && current == instance.DismissedIcon ? null : icon;
    }

    /// <summary>
    ///     卡片的 tag 写「Fabric 0.16.10」这样的整串，加载器筛选按种类分组，所以版本号纯粹是显示 ——
    ///     库里没有那条坐标（比如只装了 OptiFine）就原样留着种类名。
    /// </summary>
    private static string WithLoaderVersion(string kind, ResolvedVersion resolved, string mcVersion)
    {
        var version = VersionMetadataHelper.FindLoader(resolved)?.Version;
        if (string.IsNullOrWhiteSpace(version)) return kind;

        if (!string.IsNullOrWhiteSpace(mcVersion))
        {
            var prefix = mcVersion + "-";
            if (version.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) version = version[prefix.Length..];
        }

        var rootPrefix = resolved.RootVersionId + "-";
        if (version.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) version = version[rootPrefix.Length..];

        return version.Length == 0 ? kind : $"{kind} {version}";
    }

    private static string DetectLoader(string id, string json)
    {
        var haystack = id + "\n" + json;
        if (haystack.Contains("neoforge", StringComparison.OrdinalIgnoreCase)) return "NeoForge";
        if (haystack.Contains("fabric-loader", StringComparison.OrdinalIgnoreCase)) return "Fabric";
        if (haystack.Contains("quilt-loader", StringComparison.OrdinalIgnoreCase)) return "Quilt";
        if (haystack.Contains("optifine", StringComparison.OrdinalIgnoreCase)) return "OptiFine";
        if (haystack.Contains("forge", StringComparison.OrdinalIgnoreCase)) return "Forge";
        return "原版";
    }

    private DateTime DirectoryCreationTime(string id)
    {
        try
        {
            return Directory.GetCreationTime(_repository.DirectoryOf(id));
        }
        catch (Exception)
        {
            return DateTime.Now;
        }
    }

    private MetadataDocument ReadDocument()
    {
        try
        {
            if (!File.Exists(_metadataPath)) return new MetadataDocument();
            return NclJson.Deserialize<MetadataDocument>(File.ReadAllText(_metadataPath)) ?? new MetadataDocument();
        }
        catch (Exception)
        {
            return new MetadataDocument();
        }
    }

    private List<Instance> ReadMetadata() =>
        ReadDocument().Folders.FirstOrDefault(f => Owns(f.Path))?.Instances ?? new List<Instance>();

    private bool Owns(string? path) =>
        string.Equals(NclPaths.NormaliseGameRoot(path), _gameRoot, StringComparison.OrdinalIgnoreCase);

    private static int CountMods(string gameDirectory)
    {
        var mods = Path.Combine(gameDirectory, "mods");
        if (!Directory.Exists(mods)) return 0;

        try
        {
            return Directory.EnumerateFiles(mods, "*", SearchOption.TopDirectoryOnly)
                .Count(file => ModFileExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private sealed class MetadataDocument
    {
        /// <summary>旧格式：不分目录的一整份，只由 <see cref="AdoptLegacyMetadata"/> 读一次。</summary>
        public List<Instance> Instances { get; set; } = new();

        public List<FolderMetadata> Folders { get; set; } = new();
    }

    private sealed class FolderMetadata
    {
        public string Path { get; set; } = "";
        public List<Instance> Instances { get; set; } = new();
    }
}
