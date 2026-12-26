using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Net;

namespace NegiCraftLauncher.Core.Auth;

/// <summary>
/// Uploads a skin PNG to Minecraft Services for an authenticated Microsoft account.
/// </summary>
public sealed class SkinUploader
{
    public const string UploadSkinUrl = "https://api.minecraftservices.com/minecraft/profile/skins";

    private readonly HttpClient _http;

    public SkinUploader(HttpClient? http = null) => _http = http ?? NclHttp.Shared;

    public async Task UploadMicrosoftSkinAsync(
        GameAccount account,
        string pngPath,
        bool isSlim,
        CancellationToken ct = default)
    {
        if (account.Type != GameAccountType.Microsoft)
            throw new ArgumentException("仅支持为微软正版账户上传皮肤。", nameof(account));
        if (string.IsNullOrWhiteSpace(account.AccessToken))
            throw new InvalidOperationException("账户缺少有效的访问令牌，请重新登录。");
        if (!File.Exists(pngPath))
            throw new FileNotFoundException("找不到皮肤文件。", pngPath);

        var bytes = await File.ReadAllBytesAsync(pngPath, ct).ConfigureAwait(false);
        await UploadMicrosoftSkinBytesAsync(account, bytes, isSlim, Path.GetFileName(pngPath), ct)
            .ConfigureAwait(false);
    }

    public async Task UploadMicrosoftSkinBytesAsync(
        GameAccount account,
        byte[] pngBytes,
        bool isSlim,
        string fileName = "skin.png",
        CancellationToken ct = default)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(isSlim ? "slim" : "classic"), "variant");
        var fileContent = new ByteArrayContent(pngBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(fileContent, "file", fileName);

        using var request = new HttpRequestMessage(HttpMethod.Post, UploadSkinUrl) { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.AccessToken);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(25));
        using var response = await _http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"上传皮肤失败（HTTP {(int)response.StatusCode}）。");
        }
    }
}
