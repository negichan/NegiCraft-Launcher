using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.Core.Auth;

public sealed record DeviceCodeResponse(
    string DeviceCode,
    string UserCode,
    string VerificationUri,
    int ExpiresInSeconds,
    int IntervalSeconds,
    string Message);

public sealed record MicrosoftOAuthToken(
    string AccessToken,
    string RefreshToken,
    int ExpiresInSeconds);

/// <summary>
/// Implements the standard OAuth 2.0 Device Code flow and token exchange chain:
/// Microsoft OAuth → Xbox Live → XSTS → Minecraft Services → Profile.
/// Uses the user-configured Azure / Entra ID Client ID and NegiCraft Launcher's own HTTP identity.
/// </summary>
public sealed class MicrosoftAuthClient
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;
    private readonly MicrosoftAuthEndpoints _endpoints;

    public MicrosoftAuthClient(HttpClient? http = null, MicrosoftAuthEndpoints? endpoints = null)
    {
        _http = http ?? NclHttp.Shared;
        _endpoints = endpoints ?? MicrosoftAuthEndpoints.Official;
    }

    public async Task<DeviceCodeResponse> RequestDeviceCodeAsync(
        string clientId,
        CancellationToken ct = default)
    {
        var normalisedId = RequireClientId(clientId);

        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = normalisedId,
            ["scope"] = _endpoints.Scope,
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoints.DeviceCodeUrl)
        {
            Content = content,
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var doc = await SendForJsonAsync(request, "请求微软设备码失败", allowNonSuccess: true, ct)
            .ConfigureAwait(false);
        var root = doc.RootElement;

        if (TryGetString(root, "error") is { } error)
        {
            throw MapOAuthError(error, TryGetString(root, "error_description"));
        }

        var deviceCode = TryGetString(root, "device_code");
        var userCode = TryGetString(root, "user_code");
        var verificationUri = TryGetString(root, "verification_uri") ?? TryGetString(root, "verification_url");
        if (string.IsNullOrWhiteSpace(deviceCode) ||
            string.IsNullOrWhiteSpace(userCode) ||
            string.IsNullOrWhiteSpace(verificationUri))
        {
            throw new MicrosoftAuthException(
                MicrosoftAuthErrorKind.InvalidResponse,
                "微软授权服务返回的设备码信息不完整。");
        }

        var expiresIn = TryGetInt(root, "expires_in") ?? 900;
        var interval = Math.Max(1, TryGetInt(root, "interval") ?? 5);
        var message = TryGetString(root, "message")
                      ?? $"请在浏览器打开 {verificationUri} 并输入验证码 {userCode}";

        return new DeviceCodeResponse(deviceCode, userCode, verificationUri, expiresIn, interval, message);
    }

    public async Task<MicrosoftOAuthToken> PollDeviceCodeTokenAsync(
        string clientId,
        DeviceCodeResponse deviceCode,
        IProgress<string>? status = null,
        CancellationToken ct = default,
        SemaphoreSlim? pollNowSignal = null)
    {
        var normalisedId = RequireClientId(clientId);
        var intervalSeconds = Math.Max(1, deviceCode.IntervalSeconds);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Max(30, deviceCode.ExpiresInSeconds));
        var lastPollAt = DateTimeOffset.UtcNow;

        while (DateTimeOffset.UtcNow < deadline)
        {
            if (pollNowSignal is not null)
            {
                await pollNowSignal.WaitAsync(TimeSpan.FromSeconds(intervalSeconds), ct).ConfigureAwait(false);
                // 若是被提前唤醒且距上次轮询太近，稍作节流避免触发 slow_down
                var elapsed = DateTimeOffset.UtcNow - lastPollAt;
                if (elapsed < TimeSpan.FromSeconds(1))
                {
                    await Task.Delay(TimeSpan.FromSeconds(1) - elapsed, ct).ConfigureAwait(false);
                }
            }
            else
            {
                await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), ct).ConfigureAwait(false);
            }

            lastPollAt = DateTimeOffset.UtcNow;

            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                ["client_id"] = normalisedId,
                ["device_code"] = deviceCode.DeviceCode,
            });

            using var request = new HttpRequestMessage(HttpMethod.Post, _endpoints.TokenUrl)
            {
                Content = content,
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var doc = await SendForJsonAsync(request, "轮询微软授权状态失败", allowNonSuccess: true, ct)
                .ConfigureAwait(false);
            var root = doc.RootElement;

            if (TryGetString(root, "error") is { } error)
            {
                switch (error)
                {
                    case "authorization_pending":
                        continue;
                    case "slow_down":
                        intervalSeconds += 5;
                        status?.Report("授权服务请求降低轮询频率，继续等待…");
                        continue;
                    default:
                        throw MapOAuthError(error, TryGetString(root, "error_description"));
                }
            }

            return ParseOAuthToken(root, fallbackRefreshToken: "");
        }

        throw new MicrosoftAuthException(
            MicrosoftAuthErrorKind.ExpiredToken,
            "设备码已过期，请重新发起登录。");
    }

    public async Task<MicrosoftOAuthToken> RefreshOAuthTokenAsync(
        string clientId,
        string refreshToken,
        CancellationToken ct = default)
    {
        var normalisedId = RequireClientId(clientId);
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            throw new MicrosoftAuthException(
                MicrosoftAuthErrorKind.ExpiredToken,
                "账户缺少刷新令牌，请重新使用微软账户登录。");
        }

        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = normalisedId,
            ["refresh_token"] = refreshToken,
            ["scope"] = _endpoints.Scope,
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoints.TokenUrl)
        {
            Content = content,
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var doc = await SendForJsonAsync(request, "刷新微软授权令牌失败", allowNonSuccess: true, ct)
            .ConfigureAwait(false);
        var root = doc.RootElement;

        if (TryGetString(root, "error") is { } error)
        {
            throw MapOAuthError(error, TryGetString(root, "error_description"));
        }

        return ParseOAuthToken(root, fallbackRefreshToken: refreshToken);
    }

    public async Task<GameAccount> CompleteLoginFromOAuthAsync(
        string clientId,
        MicrosoftOAuthToken oauthToken,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        var normalisedId = RequireClientId(clientId);

        status?.Report("正在验证 Xbox 身份…");
        var (xblToken, userHash) = await AuthenticateXboxLiveAsync(oauthToken.AccessToken, ct)
            .ConfigureAwait(false);

        status?.Report("正在获取 XSTS 令牌…");
        var (xstsToken, xstsHash, xuid) = await AuthorizeXstsAsync(xblToken, ct)
            .ConfigureAwait(false);
        var effectiveHash = string.IsNullOrEmpty(xstsHash) ? userHash : xstsHash;

        status?.Report("正在登录 Minecraft…");
        var (mcAccessToken, mcExpiresIn) = await LoginMinecraftAsync(effectiveHash, xstsToken, ct)
            .ConfigureAwait(false);

        status?.Report("正在读取游戏档案…");
        (string Id, string Name, string? SkinUrl, bool? IsSlim) profile;
        try
        {
            profile = await FetchMinecraftProfileAsync(mcAccessToken, ct).ConfigureAwait(false);
        }
        catch (MicrosoftAuthException ex) when (ex.Kind == MicrosoftAuthErrorKind.NoMinecraftLicense)
        {
            // 仅在 404 时再补充确认是“未购买游戏”还是“已购买但未创建档案”，减少正常登录时的串行往返。
            await CheckMinecraftEntitlementAsync(mcAccessToken, ct).ConfigureAwait(false);
            throw;
        }

        return new GameAccount
        {
            Id = FormatUuid(profile.Id),
            Name = profile.Name,
            Type = GameAccountType.Microsoft,
            AccessToken = mcAccessToken,
            RefreshToken = oauthToken.RefreshToken,
            Xuid = xuid,
            ClientId = normalisedId,
            ExpiresAt = DateTime.UtcNow.AddSeconds(Math.Max(60, mcExpiresIn)),
            SkinUrl = profile.SkinUrl,
            IsSlimSkin = profile.IsSlim,
        };
    }

    public async Task<GameAccount> RefreshAccountAsync(
        GameAccount account,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        if (account.Type != GameAccountType.Microsoft)
        {
            throw new ArgumentException("仅支持刷新微软账户。", nameof(account));
        }

        var clientId = !string.IsNullOrWhiteSpace(account.ClientId)
            ? account.ClientId.Trim()
            : MicrosoftAuthConfig.ResolveClientId();

        status?.Report("正在刷新微软授权令牌…");
        var oauth = await RefreshOAuthTokenAsync(clientId, account.RefreshToken, ct).ConfigureAwait(false);
        return await CompleteLoginFromOAuthAsync(clientId, oauth, status, ct).ConfigureAwait(false);
    }

    private async Task<(string Token, string UserHash)> AuthenticateXboxLiveAsync(
        string msAccessToken,
        CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(new
        {
            Properties = new
            {
                AuthMethod = "RPS",
                SiteName = "user.auth.xboxlive.com",
                RpsTicket = $"d={msAccessToken}",
            },
            RelyingParty = "http://auth.xboxlive.com",
            TokenType = "JWT",
        });

        using var request = CreateJsonPost(_endpoints.XboxAuthenticateUrl, payload);
        using var doc = await SendForJsonAsync(request, "Xbox Live 认证失败", allowNonSuccess: false, ct)
            .ConfigureAwait(false);

        var root = doc.RootElement;
        var token = TryGetString(root, "Token");
        var userHash = TryGetFirstXuiClaim(root, "uhs");
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(userHash))
        {
            throw new MicrosoftAuthException(
                MicrosoftAuthErrorKind.InvalidResponse,
                "Xbox Live 返回的凭证不完整。");
        }

        return (token, userHash);
    }

    private async Task<(string Token, string UserHash, string Xuid)> AuthorizeXstsAsync(
        string xblToken,
        CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(new
        {
            Properties = new
            {
                SandboxId = "RETAIL",
                UserTokens = new[] { xblToken },
            },
            RelyingParty = "rp://api.minecraftservices.com/",
            TokenType = "JWT",
        });

        using var request = CreateJsonPost(_endpoints.XstsAuthorizeUrl, payload);
        using var response = await SendAsync(request, "XSTS 授权失败", ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            var xerr = TryReadXErr(body);
            throw MapXstsError(xerr);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new MicrosoftAuthException(
                MicrosoftAuthErrorKind.ServiceError,
                $"XSTS 授权失败（HTTP {(int)response.StatusCode}）。");
        }

        using var doc = ParseJson(body, "XSTS 授权响应解析失败");
        var root = doc.RootElement;
        var token = TryGetString(root, "Token");
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new MicrosoftAuthException(
                MicrosoftAuthErrorKind.InvalidResponse,
                "XSTS 返回的令牌为空。");
        }

        var userHash = TryGetFirstXuiClaim(root, "uhs") ?? "";
        var xuid = TryGetFirstXuiClaim(root, "xid") ?? "";
        return (token, userHash, xuid);
    }

    private async Task<(string AccessToken, int ExpiresIn)> LoginMinecraftAsync(
        string userHash,
        string xstsToken,
        CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(new
        {
            identityToken = $"XBL3.0 x={userHash};{xstsToken}",
        });

        using var request = CreateJsonPost(_endpoints.MinecraftLoginUrl, payload);
        using var response = await SendAsync(request, "Minecraft Services 登录失败", ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var hint = response.StatusCode == HttpStatusCode.Forbidden
                ? "请确认该 Azure 应用已通过 Mojang 的 Minecraft Services API 审核。"
                : $"HTTP {(int)response.StatusCode}。";
            throw new MicrosoftAuthException(
                MicrosoftAuthErrorKind.ServiceError,
                $"Minecraft Services 登录失败：{hint}");
        }

        using var doc = ParseJson(body, "Minecraft 登录响应解析失败");
        var root = doc.RootElement;
        var token = TryGetString(root, "access_token");
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new MicrosoftAuthException(
                MicrosoftAuthErrorKind.InvalidResponse,
                "Minecraft Services 未返回访问令牌。");
        }

        var expiresIn = TryGetInt(root, "expires_in") ?? 86400;
        return (token, expiresIn);
    }

    private async Task CheckMinecraftEntitlementAsync(string mcAccessToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _endpoints.MinecraftEntitlementsUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", mcAccessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await SendAsync(request, "检查 Minecraft 正版授权失败", ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            // 部分情况下授权列表接口可能暂时波动；后续拉取 profile 仍会严格验证是否拥有游戏。
            if (response.StatusCode is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError)
            {
                return;
            }

            throw new MicrosoftAuthException(
                MicrosoftAuthErrorKind.ServiceError,
                $"检查 Minecraft 正版授权失败（HTTP {(int)response.StatusCode}）。");
        }

        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = ParseJson(body, "正版授权响应解析失败");
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var ownsGame = items.EnumerateArray().Any(item =>
            TryGetString(item, "name") is "product_minecraft" or "game_minecraft");

        if (!ownsGame)
        {
            throw new MicrosoftAuthException(
                MicrosoftAuthErrorKind.NoMinecraftLicense,
                "该微软账户未拥有 Minecraft Java 版授权。");
        }
    }

    private async Task<(string Id, string Name, string? SkinUrl, bool? IsSlim)> FetchMinecraftProfileAsync(
        string mcAccessToken,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _endpoints.MinecraftProfileUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", mcAccessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await SendAsync(request, "读取 Minecraft 档案失败", ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new MicrosoftAuthException(
                MicrosoftAuthErrorKind.NoMinecraftLicense,
                "未找到该账户的 Minecraft Java 版档案，请确认已购买游戏并创建玩家名。");
        }

        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new MicrosoftAuthException(
                MicrosoftAuthErrorKind.ServiceError,
                $"读取 Minecraft 档案失败（HTTP {(int)response.StatusCode}）。");
        }

        using var doc = ParseJson(body, "Minecraft 档案响应解析失败");
        var root = doc.RootElement;
        var id = TryGetString(root, "id");
        var name = TryGetString(root, "name");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
        {
            throw new MicrosoftAuthException(
                MicrosoftAuthErrorKind.InvalidResponse,
                "Minecraft 档案响应缺少 UUID 或玩家名。");
        }

        string? skinUrl = null;
        bool? isSlim = null;
        if (root.TryGetProperty("skins", out var skins) && skins.ValueKind == JsonValueKind.Array)
        {
            var active = skins.EnumerateArray().FirstOrDefault(s =>
                string.Equals(TryGetString(s, "state"), "ACTIVE", StringComparison.OrdinalIgnoreCase));
            if (active.ValueKind == JsonValueKind.Object)
            {
                skinUrl = TryGetString(active, "url");
                var variant = TryGetString(active, "variant");
                if (!string.IsNullOrWhiteSpace(variant))
                {
                    isSlim = string.Equals(variant, "SLIM", StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        return (id, name, skinUrl, isSlim);
    }

    private async Task<JsonDocument> SendForJsonAsync(
        HttpRequestMessage request,
        string actionName,
        bool allowNonSuccess,
        CancellationToken ct)
    {
        using var response = await SendAsync(request, actionName, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!allowNonSuccess && !response.IsSuccessStatusCode)
        {
            throw new MicrosoftAuthException(
                MicrosoftAuthErrorKind.ServiceError,
                $"{actionName}（HTTP {(int)response.StatusCode}）。");
        }

        return ParseJson(body, $"{actionName}：响应格式无效");
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        string actionName,
        CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(RequestTimeout);

        try
        {
            return await _http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw new MicrosoftAuthException(MicrosoftAuthErrorKind.Cancelled, "已取消微软账户登录。");
        }
        catch (OperationCanceledException ex)
        {
            throw new MicrosoftAuthException(
                MicrosoftAuthErrorKind.NetworkError,
                $"{actionName}：请求超时，请检查网络连接。", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new MicrosoftAuthException(
                MicrosoftAuthErrorKind.NetworkError,
                $"{actionName}：网络异常（{ex.Message}）。", ex);
        }
    }

    private static HttpRequestMessage CreateJsonPost(string url, string json)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private static JsonDocument ParseJson(string body, string errorMessage)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new MicrosoftAuthException(MicrosoftAuthErrorKind.InvalidResponse, errorMessage, ex);
        }
    }

    private static MicrosoftOAuthToken ParseOAuthToken(JsonElement root, string fallbackRefreshToken)
    {
        var accessToken = TryGetString(root, "access_token");
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            throw new MicrosoftAuthException(
                MicrosoftAuthErrorKind.InvalidResponse,
                "微软授权服务未返回访问令牌。");
        }

        var refreshToken = TryGetString(root, "refresh_token") ?? fallbackRefreshToken;
        var expiresIn = TryGetInt(root, "expires_in") ?? 3600;
        return new MicrosoftOAuthToken(accessToken, refreshToken, expiresIn);
    }

    private static string RequireClientId(string clientId)
    {
        var trimmed = clientId?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            throw new MicrosoftAuthException(
                MicrosoftAuthErrorKind.MissingClientId,
                $"未配置 Client ID，请在编译时设置环境变量 {MicrosoftAuthConfig.EnvVarName}。");
        }

        if (!MicrosoftAuthConfig.IsLikelyValidClientId(trimmed))
        {
            throw new MicrosoftAuthException(
                MicrosoftAuthErrorKind.InvalidClientId,
                "Client ID 格式不正确，应为标准的 GUID（例如 xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx）。");
        }

        return trimmed;
    }

    private static MicrosoftAuthException MapOAuthError(string error, string? description) => error switch
    {
        "authorization_declined" or "access_denied" => new MicrosoftAuthException(
            MicrosoftAuthErrorKind.AccessDenied,
            "已在浏览器中拒绝授权请求。"),
        "expired_token" => new MicrosoftAuthException(
            MicrosoftAuthErrorKind.ExpiredToken,
            "授权令牌已过期，请重新发起登录。"),
        "bad_verification_code" => new MicrosoftAuthException(
            MicrosoftAuthErrorKind.ExpiredToken,
            "设备验证码无效，请重新获取。"),
        "invalid_client" or "unauthorized_client" => new MicrosoftAuthException(
            MicrosoftAuthErrorKind.InvalidClientId,
            "Client ID 无效或未启用公共客户端设备码流程（请在 Azure 应用注册 → 身份验证 中开启“允许公共客户端流”）。"),
        "invalid_grant" => new MicrosoftAuthException(
            MicrosoftAuthErrorKind.ExpiredToken,
            "登录凭证已失效，请重新登录微软账户。"),
        _ => new MicrosoftAuthException(
            MicrosoftAuthErrorKind.ServiceError,
            string.IsNullOrWhiteSpace(description)
                ? $"微软授权失败（{error}）。"
                : $"微软授权失败（{error}）：{description}"),
    };

    private static MicrosoftAuthException MapXstsError(long? xerr) => xerr switch
    {
        2148916233 => new MicrosoftAuthException(
            MicrosoftAuthErrorKind.NoXboxAccount,
            "该微软账户尚未创建 Xbox 档案，请先前往 xbox.com 登录一次以完成创建。"),
        2148916235 => new MicrosoftAuthException(
            MicrosoftAuthErrorKind.XboxUnavailableInRegion,
            "Xbox Live 在该账户所在国家/地区不可用。"),
        2148916236 or 2148916237 => new MicrosoftAuthException(
            MicrosoftAuthErrorKind.AdultVerificationRequired,
            "该账户需要先在 Xbox 官网完成成人身份验证。"),
        2148916238 => new MicrosoftAuthException(
            MicrosoftAuthErrorKind.ChildAccount,
            "该账户为未成年人账户，需要家长将其加入 Microsoft 家庭组后才能登录。"),
        _ => new MicrosoftAuthException(
            MicrosoftAuthErrorKind.ServiceError,
            xerr is { } code
                ? $"Xbox XSTS 授权被拒绝（XErr: {code}）。"
                : "Xbox XSTS 授权被拒绝。"),
    };

    private static long? TryReadXErr(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("XErr", out var xerr))
            {
                if (xerr.ValueKind == JsonValueKind.Number && xerr.TryGetInt64(out var num)) return num;
                if (xerr.ValueKind == JsonValueKind.String && long.TryParse(xerr.GetString(), out var parsed)) return parsed;
            }
        }
        catch (JsonException)
        {
            // Ignore parse errors and return null for generic error reporting.
        }

        return null;
    }

    private static string? TryGetFirstXuiClaim(JsonElement root, string claimName)
    {
        if (!root.TryGetProperty("DisplayClaims", out var claims) ||
            !claims.TryGetProperty("xui", out var xui) ||
            xui.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var first = xui.EnumerateArray().FirstOrDefault();
        return first.ValueKind == JsonValueKind.Object ? TryGetString(first, claimName) : null;
    }

    private static string? TryGetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static int? TryGetInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var value)
            ? value
            : null;

    public static string FormatUuid(string rawId)
    {
        var hex = rawId.Replace("-", "").Trim();
        return Guid.TryParseExact(hex, "N", out var guid) ? guid.ToString("D") : rawId;
    }
}
