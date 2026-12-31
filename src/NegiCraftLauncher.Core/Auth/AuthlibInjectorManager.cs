using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.Core.Auth;

public sealed record ExternalAuthPreset(string Name, string ApiRoot);

/// <summary>
/// Manages downloading, caching, and JVM argument generation for <c>authlib-injector</c>,
/// enabling external Yggdrasil / Blessing Skin servers to work seamlessly at game launch.
/// </summary>
public sealed class AuthlibInjectorManager
{
    public static readonly IReadOnlyList<ExternalAuthPreset> Presets =
    [
        new("LittleSkin", "https://littleskin.cn/api/yggdrasil"),
        new("Blessing Skin", "https://skin.prinzeugen.net/api/yggdrasil"),
    ];

    private static readonly string[] ArtifactMetadataUrls =
    [
        "https://bmclapi2.bangbang93.com/mirrors/authlib-injector/artifact/latest.json",
        "https://authlib-injector.yushi.moe/artifact/latest.json",
    ];

    private readonly HttpClient _http;
    private readonly string _cacheDir;
    private readonly string[] _metadataUrls;

    public AuthlibInjectorManager(HttpClient? http = null, string? cacheDirectory = null, string[]? metadataUrls = null)
    {
        _http = http ?? NclHttp.Shared;
        _cacheDir = string.IsNullOrWhiteSpace(cacheDirectory)
            ? Path.Combine(NclPaths.ToolsDirectory, "authlib-injector")
            : cacheDirectory;
        _metadataUrls = metadataUrls ?? ArtifactMetadataUrls;
    }

    public string JarPath => Path.Combine(_cacheDir, "authlib-injector.jar");
    private string VersionStampPath => Path.Combine(_cacheDir, "version.txt");

    /// <summary>
    /// Ensures <c>authlib-injector.jar</c> exists locally (downloading from mirrors if missing).
    /// Returns the full path to the jar on disk.
    /// </summary>
    public async Task<string> EnsureJarAsync(
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(_cacheDir);
        var hasCached = File.Exists(JarPath) && new FileInfo(JarPath).Length > 10 * 1024;
        if (hasCached)
        {
            return JarPath;
        }

        status?.Report("正在下载 authlib-injector…");
        Exception? lastError = null;
        foreach (var metaUrl in _metadataUrls)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

                var metaJson = await _http.GetStringAsync(metaUrl, timeoutCts.Token).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(metaJson);
                var root = doc.RootElement;
                var downloadUrl = root.TryGetProperty("download_url", out var urlEl) ? urlEl.GetString() : null;
                var expectedSha256 = root.TryGetProperty("checksums", out var csEl) &&
                                     csEl.TryGetProperty("sha256", out var shaEl)
                    ? shaEl.GetString()
                    : null;
                var version = root.TryGetProperty("version", out var verEl) ? verEl.GetString() : null;

                if (string.IsNullOrWhiteSpace(downloadUrl))
                    throw new InvalidDataException("authlib-injector 元数据缺少 download_url。");

                var bytes = await _http.GetByteArrayAsync(downloadUrl, timeoutCts.Token).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(expectedSha256))
                {
                    var actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                    if (!string.Equals(actual, expectedSha256.Trim().ToLowerInvariant(), StringComparison.Ordinal))
                    {
                        throw new InvalidDataException("authlib-injector SHA-256 校验失败。");
                    }
                }

                var tmp = JarPath + ".part";
                await File.WriteAllBytesAsync(tmp, bytes, ct).ConfigureAwait(false);
                File.Move(tmp, JarPath, overwrite: true);
                if (!string.IsNullOrWhiteSpace(version))
                {
                    try { await File.WriteAllTextAsync(VersionStampPath, version, ct).ConfigureAwait(false); } catch { }
                }

                return JarPath;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        throw new InvalidOperationException(
            $"无法下载 authlib-injector：{lastError?.Message ?? "所有镜像均不可用"}",
            lastError);
    }

    /// <summary>
    /// Fetches the authentication server's Yggdrasil metadata document as Base64 for
    /// <c>-Dauthlibinjector.yggdrasil.prefetched</c>. Returns null if fetching fails.
    /// </summary>
    public async Task<string?> TryFetchPrefetchedMetadataAsync(string authServerUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(authServerUrl)) return null;
        try
        {
            var apiRoot = YggdrasilAuthClient.NormaliseApiRoot(authServerUrl);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));
            var json = await _http.GetStringAsync(apiRoot, timeoutCts.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return null;
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        }
        catch
        {
            return null;
        }
    }

    public static IReadOnlyList<string> BuildJvmArguments(
        string jarPath,
        string authServerUrl,
        string? prefetchedBase64 = null)
    {
        var apiRoot = YggdrasilAuthClient.NormaliseApiRoot(authServerUrl);
        var args = new List<string>(2)
        {
            $"-javaagent:{jarPath}={apiRoot}",
        };
        if (!string.IsNullOrWhiteSpace(prefetchedBase64))
        {
            args.Add($"-Dauthlibinjector.yggdrasil.prefetched={prefetchedBase64}");
        }
        return args;
    }
}
