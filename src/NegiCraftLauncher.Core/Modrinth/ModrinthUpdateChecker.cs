using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.Core.Modrinth;

public sealed record ModUpdateCandidate(
    string FilePath,
    string Sha1,
    string ProjectId,
    string CurrentVersionId,
    string LatestVersionId,
    string LatestVersionNumber,
    string LatestFileName,
    string DownloadUrl,
    long FileSize,
    string? ExpectedSha1);

/// <summary>
/// Checks installed mods/resourcepacks/shaders against Modrinth's batch hash-update endpoint
/// (<c>POST /v2/version_files/update</c>).
/// </summary>
public sealed class ModrinthUpdateChecker
{
    private const string UpdateUrl = "https://api.modrinth.com/v2/version_files/update";
    private readonly HttpClient _http;

    public ModrinthUpdateChecker(HttpClient? http = null) => _http = http ?? NclHttp.Shared;

    public async Task<IReadOnlyList<ModUpdateCandidate>> CheckUpdatesAsync(
        IEnumerable<string> filePaths,
        string gameVersion,
        IEnumerable<string>? loaders = null,
        CancellationToken ct = default)
    {
        var hashToPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in filePaths.Where(File.Exists))
        {
            ct.ThrowIfCancellationRequested();
            var sha1 = await ComputeSha1HexAsync(path, ct).ConfigureAwait(false);
            hashToPath[sha1] = path;
        }

        if (hashToPath.Count == 0) return Array.Empty<ModUpdateCandidate>();

        var payload = JsonSerializer.Serialize(new
        {
            hashes = hashToPath.Keys.ToArray(),
            algorithm = "sha1",
            loaders = (loaders ?? Array.Empty<string>()).ToArray(),
            game_versions = string.IsNullOrWhiteSpace(gameVersion) ? Array.Empty<string>() : new[] { gameVersion },
        });

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

        HttpResponseMessage? response = null;
        Exception? lastError = null;
        foreach (var candidateUrl in NegiCraftLauncher.Core.Net.McimMirror.ModrinthApiCandidates(UpdateUrl))
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, candidateUrl)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                };
                var resp = await _http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    response = resp;
                    break;
                }
                lastError = new HttpRequestException($"Modrinth 更新检查失败（HTTP {(int)resp.StatusCode}）。");
                resp.Dispose();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                lastError = ex;
            }
        }
        if (response is null)
            throw lastError ?? new HttpRequestException("Modrinth 更新检查失败。");
        using var _ = response;

        var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return Array.Empty<ModUpdateCandidate>();

        var updates = new List<ModUpdateCandidate>();
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (!hashToPath.TryGetValue(prop.Name, out var localPath)) continue;
            var latest = prop.Value;
            if (latest.ValueKind != JsonValueKind.Object) continue;

            var latestVersionId = GetString(latest, "id") ?? "";
            var projectId = GetString(latest, "project_id") ?? "";
            var versionNumber = GetString(latest, "version_number") ?? latestVersionId;
            if (!latest.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) continue;

            var primary = files.EnumerateArray().FirstOrDefault(f =>
                f.TryGetProperty("primary", out var p) && p.ValueKind == JsonValueKind.True);
            if (primary.ValueKind != JsonValueKind.Object)
                primary = files.EnumerateArray().FirstOrDefault();
            if (primary.ValueKind != JsonValueKind.Object) continue;

            var url = GetString(primary, "url") ?? "";
            var fileName = GetString(primary, "filename") ?? "";
            var size = primary.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var n) ? n : 0;
            string? expectedSha1 = null;
            if (primary.TryGetProperty("hashes", out var hashes) && hashes.ValueKind == JsonValueKind.Object)
            {
                expectedSha1 = GetString(hashes, "sha1");
            }

            if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(fileName)) continue;
            if (!string.IsNullOrEmpty(expectedSha1) &&
                string.Equals(expectedSha1, prop.Name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            updates.Add(new ModUpdateCandidate(
                localPath,
                prop.Name,
                projectId,
                "",
                latestVersionId,
                versionNumber,
                fileName,
                url,
                size,
                expectedSha1));
        }

        return updates;
    }

    public static async Task<string> ComputeSha1HexAsync(string path, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA1.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string? GetString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;
}
