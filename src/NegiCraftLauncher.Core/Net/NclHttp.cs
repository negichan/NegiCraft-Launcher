using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Authentication;

namespace NegiCraftLauncher.Core.Net;

public static class NclHttp
{
    private static readonly Lazy<HttpClient> LazyClient = new(CreateClient);

    public static HttpClient Shared => LazyClient.Value;

    public static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(8),
            MaxConnectionsPerServer = 128,
            // Windows SChannel TLS 1.3 在部分国内镜像/CDN（如 BMCLAPI 入口）上会直接 RST，
            // 显式使用 TLS 1.2 与 Java/HMCL/PCL2 行为保持一致，兼顾 Mojang、BMCLAPI、Fabric 与 Modrinth。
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

        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NegiCraftLauncher", "1.0"));
        client.DefaultRequestHeaders.Accept.ParseAdd("*/*");
        return client;
    }
}
