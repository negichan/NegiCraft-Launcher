using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Authentication;

namespace NegiCraftLauncher.Core.Net;

public static class NclHttp
{
    private static readonly ConfigurableWebProxy DynamicProxy = new();
    private static readonly Lazy<HttpClient> LazyClient = new(() => CreateClient(allowAutoRedirect: true));
    private static readonly Lazy<HttpClient> LazyNoRedirectClient = new(() => CreateClient(allowAutoRedirect: false));

    public static HttpClient Shared => LazyClient.Value;

    /// <summary>
    /// Shares the same proxy, TLS 1.2, and headers as <see cref="Shared"/>, but does not auto-follow
    /// redirects so callers (e.g. BMCLAPI probing/downloading) can distinguish a healthy center from
    /// a dead 302 edge node.
    /// </summary>
    public static HttpClient SharedNoRedirect => LazyNoRedirectClient.Value;

    public static IWebProxy Proxy => DynamicProxy;

    public static bool TryValidateProxyUrl(string? proxyUrl, out string error)
    {
        error = "";
        var trimmed = proxyUrl?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            error = "请输入代理地址。";
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https" or "socks5" or "socks4"))
        {
            error = "代理地址格式无效，支持 http://、https://、socks5://。";
            return false;
        }

        return true;
    }

    /// <summary>Updates the shared dynamic proxy at runtime without recreating <see cref="Shared"/>.</summary>
    public static void ConfigureProxy(bool enabled, string? proxyUrl)
    {
        if (!enabled || string.IsNullOrWhiteSpace(proxyUrl))
        {
            DynamicProxy.SetInner(null);
            return;
        }

        if (!Uri.TryCreate(proxyUrl.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https" or "socks5" or "socks4"))
        {
            DynamicProxy.SetInner(null);
            return;
        }

        var proxy = new WebProxy(uri);
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            var sep = uri.UserInfo.IndexOf(':');
            if (sep >= 0)
            {
                proxy.Credentials = new NetworkCredential(
                    Uri.UnescapeDataString(uri.UserInfo[..sep]),
                    Uri.UnescapeDataString(uri.UserInfo[(sep + 1)..]));
            }
        }

        DynamicProxy.SetInner(proxy);
    }

    public static HttpClient CreateClient(bool allowAutoRedirect = true)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = allowAutoRedirect,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(8),
            MaxConnectionsPerServer = 128,
            Proxy = DynamicProxy,
            UseProxy = true,
            // Windows SChannel TLS 1.3 在部分国内镜像/CDN（如 BMCLAPI 入口）上会直接 RST，
            // 显式使用 TLS 1.2，兼顾 Mojang、BMCLAPI、Fabric 与 Modrinth。
            SslOptions =
            {
                EnabledSslProtocols = SslProtocols.Tls12,
            },
        };

        var client = new HttpClient(handler)
        {
            // Per-attempt limits are enforced by the downloader so a slow-but-progressing
            // download of a large jar is never killed by a blanket request timeout.
            Timeout = Timeout.InfiniteTimeSpan,
        };

        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NegiCraftLauncher", ResolveAppVersion()));
        client.DefaultRequestHeaders.Accept.ParseAdd("*/*");
        return client;
    }

    private static string ResolveAppVersion()
    {
        var v = Assembly.GetEntryAssembly()?.GetName().Version;
        if (v is null) return "0.9.5";
        return v.Build >= 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : $"{v.Major}.{v.Minor}";
    }

    private sealed class ConfigurableWebProxy : IWebProxy
    {
        private volatile IWebProxy? _inner;

        public void SetInner(IWebProxy? proxy) => _inner = proxy;

        public ICredentials? Credentials
        {
            get => _inner?.Credentials;
            set
            {
                if (_inner is { } inner) inner.Credentials = value;
            }
        }

        public Uri? GetProxy(Uri destination) => _inner?.GetProxy(destination);

        public bool IsBypassed(Uri host) =>
            _inner is not { } inner ||
            host.IsLoopback ||
            inner.IsBypassed(host);
    }
}
