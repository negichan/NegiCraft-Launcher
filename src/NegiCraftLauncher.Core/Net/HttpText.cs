using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.Core.Net;

/// <summary>
/// 服务器上次给的缓存验证头。下次原样带回去（<c>If-None-Match</c> / <c>If-Modified-Since</c>），
/// 内容没变就只会拿回一个 304，不用重新下载和解析。
/// </summary>
public sealed record HttpValidators(string? ETag, string? LastModified);

/// <summary>一次文本抓取的结果。<see cref="NotModified"/> 为 true 时 <see cref="Text"/> 是 <c>null</c>。</summary>
public sealed record HttpTextResult(string? Text, HttpValidators Validators, bool NotModified);

/// <summary>
/// Small text fetches with mirror fallback. Separate from <see cref="Downloader"/> because these are
/// parsed in memory rather than written to disk.
/// </summary>
public static class HttpText
{
    public static async Task<string> FetchAsync(HttpClient http, IReadOnlyList<string> urls,
        CancellationToken ct = default, TimeSpan? perAttemptTimeout = null)
    {
        var timeout = perAttemptTimeout ?? (urls.Count > 1 ? TimeSpan.FromSeconds(10) : TimeSpan.FromSeconds(25));
        var maxAttempts = urls.Count > 1 ? 1 : 2;
        Exception? last = null;
        foreach (var url in urls)
        {
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (timeout > TimeSpan.Zero) attemptCts.CancelAfter(timeout);
                try
                {
                    using var response = await http.GetAsync(url, attemptCts.Token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    var bytes = await response.Content.ReadAsByteArrayAsync(attemptCts.Token).ConfigureAwait(false);
                    return Encoding.UTF8.GetString(bytes);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Gone)
                {
                    last = ex;
                    break;
                }
                catch (Exception ex)
                {
                    last = ex;
                    if (attempt < maxAttempts) await Task.Delay(250, ct).ConfigureAwait(false);
                }
            }
        }

        throw new IOException($"无法获取 {urls[0]}" + (last is null ? "" : $"：{last.Message}"), last);
    }

    /// <summary>
    /// 带验证头的抓取：带上 <paramref name="validators"/>（有的话），服务器认得就回 304。
    /// 换了镜像也不碍事 —— 对方不认这个验证头就会照常给 200 和一份新内容。
    /// 镜像回退与重试的节奏和 <see cref="FetchAsync"/> 一致。
    /// </summary>
    public static async Task<HttpTextResult> FetchConditionalAsync(HttpClient http, IReadOnlyList<string> urls,
        HttpValidators? validators, CancellationToken ct = default, TimeSpan? perAttemptTimeout = null)
    {
        Exception? last = null;
        foreach (var url in urls)
        {
            // 多候选源时每个候选先试一次快速回退；单候选源才重试两次。
            var maxAttempts = urls.Count > 1 ? 1 : 2;
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                CancellationTokenSource? attemptCts = null;
                var effectiveCt = ct;
                if (perAttemptTimeout is { } limit && limit > TimeSpan.Zero)
                {
                    attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    attemptCts.CancelAfter(limit);
                    effectiveCt = attemptCts.Token;
                }

                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    if (validators?.ETag is { } etag)
                    {
                        request.Headers.TryAddWithoutValidation("If-None-Match", etag);
                    }
                    if (validators?.LastModified is { } modified)
                    {
                        request.Headers.TryAddWithoutValidation("If-Modified-Since", modified);
                    }

                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, effectiveCt)
                        .ConfigureAwait(false);
                    if (response.StatusCode == HttpStatusCode.NotModified)
                    {
                        // 304 没有正文，也不会重发验证头：原来那份继续用。
                        return new HttpTextResult(null, validators ?? new HttpValidators(null, null), NotModified: true);
                    }

                    response.EnsureSuccessStatusCode();
                    var bytes = await response.Content.ReadAsByteArrayAsync(effectiveCt).ConfigureAwait(false);
                    var next = new HttpValidators(
                        response.Headers.ETag?.ToString(),
                        response.Content.Headers.LastModified?.ToString("R"));
                    return new HttpTextResult(Encoding.UTF8.GetString(bytes), next, NotModified: false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    last = ex;
                    if (attempt < maxAttempts) await Task.Delay(300, ct).ConfigureAwait(false);
                }
                finally
                {
                    attemptCts?.Dispose();
                }
            }
        }

        throw new IOException($"无法获取 {urls[0]}" + (last is null ? "" : $"：{last.Message}"), last);
    }

    public static async Task<byte[]> FetchBytesAsync(HttpClient http, IReadOnlyList<string> urls,
        CancellationToken ct = default, TimeSpan? perAttemptTimeout = null)
    {
        var timeout = perAttemptTimeout ?? (urls.Count > 1 ? TimeSpan.FromSeconds(10) : TimeSpan.FromSeconds(25));
        Exception? last = null;
        foreach (var url in urls)
        {
            ct.ThrowIfCancellationRequested();
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (timeout > TimeSpan.Zero) attemptCts.CancelAfter(timeout);
            try
            {
                return await http.GetByteArrayAsync(url, attemptCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
            }
        }

        throw new IOException($"无法获取 {urls[0]}" + (last is null ? "" : $"：{last.Message}"), last);
    }
}
