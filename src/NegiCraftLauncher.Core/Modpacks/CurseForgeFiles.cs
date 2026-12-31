using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.CurseForge;

namespace NegiCraftLauncher.Core.Modpacks;

/// <summary>
/// CurseForge 的包只写 <c>projectID / fileID</c>，下载地址要现查。
///
/// <para>优先走 MCIM 免密钥批量接口（<c>POST https://mod.mcimirror.top/curseforge/v1/mods/files</c>）：
/// 一次可解析 100 个 fileId，返回真实文件名、CDN 直链、大小与 SHA-1，速度比逐项目拉取
/// <c>cfwidget</c> 全量历史快一个数量级，且不会因热门模组 JSON 过大而超时。</para>
///
/// <para>若批量接口漏掉个别文件，按顺序回退：MCIM 单文件 → 官方 API（若已配置 Key）→ <c>api.cfwidget.com</c>。</para>
/// </summary>
public sealed class CurseForgeFiles
{
    private const string McimFilesBatchUrl = "https://mod.mcimirror.top/curseforge/v1/mods/files";
    private const string OfficialFilesBatchUrl = "https://api.curseforge.com/v1/mods/files";
    private const int BatchSize = 100;

    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, Dictionary<string, CursedFile>> _byProject =
        new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CursedFile> _byFileId =
        new(StringComparer.Ordinal);

    public CurseForgeFiles(HttpClient? http = null) => _http = http ?? Net.NclHttp.Shared;

    private sealed record CursedFile(string Name, long Size, string? DownloadUrl = null, string? Sha1 = null);

    public async Task PrepareBatchAsync(
        IEnumerable<(string ProjectId, string FileId)> entries,
        CancellationToken ct,
        IProgress<(int Done, int Total)>? progress = null)
    {
        var list = entries
            .Where(e => !string.IsNullOrWhiteSpace(e.ProjectId) && !string.IsNullOrWhiteSpace(e.FileId))
            .Distinct()
            .ToList();
        if (list.Count == 0) return;

        var total = list.Count;
        var numericIds = list
            .Select(e => long.TryParse(e.FileId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : -1)
            .Where(id => id > 0)
            .Distinct()
            .ToList();

        // 1. 优先 MCIM 免密钥批量解析（一次 100 个，秒级完成）。
        var resolvedCount = 0;
        foreach (var chunk in numericIds.Chunk(BatchSize))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                resolvedCount += await FetchBatchAsync(McimFilesBatchUrl, apiKey: null, chunk, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // 批量接口波动时留给后续回退通道处理。
            }
            progress?.Report((Math.Min(total, resolvedCount), total));
        }

        // 2. 仍在缺失列表里且配置了官方 Key 的，补一次官方批量查询。
        var missing = list
            .Where(e => !_byFileId.ContainsKey(e.FileId) &&
                        !(_byProject.TryGetValue(e.ProjectId, out var m) && m.ContainsKey(e.FileId)))
            .ToList();

        if (missing.Count > 0 && CurseForgeConfig.IsConfigured)
        {
            var apiKey = CurseForgeConfig.ResolveApiKey();
            var missingIds = missing
                .Select(e => long.TryParse(e.FileId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : -1)
                .Where(id => id > 0)
                .Distinct()
                .ToList();

            foreach (var chunk in missingIds.Chunk(BatchSize))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await FetchBatchAsync(OfficialFilesBatchUrl, apiKey, chunk, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch { }
            }

            missing = list
                .Where(e => !_byFileId.ContainsKey(e.FileId) &&
                            !(_byProject.TryGetValue(e.ProjectId, out var m) && m.ContainsKey(e.FileId)))
                .ToList();
        }

        // 3. 批量接口漏掉的少数文件，尝试 MCIM 单文件端点。
        if (missing.Count > 0)
        {
            await Parallel.ForEachAsync(
                missing,
                new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
                async (entry, token) =>
                {
                    try
                    {
                        await FetchSingleFileFromMcimAsync(entry.ProjectId, entry.FileId, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch { }
                }).ConfigureAwait(false);

            missing = list
                .Where(e => !_byFileId.ContainsKey(e.FileId) &&
                            !(_byProject.TryGetValue(e.ProjectId, out var m) && m.ContainsKey(e.FileId)))
                .ToList();
        }

        // 4. 最后兜底：仅对仍未查到的 projectId 调用 cfwidget。
        if (missing.Count > 0)
        {
            var missingProjects = missing.Select(e => e.ProjectId).Distinct(StringComparer.Ordinal).ToList();
            await Parallel.ForEachAsync(
                missingProjects,
                new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
                async (projectId, token) =>
                {
                    try
                    {
                        await PrepareAsync(projectId, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch { }
                }).ConfigureAwait(false);
        }

        progress?.Report((total, total));
    }

    private async Task<int> FetchBatchAsync(string endpointUrl, string? apiKey, long[] fileIds, CancellationToken ct)
    {
        if (fileIds.Length == 0) return 0;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

        var payload = JsonSerializer.Serialize(new { fileIds });
        using var request = new HttpRequestMessage(HttpMethod.Post, endpointUrl)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrEmpty(apiKey))
            request.Headers.Add("x-api-key", apiKey);

        using var response = await _http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return 0;

        var json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return 0;

        var added = 0;
        foreach (var item in data.EnumerateArray())
        {
            if (RecordCurseFileObject(item)) added++;
        }
        return added;
    }

    private async Task FetchSingleFileFromMcimAsync(string projectId, string fileId, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

        var url = $"https://mod.mcimirror.top/curseforge/v1/mods/{projectId}/files/{fileId}";
        using var response = await _http.GetAsync(url, timeoutCts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return;

        var json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            RecordCurseFileObject(data);
        }
    }

    private bool RecordCurseFileObject(JsonElement item)
    {
        var id = Text(item, "id");
        var name = Text(item, "fileName") ?? Text(item, "name");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) return false;

        var size = item.TryGetProperty("fileLength", out var fl) && fl.TryGetInt64(out var n)
            ? n
            : (item.TryGetProperty("filesize", out var fs) && fs.TryGetInt64(out var n2) ? n2 : 0);

        var downloadUrl = Text(item, "downloadUrl");
        string? sha1 = null;
        if (item.TryGetProperty("hashes", out var hashes) && hashes.ValueKind == JsonValueKind.Array)
        {
            foreach (var h in hashes.EnumerateArray())
            {
                if (h.TryGetProperty("algo", out var algo) && algo.TryGetInt32(out var a) && a == 1)
                {
                    sha1 = Text(h, "value");
                    break;
                }
            }
        }

        _byFileId[id] = new CursedFile(name, size, downloadUrl, sha1);
        return true;
    }

    public async Task<bool> PrepareAsync(string projectId, CancellationToken ct)
    {
        if (_byProject.ContainsKey(projectId)) return true;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(12));
        using var response = await _http
            .GetAsync($"https://api.cfwidget.com/minecraft/mods/projects/{projectId}", timeoutCts.Token)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return false;

        var json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);

        var files = FindFilesArray(document.RootElement);
        if (files is null) return false;

        var map = new Dictionary<string, CursedFile>(StringComparer.Ordinal);
        foreach (var file in files.Value.EnumerateArray())
        {
            var id = Text(file, "id");
            var name = Text(file, "name");
            if (id is null || string.IsNullOrEmpty(name)) continue;

            map[id] = new CursedFile(name!, file.TryGetProperty("filesize", out var size) && size.TryGetInt64(out var n) ? n : 0);
        }

        _byProject[projectId] = map;
        return map.Count > 0;
    }

    /// <summary>cfwidget 把内容包在 <c>data</c> 里，也有版本直接摊平；两种都认。</summary>
    private static JsonElement? FindFilesArray(JsonElement root)
    {
        foreach (var candidate in new[] { root, Property(root, "data") ?? default }.Where(e => e.ValueKind == JsonValueKind.Object))
        {
            if (Property(candidate, "files") is { } files && files.ValueKind == JsonValueKind.Array) return files;
        }

        return null;
    }

    private static JsonElement? Property(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) ? value : null;

    private static string? Text(JsonElement obj, string name) =>
        Property(obj, name) is not { } value
            ? null
            : value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            };

    /// <summary>查不到就返回 false：必需文件由调用方报错，可选文件由调用方跳过。</summary>
    public bool TryResolve(string projectId, string fileId, out string url, out string fileName, out long size) =>
        TryResolve(projectId, fileId, out url, out fileName, out size, out _);

    public bool TryResolve(string projectId, string fileId, out string url, out string fileName, out long size, out string? sha1)
    {
        url = "";
        fileName = "";
        size = 0;
        sha1 = null;

        CursedFile? entry = null;
        if (!_byFileId.TryGetValue(fileId, out entry))
        {
            if (!_byProject.TryGetValue(projectId, out var map) || !map.TryGetValue(fileId, out entry))
                return false;
        }

        fileName = entry.Name;
        size = entry.Size;
        sha1 = entry.Sha1;

        if (!string.IsNullOrWhiteSpace(entry.DownloadUrl))
        {
            url = entry.DownloadUrl!;
            return true;
        }

        var numeric = long.TryParse(fileId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
            ? id
            : -1;
        if (numeric < 0) return false;

        url = string.Format(
            CultureInfo.InvariantCulture,
            "https://edge.forgecdn.net/files/{0:D4}/{1:D3}/{2}",
            numeric / 1000,
            numeric % 1000,
            Uri.EscapeDataString(entry.Name));
        return true;
    }
}
