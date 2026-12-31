using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NegiCraftLauncher.Core.Localization;

namespace NegiCraftLauncher.Core.Launch;

public enum CrashActionKind
{
    None,
    AdjustMemory,
    OpenJavaSettings,
    OpenModsFolder,
    SearchModrinth,
    RepairInstance,
    CheckDrivers,
    DisableSuspectMods,
}

public sealed record CrashDiagnosis(
    string Category,
    string Summary,
    string Suggestion)
{
    public string RuleId { get; init; } = "generic";
    public string? Detail { get; init; }
    public string? MissingDependency { get; init; }
    public string? RequiredVersion { get; init; }
    public string? RequiringMod { get; init; }
    public IReadOnlyList<string> SuspectMods { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> KeyLines { get; init; } = Array.Empty<string>();
    public CrashActionKind PrimaryAction { get; init; } = CrashActionKind.None;

    public string CategoryKey => $"crash.{RuleId}.category";
    public string SummaryKey => $"crash.{RuleId}.summary";
    public string SuggestionKey => $"crash.{RuleId}.suggestion";

    public string GetLocalizedCategory(Loc? loc = null)
    {
        var l = loc ?? Loc.Current;
        var text = l.Get(CategoryKey);
        return text == CategoryKey ? Category : text;
    }

    public string GetLocalizedSummary(Loc? loc = null)
    {
        var l = loc ?? Loc.Current;
        var template = l.Get(SummaryKey);
        if (template == SummaryKey) return Summary;
        return string.IsNullOrWhiteSpace(Detail)
            ? template
            : string.Format(template, Detail);
    }

    public string GetLocalizedSuggestion(Loc? loc = null)
    {
        var l = loc ?? Loc.Current;
        var text = l.Get(SuggestionKey);
        return text == SuggestionKey ? Suggestion : text;
    }

    public static string FormatModDisplayName(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.Length == 0) return "";
        if (trimmed.Any(char.IsUpper)) return trimmed;
        return string.Join(' ', trimmed
            .Split(new[] { '_', '-' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => char.ToUpperInvariant(p[0]) + (p.Length > 1 ? p[1..] : "")));
    }
}

/// <summary>
/// Analyses Minecraft stdout/stderr or crash report text to produce structured, localizable
/// diagnostics along with suspect mods, missing dependencies, and suggested repair actions.
/// </summary>
public static partial class CrashAnalyzer
{
    public static CrashDiagnosis? Analyze(string? logText)
    {
        if (string.IsNullOrWhiteSpace(logText)) return null;

        var suspects = ExtractSuspectMods(logText);
        var keyLines = ExtractKeyLines(logText);

        if (logText.Contains("java.lang.OutOfMemoryError", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosis(
                "内存不足",
                "JVM 堆内存耗尽（OutOfMemoryError）。",
                "请在实例设置中适当调高最大内存分配，或减少大型模组/高分辨率材质包。")
            {
                RuleId = "oom",
                SuspectMods = suspects,
                KeyLines = keyLines,
                PrimaryAction = CrashActionKind.AdjustMemory,
            };
        }

        if (logText.Contains("UnsupportedClassVersionError", StringComparison.OrdinalIgnoreCase))
        {
            var classVer = ClassVersionPattern().Match(logText);
            var detail = classVer.Success ? $"class file version {classVer.Groups[1].Value}" : null;
            return new CrashDiagnosis(
                "Java 版本不匹配",
                "当前 Java 版本过低，无法加载游戏或模组字节码。",
                "请在设置 → Java 中切换到更高版本的运行时（1.20.5+ 通常需要 Java 21）。")
            {
                RuleId = "javaVersion",
                Detail = detail,
                SuspectMods = suspects,
                KeyLines = keyLines,
                PrimaryAction = CrashActionKind.OpenJavaSettings,
            };
        }

        if (logText.Contains("DuplicateModsFoundException", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("duplicate mod", StringComparison.OrdinalIgnoreCase))
        {
            var dupMatch = DuplicateModPattern().Match(logText);
            var detail = dupMatch.Success ? dupMatch.Groups[1].Value.Trim() : (suspects.Count > 0 ? string.Join(", ", suspects) : null);
            return new CrashDiagnosis(
                "存在重复模组",
                string.IsNullOrWhiteSpace(detail) ? "检测到同一模组存在多个重复文件。" : $"检测到重复模组：{detail}",
                "请打开模组目录，保留一个对应版本的 .jar 文件并移除旧版或重复副本。")
            {
                RuleId = "duplicateMod",
                Detail = detail,
                SuspectMods = suspects,
                KeyLines = keyLines,
                PrimaryAction = CrashActionKind.OpenModsFolder,
            };
        }

        var missingDep = ExtractMissingDependency(logText);
        if (missingDep is not null)
        {
            var depInfo = missingDep.Value;
            var modName = depInfo.Display;
            var searchId = depInfo.SearchTerm;
            var requiringMods = !string.IsNullOrWhiteSpace(depInfo.RequiringMod)
                ? new[] { depInfo.RequiringMod! }
                : suspects;
            return new CrashDiagnosis(
                "缺少前置模组",
                $"模组加载器报告依赖缺失：{modName}",
                "安装对应的前置模组或匹配版本后重新启动。")
            {
                RuleId = "missingDep",
                Detail = modName,
                MissingDependency = searchId,
                RequiredVersion = depInfo.RequiredVersion,
                RequiringMod = depInfo.RequiringMod,
                SuspectMods = requiringMods,
                KeyLines = keyLines,
                PrimaryAction = !string.IsNullOrWhiteSpace(searchId)
                    ? CrashActionKind.SearchModrinth
                    : CrashActionKind.OpenModsFolder,
            };
        }

        if (logText.Contains("ModResolutionException", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("Incompatible mods found", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("Incompatible mod set", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosis(
                "模组冲突或不兼容",
                "检测到模组版本不兼容或依赖冲突。",
                "请检查近期新增的模组是否匹配当前游戏版本与加载器。")
            {
                RuleId = "modConflict",
                SuspectMods = suspects,
                KeyLines = keyLines,
                PrimaryAction = suspects.Count > 0 ? CrashActionKind.DisableSuspectMods : CrashActionKind.OpenModsFolder,
            };
        }

        if (logText.Contains("Pixel format not accelerated", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("GLFW error 65542", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("GLFW error 65543", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("WGL: The driver does not appear to support OpenGL", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosis(
                "显卡驱动 / OpenGL 异常",
                "无法创建兼容的 OpenGL 渲染上下文。",
                "请更新显卡驱动，或在双显卡设备上为 Java 指定独立显卡运行。")
            {
                RuleId = "opengl",
                SuspectMods = suspects,
                KeyLines = keyLines,
                PrimaryAction = CrashActionKind.CheckDrivers,
            };
        }

        if (logText.Contains("MixinApplyError", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("MixinTransformerError", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("MixinInjectionException", StringComparison.OrdinalIgnoreCase))
        {
            var detail = suspects.Count > 0 ? string.Join(", ", suspects.Take(3)) : null;
            return new CrashDiagnosis(
                "Mixin 注入失败",
                string.IsNullOrWhiteSpace(detail)
                    ? "模组字节码注入阶段发生冲突或崩溃。"
                    : $"模组字节码注入冲突（疑似：{detail}）。",
                "请排查同时修改同一游戏逻辑的模组（如优化/渲染/光影类模组）。")
            {
                RuleId = "mixin",
                Detail = detail,
                SuspectMods = suspects,
                KeyLines = keyLines,
                PrimaryAction = suspects.Count > 0 ? CrashActionKind.DisableSuspectMods : CrashActionKind.OpenModsFolder,
            };
        }

        if (logText.Contains("net.coderbot.iris", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("net.irisshaders", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("Shader compilation failed", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("optifine.shaders", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosis(
                "光影或渲染模组异常",
                "光影包编译或渲染扩展（Iris / OptiFine）在初始化时崩溃。",
                "请尝试更换或暂时移除 shaderpacks 中的光影包，并检查显卡驱动版本。")
            {
                RuleId = "shader",
                SuspectMods = suspects,
                KeyLines = keyLines,
                PrimaryAction = CrashActionKind.OpenModsFolder,
            };
        }

        if (logText.Contains("UnsatisfiedLinkError", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("no lwjgl", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosis(
                "原生库加载失败",
                "无法加载游戏所需的原生动态库（如 LWJGL）。",
                "请删除实例的 natives 目录或启用完整性校验后重新启动。")
            {
                RuleId = "natives",
                SuspectMods = suspects,
                KeyLines = keyLines,
                PrimaryAction = CrashActionKind.RepairInstance,
            };
        }

        if (logText.Contains("Could not find or load main class", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosis(
                "游戏核心不完整",
                "找不到启动所需的主类，游戏文件可能损坏或缺失。",
                "请在实例设置中开启完整性校验或重新安装该实例/加载器。")
            {
                RuleId = "missingMain",
                SuspectMods = suspects,
                KeyLines = keyLines,
                PrimaryAction = CrashActionKind.RepairInstance,
            };
        }

        if (logText.Contains("java.lang.ClassNotFoundException", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("java.lang.NoClassDefFoundError", StringComparison.OrdinalIgnoreCase))
        {
            var cls = MissingClassPattern().Match(logText);
            var detail = cls.Success ? cls.Groups[1].Value.Trim() : null;
            return new CrashDiagnosis(
                "类或库文件缺失",
                string.IsNullOrWhiteSpace(detail)
                    ? "启动时找不到必需的 Java 类或依赖库。"
                    : $"启动时找不到类或依赖库：{detail}",
                "请检查游戏库文件是否完整，或尝试重新安装该实例/加载器。")
            {
                RuleId = "missingClass",
                Detail = detail,
                SuspectMods = suspects,
                KeyLines = keyLines,
                PrimaryAction = CrashActionKind.RepairInstance,
            };
        }

        if (logText.Contains("No space left on device", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("There is not enough space on the disk", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosis(
                "磁盘空间不足",
                "游戏写入存档、日志或缓存时磁盘空间耗尽。",
                "请清理磁盘空间后重新启动游戏。")
            {
                RuleId = "diskFull",
                SuspectMods = suspects,
                KeyLines = keyLines,
                PrimaryAction = CrashActionKind.None,
            };
        }

        if (logText.Contains("EXCEPTION_ACCESS_VIOLATION", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("hs_err_pid", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosis(
                "原生崩溃",
                "JVM 或原生动态库（显卡驱动 / LWJGL / 模组原生库）发生严重崩溃。",
                "请更新显卡驱动、更换 Java 版本，或排查使用原生库的模组。")
            {
                RuleId = "nativeCrash",
                SuspectMods = suspects,
                KeyLines = keyLines,
                PrimaryAction = CrashActionKind.CheckDrivers,
            };
        }

        if (logText.Contains("java.nio.file.InvalidPathException", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosis(
                "文件路径无效",
                "启动参数或游戏目录路径中包含非法字符。",
                "请检查实例目录或游戏根路径，避免特殊符号。")
            {
                RuleId = "invalidPath",
                SuspectMods = suspects,
                KeyLines = keyLines,
                PrimaryAction = CrashActionKind.None,
            };
        }

        if (logText.Contains("Error occurred during initialization of boot layer", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosis(
                "JVM 模块层初始化失败",
                "Java 模块系统在启动阶段加载失败。",
                "请检查 JVM 附加参数与 Java 运行时版本是否匹配当前加载器。")
            {
                RuleId = "bootLayer",
                SuspectMods = suspects,
                KeyLines = keyLines,
                PrimaryAction = CrashActionKind.OpenJavaSettings,
            };
        }

        return null;
    }

    private readonly record struct MissingDependencyInfo(
        string Display,
        string SearchTerm,
        string? RequiredVersion,
        string? RequiringMod);

    private static MissingDependencyInfo? ExtractMissingDependency(string logText)
    {
        // Fabric / Quilt full form: "Mod 'Iris' (iris) 1.7.0 requires version 0.5.8 or later of mod 'sodium' (sodium)"
        var fabricFull = FabricFullRequiresPattern().Match(logText);
        if (fabricFull.Success)
        {
            var reqModName = fabricFull.Groups[1].Value.Trim();
            var reqModVer = fabricFull.Groups[2].Value.Trim();
            var reqVer = fabricFull.Groups[3].Value.Trim();
            var depId = fabricFull.Groups[4].Value.Trim();
            var requiring = string.IsNullOrWhiteSpace(reqModVer) ? reqModName : $"{reqModName} {reqModVer}";
            return new MissingDependencyInfo(
                CrashDiagnosis.FormatModDisplayName(depId),
                CleanModSearchTerm(depId),
                string.IsNullOrWhiteSpace(reqVer) ? null : reqVer,
                string.IsNullOrWhiteSpace(requiring) ? null : requiring);
        }

        // Fabric / Quilt style: "Mod 'Foo' requires version ... of mod 'bar' (bar)"
        var fabricMatch = FabricRequiresPattern().Match(logText);
        if (fabricMatch.Success)
        {
            var dep = (fabricMatch.Groups[1].Success ? fabricMatch.Groups[1].Value : fabricMatch.Groups[2].Value).Trim();
            var verMatch = RequiredVersionPattern().Match(fabricMatch.Value);
            return new MissingDependencyInfo(
                dep,
                CleanModSearchTerm(dep),
                verMatch.Success ? verMatch.Groups[1].Value.Trim() : null,
                null);
        }

        // Forge / NeoForge style: "Mod foo requires bar 1.0 or above"
        var forgeMatch = ForgeRequiresPattern().Match(logText);
        if (forgeMatch.Success)
        {
            var dep = forgeMatch.Groups[1].Value.Trim();
            var full = forgeMatch.Groups[0].Value.Trim();
            var verMatch = RequiredVersionPattern().Match(full);
            return new MissingDependencyInfo(
                full,
                CleanModSearchTerm(dep),
                verMatch.Success ? verMatch.Groups[1].Value.Trim() : null,
                null);
        }

        // Generic fallback
        var generic = MissingModPattern().Match(logText);
        if (generic.Success)
        {
            var detail = generic.Groups[1].Value.Trim();
            return new MissingDependencyInfo(detail, CleanModSearchTerm(detail), null, null);
        }

        return null;
    }

    private static string CleanModSearchTerm(string raw)
    {
        var token = raw
            .Split(new[] { ' ', '\t', '(', ')', ',', ';', ':' }, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault() ?? "";
        token = token.Trim('\'', '"', '`');
        return token is "minecraft" or "java" or "fabricloader" or "forge" or "neoforge" or "quilt_loader"
            ? ""
            : token;
    }

    private static IReadOnlyList<string> ExtractSuspectMods(string logText)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in JarNamePattern().Matches(logText))
        {
            var jar = match.Groups[1].Value.Trim();
            if (jar.Length < 5 || jar.Length > 120) continue;
            if (jar.StartsWith("minecraft", StringComparison.OrdinalIgnoreCase) ||
                jar.StartsWith("forge-", StringComparison.OrdinalIgnoreCase) ||
                jar.StartsWith("neoforge-", StringComparison.OrdinalIgnoreCase) ||
                jar.StartsWith("fabric-loader", StringComparison.OrdinalIgnoreCase) ||
                jar.StartsWith("lwjgl", StringComparison.OrdinalIgnoreCase) ||
                jar.StartsWith("authlib", StringComparison.OrdinalIgnoreCase) ||
                jar.StartsWith("client-", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (seen.Add(jar)) list.Add(jar);
            if (list.Count >= 6) break;
        }

        foreach (Match match in MixinFromModPattern().Matches(logText))
        {
            var modId = match.Groups[1].Value.Trim();
            if (modId.Length is < 2 or > 64) continue;
            if (seen.Add(modId)) list.Add(modId);
            if (list.Count >= 6) break;
        }

        return list;
    }

    private static IReadOnlyList<string> ExtractKeyLines(string logText)
    {
        var lines = logText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var highPriority = new List<string>();
        var normalPriority = new List<string>();
        foreach (var raw in lines)
        {
            var line = TrimJavaExceptionPrefix(raw.Trim());
            if (line.Length == 0) continue;
            if (line.Contains("requires ", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("which is missing", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("OutOfMemoryError", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("UnsupportedClassVersionError", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("DuplicateModsFoundException", StringComparison.OrdinalIgnoreCase))
            {
                highPriority.Add(line.Length > 240 ? line[..240] + "…" : line);
            }
            else if (line.Contains("Exception", StringComparison.OrdinalIgnoreCase) ||
                     line.Contains("Error:", StringComparison.OrdinalIgnoreCase) ||
                     line.Contains("FATAL", StringComparison.OrdinalIgnoreCase) ||
                     line.Contains("Caused by:", StringComparison.OrdinalIgnoreCase) ||
                     line.Contains("Incompatible", StringComparison.OrdinalIgnoreCase))
            {
                normalPriority.Add(line.Length > 240 ? line[..240] + "…" : line);
            }
        }
        return highPriority.Concat(normalPriority).Distinct().Take(8).ToList();
    }

    private static string TrimJavaExceptionPrefix(string line) =>
        JavaExceptionPrefixPattern().Replace(line, "");

    [GeneratedRegex(@"^(?:net\.fabricmc\.loader\.impl\.FormattedException|java\.lang\.RuntimeException|java\.lang\.IllegalStateException):\s*", RegexOptions.IgnoreCase)]
    private static partial Regex JavaExceptionPrefixPattern();

    [GeneratedRegex(@"Mod\s+['""]([^'""]+)['""](?:\s*\([^)]*\))?(?:\s+([0-9][^\s]*))?\s+requires\s+version\s+([0-9][^\s]*)\s+(?:or\s+later\s+)?of\s+mod\s+['""]([^'""]+)['""]", RegexOptions.IgnoreCase)]
    private static partial Regex FabricFullRequiresPattern();

    [GeneratedRegex(@"(?:version\s+|requires\s+[A-Za-z0-9_.-]+\s+)([0-9]+(?:\.[0-9A-Za-z+-]+)*)", RegexOptions.IgnoreCase)]
    private static partial Regex RequiredVersionPattern();

    [GeneratedRegex(@"requires\s+(?:[^\r\n]{0,80}?\bof\s+mod\s+['""]?([A-Za-z0-9_.-]+)['""]?|(?:any\s+version\s+of\s+)?(?:mod\s+)?['""]?([A-Za-z0-9_.-]+)['""]?)", RegexOptions.IgnoreCase)]
    private static partial Regex FabricRequiresPattern();

    [GeneratedRegex(@"Mod\s+[A-Za-z0-9_.-]+\s+requires\s+([A-Za-z0-9_.-]+)(?:\s+[^\r\n]{1,60})?", RegexOptions.IgnoreCase)]
    private static partial Regex ForgeRequiresPattern();

    [GeneratedRegex(@"(?:requires|needs)\s+([^\r\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex MissingModPattern();

    [GeneratedRegex(@"class file version\s+(\d+(?:\.\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex ClassVersionPattern();

    [GeneratedRegex(@"DuplicateModsFoundException[^\r\n]*?:\s*([^\r\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex DuplicateModPattern();

    [GeneratedRegex(@"(?:ClassNotFoundException|NoClassDefFoundError):\s*([A-Za-z0-9_.$:/]+)", RegexOptions.IgnoreCase)]
    private static partial Regex MissingClassPattern();

    [GeneratedRegex(@"([A-Za-z0-9][A-Za-z0-9_.+()-]*\.jar)\b", RegexOptions.IgnoreCase)]
    private static partial Regex JarNamePattern();

    [GeneratedRegex(@"(?:from mod|in mod|Mixin config)\s+['""]?([a-z0-9_.-]{2,40})['""]?", RegexOptions.IgnoreCase)]
    private static partial Regex MixinFromModPattern();
}
