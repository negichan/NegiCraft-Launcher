using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.Core.Auth;

/// <summary>
/// Standard Yggdrasil / authlib-injector authentication client for external login servers
/// (e.g., LittleSkin or self-hosted Blessing Skin servers).
/// </summary>
public sealed class YggdrasilAuthClient
{
    private readonly HttpClient _http;

    public YggdrasilAuthClient(HttpClient? http = null) => _http = http ?? NclHttp.Shared;

    public async Task<IReadOnlyList<GameAccount>> AuthenticateAsync(
        string authServerRoot,
        string username,
        string password,
        string clientToken = "",
        CancellationToken ct = default)
    {
        var apiRoot = NormaliseApiRoot(authServerRoot);
        var token = string.IsNullOrWhiteSpace(clientToken) ? Guid.NewGuid().ToString("N") : clientToken.Trim();
        var payload = JsonSerializer.Serialize(new
        {
            agent = new { name = "Minecraft", version = 1 },
            username = username.Trim(),
            password,
            clientToken = token,
            requestUser = false,
        });

        var response = await PostJsonAsync($"{apiRoot}/authserver/authenticate", payload, ct)
            .ConfigureAwait(false);
        using var doc = JsonDocument.Parse(response);
        var root = doc.RootElement;

        var accessToken = GetString(root, "accessToken")
                          ?? throw new InvalidOperationException("认证服务器未返回 accessToken。");
        var returnedClientToken = GetString(root, "clientToken") ?? token;

        var accounts = new List<GameAccount>();
        if (root.TryGetProperty("availableProfiles", out var profiles) && profiles.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in profiles.EnumerateArray())
            {
                var id = GetString(p, "id");
                var name = GetString(p, "name");
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;

                accounts.Add(new GameAccount
                {
                    Id = MicrosoftAuthClient.FormatUuid(id),
                    Name = name,
                    Type = GameAccountType.External,
                    AccessToken = accessToken,
                    RefreshToken = returnedClientToken,
                    AuthServerUrl = apiRoot,
                });
            }
        }
        else if (root.TryGetProperty("selectedProfile", out var selected) && selected.ValueKind == JsonValueKind.Object)
        {
            var id = GetString(selected, "id");
            var name = GetString(selected, "name");
            if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(name))
            {
                accounts.Add(new GameAccount
                {
                    Id = MicrosoftAuthClient.FormatUuid(id),
                    Name = name,
                    Type = GameAccountType.External,
                    AccessToken = accessToken,
                    RefreshToken = returnedClientToken,
                    AuthServerUrl = apiRoot,
                });
            }
        }

        if (accounts.Count == 0)
        {
            throw new InvalidOperationException("该外置账户下没有可用角色。");
        }

        // Best-effort: populate skin URL and model from the server's sessionserver so avatars
        // render accurately right after sign-in without falling back to Mojang.
        foreach (var acc in accounts)
        {
            try
            {
                var skin = await TryFetchProfileSkinAsync(apiRoot, acc.UuidHex, ct).ConfigureAwait(false);
                if (skin is not null)
                {
                    acc.SkinUrl = skin.Value.Url;
                    acc.IsSlimSkin = skin.Value.IsSlim;
                }
            }
            catch
            {
                // Skin lookup is optional and must not block authentication.
            }
        }

        return accounts;
    }

    private async Task<(string Url, bool IsSlim)?> TryFetchProfileSkinAsync(
        string apiRoot,
        string uuidHex,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(uuidHex)) return null;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

        var url = $"{apiRoot}/sessionserver/session/minecraft/profile/{uuidHex}";
        using var response = await _http.GetAsync(url, timeoutCts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;

        var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var prop in props.EnumerateArray())
        {
            var name = GetString(prop, "name");
            var val = GetString(prop, "value");
            if (!string.Equals(name, "textures", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(val))
                continue;

            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(val));
            using var texDoc = JsonDocument.Parse(decoded);
            if (texDoc.RootElement.TryGetProperty("textures", out var textures) &&
                textures.TryGetProperty("SKIN", out var skinEl))
            {
                var skinUrl = GetString(skinEl, "url");
                if (!string.IsNullOrWhiteSpace(skinUrl))
                {
                    var isSlim = skinEl.TryGetProperty("metadata", out var meta) &&
                                 string.Equals(GetString(meta, "model"), "slim", StringComparison.OrdinalIgnoreCase);
                    return (skinUrl, isSlim);
                }
            }
        }

        return null;
    }

    public async Task<GameAccount> RefreshAsync(GameAccount account, CancellationToken ct = default)
    {
        if (account.Type != GameAccountType.External || string.IsNullOrWhiteSpace(account.AuthServerUrl))
            throw new ArgumentException("不是有效的外置登录账户。", nameof(account));

        var apiRoot = NormaliseApiRoot(account.AuthServerUrl);
        var payload = JsonSerializer.Serialize(new
        {
            accessToken = account.AccessToken,
            clientToken = account.RefreshToken,
            requestUser = false,
        });

        var response = await PostJsonAsync($"{apiRoot}/authserver/refresh", payload, ct)
            .ConfigureAwait(false);
        using var doc = JsonDocument.Parse(response);
        var accessToken = GetString(doc.RootElement, "accessToken")
                          ?? throw new InvalidOperationException("认证服务器未返回新的 accessToken。");

        return new GameAccount
        {
            Id = account.Id,
            Name = account.Name,
            Type = GameAccountType.External,
            AccessToken = accessToken,
            RefreshToken = GetString(doc.RootElement, "clientToken") ?? account.RefreshToken,
            AuthServerUrl = apiRoot,
            SkinUrl = account.SkinUrl,
            IsSlimSkin = account.IsSlimSkin,
        };
    }

    public static string NormaliseApiRoot(string raw)
    {
        var trimmed = raw.Trim().TrimEnd('/');
        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = "https://" + trimmed;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            throw new ArgumentException("认证服务器地址无效。", nameof(raw));

        return uri.AbsoluteUri.TrimEnd('/');
    }

    private async Task<string> PostJsonAsync(string url, string json, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await _http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string? errorMsg = null;
            try
            {
                using var errDoc = JsonDocument.Parse(body);
                errorMsg = GetString(errDoc.RootElement, "errorMessage") ?? GetString(errDoc.RootElement, "error");
            }
            catch (JsonException) { }

            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(errorMsg)
                    ? $"外置登录失败（HTTP {(int)response.StatusCode}）。"
                    : errorMsg);
        }

        return body;
    }

    private static string? GetString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;
}
