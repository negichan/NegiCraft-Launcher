using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace NegiCraftLauncher.Core.Net;

public sealed record DownloadItem(
    IReadOnlyList<string> Urls,
    string TargetPath,
    long? Size = null,
    string? Sha1 = null,
    string? Label = null)
{
    /// <summary>Re-hash files that already exist. Worth it for the few large, critical files; too
    /// slow to do for the thousands of small asset objects, which are verified once on arrival.</summary>
    public bool CheckExistingHash { get; init; }

    public static DownloadItem Of(string url, string targetPath, long? size = null, string? sha1 = null,
        string? label = null, bool checkExistingHash = false) =>
        new(new[] { url }, targetPath, size, sha1, label) { CheckExistingHash = checkExistingHash };
}

public sealed record DownloadFailure(string TargetPath, string Url, string Reason);

public sealed class DownloadReport
{
    public required int Total { get; init; }
    public int Fetched { get; init; }
    public int Reused { get; init; }
    public long BytesTransferred { get; init; }
    public IReadOnlyList<DownloadFailure> Failures { get; init; } = [];

    public bool Success => Failures.Count == 0;

    public void ThrowIfFailed(string stage)
    {
        if (Success) return;
        const int maxListed = 10;
        if (Failures.Count == 1)
        {
            var only = Failures[0];
            throw new IOException($"{stage}失败：{Path.GetFileName(only.TargetPath)} — {only.Reason}");
        }

        var lines = Failures
            .Take(maxListed)
            .Select(f => $"  - {Path.GetFileName(f.TargetPath)} — {f.Reason}");
        var extra = Failures.Count > maxListed
            ? $"{Environment.NewLine}  - …（其余 {Failures.Count - maxListed} 个文件失败）"
            : "";
        throw new IOException($"{stage}失败（共 {Failures.Count} 个文件）：{Environment.NewLine}{string.Join(Environment.NewLine, lines)}{extra}");
    }
}

public sealed record DownloadProgress(
    string Stage,
    int TotalItems,
    int CompletedItems,
    long TotalBytes,
    long CompletedBytes,
    string? CurrentItem,
    double BytesPerSecond = 0,
    double? EstimatedSecondsRemaining = null)
{
    public double Percent => TotalBytes > 0
        ? Math.Clamp((double)CompletedBytes / TotalBytes, 0, 1)
        : (TotalItems == 0 ? 1 : Math.Clamp((double)CompletedItems / TotalItems, 0, 1));
}

public sealed class Downloader
{
    private const string TempSuffix = ".nclpart";
    private const string SegmentedTempSuffix = ".nclseg";
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(15);

    // 4 MB 一片，>= 8 MB 启用多段并行（最高 8 片，受并发度限制），兼顾 client.jar 与大模组加速。
    private const long SegmentSize = 4L * 1024 * 1024;
    private const int MaxSegmentsPerFile = 8;

    // 按主机记录短暂冷却（超时/TLS 断连/5xx/429），避免对当前网络不可达的源反复等待超时。
    private static readonly ConcurrentDictionary<string, DateTimeOffset> HostCooldowns =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly HttpClient _http;
    private readonly int _maxConcurrency;
    private readonly int _maxAttemptsPerUrl;

    // 控制真实在途连接数（而非单纯文件数），发送 HTTP 请求前就拿槽位，避免提前打开一堆排队连接。
    private readonly SemaphoreSlim _slots;

    public Downloader(HttpClient? http = null, int maxConcurrency = 16, int maxAttemptsPerUrl = 3)
    {
        _http = http ?? NclHttp.Shared;
        _maxConcurrency = Math.Max(1, maxConcurrency);
        _maxAttemptsPerUrl = Math.Max(1, maxAttemptsPerUrl);
        _slots = new SemaphoreSlim(_maxConcurrency);
    }

    public async Task<DownloadReport> RunAsync(
        string stage,
        IReadOnlyList<DownloadItem> items,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (items.Count == 0)
        {
            progress?.Report(new DownloadProgress(stage, 0, 0, 0, 0, null));
            return new DownloadReport { Total = 0 };
        }

        // LPT（最长任务优先）：大文件先排进并发槽位，避免最后只剩一个大文件拖尾。
        var ordered = items.OrderByDescending(i => i.Size ?? 0).ToList();

        var totalBytes = ordered.Sum(i => i.Size ?? 0);
        long completedBytes = 0;
        long transferredBytes = 0;
        var completedItems = 0;
        var fetched = 0;
        var reused = 0;
        var failures = new List<DownloadFailure>();
        var failuresLock = new object();
        var currentLabel = "";

        var speedLock = new object();
        var lastPublish = Stopwatch.GetTimestamp();
        var lastSpeedSample = lastPublish;
        long lastTransferredSample = 0;
        double smoothedBps = 0;

        void Publish(bool force = false)
        {
            double bps;
            long done;
            int doneItems;
            string label;
            lock (speedLock)
            {
                var now = Stopwatch.GetTimestamp();
                if (!force && Stopwatch.GetElapsedTime(lastPublish).TotalMilliseconds < 80) return;

                var dt = Stopwatch.GetElapsedTime(lastSpeedSample).TotalSeconds;
                var curTransferred = Interlocked.Read(ref transferredBytes);
                if (dt >= 0.15)
                {
                    var instant = Math.Max(0, curTransferred - lastTransferredSample) / dt;
                    smoothedBps = smoothedBps <= 0 ? instant : smoothedBps * 0.65 + instant * 0.35;
                    lastSpeedSample = now;
                    lastTransferredSample = curTransferred;
                }

                lastPublish = now;
                bps = smoothedBps;
                done = Interlocked.Read(ref completedBytes);
                doneItems = Volatile.Read(ref completedItems);
                label = Volatile.Read(ref currentLabel);
            }

            double? eta = (totalBytes > 0 && bps >= 1024 && done < totalBytes)
                ? (totalBytes - done) / bps
                : null;

            progress?.Report(new DownloadProgress(stage, ordered.Count, doneItems, totalBytes,
                Math.Clamp(done, 0, totalBytes > 0 ? totalBytes : long.MaxValue), label, bps, eta));
        }

        // 实时字节增量，并支持失败重下时回退本次未提交的字节，避免重复累加。
        void AdjustBytes(long delta, bool countsAsTransfer)
        {
            if (delta == 0) return;
            Interlocked.Add(ref completedBytes, delta);
            if (countsAsTransfer && delta > 0) Interlocked.Add(ref transferredBytes, delta);
            Publish();
        }

        Publish(force: true);

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = _maxConcurrency,
            CancellationToken = ct,
        };

        await Parallel.ForEachAsync(ordered, options, async (item, token) =>
        {
            NclPaths.EnsureDirectory(Path.GetDirectoryName(item.TargetPath)!);
            Volatile.Write(ref currentLabel, item.Label ?? Path.GetFileName(item.TargetPath));

            if (File.Exists(item.TargetPath) && ExistingFileIsUsable(item))
            {
                Interlocked.Increment(ref reused);
                Interlocked.Add(ref completedBytes, item.Size ?? new FileInfo(item.TargetPath).Length);
                Interlocked.Increment(ref completedItems);
                Publish();
                return;
            }

            long itemTicked = 0;
            void OnBytes(long n, bool isNetwork)
            {
                Interlocked.Add(ref itemTicked, n);
                AdjustBytes(n, isNetwork);
            }

            void ResetItemTicks()
            {
                var prev = Interlocked.Exchange(ref itemTicked, 0);
                if (prev > 0) AdjustBytes(-prev, countsAsTransfer: false);
            }

            DownloadFailure? failure = null;
            var candidateUrls = OrderByHostHealth(item.Urls);
            foreach (var url in candidateUrls)
            {
                for (var attempt = 1; attempt <= _maxAttemptsPerUrl; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        await FetchAsync(url, item, OnBytes, ResetItemTicks, token).ConfigureAwait(false);
                        ClearHostCooldown(url);
                        failure = null;
                        break;
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (HttpRequestException ex) when (IsNonRetryableStatus(ex.StatusCode))
                    {
                        // 404/403/401/410 等状态直接切下一个镜像源，避免白白重试浪费时间；不惩罚主机健康度。
                        failure = new DownloadFailure(item.TargetPath, url, Describe(ex));
                        break;
                    }
                    catch (RedirectNodeException ex)
                    {
                        // BMCLAPI 的 302 边缘节点断连/超时只冷却该边缘节点，避免误伤中心入口域名。
                        RecordHostFailure(ex.NodeUrl, ex.InnerException ?? ex);
                        failure = new DownloadFailure(item.TargetPath, url, Describe(ex.InnerException ?? ex));
                        if (attempt < _maxAttemptsPerUrl)
                        {
                            var delay = GetRetryDelay(ex.InnerException ?? ex, attempt);
                            await Task.Delay(delay, token).ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex)
                    {
                        RecordHostFailure(url, ex);
                        failure = new DownloadFailure(item.TargetPath, url, Describe(ex));
                        if (attempt < _maxAttemptsPerUrl)
                        {
                            var delay = GetRetryDelay(ex, attempt);
                            await Task.Delay(delay, token).ConfigureAwait(false);
                        }
                    }
                }

                if (failure is null) break;
            }

            if (failure is null)
            {
                Interlocked.Increment(ref fetched);
                var expected = item.Size ?? 0;
                var unsettled = expected - Interlocked.Read(ref itemTicked);
                if (unsettled > 0) AdjustBytes(unsettled, countsAsTransfer: false);
            }
            else
            {
                lock (failuresLock) failures.Add(failure);
                var unsettled = (item.Size ?? 0) - Interlocked.Read(ref itemTicked);
                if (unsettled > 0) AdjustBytes(unsettled, countsAsTransfer: false);
            }

            Interlocked.Increment(ref completedItems);
            Publish();
        }).ConfigureAwait(false);

        Publish(force: true);

        return new DownloadReport
        {
            Total = ordered.Count,
            Fetched = Volatile.Read(ref fetched),
            Reused = Volatile.Read(ref reused),
            BytesTransferred = Interlocked.Read(ref transferredBytes),
            Failures = failures,
        };
    }

    private static bool IsNonRetryableStatus(HttpStatusCode? status) => status is
        HttpStatusCode.Unauthorized or
        HttpStatusCode.Forbidden or
        HttpStatusCode.NotFound or
        HttpStatusCode.MethodNotAllowed or
        HttpStatusCode.Gone or
        HttpStatusCode.UnavailableForLegalReasons;

    private bool ExistingFileIsUsable(DownloadItem item)
    {
        try
        {
            var info = new FileInfo(item.TargetPath);
            if (!info.Exists || info.Length == 0) return false;
            if (item.CheckExistingHash && item.Sha1 is { } sha1)
            {
                return string.Equals(HashFile(item.TargetPath), sha1, StringComparison.OrdinalIgnoreCase);
            }
            if (item.Size is { } expected && info.Length != expected) return false;

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private async Task FetchAsync(
        string url, DownloadItem item, Action<long, bool> onBytes, Action resetItemTicks, CancellationToken ct)
    {
        var tempPath = item.TargetPath + TempSuffix;
        var segPath = item.TargetPath + SegmentedTempSuffix;

        var usedSegmented = false;
        if (item.Size is >= SegmentSize * 2 && _maxConcurrency >= 2)
        {
            try
            {
                resetItemTicks();
                usedSegmented = await FetchSegmentedAsync(url, segPath, item.Size.Value, onBytes, ct)
                    .ConfigureAwait(false);
                if (usedSegmented)
                {
                    VerifyAndCommit(segPath, item);
                    TryDelete(tempPath);
                    return;
                }
            }
            catch
            {
                TryDelete(segPath);
                throw;
            }
            finally
            {
                if (!usedSegmented) TryDelete(segPath);
            }
        }

        // 单流下载保留 .nclpart 以支持暂停/取消/弱网中断后的 HTTP Range 断点续传；
        // 仅在校验失败（大小或 SHA-1 不符）或成功提交后才删掉它。
        await FetchWholeAsync(url, tempPath, item.Size, onBytes, resetItemTicks, ct).ConfigureAwait(false);
        try
        {
            VerifyAndCommit(tempPath, item);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    /// <summary>
    ///     把大文件切为多个 Range 分片并发下载。
    ///     <para>
    ///     防死锁策略：只有第 0 片会等待信号量；其余分片通过 <see cref="SemaphoreSlim.Wait(int)"/>
    ///     机会式抢占空闲槽位。当整条链路已被其他文件占满时，不会互相等待卡死；而单独下载大文件时
    ///     能立即吃满最多 <see cref="MaxSegmentsPerFile"/> 条连接。
    ///     </para>
    /// </summary>
    private async Task<bool> FetchSegmentedAsync(string url, string tempPath, long size,
        Action<long, bool> onBytes, CancellationToken ct)
    {
        var segmentCount = (int)Math.Clamp((size + SegmentSize - 1) / SegmentSize, 2, Math.Min(MaxSegmentsPerFile, _maxConcurrency));
        var chunk = (size + segmentCount - 1) / segmentCount;

        // 构造所有分片范围，第 0 片兼作 Range 探测。
        var ranges = new List<(long From, long To)>(segmentCount);
        for (var start = 0L; start < size; start += chunk)
        {
            ranges.Add((start, Math.Min(size, start + chunk) - 1));
        }

        using var firstSlot = await AcquireSlotAsync(ct).ConfigureAwait(false);
        using var probe = await SendRangeAsync(url, ranges[0].From, ranges[0].To, ct).ConfigureAwait(false);
        if (IsNonRetryableStatus(probe.StatusCode))
        {
            probe.EnsureSuccessStatusCode();
        }
        if (probe.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
        {
            throw new RateLimitedException(probe.StatusCode, ParseRateLimitDelay(probe));
        }
        if (probe.StatusCode != HttpStatusCode.PartialContent)
        {
            return false;
        }

        await using var target = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None,
            81920, FileOptions.Asynchronous);
        target.SetLength(size);
        var handle = target.SafeFileHandle;

        var nextIndex = 1; // 索引 0 已在 probe 手上。
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var linkedCt = linkedCts.Token;

        async Task RunExtraWorkerAsync()
        {
            while (true)
            {
                if (!_slots.Wait(0)) return;
                using var slot = new Slot(_slots);
                var idx = Interlocked.Increment(ref nextIndex) - 1;
                if (idx >= ranges.Count) return;

                var (from, to) = ranges[idx];
                using var response = await SendRangeAsync(url, from, to, linkedCt).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.StatusCode != HttpStatusCode.PartialContent)
                {
                    throw new IOException($"分片响应异常（期望 206，实际 {(int)response.StatusCode}）");
                }
                await CopySegmentAsync(response, handle, from, to - from + 1, onBytes, linkedCt).ConfigureAwait(false);
            }
        }

        // 先启动最多 (ranges.Count - 1) 个机会式辅助协程去吃空闲槽位；第 0 片在当前已持有的槽位上并行拉取。
        var helperCount = Math.Min(ranges.Count - 1, MaxSegmentsPerFile - 1);
        var workers = new List<Task>(helperCount + 1);
        for (var i = 0; i < helperCount; i++)
        {
            workers.Add(Task.Run(RunExtraWorkerAsync, linkedCt));
        }

        workers.Add(Task.Run(async () =>
        {
            // 先把已打开的 probe 读完，然后继续从剩余分片队列里取活干（不会再等待新槽位）。
            await CopySegmentAsync(probe, handle, ranges[0].From, ranges[0].To - ranges[0].From + 1, onBytes, linkedCt).ConfigureAwait(false);
            while (true)
            {
                var idx = Interlocked.Increment(ref nextIndex) - 1;
                if (idx >= ranges.Count) return;
                var (from, to) = ranges[idx];
                using var response = await SendRangeAsync(url, from, to, linkedCt).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.StatusCode != HttpStatusCode.PartialContent)
                {
                    throw new IOException($"分片响应异常（期望 206，实际 {(int)response.StatusCode}）");
                }
                await CopySegmentAsync(response, handle, from, to - from + 1, onBytes, linkedCt).ConfigureAwait(false);
            }
        }, linkedCt));

        try
        {
            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        catch
        {
            linkedCts.Cancel();
            try { await Task.WhenAll(workers).ConfigureAwait(false); } catch { }
            throw;
        }

        return true;
    }

    private async Task<HttpResponseMessage> SendRangeAsync(string url, long from, long to, CancellationToken ct)
    {
        using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        headerCts.CancelAfter(HeaderTimeout);
        try
        {
            return await _http.SendAsync(new HttpRequestMessage(HttpMethod.Get, url)
            {
                Headers = { Range = new RangeHeaderValue(from, to) },
            }, HttpCompletionOption.ResponseHeadersRead, headerCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException($"连接响应超时（超过 {(int)HeaderTimeout.TotalSeconds} 秒）");
        }
    }

    private static async Task CopySegmentAsync(HttpResponseMessage response, SafeFileHandle handle, long offset,
        long expectedLength, Action<long, bool> onBytes, CancellationToken ct)
    {
        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var position = offset;
        await CopyWithStallTimeoutAsync(source, async (chunk, token) =>
        {
            await RandomAccess.WriteAsync(handle, chunk, position, token).ConfigureAwait(false);
            position += chunk.Length;
        }, n => onBytes(n, true), ct).ConfigureAwait(false);

        var written = position - offset;
        if (written != expectedLength)
        {
            throw new IOException($"分片大小不符（期望 {expectedLength}，实际 {written}）");
        }
    }

    private async Task FetchWholeAsync(
        string url, string tempPath, long? expectedSize,
        Action<long, bool> onBytes, Action resetItemTicks, CancellationToken ct)
    {
        using var slot = await AcquireSlotAsync(ct).ConfigureAwait(false);

        long resumeFrom = 0;
        try
        {
            var info = new FileInfo(tempPath);
            if (info.Exists && info.Length > 0)
            {
                if (expectedSize is { } expected && info.Length >= expected)
                {
                    // 已够大但之前可能未通过校验，清理重来。
                    TryDelete(tempPath);
                }
                else
                {
                    resumeFrom = info.Length;
                }
            }
        }
        catch
        {
            resumeFrom = 0;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (resumeFrom > 0)
        {
            request.Headers.Range = new RangeHeaderValue(resumeFrom, null);
        }

        HttpResponseMessage response;
        using (var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            headerCts.CancelAfter(HeaderTimeout);
            try
            {
                response = await SendWithEdgeIsolationAsync(request, url, resumeFrom, headerCts.Token, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new IOException($"连接响应超时（超过 {(int)HeaderTimeout.TotalSeconds} 秒）");
            }
        }

        using (response)
        {
            if (resumeFrom > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                // 本地残片比服务端文件大，删掉残片触发重试。
                TryDelete(tempPath);
                throw new IOException("断点范围无效，将重新下载");
            }

            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                var wait = ParseRateLimitDelay(response);
                throw new RateLimitedException(response.StatusCode, wait);
            }

            response.EnsureSuccessStatusCode();

            var isResume = resumeFrom > 0 && response.StatusCode == HttpStatusCode.PartialContent;
            resetItemTicks();
            if (isResume)
            {
                onBytes(resumeFrom, false);
            }

            await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var target = new FileStream(
                tempPath,
                isResume ? FileMode.Append : FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                81920,
                FileOptions.SequentialScan | FileOptions.Asynchronous);

            await CopyWithStallTimeoutAsync(source, (chunk, token) => target.WriteAsync(chunk, token),
                n => onBytes(n, true), ct).ConfigureAwait(false);
        }
    }

    private static void VerifyAndCommit(string tempPath, DownloadItem item)
    {
        // 优先校验 SHA1：部分整合包（如 Better MC）的 manifest fileSize 可能与上游 CDN 相差 1～2 字节，
        // 只要哈希完全一致即表明文件完整有效；无哈希时才严格校验大小。
        if (item.Sha1 is { } sha1)
        {
            var actual = HashFile(tempPath);
            if (!string.Equals(actual, sha1, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"校验和不符（期望 {sha1[..Math.Min(12, sha1.Length)]}…，实际 {actual[..Math.Min(12, actual.Length)]}…）");
            }
        }
        else if (item.Size is { } expected)
        {
            var written = new FileInfo(tempPath).Length;
            if (written != expected)
            {
                throw new IOException($"大小不符（期望 {expected}，实际 {written}）");
            }
        }

        File.Move(tempPath, item.TargetPath, overwrite: true);
    }

    private async ValueTask<IDisposable> AcquireSlotAsync(CancellationToken ct)
    {
        await _slots.WaitAsync(ct).ConfigureAwait(false);
        return new Slot(_slots);
    }

    private sealed class Slot : IDisposable
    {
        private readonly SemaphoreSlim _semaphore;

        public Slot(SemaphoreSlim semaphore) => _semaphore = semaphore;

        public void Dispose() => _semaphore.Release();
    }

    private static async Task CopyWithStallTimeoutAsync(Stream source,
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> write, Action<long> onBytes, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        long lastActivity = Stopwatch.GetTimestamp();

        // A connection that accepts but never answers would otherwise block the slot forever.
        var watchdog = Task.Run(async () =>
        {
            try
            {
                while (!linked.IsCancellationRequested)
                {
                    await Task.Delay(2000, linked.Token).ConfigureAwait(false);
                    if (Stopwatch.GetElapsedTime(Interlocked.Read(ref lastActivity)) > StallTimeout)
                    {
                        linked.Cancel();
                        return;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, CancellationToken.None);

        var buffer = new byte[81920];
        try
        {
            while (true)
            {
                var read = await source.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
                if (read == 0) break;
                await write(buffer.AsMemory(0, read), linked.Token).ConfigureAwait(false);
                onBytes(read);
                Interlocked.Exchange(ref lastActivity, Stopwatch.GetTimestamp());
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException($"连接停滞超过 {(int)StallTimeout.TotalSeconds} 秒");
        }
        finally
        {
            // The watchdog only stops itself when it decides a download has stalled, so a completed
            // copy has to release it; otherwise every file waits out the whole stall timeout.
            linked.Cancel();
            await watchdog.ConfigureAwait(false);
        }
    }

    public static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA1.HashData(stream)).ToLowerInvariant();
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception)
        {
        }
    }

    private static IReadOnlyList<string> OrderByHostHealth(IReadOnlyList<string> urls)
    {
        if (urls.Count <= 1 || HostCooldowns.IsEmpty) return urls;
        var now = DateTimeOffset.UtcNow;
        var healthy = new List<string>(urls.Count);
        var cooling = new List<string>();
        foreach (var url in urls)
        {
            if (TryGetHost(url, out var host) &&
                HostCooldowns.TryGetValue(host, out var until) &&
                until > now)
            {
                cooling.Add(url);
            }
            else
            {
                healthy.Add(url);
            }
        }

        if (cooling.Count == 0 || healthy.Count == 0) return urls;
        healthy.AddRange(cooling);
        return healthy;
    }

    private static void RecordHostFailure(string url, Exception ex)
    {
        if (!TryGetHost(url, out var host)) return;
        TimeSpan duration;
        if (ex is RateLimitedException rl)
        {
            duration = rl.RetryDelay ?? TimeSpan.FromSeconds(5);
        }
        else if (ex is HttpRequestException { StatusCode: >= HttpStatusCode.InternalServerError })
        {
            duration = TimeSpan.FromSeconds(20);
        }
        else
        {
            // 超时 / TLS 握手失败 / 断连：短暂降权，后续文件优先直奔可用源。
            duration = TimeSpan.FromSeconds(60);
        }

        HostCooldowns[host] = DateTimeOffset.UtcNow + duration;
    }

    private static void ClearHostCooldown(string url)
    {
        if (TryGetHost(url, out var host))
        {
            HostCooldowns.TryRemove(host, out _);
        }
    }

    private static bool TryGetHost(string url, out string host)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
        {
            host = uri.Host;
            return true;
        }
        host = "";
        return false;
    }

    private async Task<HttpResponseMessage> SendWithEdgeIsolationAsync(
        HttpRequestMessage request, string originalUrl, long resumeFrom, CancellationToken headerCt, CancellationToken outerCt)
    {
        var isBmclapiCenter = ReferenceEquals(_http, NclHttp.Shared) &&
                              TryGetHost(originalUrl, out var host) &&
                              string.Equals(host, BmclapiDownloadSource.Host, StringComparison.OrdinalIgnoreCase);
        if (!isBmclapiCenter)
        {
            return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerCt)
                .ConfigureAwait(false);
        }

        var centerResponse = await NclHttp.SharedNoRedirect
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerCt)
            .ConfigureAwait(false);

        if (centerResponse.StatusCode is not (HttpStatusCode.Found or HttpStatusCode.MovedPermanently
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect) ||
            centerResponse.Headers.Location is not { } location)
        {
            return centerResponse;
        }

        var targetUri = location.IsAbsoluteUri ? location : new Uri(new Uri(originalUrl), location);
        centerResponse.Dispose();

        // 若该边缘节点正处于冷却期，直接快速跳过并触发重试换节点，不再白等一次握手超时。
        if (HostCooldowns.TryGetValue(targetUri.Host, out var until) && until > DateTimeOffset.UtcNow)
        {
            throw new RedirectNodeException(targetUri.AbsoluteUri,
                new IOException($"镜像节点 {targetUri.Host} 暂时不可达，正在切换节点"));
        }

        using var edgeRequest = new HttpRequestMessage(HttpMethod.Get, targetUri);
        if (resumeFrom > 0)
        {
            edgeRequest.Headers.Range = new RangeHeaderValue(resumeFrom, null);
        }

        try
        {
            return await _http.SendAsync(edgeRequest, HttpCompletionOption.ResponseHeadersRead, headerCt)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (outerCt.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var inner = ex is OperationCanceledException
                ? new IOException($"镜像节点响应超时（超过 {(int)HeaderTimeout.TotalSeconds} 秒）", ex)
                : ex;
            throw new RedirectNodeException(targetUri.AbsoluteUri, inner);
        }
    }

    private sealed class RedirectNodeException : Exception
    {
        public string NodeUrl { get; }

        public RedirectNodeException(string nodeUrl, Exception inner)
            : base(inner.Message, inner)
        {
            NodeUrl = nodeUrl;
        }
    }

    private sealed class RateLimitedException : HttpRequestException
    {
        public TimeSpan? RetryDelay { get; }

        public RateLimitedException(HttpStatusCode status, TimeSpan? retryDelay)
            : base($"HTTP {(int)status} {status}", null, status)
        {
            RetryDelay = retryDelay;
        }
    }

    private static TimeSpan? ParseRateLimitDelay(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter is { } retryAfter)
        {
            if (retryAfter.Delta is { } delta && delta > TimeSpan.Zero)
            {
                return delta > TimeSpan.FromSeconds(20) ? TimeSpan.FromSeconds(20) : delta;
            }
            if (retryAfter.Date is { } date)
            {
                var diff = date - DateTimeOffset.UtcNow;
                if (diff > TimeSpan.Zero)
                {
                    return diff > TimeSpan.FromSeconds(20) ? TimeSpan.FromSeconds(20) : diff;
                }
            }
        }

        if (response.Headers.TryGetValues("X-RateLimit-Reset-short", out var values))
        {
            var raw = values.FirstOrDefault();
            if (int.TryParse(raw, out var seconds) && seconds > 0)
            {
                return TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 20));
            }
        }

        return null;
    }

    private static TimeSpan GetRetryDelay(Exception ex, int attempt)
    {
        if (ex is RateLimitedException rl)
        {
            return rl.RetryDelay ?? TimeSpan.FromSeconds(Math.Min(6, 2 * attempt));
        }
        if (ex is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable })
        {
            return TimeSpan.FromSeconds(Math.Min(6, 2 * attempt));
        }
        return TimeSpan.FromMilliseconds(250 * attempt);
    }

    private static string Describe(Exception ex) => ex switch
    {
        HttpRequestException http when http.StatusCode is { } code => $"HTTP {(int)code} {code}",
        HttpRequestException http => http.Message,
        IOException io => io.Message,
        _ => ex.Message,
    };
}
