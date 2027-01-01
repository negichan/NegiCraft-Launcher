using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NegiCraftLauncher.Core;

/// <summary>从 mod jar 里解析出的显示信息：真实的模组名、版本、包内图标与可选元数据（ID/简介/作者/依赖）。</summary>
public sealed record ModMeta(
    string Name,
    string? Version,
    string? IconEntry = null,
    string? Id = null,
    string? Description = null,
    IReadOnlyList<string>? Authors = null,
    IReadOnlyList<string>? Depends = null);

/// <summary>从世界存档 <c>level.dat</c> 读取的基础信息。</summary>
public sealed record WorldMeta(
    string? DisplayName,
    string? GameModeLabel,
    string? VersionName,
    DateTime? LastPlayed,
    long? Seed = null,
    string? DifficultyLabel = null,
    long? TimeTicks = null,
    string? SpawnText = null,
    bool? AllowCommands = null,
    bool? DifficultyLocked = null,
    string? GeneratorType = null,
    int? EnabledDatapacksCount = null);

/// <summary>
/// 模组 jar、资源包与世界存档的本地元数据 / 图标读取器。
/// 模组清单按常见程度依次尝试：
/// <c>fabric.mod.json</c> → <c>quilt.mod.json</c> → <c>META-INF/mods.toml</c>（Forge 1.13+）
/// → <c>mcmod.info</c>（Forge 1.12-）。全都没有（或 jar 坏了）返回 null，调用方退回文件名。
///
/// <para>只读 zip 目录里的极小条目，不解压整包、不校验签名、不抛异常。</para>
/// </summary>
public static class ModMetaReader
{
    private const int MaxIconBytes = 4 * 1024 * 1024;
    private const int MaxMetaBytes = 256 * 1024;
    private static readonly Regex FormattingCodeRegex = new(
        @"§(?:[xX](?:§[0-9a-fA-F]){6}|[0-9a-fA-Fk-oK-OrR])",
        RegexOptions.Compiled);
    private static readonly Regex MultiSpaceRegex = new(@"\s+", RegexOptions.Compiled);

    /// <summary>去掉 Minecraft 传统颜色与样式控制符（如 <c>§8</c>、<c>§l</c>、<c>§x§r§r...</c>）。</summary>
    public static string StripFormattingCodes(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return FormattingCodeRegex.Replace(text, "");
    }

    public static ModMeta? Read(string jarPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(jarPath);
            return Read(zip);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>单次打开 jar 同时读取元数据与图标字节，避免扫描列表时把每个 zip 打开两遍。</summary>
    public static (ModMeta? Meta, byte[]? IconBytes) ReadWithIcon(string jarPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(jarPath);
            var meta = Read(zip);
            var iconEntry = !string.IsNullOrWhiteSpace(meta?.IconEntry)
                ? meta.IconEntry
                : FindFallbackIconEntry(zip, modId: null);
            var entry = string.IsNullOrWhiteSpace(iconEntry) ? null : ResolveZipEntry(zip, iconEntry);
            var bytes = entry is null ? null : ReadEntryBytes(entry);
            return (meta, bytes);
        }
        catch
        {
            return (null, null);
        }
    }

    /// <summary>读取模组 jar 内的图标字节；<paramref name="iconEntry"/> 为空时按清单和常见文件名回落查找。</summary>
    public static byte[]? ReadIconBytes(string jarPath, string? iconEntry = null)
    {
        try
        {
            using var zip = ZipFile.OpenRead(jarPath);
            ZipArchiveEntry? entry = null;

            if (!string.IsNullOrWhiteSpace(iconEntry))
            {
                entry = ResolveZipEntry(zip, iconEntry);
            }

            if (entry is null)
            {
                var meta = Read(zip);
                var fallbackEntry = !string.IsNullOrWhiteSpace(meta?.IconEntry)
                    ? meta.IconEntry
                    : FindFallbackIconEntry(zip, modId: null);
                if (!string.IsNullOrWhiteSpace(fallbackEntry))
                {
                    entry = ResolveZipEntry(zip, fallbackEntry);
                }
            }

            return entry is null ? null : ReadEntryBytes(entry);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>单次读取资源包（目录或 .zip）的 <c>pack.mcmeta</c> 简介与 <c>pack.png</c> 图标。</summary>
    public static (string? Description, byte[]? IconBytes) ReadResourcePackInfo(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                var desc = ParsePackMcmetaDescription(ReadFileBytesBounded(Path.Combine(path, "pack.mcmeta"), MaxMetaBytes));
                var icon = ReadFileBytesBounded(Path.Combine(path, "pack.png"), MaxIconBytes);
                return (desc, icon);
            }

            if (File.Exists(path) && Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var zip = ZipFile.OpenRead(path);
                var mcmeta = ResolveZipEntry(zip, "pack.mcmeta");
                var desc = mcmeta is null ? null : ParsePackMcmetaDescription(ReadEntryBytes(mcmeta, MaxMetaBytes));
                var iconEntry = ResolveZipEntry(zip, "pack.png");
                var icon = iconEntry is null ? null : ReadEntryBytes(iconEntry, MaxIconBytes);
                return (desc, icon);
            }
        }
        catch { }

        return (null, null);
    }

    /// <summary>读取世界存档目录下的 <c>level.dat</c> 基础信息与 <c>icon.png</c> 图标。</summary>
    public static (WorldMeta? Meta, byte[]? IconBytes) ReadWorldInfo(string folderPath)
    {
        try
        {
            if (!Directory.Exists(folderPath)) return (null, null);
            var meta = ReadWorldMeta(Path.Combine(folderPath, "level.dat"));
            if (meta is not null && (meta.Seed is null || meta.GeneratorType is null))
            {
                var (extSeed, extGen) = ReadWorldGenSettings(Path.Combine(folderPath, "data", "minecraft", "world_gen_settings.dat"));
                if (meta.Seed is null && extSeed is not null || meta.GeneratorType is null && extGen is not null)
                {
                    meta = meta with
                    {
                        Seed = meta.Seed ?? extSeed,
                        GeneratorType = meta.GeneratorType ?? extGen,
                    };
                }
            }
            var icon = ReadFileBytesBounded(Path.Combine(folderPath, "icon.png"), MaxIconBytes);
            return (meta, icon);
        }
        catch
        {
            return (null, null);
        }
    }

    /// <summary>安全累加目录总字节数，遇到单个无权限或消失的文件直接跳过。</summary>
    public static long GetDirectorySize(string folderPath)
    {
        if (!Directory.Exists(folderPath)) return 0;
        long total = 0;
        var pending = new Stack<string>();
        pending.Push(folderPath);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            try
            {
                foreach (var file in Directory.EnumerateFiles(current))
                {
                    try { total += new FileInfo(file).Length; } catch { }
                }
                foreach (var sub in Directory.EnumerateDirectories(current))
                {
                    pending.Push(sub);
                }
            }
            catch { }
        }
        return total;
    }

    private static string? ParsePackMcmetaDescription(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0) return null;
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            if (!doc.RootElement.TryGetProperty("pack", out var pack) ||
                pack.ValueKind != JsonValueKind.Object ||
                !pack.TryGetProperty("description", out var desc))
            {
                return null;
            }

            var sb = new StringBuilder();
            AppendTextComponent(desc, sb);
            var cleaned = StripPrivateUse(StripFormattingCodes(sb.ToString()));
            cleaned = MultiSpaceRegex.Replace(cleaned, " ").Trim();
            return cleaned.Length > 0 ? cleaned : null;
        }
        catch
        {
            return null;
        }
    }

    private static string StripPrivateUse(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        StringBuilder? sb = null;
        foreach (var rune in text.EnumerateRunes())
        {
            var v = rune.Value;
            var isPua = (v >= 0xE000 && v <= 0xF8FF) || (v >= 0xF0000 && v <= 0xFFFFD) || (v >= 0x100000 && v <= 0x10FFFD);
            if (isPua)
            {
                sb ??= new StringBuilder(text.Length);
                if (sb.Length == 0 && text.Length > 0)
                {
                    // Copy everything before first PUA rune
                    foreach (var prev in text.EnumerateRunes())
                    {
                        if (prev == rune) break;
                        sb.Append(prev.ToString());
                    }
                }
                continue;
            }

            if (sb is not null) sb.Append(rune.ToString());
        }

        return sb is null ? text : sb.ToString();
    }

    private static void AppendTextComponent(JsonElement element, StringBuilder sb)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                sb.Append(element.GetString());
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    AppendTextComponent(item, sb);
                }
                break;
            case JsonValueKind.Object:
                if (element.TryGetProperty("text", out var text))
                {
                    AppendTextComponent(text, sb);
                }
                else if (element.TryGetProperty("fallback", out var fallback))
                {
                    AppendTextComponent(fallback, sb);
                }
                if (element.TryGetProperty("extra", out var extra))
                {
                    AppendTextComponent(extra, sb);
                }
                break;
        }
    }

    private static WorldMeta? ReadWorldMeta(string levelDatPath)
    {
        if (!File.Exists(levelDatPath)) return null;
        try
        {
            using var fs = File.OpenRead(levelDatPath);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var ms = new MemoryStream();
            var buf = new byte[8192];
            int read;
            while ((read = gz.Read(buf, 0, buf.Length)) > 0)
            {
                if (ms.Length + read > MaxIconBytes) return null;
                ms.Write(buf, 0, read);
            }

            var data = ms.ToArray();
            var pos = 0;
            if (ReadByte(data, ref pos) != 10) return null; // Root must be TAG_Compound
            SkipString(data, ref pos); // Root name

            string? levelName = null;
            int? gameType = null;
            byte? hardcore = null;
            byte? difficulty = null;
            string? difficultyName = null;
            byte? difficultyLocked = null;
            long? seed = null;
            long? timeTicks = null;
            int? spawnX = null, spawnY = null, spawnZ = null;
            bool? allowCommands = null;
            string? generatorType = null;
            int? enabledDatapacks = null;
            string? versionName = null;
            long? lastPlayedMs = null;

            while (pos < data.Length)
            {
                var tagType = ReadByte(data, ref pos);
                if (tagType == 0) break;
                var name = ReadString(data, ref pos);
                if (tagType == 10 && name == "Data")
                {
                    while (pos < data.Length)
                    {
                        var childType = ReadByte(data, ref pos);
                        if (childType == 0) break;
                        var childName = ReadString(data, ref pos);
                        if (childType == 8 && childName == "LevelName")
                        {
                            levelName = ReadString(data, ref pos);
                        }
                        else if (childType == 3 && childName == "GameType")
                        {
                            gameType = ReadInt32(data, ref pos);
                        }
                        else if (childType == 1 && childName == "hardcore")
                        {
                            hardcore = ReadByte(data, ref pos);
                        }
                        else if (childType == 1 && childName == "Difficulty")
                        {
                            difficulty = ReadByte(data, ref pos);
                        }
                        else if (childType == 1 && childName == "DifficultyLocked")
                        {
                            difficultyLocked = ReadByte(data, ref pos);
                        }
                        else if (childType == 1 && childName == "allowCommands")
                        {
                            allowCommands = ReadByte(data, ref pos) != 0;
                        }
                        else if (childType == 3 && childName == "SpawnX")
                        {
                            spawnX = ReadInt32(data, ref pos);
                        }
                        else if (childType == 3 && childName == "SpawnY")
                        {
                            spawnY = ReadInt32(data, ref pos);
                        }
                        else if (childType == 3 && childName == "SpawnZ")
                        {
                            spawnZ = ReadInt32(data, ref pos);
                        }
                        else if (childType == 10 && childName == "spawn")
                        {
                            while (pos < data.Length)
                            {
                                var st = ReadByte(data, ref pos);
                                if (st == 0) break;
                                var sn = ReadString(data, ref pos);
                                if (st == 11 && sn == "pos")
                                {
                                    var len = ReadInt32(data, ref pos);
                                    if (len == 3)
                                    {
                                        spawnX = ReadInt32(data, ref pos);
                                        spawnY = ReadInt32(data, ref pos);
                                        spawnZ = ReadInt32(data, ref pos);
                                    }
                                    else
                                    {
                                        pos += len * 4;
                                    }
                                }
                                else
                                {
                                    SkipPayload(data, ref pos, st);
                                }
                            }
                        }
                        else if (childType == 4 && childName == "RandomSeed")
                        {
                            seed ??= ReadInt64(data, ref pos);
                        }
                        else if (childType == 4 && childName == "Time")
                        {
                            timeTicks = ReadInt64(data, ref pos);
                        }
                        else if (childType == 10 && childName == "WorldGenSettings")
                        {
                            while (pos < data.Length)
                            {
                                var wt = ReadByte(data, ref pos);
                                if (wt == 0) break;
                                var wn = ReadString(data, ref pos);
                                if (wt == 4 && wn == "seed")
                                {
                                    seed = ReadInt64(data, ref pos);
                                }
                                else if (wt == 10 && wn == "dimensions")
                                {
                                    generatorType ??= ReadOverworldGeneratorType(data, ref pos);
                                }
                                else
                                {
                                    SkipPayload(data, ref pos, wt);
                                }
                            }
                        }
                        else if (childType == 10 && childName == "difficulty_settings")
                        {
                            while (pos < data.Length)
                            {
                                var dt = ReadByte(data, ref pos);
                                if (dt == 0) break;
                                var dn = ReadString(data, ref pos);
                                if (dt == 1 && dn == "hardcore")
                                {
                                    hardcore = ReadByte(data, ref pos);
                                }
                                else if (dt == 1 && dn == "locked")
                                {
                                    difficultyLocked = ReadByte(data, ref pos);
                                }
                                else if (dt == 8 && dn == "difficulty")
                                {
                                    difficultyName = ReadString(data, ref pos);
                                }
                                else
                                {
                                    SkipPayload(data, ref pos, dt);
                                }
                            }
                        }
                        else if (childType == 10 && childName == "DataPacks")
                        {
                            while (pos < data.Length)
                            {
                                var pt = ReadByte(data, ref pos);
                                if (pt == 0) break;
                                var pn = ReadString(data, ref pos);
                                if (pt == 9 && pn == "Enabled")
                                {
                                    var elemType = ReadByte(data, ref pos);
                                    var count = ReadInt32(data, ref pos);
                                    enabledDatapacks = count;
                                    for (var i = 0; i < count; i++) SkipPayload(data, ref pos, elemType);
                                }
                                else
                                {
                                    SkipPayload(data, ref pos, pt);
                                }
                            }
                        }
                        else if (childType == 4 && childName == "LastPlayed")
                        {
                            lastPlayedMs = ReadInt64(data, ref pos);
                        }
                        else if (childType == 10 && childName == "Version")
                        {
                            while (pos < data.Length)
                            {
                                var vt = ReadByte(data, ref pos);
                                if (vt == 0) break;
                                var vn = ReadString(data, ref pos);
                                if (vt == 8 && vn == "Name")
                                {
                                    versionName = ReadString(data, ref pos);
                                }
                                else
                                {
                                    SkipPayload(data, ref pos, vt);
                                }
                            }
                        }
                        else
                        {
                            SkipPayload(data, ref pos, childType);
                        }
                    }
                    break;
                }

                SkipPayload(data, ref pos, tagType);
            }

            var modeLabel = hardcore == 1
                ? "极限"
                : gameType switch
                {
                    0 => "生存",
                    1 => "创造",
                    2 => "冒险",
                    3 => "旁观",
                    _ => null,
                };

            var difficultyLabel = difficulty switch
            {
                0 => "和平",
                1 => "简单",
                2 => "普通",
                3 => "困难",
                _ => difficultyName?.ToLowerInvariant() switch
                {
                    "peaceful" => "和平",
                    "easy" => "简单",
                    "normal" => "普通",
                    "hard" => "困难",
                    _ => null,
                },
            };

            DateTime? lastPlayed = lastPlayedMs is > 0 and < 4102444800000L
                ? DateTimeOffset.FromUnixTimeMilliseconds(lastPlayedMs.Value).LocalDateTime
                : null;

            var cleanedName = string.IsNullOrWhiteSpace(levelName)
                ? null
                : StripFormattingCodes(levelName).Trim();
            var cleanedVer = string.IsNullOrWhiteSpace(versionName)
                ? null
                : versionName!.Trim();
            var spawnText = spawnX.HasValue && spawnY.HasValue && spawnZ.HasValue
                ? $"{spawnX.Value}, {spawnY.Value}, {spawnZ.Value}"
                : null;

            return new WorldMeta(
                cleanedName,
                modeLabel,
                cleanedVer,
                lastPlayed,
                seed,
                difficultyLabel,
                timeTicks,
                spawnText,
                allowCommands,
                difficultyLocked.HasValue ? difficultyLocked.Value != 0 : null,
                generatorType,
                enabledDatapacks);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Minecraft 26.1+ 将世界生成设置与种子从 level.dat 拆分到了 data/minecraft/world_gen_settings.dat。</summary>
    private static (long? Seed, string? GeneratorType) ReadWorldGenSettings(string path)
    {
        if (!File.Exists(path)) return (null, null);
        try
        {
            using var fs = File.OpenRead(path);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var ms = new MemoryStream();
            var buf = new byte[4096];
            int read;
            while ((read = gz.Read(buf, 0, buf.Length)) > 0)
            {
                if (ms.Length + read > MaxIconBytes) return (null, null);
                ms.Write(buf, 0, read);
            }

            var data = ms.ToArray();
            var pos = 0;
            if (ReadByte(data, ref pos) != 10) return (null, null);
            SkipString(data, ref pos);

            long? seed = null;
            string? generatorType = null;
            while (pos < data.Length)
            {
                var tagType = ReadByte(data, ref pos);
                if (tagType == 0) break;
                var name = ReadString(data, ref pos);
                if (tagType == 4 && name == "seed")
                {
                    seed ??= ReadInt64(data, ref pos);
                }
                else if (tagType == 10 && name == "dimensions")
                {
                    generatorType ??= ReadOverworldGeneratorType(data, ref pos);
                }
                else if (tagType == 10 && name == "data")
                {
                    while (pos < data.Length)
                    {
                        var dt = ReadByte(data, ref pos);
                        if (dt == 0) break;
                        var dn = ReadString(data, ref pos);
                        if (dt == 4 && dn == "seed")
                        {
                            seed ??= ReadInt64(data, ref pos);
                        }
                        else if (dt == 10 && dn == "dimensions")
                        {
                            generatorType ??= ReadOverworldGeneratorType(data, ref pos);
                        }
                        else
                        {
                            SkipPayload(data, ref pos, dt);
                        }
                    }
                    break;
                }
                else
                {
                    SkipPayload(data, ref pos, tagType);
                }
            }
            return (seed, generatorType);
        }
        catch
        {
            return (null, null);
        }
    }

    private static string? ReadOverworldGeneratorType(byte[] data, ref int pos)
    {
        string? genType = null;
        while (pos < data.Length)
        {
            var dt = ReadByte(data, ref pos);
            if (dt == 0) break;
            var dn = ReadString(data, ref pos);
            if (dt == 10 && dn == "minecraft:overworld")
            {
                while (pos < data.Length)
                {
                    var ot = ReadByte(data, ref pos);
                    if (ot == 0) break;
                    var on = ReadString(data, ref pos);
                    if (ot == 10 && on == "generator")
                    {
                        while (pos < data.Length)
                        {
                            var gt = ReadByte(data, ref pos);
                            if (gt == 0) break;
                            var gn = ReadString(data, ref pos);
                            if (gt == 8 && gn == "type")
                            {
                                genType = ReadString(data, ref pos);
                            }
                            else
                            {
                                SkipPayload(data, ref pos, gt);
                            }
                        }
                    }
                    else
                    {
                        SkipPayload(data, ref pos, ot);
                    }
                }
            }
            else
            {
                SkipPayload(data, ref pos, dt);
            }
        }
        return genType;
    }

    private static byte ReadByte(byte[] data, ref int pos) => data[pos++];

    private static int ReadInt16BE(byte[] data, ref int pos)
    {
        var value = (data[pos] << 8) | data[pos + 1];
        pos += 2;
        return value;
    }

    private static int ReadInt32(byte[] data, ref int pos)
    {
        var value = (data[pos] << 24) | (data[pos + 1] << 16) | (data[pos + 2] << 8) | data[pos + 3];
        pos += 4;
        return value;
    }

    private static long ReadInt64(byte[] data, ref int pos)
    {
        long value = 0;
        for (var i = 0; i < 8; i++)
        {
            value = (value << 8) | data[pos + i];
        }
        pos += 8;
        return value;
    }

    private static string ReadString(byte[] data, ref int pos)
    {
        var len = ReadInt16BE(data, ref pos);
        var text = Encoding.UTF8.GetString(data, pos, len);
        pos += len;
        return text;
    }

    private static void SkipString(byte[] data, ref int pos)
    {
        var len = ReadInt16BE(data, ref pos);
        pos += len;
    }

    private static void SkipPayload(byte[] data, ref int pos, byte tagType)
    {
        switch (tagType)
        {
            case 1: pos += 1; break; // Byte
            case 2: pos += 2; break; // Short
            case 3: pos += 4; break; // Int
            case 4: pos += 8; break; // Long
            case 5: pos += 4; break; // Float
            case 6: pos += 8; break; // Double
            case 7:
            {
                var len = ReadInt32(data, ref pos);
                pos += len;
                break; // Byte_Array
            }
            case 8: SkipString(data, ref pos); break; // String
            case 9: // List
                var elemType = ReadByte(data, ref pos);
                var count = ReadInt32(data, ref pos);
                for (var i = 0; i < count; i++) SkipPayload(data, ref pos, elemType);
                break;
            case 10: // Compound
                while (true)
                {
                    var childType = ReadByte(data, ref pos);
                    if (childType == 0) break;
                    SkipString(data, ref pos);
                    SkipPayload(data, ref pos, childType);
                }
                break;
            case 11:
            {
                var len = ReadInt32(data, ref pos);
                pos += len * 4;
                break; // Int_Array
            }
            case 12:
            {
                var len = ReadInt32(data, ref pos);
                pos += len * 8;
                break; // Long_Array
            }
            default: throw new InvalidDataException($"Unknown NBT tag {tagType}");
        }
    }

    /// <summary>读取资源包（目录或 .zip）根目录的 <c>pack.png</c>。</summary>
    public static byte[]? ReadResourcePackIconBytes(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                var file = Path.Combine(path, "pack.png");
                return ReadFileBytesBounded(file);
            }

            if (File.Exists(path) && Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var zip = ZipFile.OpenRead(path);
                var entry = ResolveZipEntry(zip, "pack.png");
                return entry is null ? null : ReadEntryBytes(entry);
            }
        }
        catch { }

        return null;
    }

    /// <summary>读取世界存档目录下的 <c>icon.png</c>。</summary>
    public static byte[]? ReadWorldIconBytes(string folderPath)
    {
        try
        {
            if (!Directory.Exists(folderPath)) return null;
            return ReadFileBytesBounded(Path.Combine(folderPath, "icon.png"));
        }
        catch
        {
            return null;
        }
    }

    private static ModMeta? Read(ZipArchive zip)
    {
        var fabric = ReadFabric(zip);
        if (fabric is not null && !IsWrongLoaderStub(fabric)) return fabric;

        var quilt = ReadQuilt(zip);
        if (quilt is not null && !IsWrongLoaderStub(quilt)) return quilt;

        var toml = ReadModsToml(zip);
        if (toml is not null && !IsWrongLoaderStub(toml)) return toml;

        var legacy = ReadMcModInfo(zip);
        if (legacy is not null && !IsWrongLoaderStub(legacy)) return legacy;

        return fabric ?? quilt ?? toml ?? legacy;
    }

    private static bool IsWrongLoaderStub(ModMeta meta)
    {
        if (!string.IsNullOrEmpty(meta.Id) && meta.Id.Contains("wrongloader", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.IsNullOrEmpty(meta.Version))
        {
            var v = meta.Version;
            if (v.Contains("not a fabric", StringComparison.OrdinalIgnoreCase)
                || v.Contains("not a quilt", StringComparison.OrdinalIgnoreCase)
                || v.Contains("not a forge", StringComparison.OrdinalIgnoreCase)
                || v.Contains("not a neoforge", StringComparison.OrdinalIgnoreCase)
                || v.Contains("wrong loader", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static ModMeta? ReadFabric(ZipArchive zip)
    {
        var entry = zip.GetEntry("fabric.mod.json");
        if (entry is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(OpenText(entry));
            var root = doc.RootElement;
            var id = String(root, "id");
            var name = String(root, "name") ?? id;
            if (name is null) return null;

            var version = CleanVersion(String(root, "version"), zip);
            var icon = ExtractVerifiedIcon(zip, ReadIconValue(root, "icon"), id);
            var desc = String(root, "description");
            var authors = ReadAuthors(root, "authors");
            var depends = ReadDependencyKeys(root, "depends");
            return new ModMeta(name, version, icon, id, desc, authors, depends);
        }
        catch { return null; }
    }

    private static ModMeta? ReadQuilt(ZipArchive zip)
    {
        var entry = zip.GetEntry("quilt.mod.json");
        if (entry is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(OpenText(entry));
            var root = doc.RootElement;
            if (!root.TryGetProperty("quiltLoader", out var loader)) return null;

            var id = String(loader, "id");
            var hasMeta = loader.TryGetProperty("metadata", out var metadata);
            var name = hasMeta ? String(metadata, "name") : null;
            name ??= id;
            if (name is null) return null;

            var version = CleanVersion(String(loader, "version"), zip);
            var rawIcon = hasMeta ? ReadIconValue(metadata, "icon") : null;
            var icon = ExtractVerifiedIcon(zip, rawIcon, id);
            var desc = hasMeta ? String(metadata, "description") : null;
            var authors = hasMeta ? ReadQuiltContributors(metadata) : null;
            var depends = ReadQuiltDepends(loader);
            return new ModMeta(name, version, icon, id, desc, authors, depends);
        }
        catch { return null; }
    }

    private static ModMeta? ReadModsToml(ZipArchive zip)
    {
        var entry = zip.GetEntry("META-INF/mods.toml") ?? zip.GetEntry("META-INF/neoforge.mods.toml");
        if (entry is null) return null;
        try
        {
            // 取第一个 [[mods]] 块里的 modId / displayName / version / logoFile，
            // 同时解析 [[dependencies.*]] 中的必选依赖，兼容顶层 logoFile。
            string? id = null, displayName = null, version = null, topLogo = null, modLogo = null, description = null;
            List<string>? authorsList = null;
            var depends = new List<string>();
            var depSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var section = ""; // "", "mod", "modDone", "dep"
            string? curDepId = null;
            bool curDepRequired = true;

            void FlushDep()
            {
                if (!string.IsNullOrWhiteSpace(curDepId) && curDepRequired && depSeen.Add(curDepId))
                {
                    depends.Add(curDepId);
                }
                curDepId = null;
                curDepRequired = true;
            }

            foreach (var raw in OpenText(entry).Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (line.StartsWith("[[mods]]", StringComparison.Ordinal))
                {
                    FlushDep();
                    section = string.IsNullOrEmpty(id) && string.IsNullOrEmpty(displayName) ? "mod" : "modDone";
                    continue;
                }
                if (line.StartsWith("[[dependencies", StringComparison.Ordinal))
                {
                    FlushDep();
                    section = "dep";
                    continue;
                }
                if (line.StartsWith('['))
                {
                    FlushDep();
                    section = "other";
                    continue;
                }

                if (!line.Contains('=')) continue;
                var value = TomlValue(line);
                if (value is null) continue;
                var key = TomlKey(line);

                if (section == "")
                {
                    if (string.Equals(key, "logoFile", StringComparison.Ordinal)) topLogo ??= value;
                    continue;
                }

                if (section == "mod")
                {
                    if (string.Equals(key, "displayName", StringComparison.Ordinal)) displayName ??= value;
                    else if (string.Equals(key, "modId", StringComparison.Ordinal)) id ??= value;
                    else if (string.Equals(key, "version", StringComparison.Ordinal)) version ??= value;
                    else if (string.Equals(key, "logoFile", StringComparison.Ordinal)) modLogo ??= value;
                    else if (string.Equals(key, "description", StringComparison.Ordinal)) description ??= value;
                    else if (string.Equals(key, "authors", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(value))
                    {
                        authorsList = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                    }
                }
                else if (section == "dep")
                {
                    if (string.Equals(key, "modId", StringComparison.Ordinal)) curDepId = value.Trim();
                    else if (string.Equals(key, "mandatory", StringComparison.Ordinal))
                        curDepRequired = !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
                    else if (string.Equals(key, "type", StringComparison.Ordinal))
                        curDepRequired = string.Equals(value, "required", StringComparison.OrdinalIgnoreCase);
                }
            }
            FlushDep();

            var name = displayName ?? id;
            if (name is null) return null;

            var cleanVer = CleanVersion(version, zip);
            var icon = ExtractVerifiedIcon(zip, modLogo ?? topLogo, id);
            return new ModMeta(
                name,
                cleanVer,
                icon,
                id,
                description,
                authorsList is { Count: > 0 } ? authorsList : null,
                depends.Count > 0 ? depends : null);
        }
        catch { return null; }
    }

    private static ModMeta? ReadMcModInfo(ZipArchive zip)
    {
        var entry = zip.GetEntry("mcmod.info");
        if (entry is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(OpenText(entry));
            var root = doc.RootElement.ValueKind == JsonValueKind.Array
                ? (doc.RootElement.EnumerateArray().FirstOrDefault() is { } first ? (JsonElement?)first : null)
                : doc.RootElement;
            if (root is not { } element) return null;

            var id = String(element, "modid");
            var name = String(element, "name") ?? id;
            if (name is null) return null;

            var version = CleanVersion(String(element, "version"), zip);
            var icon = ExtractVerifiedIcon(zip, String(element, "logoFile"), id);
            var desc = String(element, "description");
            var authors = ReadAuthors(element, "authorList");
            return new ModMeta(name, version, icon, id, desc, authors);
        }
        catch { return null; }
    }

    private static IReadOnlyList<string>? ReadAuthors(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var prop) ||
            prop.ValueKind != JsonValueKind.Array)
            return null;

        var list = new List<string>();
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var s = item.GetString()?.Trim();
                if (!string.IsNullOrEmpty(s)) list.Add(s);
            }
            else if (item.ValueKind == JsonValueKind.Object && String(item, "name") is { } objName)
            {
                list.Add(objName);
            }
        }
        return list.Count > 0 ? list : null;
    }

    private static IReadOnlyList<string>? ReadQuiltContributors(JsonElement metadata)
    {
        if (!metadata.TryGetProperty("contributors", out var contrib) || contrib.ValueKind != JsonValueKind.Object)
            return null;
        var list = new List<string>();
        foreach (var prop in contrib.EnumerateObject())
        {
            if (!string.IsNullOrWhiteSpace(prop.Name)) list.Add(prop.Name.Trim());
        }
        return list.Count > 0 ? list : null;
    }

    private static IReadOnlyList<string>? ReadDependencyKeys(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var prop) ||
            prop.ValueKind != JsonValueKind.Object)
            return null;
        var list = new List<string>();
        foreach (var dep in prop.EnumerateObject())
        {
            if (!string.IsNullOrWhiteSpace(dep.Name)) list.Add(dep.Name.Trim());
        }
        return list.Count > 0 ? list : null;
    }

    private static IReadOnlyList<string>? ReadQuiltDepends(JsonElement loader)
    {
        if (!loader.TryGetProperty("depends", out var depends) || depends.ValueKind != JsonValueKind.Array)
            return null;
        var list = new List<string>();
        foreach (var dep in depends.EnumerateArray())
        {
            if (dep.ValueKind == JsonValueKind.Object && String(dep, "id") is { } depId)
                list.Add(depId);
        }
        return list.Count > 0 ? list : null;
    }

    private static string? CleanVersion(string? raw, ZipArchive zip)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        if (string.Equals(trimmed, "${file.jarVersion}", StringComparison.OrdinalIgnoreCase))
        {
            var manifestVer = ReadManifestVersion(zip);
            return string.IsNullOrWhiteSpace(manifestVer) || manifestVer.Contains("${", StringComparison.Ordinal)
                ? null
                : manifestVer;
        }
        return trimmed.Contains("${", StringComparison.Ordinal) ? null : trimmed;
    }

    private static string? ReadManifestVersion(ZipArchive zip)
    {
        var entry = zip.GetEntry("META-INF/MANIFEST.MF");
        if (entry is null) return null;
        try
        {
            foreach (var raw in OpenText(entry).Split('\n'))
            {
                var line = raw.Trim();
                const string prefix = "Implementation-Version:";
                if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    var val = line[prefix.Length..].Trim();
                    return string.IsNullOrWhiteSpace(val) ? null : val;
                }
            }
        }
        catch { }
        return null;
    }

    private static string? ReadIconValue(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
            return null;

        if (value.ValueKind == JsonValueKind.String)
            return value.GetString();

        // Fabric / Quilt 支持按像素尺寸分发的字典：优先挑 >= 64 中最接近的，否则取最大尺寸。
        if (value.ValueKind == JsonValueKind.Object)
        {
            string? bestGe64 = null;
            var bestGe64Size = int.MaxValue;
            string? largest = null;
            var largestSize = -1;

            foreach (var prop in value.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.String) continue;
                var path = prop.Value.GetString();
                if (string.IsNullOrWhiteSpace(path)) continue;

                if (int.TryParse(prop.Name, out var size))
                {
                    if (size >= 64 && size < bestGe64Size)
                    {
                        bestGe64Size = size;
                        bestGe64 = path;
                    }
                    if (size > largestSize)
                    {
                        largestSize = size;
                        largest = path;
                    }
                }
                else
                {
                    largest ??= path;
                }
            }

            return bestGe64 ?? largest;
        }

        return null;
    }

    private static string? ExtractVerifiedIcon(ZipArchive zip, string? declaredPath, string? modId)
    {
        if (!string.IsNullOrWhiteSpace(declaredPath) && ResolveZipEntry(zip, declaredPath) is { } declared)
            return declared.FullName;

        return FindFallbackIconEntry(zip, modId);
    }

    private static string? FindFallbackIconEntry(ZipArchive zip, string? modId)
    {
        if (!string.IsNullOrWhiteSpace(modId))
        {
            string[] modCandidates =
            [
                $"assets/{modId}/icon.png",
                $"assets/{modId}/logo.png",
            ];
            foreach (var candidate in modCandidates)
            {
                if (ResolveZipEntry(zip, candidate) is { } hit) return hit.FullName;
            }
        }

        foreach (var rootCandidate in new[] { "icon.png", "logo.png" })
        {
            if (ResolveZipEntry(zip, rootCandidate) is { } hit) return hit.FullName;
        }

        foreach (var entry in zip.Entries)
        {
            var full = entry.FullName.Replace('\\', '/');
            if (!full.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)) continue;
            if (!full.EndsWith("/icon.png", StringComparison.OrdinalIgnoreCase) &&
                !full.EndsWith("/logo.png", StringComparison.OrdinalIgnoreCase))
                continue;

            // 只认 assets/<modid>/(icon|logo).png 一层结构，避免抓到方块/GUI 贴图。
            var parts = full.Split('/');
            if (parts.Length == 3) return entry.FullName;
        }

        return null;
    }

    private static ZipArchiveEntry? ResolveZipEntry(ZipArchive zip, string rawPath)
    {
        var normalized = rawPath.Trim().Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal)) normalized = normalized[2..];
        normalized = normalized.TrimStart('/');
        if (normalized.Length == 0) return null;

        var exact = zip.GetEntry(normalized);
        if (exact is not null) return exact;

        foreach (var entry in zip.Entries)
        {
            if (string.Equals(entry.FullName.Replace('\\', '/'), normalized, StringComparison.OrdinalIgnoreCase))
                return entry;
        }

        return null;
    }

    private static byte[]? ReadEntryBytes(ZipArchiveEntry entry, int maxBytes = MaxIconBytes)
    {
        if (entry.Length <= 0 || entry.Length > maxBytes) return null;
        using var stream = entry.Open();
        using var ms = new MemoryStream((int)Math.Min(entry.Length, maxBytes));
        var buffer = new byte[8192];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (ms.Length + read > maxBytes) return null;
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static byte[]? ReadFileBytesBounded(string path, int maxBytes = MaxIconBytes)
    {
        if (!File.Exists(path)) return null;
        var fi = new FileInfo(path);
        if (fi.Length <= 0 || fi.Length > maxBytes) return null;
        return File.ReadAllBytes(path);
    }

    private static string OpenText(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string? String(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string TomlKey(string line)
    {
        var eq = line.IndexOf('=');
        return eq < 0 ? "" : line[..eq].Trim();
    }

    /// <summary>取 <c>key = "value"</c> 或 <c>key = 'value'</c> 里引号内的部分。</summary>
    private static string? TomlValue(string line)
    {
        var eq = line.IndexOf('=');
        if (eq < 0) return null;
        var rest = line[(eq + 1)..].Trim();
        if (rest.Length < 2) return null;
        var quote = rest[0];
        if (quote is not ('"' or '\'')) return null;
        var end = rest.IndexOf(quote, 1);
        return end > 1 ? rest[1..end] : null;
    }
}
