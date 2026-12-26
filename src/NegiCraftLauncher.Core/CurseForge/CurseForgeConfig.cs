using System;
using System.Linq;
using System.Reflection;

namespace NegiCraftLauncher.Core.CurseForge;

/// <summary>
/// Resolves the CurseForge API key without reading or committing <c>.env</c> files.
/// Priority: runtime <see cref="EnvVarName"/> environment variable → compile-time <c>AssemblyMetadata</c>.
/// </summary>
public static class CurseForgeConfig
{
    public const string EnvVarName = "CURSEFORGE_API_KEY";

    private static readonly string CompileTimeApiKey =
        typeof(CurseForgeConfig).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "CurseForgeApiKey")
            ?.Value?.Trim() ?? "";

    public static string ResolveApiKey()
    {
        var fromEnv = Environment.GetEnvironmentVariable(EnvVarName)?.Trim();
        if (!string.IsNullOrEmpty(fromEnv)) return fromEnv;

        return CompileTimeApiKey;
    }

    public static bool IsConfigured => !string.IsNullOrEmpty(ResolveApiKey());
}
