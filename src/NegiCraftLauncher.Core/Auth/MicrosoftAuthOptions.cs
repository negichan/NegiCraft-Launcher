using System;
using System.Linq;
using System.Reflection;

namespace NegiCraftLauncher.Core.Auth;

/// <summary>
/// Endpoints used by the standard Microsoft → Xbox Live → XSTS → Minecraft Services OAuth flow.
/// Defaults point to the official services; tests can override them via <see cref="MicrosoftAuthEndpoints"/>.
/// </summary>
public sealed record MicrosoftAuthEndpoints
{
    public const string DefaultScope = "XboxLive.signin offline_access";

    public string DeviceCodeUrl { get; init; } =
        "https://login.microsoftonline.com/consumers/oauth2/v2.0/devicecode";

    public string TokenUrl { get; init; } =
        "https://login.microsoftonline.com/consumers/oauth2/v2.0/token";

    public string XboxAuthenticateUrl { get; init; } =
        "https://user.auth.xboxlive.com/user/authenticate";

    public string XstsAuthorizeUrl { get; init; } =
        "https://xsts.auth.xboxlive.com/xsts/authorize";

    public string MinecraftLoginUrl { get; init; } =
        "https://api.minecraftservices.com/authentication/login_with_xbox";

    public string MinecraftEntitlementsUrl { get; init; } =
        "https://api.minecraftservices.com/entitlements/mcstore";

    public string MinecraftProfileUrl { get; init; } =
        "https://api.minecraftservices.com/minecraft/profile";

    public string Scope { get; init; } = DefaultScope;

    public static MicrosoftAuthEndpoints Official { get; } = new();
}

/// <summary>
/// Resolves the Azure / Microsoft Entra ID Client ID.
/// Priority: runtime <see cref="EnvVarName"/> → compile-time <c>AssemblyMetadata</c> (from <see cref="EnvVarName"/>) → <see cref="DefaultClientId"/>.
/// </summary>
public static class MicrosoftAuthConfig
{
    public const string EnvVarName = "NCL_MS_CLIENT_ID";

    /// <summary>
    /// Optional built-in Client ID placeholder for packaged builds.
    /// Prefer passing <see cref="EnvVarName"/> at build time instead of hardcoding secrets.
    /// </summary>
    public const string DefaultClientId = "";

    private static readonly string CompileTimeClientId =
        typeof(MicrosoftAuthConfig).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "MicrosoftClientId")
            ?.Value?.Trim() ?? "";

    public static string ResolveClientId()
    {
        var fromEnv = Environment.GetEnvironmentVariable(EnvVarName)?.Trim();
        if (!string.IsNullOrEmpty(fromEnv)) return fromEnv;

        if (!string.IsNullOrEmpty(CompileTimeClientId)) return CompileTimeClientId;

        return DefaultClientId.Trim();
    }

    public static bool IsLikelyValidClientId(string? clientId) =>
        Guid.TryParse(clientId?.Trim(), out var guid) && guid != Guid.Empty;
}
