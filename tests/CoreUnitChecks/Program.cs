using System.Net;
using System.Text;
using System.Text.Json;
using NegiCraftLauncher.Core.Auth;
using NegiCraftLauncher.Core.CurseForge;
using NegiCraftLauncher.Core.Instances;
using NegiCraftLauncher.Core.Java;
using NegiCraftLauncher.Core.Launch;
using NegiCraftLauncher.Core.Modrinth;
using NegiCraftLauncher.Core.Net;
using NegiCraftLauncher.Core.Versions;

int failures = 0;
void Assert(bool cond, string msg)
{
    if (!cond)
    {
        Console.Error.WriteLine($"FAIL: {msg}");
        failures++;
    }
    else
    {
        Console.WriteLine($"PASS: {msg}");
    }
}

HttpResponseMessage JsonResp(string body, HttpStatusCode status = HttpStatusCode.OK) =>
    new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

// 1. TokenProtector DPAPI round-trip & AccountStore migration
var sampleSecret = "eyJhbGciOiJSUzI1NiJ9.super-secret-token";
var protectedVal = TokenProtector.Protect(sampleSecret);
if (OperatingSystem.IsWindows())
{
    Assert(TokenProtector.IsProtected(protectedVal) && !protectedVal.Contains(sampleSecret), "DPAPI encrypts token");
    Assert(TokenProtector.Unprotect(protectedVal) == sampleSecret, "DPAPI decrypts token back");
}
else
{
    Assert(TokenProtector.Unprotect(protectedVal) == sampleSecret, "non-Windows round-trip works");
}
Assert(TokenProtector.Unprotect("dpapi:not-valid-base64!!!") == "", "corrupted DPAPI returns empty safely");

var tempAccounts = Path.Combine(Path.GetTempPath(), $"ncl-acc-{Guid.NewGuid():N}.json");
try
{
    // Legacy plaintext Microsoft account should load and transparently upgrade to DPAPI on Windows
    await File.WriteAllTextAsync(tempAccounts, """
    {
      "accounts": [
        { "id": "11111111-1111-1111-1111-111111111111", "name": "LegacyMs", "type": "microsoft", "accessToken": "plain-at", "refreshToken": "plain-rt" }
      ],
      "currentId": "11111111-1111-1111-1111-111111111111"
    }
    """);
    var store = new AccountStore(tempAccounts);
    store.Load();
    Assert(store.Current?.AccessToken == "plain-at" && store.Current?.RefreshToken == "plain-rt", "legacy plaintext MS token loads");
    if (OperatingSystem.IsWindows())
    {
        var raw = await File.ReadAllTextAsync(tempAccounts);
        Assert(raw.Contains("dpapi:") && !raw.Contains("plain-at") && !raw.Contains("plain-rt"), "legacy plaintext MS token upgraded on disk");
    }

    var reloaded = new AccountStore(tempAccounts);
    reloaded.Load();
    Assert(reloaded.Current?.AccessToken == "plain-at" && reloaded.Current?.RefreshToken == "plain-rt", "encrypted MS account reloads cleanly");
}
finally
{
    if (File.Exists(tempAccounts)) File.Delete(tempAccounts);
}

// 2. NclHttp dynamic proxy configuration & validation
Assert(!NclHttp.TryValidateProxyUrl("ftp://127.0.0.1:8080", out _), "invalid proxy scheme rejected");
Assert(NclHttp.TryValidateProxyUrl("http://127.0.0.1:7890", out _), "http proxy accepted");
Assert(NclHttp.TryValidateProxyUrl("socks5://127.0.0.1:1080", out _), "socks5 proxy accepted");
NclHttp.ConfigureProxy(true, "http://127.0.0.1:7890");
Assert(NclHttp.Proxy.GetProxy(new Uri("https://api.mojang.com"))?.AbsoluteUri == "http://127.0.0.1:7890/", "dynamic proxy routes external host");
Assert(NclHttp.Proxy.IsBypassed(new Uri("http://127.0.0.1:8080/test")), "dynamic proxy bypasses loopback");
NclHttp.ConfigureProxy(false, null);
Assert(NclHttp.Proxy.IsBypassed(new Uri("https://api.mojang.com")), "disabling proxy bypasses all");

// 3. CurseForgeClient mock search & missing key check
var cfNoKey = new CurseForgeClient(new HttpClient(new StubHandler((_, _) => throw new InvalidOperationException())), apiKey: "");
Assert(!cfNoKey.HasApiKey || Environment.GetEnvironmentVariable(CurseForgeConfig.EnvVarName) is { Length: > 0 },
    "CurseForgeClient reflects API key presence");

using var cfHttp = new HttpClient(new StubHandler((req, _) =>
{
    Assert(req.Headers.Contains("x-api-key"), "CurseForge sends x-api-key header");
    Assert(req.RequestUri!.Query.Contains("classId=6") && req.RequestUri.Query.Contains("modLoaderType=4"), "CurseForge sends classId and modLoaderType");
    return Task.FromResult(JsonResp("""
    {
      "data": [
        {
          "id": 394468,
          "slug": "sodium",
          "name": "Sodium",
          "summary": "Fast rendering engine",
          "downloadCount": 50000000,
          "classId": 6,
          "authors": [{"name":"jellysquid3"}],
          "categories": [{"name":"Performance"}],
          "logo": {"thumbnailUrl":"https://media.forgecdn.net/icon.png"},
          "links": {"websiteUrl":"https://www.curseforge.com/minecraft/mc-mods/sodium"},
          "latestFilesIndexes": [{"gameVersion":"1.21.1"}]
        }
      ],
      "pagination": {"totalCount": 1}
    }
    """));
}));
var cf = new CurseForgeClient(cfHttp, apiKey: "test-key");
var cfPage = await cf.SearchAsync(CurseForgeClient.ClassIdMods, "sodium", gameVersion: "1.21.1", loader: "fabric");
Assert(cfPage.TotalCount == 1 && cfPage.Projects[0].Name == "Sodium" && cfPage.Projects[0].Author == "jellysquid3",
    "CurseForge search parses response");

// 4. ArgumentBuilder Quick Play & account placeholders
var resolved = new ResolvedVersion
{
    GameRoot = Path.GetTempPath(),
    InstanceId = "1.21.1",
    RootVersionId = "1.21.1",
    Profile = new VersionProfile
    {
        Id = "1.21.1",
        MainClass = "net.minecraft.client.main.Main",
        MinecraftArguments = "--username ${auth_player_name} --xuid ${auth_xuid} --clientId ${clientid}",
    },
};
var ctx = new LaunchContext
{
    Version = resolved,
    Account = new GameAccount { Id = "u1", Name = "Player", Type = GameAccountType.Microsoft, AccessToken = "tok", Xuid = "12345", ClientId = "cid" },
    Java = new JavaRuntime { ExecutablePath = "java", MajorVersion = 21, Label = "Java 21" },
    GameDirectory = Path.GetTempPath(),
    NativesDirectory = Path.GetTempPath(),
    LibrariesRoot = Path.GetTempPath(),
    Classpath = [],
    MaxMemoryMb = 2048,
    QuickPlayMultiplayer = "play.example.com:25565",
};
var gameArgs = ArgumentBuilder.BuildGameArguments(ctx);
Assert(gameArgs.Contains("12345") && gameArgs.Contains("cid"), "ArgumentBuilder emits auth_xuid and clientid");
Assert(gameArgs.Contains("--quickPlayMultiplayer") && gameArgs.Contains("play.example.com:25565"), "ArgumentBuilder emits Quick Play multiplayer");

// 5. GameLauncher env var parser
var env = GameLauncher.ParseEnvironmentVariables("""
# comment line
FOO=bar
BAZ = qux=1

INVALID_LINE
=emptykey
""");
Assert(env.Count == 2 && env["FOO"] == "bar" && env["BAZ"] == "qux=1", "ParseEnvironmentVariables handles comments & equals");

// 6. WorldManager list / backup / restore / delete
var tempGame = Path.Combine(Path.GetTempPath(), $"ncl-world-{Guid.NewGuid():N}");
var tempBackup = Path.Combine(Path.GetTempPath(), $"ncl-backup-{Guid.NewGuid():N}");
try
{
    var worldDir = Path.Combine(WorldManager.SavesDirectory(tempGame), "MyWorld");
    Directory.CreateDirectory(worldDir);
    await File.WriteAllBytesAsync(Path.Combine(worldDir, "level.dat"), [1, 2, 3, 4]);
    var worlds = WorldManager.ListWorlds(tempGame);
    Assert(worlds.Count == 1 && worlds[0].FolderName == "MyWorld" && worlds[0].SizeBytes == 4, "WorldManager lists world");

    var zip = await WorldManager.BackupWorldAsync(worldDir, tempBackup);
    Assert(File.Exists(zip), "WorldManager creates backup zip");

    Directory.Delete(worldDir, true);
    var restored = await WorldManager.RestoreWorldAsync(zip, tempGame);
    Assert(File.Exists(Path.Combine(restored, "level.dat")), "WorldManager restores backup zip");
}
finally
{
    if (Directory.Exists(tempGame)) Directory.Delete(tempGame, true);
    if (Directory.Exists(tempBackup)) Directory.Delete(tempBackup, true);
}

// 7. CrashAnalyzer diagnoses common failures
Assert(CrashAnalyzer.Analyze("java.lang.OutOfMemoryError: Java heap space")?.Category == "内存不足", "CrashAnalyzer detects OOM");
Assert(CrashAnalyzer.Analyze("UnsupportedClassVersionError")?.Category == "Java 版本不匹配", "CrashAnalyzer detects Java mismatch");
Assert(CrashAnalyzer.Analyze("MixinApplyError failed")?.Category == "Mixin 注入失败", "CrashAnalyzer detects Mixin error");
Assert(CrashAnalyzer.Analyze("normal game log") is null, "CrashAnalyzer returns null for clean log");

// 8. UpdateChecker version comparison & mock fetch
Assert(UpdateChecker.IsNewerVersion("1.0.0", "v1.2.0"), "UpdateChecker detects newer version");
Assert(!UpdateChecker.IsNewerVersion("1.2.0", "v1.2.0"), "UpdateChecker ignores equal version");
using (var updHttp = new HttpClient(new StubHandler((_, _) =>
    Task.FromResult(JsonResp("""{"tag_name":"v2.0.0","html_url":"https://github.com/negichan/NegiCraft-Launcher/releases/tag/v2.0.0","body":"notes","assets":[{"name":"NegiCraftLauncher.zip","browser_download_url":"https://example.com/ncl.zip"}]}""")))))
{
    var info = await new UpdateChecker(updHttp, "https://example.test/latest").CheckAsync("1.0.0");
    Assert(info.HasUpdate && info.LatestVersion == "2.0.0" && info.DownloadUrl == "https://example.com/ncl.zip", "UpdateChecker parses release JSON");
}

// 9. YggdrasilAuthClient mock authenticate & DPAPI persistence
using (var yggHttp = new HttpClient(new StubHandler((_, _) =>
    Task.FromResult(JsonResp("""{"accessToken":"ygg-at","clientToken":"ygg-ct","availableProfiles":[{"id":"069a79f444e94726a5befca90e38aaf5","name":"ExtPlayer"}]}""")))))
{
    var profiles = await new YggdrasilAuthClient(yggHttp).AuthenticateAsync("https://skin.example.com/api/yggdrasil", "u@example.com", "pw");
    Assert(profiles.Count == 1 && profiles[0].Type == GameAccountType.External && profiles[0].Name == "ExtPlayer", "Yggdrasil authenticates external profile");
}

// 10. ModrinthUpdateChecker mock hash update
var tempMod = Path.Combine(Path.GetTempPath(), $"ncl-mod-{Guid.NewGuid():N}.jar");
try
{
    await File.WriteAllBytesAsync(tempMod, [10, 20, 30, 40]);
    var sha1 = await ModrinthUpdateChecker.ComputeSha1HexAsync(tempMod);
    using var mrHttp = new HttpClient(new StubHandler((_, _) =>
        Task.FromResult(JsonResp(JsonSerializer.Serialize(new Dictionary<string, object>
        {
            [sha1] = new
            {
                id = "ver-new",
                project_id = "proj-1",
                version_number = "2.0.0",
                files = new[]
                {
                    new { primary = true, filename = "mod-2.0.0.jar", url = "https://cdn.modrinth.com/mod-2.0.0.jar", size = 123, hashes = new { sha1 = "deadbeef" } },
                },
            },
        })))));
    var updates = await new ModrinthUpdateChecker(mrHttp).CheckUpdatesAsync([tempMod], "1.21.1", ["fabric"]);
    Assert(updates.Count == 1 && updates[0].LatestFileName == "mod-2.0.0.jar", "ModrinthUpdateChecker detects update");
}
finally
{
    if (File.Exists(tempMod)) File.Delete(tempMod);
}

// 11. SystemMemory & GC strategy arguments
var memSnap = SystemMemory.Read();
Assert(memSnap.TotalMb > 0 && memSnap.AvailableMb >= 0 && memSnap.UsedMb <= memSnap.TotalMb, "SystemMemory reads valid stats");
var recMb = SystemMemory.ComputeRecommendedMb(memSnap);
Assert(recMb >= 2048 && recMb <= 8192, $"SystemMemory recommends sensible heap ({recMb} MB)");
Assert(GameLauncher.BuildGcArguments("g1gc", 21).Contains("-XX:+UseG1GC"), "BuildGcArguments emits G1GC");
Assert(GameLauncher.BuildGcArguments("zgc", 21).Contains("-XX:+ZGenerational"), "BuildGcArguments emits generational ZGC on Java 21");
Assert(GameLauncher.BuildGcArguments("zgc", 11).Count == 0, "BuildGcArguments skips ZGC on Java 11");

Console.WriteLine(failures == 0 ? "\nALL CORE UNIT CHECKS PASSED" : $"\n{failures} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;

sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        fn(request, cancellationToken);
}
