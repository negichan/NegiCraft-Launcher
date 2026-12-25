using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace NegiCraftLauncher.Core.Launch;

public sealed record CrashDiagnosis(
    string Category,
    string Summary,
    string Suggestion);

/// <summary>
/// Analyses Minecraft stdout/stderr or crash report text to produce actionable Chinese diagnostics.
/// </summary>
public static partial class CrashAnalyzer
{
    public static CrashDiagnosis? Analyze(string? logText)
    {
        if (string.IsNullOrWhiteSpace(logText)) return null;

        if (logText.Contains("java.lang.OutOfMemoryError", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosis(
                "内存不足",
                "JVM 堆内存耗尽（OutOfMemoryError）。",
                "请在实例设置中适当调高最大内存分配，或减少大型模组/高分辨率材质包。");
        }

        if (logText.Contains("UnsupportedClassVersionError", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosis(
                "Java 版本不匹配",
                "当前 Java 版本过低，无法加载游戏或模组字节码。",
                "请在设置 → Java 中切换到更高版本的运行时（1.20.5+ 通常需要 Java 21）。");
        }

        var missingModMatch = MissingModPattern().Match(logText);
        if (missingModMatch.Success)
        {
            var detail = missingModMatch.Groups[1].Value.Trim();
            return new CrashDiagnosis(
                "缺少前置模组",
                $"模组加载器报告依赖缺失：{detail}",
                "请根据提示安装对应的前置模组或匹配的版本。");
        }

        if (logText.Contains("ModResolutionException", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("Incompatible mods found", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosis(
                "模组冲突或不兼容",
                "检测到模组版本不兼容或依赖冲突。",
                "请检查近期新增的模组是否匹配当前游戏版本与加载器。");
        }

        if (logText.Contains("Pixel format not accelerated", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("GLFW error 65542", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("GLFW error 65543", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosis(
                "显卡驱动 / OpenGL 异常",
                "无法创建兼容的 OpenGL 渲染上下文。",
                "请更新显卡驱动，或在双显卡设备上为 Java 指定独立显卡运行。");
        }

        if (logText.Contains("MixinApplyError", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("MixinTransformerError", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosis(
                "Mixin 注入失败",
                "模组字节码注入阶段发生冲突或崩溃。",
                "请排查同时修改同一游戏逻辑的模组（如优化/渲染/光影类模组）。");
        }

        if (logText.Contains("java.lang.ClassNotFoundException", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("java.lang.NoClassDefFoundError", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosis(
                "类或库文件缺失",
                "启动时找不到必需的 Java 类或依赖库。",
                "请检查游戏库文件是否完整，或尝试重新安装该实例/加载器。");
        }

        if (logText.Contains("EXCEPTION_ACCESS_VIOLATION", StringComparison.OrdinalIgnoreCase) ||
            logText.Contains("hs_err_pid", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashDiagnosis(
                "原生崩溃",
                "JVM 或原生动态库（显卡驱动 / LWJGL / 模组原生库）发生严重崩溃。",
                "请更新显卡驱动、更换 Java 版本，或排查使用原生库的模组。");
        }

        return null;
    }

    [GeneratedRegex(@"(?:requires|needs)\s+([^\r\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex MissingModPattern();
}
