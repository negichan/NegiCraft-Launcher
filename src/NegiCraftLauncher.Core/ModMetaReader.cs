using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace NegiCraftLauncher.Core;

/// <summary>从 mod jar 里解析出的显示信息：真实的模组名、版本与包内图标路径（没有就退回文件名/占位图标）。</summary>
public sealed record ModMeta(string Name, string? Version, string? IconEntry = null);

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
        if (ReadFabric(zip) is { } fabric) return fabric;
        if (ReadQuilt(zip) is { } quilt) return quilt;
        if (ReadModsToml(zip) is { } toml) return toml;
        if (ReadMcModInfo(zip) is { } legacy) return legacy;
        return null;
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
            return new ModMeta(name, version, icon);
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
            return new ModMeta(name, version, icon);
        }
        catch { return null; }
    }

    private static ModMeta? ReadModsToml(ZipArchive zip)
    {
        var entry = zip.GetEntry("META-INF/mods.toml");
        if (entry is null) return null;
        try
        {
            // 取第一个 [[mods]] 块里的 modId / displayName / version / logoFile，
            // 同时兼容把 logoFile 写在文件顶层（[[mods]] 之前）的 Forge 模组。
            string? id = null, displayName = null, version = null, topLogo = null, modLogo = null;
            var inModsBlock = false;
            foreach (var raw in OpenText(entry).Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (line.StartsWith("[[mods]]", StringComparison.Ordinal))
                {
                    if (inModsBlock) break;
                    inModsBlock = true;
                    continue;
                }
                if (line.StartsWith('[') && inModsBlock) break;

                if (!line.Contains('=')) continue;
                var value = TomlValue(line);
                if (value is null) continue;

                var key = TomlKey(line);
                if (!inModsBlock)
                {
                    if (string.Equals(key, "logoFile", StringComparison.Ordinal)) topLogo ??= value;
                    continue;
                }

                if (string.Equals(key, "displayName", StringComparison.Ordinal)) displayName ??= value;
                else if (string.Equals(key, "modId", StringComparison.Ordinal)) id ??= value;
                else if (string.Equals(key, "version", StringComparison.Ordinal)) version ??= value;
                else if (string.Equals(key, "logoFile", StringComparison.Ordinal)) modLogo ??= value;
            }

            var name = displayName ?? id;
            if (name is null) return null;

            var cleanVer = CleanVersion(version, zip);
            var icon = ExtractVerifiedIcon(zip, modLogo ?? topLogo, id);
            return new ModMeta(name, cleanVer, icon);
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
            return new ModMeta(name, version, icon);
        }
        catch { return null; }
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

    private static byte[]? ReadEntryBytes(ZipArchiveEntry entry)
    {
        if (entry.Length <= 0 || entry.Length > MaxIconBytes) return null;
        using var stream = entry.Open();
        using var ms = new MemoryStream((int)Math.Min(entry.Length, MaxIconBytes));
        var buffer = new byte[8192];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (ms.Length + read > MaxIconBytes) return null;
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static byte[]? ReadFileBytesBounded(string path)
    {
        if (!File.Exists(path)) return null;
        var fi = new FileInfo(path);
        if (fi.Length <= 0 || fi.Length > MaxIconBytes) return null;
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
