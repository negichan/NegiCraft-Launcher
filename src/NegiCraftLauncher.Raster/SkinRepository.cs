using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json;

namespace NegiCraftLauncher.Raster;

/// <summary>一张皮肤：PNG 原始字节 + 是否为细手臂模型。</summary>
public sealed record SkinData(byte[] Bytes, bool IsSlim);

/// <summary>皮肤来源，用于界面显示命中状态（缓存 / 内置 / 在线）。</summary>
public enum SkinSource
{
    MemoryCache,
    DiskCache,
    Bundled,
    Online,
}

/// <summary>携带来源信息的皮肤获取结果。</summary>
public sealed record SkinFetchResult(SkinData Data, SkinSource Source);

/// <summary>
/// 皮肤获取：内存缓存 → 磁盘缓存（<c>%APPDATA%\NCL\cache\skins</c>）→ 内置资源 → 在线拉取。
///
/// <para>这是从 Avalonia 版 <c>Skin/Services/SkinService.cs</c> 剥出来的平台中立部分：
/// 唯一改动是把 <c>AssetLoader</c>（Avalonia 资源系统）换成程序集内嵌资源，
/// 把 <c>SKBitmap</c> 换成 <see cref="SkinTexture"/>，逻辑与缓存策略逐行保持一致。</para>
/// </summary>
public static class SkinRepository
{
    private static HttpClient Http = CreateHttpClient();

    /// <summary>允许宿主注入共享的代理感知 HttpClient（如 <c>NclHttp.Shared</c>），确保皮肤请求遵循启动器代理设置。</summary>
    public static void ConfigureHttpClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        Http = httpClient;
    }
    private static readonly ConcurrentDictionary<string, SkinData> MemoryCache = new(StringComparer.OrdinalIgnoreCase);
    private static long _mojangCooldownUntilTick;

    /// <summary>Minotar 在查不到玩家时会返回一个 2425 字节的默认 Steve，必须当成失败。</summary>
    private const int MinotarDummyLength = 2425;

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(2.5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            MaxConnectionsPerServer = 16,
        };

        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3.5) };
    }

    public static string CacheDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NCL", "cache", "skins");

    /// <summary>仅查询内存缓存（零 IO），供输入预览时瞬时命中。</summary>
    public static SkinData? TryGetCached(string username) =>
        !string.IsNullOrWhiteSpace(username) && MemoryCache.TryGetValue(username, out var cached)
            ? cached
            : null;

    /// <summary>为本地/离线账户导入自定义 PNG 皮肤并立即刷新内存与磁盘缓存。</summary>
    public static async Task<SkinData> ImportLocalSkinAsync(
        string username,
        string pngPath,
        bool? isSlimOverride = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(username))
            throw new ArgumentException("玩家名不能为空。", nameof(username));
        if (string.IsNullOrWhiteSpace(pngPath) || !File.Exists(pngPath))
            throw new FileNotFoundException("找不到皮肤文件。", pngPath);

        var bytes = await File.ReadAllBytesAsync(pngPath, ct);
        if (bytes.Length == 0 || SkinTexture.Decode(bytes) is null)
            throw new InvalidDataException("选择的不是有效的 PNG 皮肤图片。");

        var isSlim = isSlimOverride ?? InferIsSlim(bytes, username);
        var data = new SkinData(bytes, isSlim);
        MemoryCache[username] = data;
        await WriteCacheAsync(
            Path.Combine(CacheDirectory, $"{username}.png"),
            Path.Combine(CacheDirectory, $"{username}.model"),
            bytes,
            isSlim);
        return data;
    }

    /// <summary>
    /// 仅查询本地来源（内存缓存 → 磁盘缓存 → 内置资源），绝不发起网络请求。
    /// 命中磁盘缓存或内置资源时会自动回填内存缓存。
    /// </summary>
    public static async Task<SkinFetchResult?> TryGetLocalAsync(
        string username,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(username)) return null;
        ct.ThrowIfCancellationRequested();

        if (MemoryCache.TryGetValue(username, out var cached))
        {
            return new SkinFetchResult(cached, SkinSource.MemoryCache);
        }

        var diskPath = Path.Combine(CacheDirectory, $"{username}.png");
        var modelPath = Path.Combine(CacheDirectory, $"{username}.model");

        // 1. 磁盘缓存
        try
        {
            if (File.Exists(diskPath))
            {
                var bytes = await File.ReadAllBytesAsync(diskPath, ct);
                if (bytes.Length > 0 && bytes.Length != MinotarDummyLength)
                {
                    bool isSlim;
                    if (File.Exists(modelPath))
                    {
                        var modelText = (await File.ReadAllTextAsync(modelPath, ct)).Trim();
                        isSlim = string.Equals(modelText, "slim", StringComparison.OrdinalIgnoreCase);
                    }
                    else
                    {
                        isSlim = InferIsSlim(bytes, username);
                        try
                        {
                            await File.WriteAllTextAsync(modelPath, isSlim ? "slim" : "classic", ct);
                        }
                        catch
                        {
                            // 缓存写不进去不影响这次使用。
                        }
                    }

                    var skinData = new SkinData(bytes, isSlim);
                    MemoryCache[username] = skinData;
                    return new SkinFetchResult(skinData, SkinSource.DiskCache);
                }

                if (bytes.Length == MinotarDummyLength)
                {
                    File.Delete(diskPath);
                    if (File.Exists(modelPath)) File.Delete(modelPath);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 缓存目录不可读就当作没有。
        }

        // 2. 内置资源（skin_miku_mew.png 之类）
        try
        {
            var bundled = DefaultSkins.TryRead(username.ToLowerInvariant());
            if (bundled is not null && bundled.Length > 0)
            {
                var isSlim = InferIsSlim(bundled, username);
                var skinData = new SkinData(bundled, isSlim);
                MemoryCache[username] = skinData;
                await WriteCacheAsync(diskPath, modelPath, bundled, isSlim);
                return new SkinFetchResult(skinData, SkinSource.Bundled);
            }
        }
        catch
        {
            // 内置资源缺失不是错误。
        }

        return null;
    }

    public static async Task<SkinData?> GetOrFetchAsync(string username, CancellationToken ct = default) =>
        (await GetOrFetchWithSourceAsync(username, forceRefresh: false, ct))?.Data;

    public static async Task<SkinFetchResult?> GetOrFetchWithSourceAsync(
        string username,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(username)) return null;
        ct.ThrowIfCancellationRequested();

        if (!forceRefresh && await TryGetLocalAsync(username, ct) is { } local)
        {
            return local;
        }

        var diskPath = Path.Combine(CacheDirectory, $"{username}.png");
        var modelPath = Path.Combine(CacheDirectory, $"{username}.model");

        // 3. 在线：官方 + mineskin + minotar 并发竞速，最快返回有效皮肤的那一路胜出并取消其他。
        var online = await FetchOnlineConcurrentlyAsync(username, ct);

        if (online is not null && online.Bytes.Length > 0 && online.Bytes.Length != MinotarDummyLength)
        {
            MemoryCache[username] = online;
            await WriteCacheAsync(diskPath, modelPath, online.Bytes, online.IsSlim);
            return new SkinFetchResult(online, SkinSource.Online);
        }

        if (forceRefresh)
        {
            try
            {
                var bundled = DefaultSkins.TryRead(username.ToLowerInvariant());
                if (bundled is not null && bundled.Length > 0)
                {
                    var isSlim = InferIsSlim(bundled, username);
                    var skinData = new SkinData(bundled, isSlim);
                    MemoryCache[username] = skinData;
                    await WriteCacheAsync(diskPath, modelPath, bundled, isSlim);
                    return new SkinFetchResult(skinData, SkinSource.Bundled);
                }
            }
            catch
            {
            }
        }

        return null;
    }

    private static async Task WriteCacheAsync(string diskPath, string modelPath, byte[] bytes, bool isSlim)
    {
        try
        {
            Directory.CreateDirectory(CacheDirectory);
            await File.WriteAllBytesAsync(diskPath, bytes);
            await File.WriteAllTextAsync(modelPath, isSlim ? "slim" : "classic");
        }
        catch
        {
            // 落盘失败不影响本次渲染。
        }
    }

    private static bool InferIsSlim(byte[] bytes, string username)
    {
        var texture = SkinTexture.Decode(bytes);
        if (texture is not null && texture.Width >= 64 && texture.Height >= 64 && texture.Width == texture.Height)
        {
            return texture.IsSlimSkin();
        }

        return IsSlimForPlayerName(username);
    }

    private static async Task<SkinData?> FetchFromMojangAsync(string username, CancellationToken ct)
    {
        var encoded = Uri.EscapeDataString(username);
        try
        {
            using var profileResp = await Http.GetAsync(
                $"https://api.mojang.com/users/profiles/minecraft/{encoded}", ct);
            if (profileResp.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                Interlocked.Exchange(ref _mojangCooldownUntilTick, Environment.TickCount64 + 60_000);
                return null;
            }
            if (!profileResp.IsSuccessStatusCode) return null;

            var profileJson = await profileResp.Content.ReadAsStringAsync(ct);
            using var profileDoc = JsonDocument.Parse(profileJson);
            if (!profileDoc.RootElement.TryGetProperty("id", out var idElem)) return null;
            var uuid = idElem.GetString() ?? "";
            if (string.IsNullOrEmpty(uuid)) return null;

            using var sessionResp = await Http.GetAsync(
                $"https://sessionserver.mojang.com/session/minecraft/profile/{uuid}", ct);
            if (sessionResp.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                Interlocked.Exchange(ref _mojangCooldownUntilTick, Environment.TickCount64 + 60_000);
                return null;
            }
            if (!sessionResp.IsSuccessStatusCode) return null;

            var sessionJson = await sessionResp.Content.ReadAsStringAsync(ct);
            using var sessionDoc = JsonDocument.Parse(sessionJson);
            if (!sessionDoc.RootElement.TryGetProperty("properties", out var props)) return null;

            foreach (var prop in props.EnumerateArray())
            {
                if (prop.TryGetProperty("name", out var nameElem) && nameElem.GetString() == "textures"
                    && prop.TryGetProperty("value", out var valElem))
                {
                    var base64 = valElem.GetString() ?? "";
                    var decoded = Convert.FromBase64String(base64);
                    using var texDoc = JsonDocument.Parse(decoded);
                    if (texDoc.RootElement.TryGetProperty("textures", out var textures)
                        && textures.TryGetProperty("SKIN", out var skin)
                        && skin.TryGetProperty("url", out var urlElem))
                    {
                        var isSlim = false;
                        if (skin.TryGetProperty("metadata", out var metaElem)
                            && metaElem.TryGetProperty("model", out var modelElem)
                            && string.Equals(modelElem.GetString(), "slim", StringComparison.OrdinalIgnoreCase))
                        {
                            isSlim = true;
                        }

                        var skinUrl = urlElem.GetString() ?? "";
                        if (!string.IsNullOrEmpty(skinUrl))
                        {
                            var bytes = await Http.GetByteArrayAsync(skinUrl.Replace("http://", "https://"), ct);
                            if (bytes.Length > 0 && bytes.Length != MinotarDummyLength)
                            {
                                return new SkinData(bytes, isSlim);
                            }
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 网络失败就交给下一个来源。
        }

        return null;
    }

    private static async Task<SkinData?> FetchOnlineConcurrentlyAsync(string username, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var tasks = new List<Task<SkinData?>>
        {
            FetchFromMineskinAsync(username, linked.Token),
            FetchFromMinotarAsync(username, linked.Token),
        };

        var mojangCooldown = Interlocked.Read(ref _mojangCooldownUntilTick);
        if (Environment.TickCount64 >= mojangCooldown)
        {
            tasks.Add(FetchFromMojangAsync(username, linked.Token));
        }

        while (tasks.Count > 0)
        {
            var finished = await Task.WhenAny(tasks);
            tasks.Remove(finished);
            try
            {
                if (await finished is { } data)
                {
                    linked.Cancel();
                    return data;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // 单个源失败就继续等其他源。
            }
        }

        return null;
    }

    private static async Task<SkinData?> FetchFromMineskinAsync(string username, CancellationToken ct)
    {
        var encoded = Uri.EscapeDataString(username);
        try
        {
            var bytes = await Http.GetByteArrayAsync($"https://mineskin.eu/skin/{encoded}", ct);
            if (bytes.Length > 0 && bytes.Length != MinotarDummyLength)
            {
                return new SkinData(bytes, InferIsSlim(bytes, username));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
        }

        return null;
    }

    private static async Task<SkinData?> FetchFromMinotarAsync(string username, CancellationToken ct)
    {
        var encoded = Uri.EscapeDataString(username);
        try
        {
            var bytes = await Http.GetByteArrayAsync($"https://minotar.net/skin/{encoded}", ct);
            if (bytes.Length > 0 && bytes.Length != MinotarDummyLength)
            {
                return new SkinData(bytes, InferIsSlim(bytes, username));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
        }

        return null;
    }

    /// <summary>
    /// 离线玩家没有 profile 声明模型，只能从名字派生：先造一个稳定的离线 UUID，
    /// 再看它的校验位奇偶决定细手臂还是宽手臂（Alex = 细，Steve = 宽）。
    /// </summary>
    public static bool IsSlimForPlayerName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;

        if (MemoryCache.TryGetValue(name, out var cached))
        {
            return cached.IsSlim;
        }

        var modelPath = Path.Combine(CacheDirectory, $"{name}.model");
        if (File.Exists(modelPath))
        {
            try
            {
                var txt = File.ReadAllText(modelPath).Trim();
                if (string.Equals(txt, "slim", StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(txt, "classic", StringComparison.OrdinalIgnoreCase)) return false;
            }
            catch
            {
            }
        }

        if (name.Contains("alex", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Contains("steve", StringComparison.OrdinalIgnoreCase)) return false;

        return McSkinSex(McLoginLegacyUuid(name)) == "Alex";
    }

    /// <summary>
    /// 按指定皮肤 URL 拉取并缓存皮肤（用于外置 Yggdrasil / 正版已返回 SkinUrl 的场景），
    /// 命中本地缓存时直接复用，失败时静默回退到常规 <see cref="GetOrFetchAsync"/>。
    /// </summary>
    public static async Task<SkinData?> GetOrFetchFromUrlAsync(
        string username,
        string? skinUrl,
        bool? isSlimHint = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(username)) return null;

        if (!string.IsNullOrWhiteSpace(skinUrl))
        {
            var local = await TryGetLocalAsync(username, ct).ConfigureAwait(false);
            if (local is not null && local.Source != SkinSource.Bundled)
            {
                return local.Data;
            }

            try
            {
                var bytes = await Http.GetByteArrayAsync(skinUrl, ct).ConfigureAwait(false);
                if (bytes.Length > 0 && SkinTexture.Decode(bytes) is not null)
                {
                    var isSlim = isSlimHint ?? InferIsSlim(bytes, username);
                    var data = new SkinData(bytes, isSlim);
                    MemoryCache[username] = data;
                    await WriteCacheAsync(
                        Path.Combine(CacheDirectory, $"{username}.png"),
                        Path.Combine(CacheDirectory, $"{username}.model"),
                        bytes,
                        isSlim).ConfigureAwait(false);
                    return data;
                }
            }
            catch
            {
                // 网络失败时回退到常规流程。
            }
        }

        return await GetOrFetchAsync(username, ct).ConfigureAwait(false);
    }

    /// <summary>跨进程稳定的字符串哈希（djb2 变体，再折一个固定常量）。
    /// 不能用 string.GetHashCode()：.NET 每进程随机加盐，同一个名字每次算出来都不一样。</summary>
    public static ulong GetStableHashCode(string str)
    {
        var result = 5381UL;
        foreach (var v in str) result = (result << 5) ^ result ^ v;
        return result ^ 0xA98F501BC684032FUL;
    }

    private static string EnsureLength(string? str, char code, int length)
    {
        str ??= "";
        return str.Length > length ? str[..length] : str.PadLeft(length, code);
    }

    /// <summary>从玩家名派生一个固定的 32 位十六进制离线 UUID：高 16 位是名字长度，
    /// 低 16 位是稳定哈希，再把版本位写成 3、变体位写成 9。同一个名字每次一样。</summary>
    public static string McLoginLegacyUuid(string name)
    {
        var part1 = EnsureLength(name.Length.ToString("X"), '0', 16);
        var part2 = EnsureLength(GetStableHashCode(name).ToString("X"), '0', 16);
        var fullUuid = part1 + part2;
        return fullUuid[..12] + "3" + fullUuid.Substring(13, 3) + "9" + fullUuid[17..];
    }

    /// <summary>取 UUID 四个校验位（每段末位）的十六进制值异或，奇数判细手臂。
    /// 返回 "Alex" 或 "Steve"。</summary>
    public static string McSkinSex(string uuid)
    {
        if (uuid.Length != 32) return "Steve";
        var a = int.Parse(uuid[7].ToString(), System.Globalization.NumberStyles.AllowHexSpecifier);
        var b = int.Parse(uuid[15].ToString(), System.Globalization.NumberStyles.AllowHexSpecifier);
        var c = int.Parse(uuid[23].ToString(), System.Globalization.NumberStyles.AllowHexSpecifier);
        var d = int.Parse(uuid[31].ToString(), System.Globalization.NumberStyles.AllowHexSpecifier);
        return (a ^ b ^ c ^ d) % 2 != 0 ? "Alex" : "Steve";
    }
}
