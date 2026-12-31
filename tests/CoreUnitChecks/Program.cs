using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NegiCraftLauncher.Core.Auth;
using NegiCraftLauncher.Core.CurseForge;
using NegiCraftLauncher.Core.Instances;
using NegiCraftLauncher.Core.Java;
using NegiCraftLauncher.Core.Launch;
using NegiCraftLauncher.Core.Localization;
using NegiCraftLauncher.Core.Modpacks;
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

// 12. Upgraded CrashAnalyzer structured diagnostics & localization
var dupDiag = CrashAnalyzer.Analyze("DuplicateModsFoundException: sodium-fabric-0.5.8.jar");
Assert(dupDiag?.RuleId == "duplicateMod" && dupDiag.SuspectMods.Contains("sodium-fabric-0.5.8.jar"), "CrashAnalyzer detects duplicate mod and jar");
var missingDiag = CrashAnalyzer.Analyze("net.fabricmc.loader.impl.FormattedException: Mod 'Iris' (iris) 1.7.0 requires version 0.5.8 or later of mod 'sodium' (sodium), which is missing!");
Assert(missingDiag?.RuleId == "missingDep" && missingDiag.MissingDependency == "sodium" &&
       missingDiag.RequiredVersion == "0.5.8" && missingDiag.RequiringMod == "Iris 1.7.0" &&
       missingDiag.PrimaryAction == CrashActionKind.SearchModrinth &&
       missingDiag.KeyLines.Count > 0 && !missingDiag.KeyLines[0].StartsWith("net.fabricmc"),
       "CrashAnalyzer extracts Fabric dependency, version, requiring mod, and trims prefix");
var shaderDiag = CrashAnalyzer.Analyze("Shader compilation failed in net.irisshaders.iris");
Assert(shaderDiag?.RuleId == "shader", "CrashAnalyzer detects shader crash");
var enLoc = new Loc();
enLoc.SetLanguage(Loc.EnUs);
Assert(missingDiag?.GetLocalizedCategory(enLoc) == "Missing dependency", "CrashAnalyzer localizes category to English");

// 13. DiagnosticExporter redaction & archive creation
var rawLeak = """
    --accessToken superSecretToken123 --clientId abc-123
    {"refreshToken":"refreshSecret","email":"player@example.com"}
    Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.abcdefghijk.lmnopqrstuv
    Path: C:\Users\Alice\AppData\Roaming\.minecraft\logs\latest.log
    """;
var redacted = DiagnosticExporter.Redact(rawLeak);
Assert(!redacted.Contains("superSecretToken123") && !redacted.Contains("refreshSecret") &&
       !redacted.Contains("player@example.com") && !redacted.Contains("Alice") &&
       !redacted.Contains("eyJhbGciOiJIUzI1NiJ9"), "DiagnosticExporter redacts tokens, email, JWT, and username");
var diagZip = Path.Combine(Path.GetTempPath(), $"ncl-diag-{Guid.NewGuid():N}.zip");
try
{
    var diagRes = await DiagnosticExporter.ExportAsync(diagZip, logLines: [rawLeak], diagnosis: missingDiag, launcherVersion: "0.9.3");
    Assert(File.Exists(diagRes.ZipPath) && diagRes.EntryCount >= 2, "DiagnosticExporter creates diagnostic zip");
    using var dz = ZipFile.OpenRead(diagRes.ZipPath);
    using var sr = new StreamReader(dz.GetEntry("game-session.log")!.Open());
    var archivedLog = await sr.ReadToEndAsync();
    Assert(!archivedLog.Contains("superSecretToken123") && !archivedLog.Contains("Alice"), "DiagnosticExporter redacts archived log");
}
finally
{
    if (File.Exists(diagZip)) File.Delete(diagZip);
}

// 14. InstanceExporter smart .mrpack (Modrinth hash indexing + overrides fallback)
var smartRoot = Path.Combine(Path.GetTempPath(), $"ncl-smart-{Guid.NewGuid():N}");
var smartOut = Path.Combine(Path.GetTempPath(), $"ncl-smart-{Guid.NewGuid():N}.mrpack");
try
{
    var instDir = Path.Combine(smartRoot, "versions", "smart-inst");
    var baseDir = Path.Combine(smartRoot, "versions", "1.21.1");
    var modsDir = Path.Combine(instDir, "mods");
    Directory.CreateDirectory(modsDir);
    Directory.CreateDirectory(baseDir);
    await File.WriteAllTextAsync(Path.Combine(baseDir, "1.21.1.json"), """{"id":"1.21.1","mainClass":"net.minecraft.client.main.Main","libraries":[]}""");
    await File.WriteAllTextAsync(Path.Combine(instDir, "smart-inst.json"), """{"id":"smart-inst","inheritsFrom":"1.21.1","mainClass":"net.fabricmc.loader.impl.launch.knot.KnotClient","libraries":[]}""");
    await File.WriteAllBytesAsync(Path.Combine(instDir, "smart-inst.jar"), [1, 2, 3]);
    var indexedModPath = Path.Combine(modsDir, "indexed.jar");
    var customModPath = Path.Combine(modsDir, "custom.jar");
    var indexedBytes = Encoding.UTF8.GetBytes("fake-modrinth-mod-content");
    await File.WriteAllBytesAsync(indexedModPath, indexedBytes);
    await File.WriteAllBytesAsync(customModPath, Encoding.UTF8.GetBytes("local-only-mod-content"));
    var indexedSha1 = await ModrinthUpdateChecker.ComputeSha1HexAsync(indexedModPath);
    var indexedSha512 = Convert.ToHexString(SHA512.HashData(indexedBytes)).ToLowerInvariant();

    var mgr = new InstanceManager(smartRoot);
    mgr.Load();
    var inst = mgr.Instances.First(i => i.Id == "smart-inst");
    inst.Isolated = true;

    using var smartHttp = new HttpClient(new StubHandler((_, _) =>
        Task.FromResult(JsonResp(JsonSerializer.Serialize(new Dictionary<string, object>
        {
            [indexedSha1] = new
            {
                id = "ver-1",
                project_id = "proj-indexed",
                version_number = "1.0.0",
                files = new[]
                {
                    new { primary = true, filename = "indexed.jar", url = "https://cdn.modrinth.com/data/proj/indexed.jar", size = indexedBytes.Length, hashes = new { sha1 = indexedSha1, sha512 = indexedSha512 } },
                },
            },
        })))));

    var exportRes = await InstanceExporter.ExportAsync(mgr, inst, smartOut, resolveModrinth: true, modrinthClient: new ModrinthClient(smartHttp));
    Assert(exportRes.IndexedFileCount == 1 && exportRes.SavedBytes == indexedBytes.Length, "InstanceExporter indexes matched Modrinth mod");
    using (var zip = ZipFile.OpenRead(smartOut))
    {
        Assert(zip.GetEntry("overrides/mods/indexed.jar") is null, "Indexed mod excluded from overrides/");
        Assert(zip.GetEntry("overrides/mods/custom.jar") is not null, "Unmatched mod kept in overrides/");
        using var idxReader = new StreamReader(zip.GetEntry("modrinth.index.json")!.Open());
        var idxJson = await idxReader.ReadToEndAsync();
        Assert(idxJson.Contains("https://cdn.modrinth.com/data/proj/indexed.jar"), "modrinth.index.json contains download URL");
    }

    // Offline / failing API gracefully falls back to overrides/
    using var failHttp = new HttpClient(new StubHandler((_, _) => throw new HttpRequestException("offline")));
    var fallbackOut = Path.Combine(Path.GetTempPath(), $"ncl-fallback-{Guid.NewGuid():N}.mrpack");
    try
    {
        var fallbackRes = await InstanceExporter.ExportAsync(mgr, inst, fallbackOut, resolveModrinth: true, modrinthClient: new ModrinthClient(failHttp));
        Assert(fallbackRes.IndexedFileCount == 0, "InstanceExporter falls back gracefully on network failure");
        using var zip = ZipFile.OpenRead(fallbackOut);
        Assert(zip.GetEntry("overrides/mods/indexed.jar") is not null, "Fallback archive keeps mod in overrides/");
    }
    finally
    {
        if (File.Exists(fallbackOut)) File.Delete(fallbackOut);
    }
}
finally
{
    if (Directory.Exists(smartRoot)) Directory.Delete(smartRoot, true);
    if (File.Exists(smartOut)) File.Delete(smartOut);
}

// 15. AuthlibInjectorManager presets, JVM args & mock download with SHA-256
Assert(AuthlibInjectorManager.Presets.Any(p => p.Name == "LittleSkin"), "AuthlibInjectorManager includes LittleSkin preset");
var injArgs = AuthlibInjectorManager.BuildJvmArguments("C:\\tools\\authlib-injector.jar", "https://littleskin.cn/api/yggdrasil", "base64meta");
Assert(injArgs.Count == 2 && injArgs[0] == "-javaagent:C:\\tools\\authlib-injector.jar=https://littleskin.cn/api/yggdrasil" &&
       injArgs[1] == "-Dauthlibinjector.yggdrasil.prefetched=base64meta", "AuthlibInjectorManager builds javaagent and prefetch args");
var injDir = Path.Combine(Path.GetTempPath(), $"ncl-inj-{Guid.NewGuid():N}");
try
{
    var fakeJar = new byte[12 * 1024];
    Random.Shared.NextBytes(fakeJar);
    var fakeSha = Convert.ToHexString(SHA256.HashData(fakeJar)).ToLowerInvariant();
    using var injHttp = new HttpClient(new StubHandler((req, _) =>
    {
        if (req.RequestUri!.AbsoluteUri.EndsWith("latest.json"))
            return Task.FromResult(JsonResp(JsonSerializer.Serialize(new
            {
                version = "1.2.5",
                download_url = "https://example.test/authlib.jar",
                checksums = new { sha256 = fakeSha },
            })));
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(fakeJar) });
    }));
    var mgr = new AuthlibInjectorManager(injHttp, injDir, ["https://example.test/latest.json"]);
    var downloaded = await mgr.EnsureJarAsync();
    Assert(File.Exists(downloaded) && new FileInfo(downloaded).Length == fakeJar.Length, "AuthlibInjectorManager downloads and verifies jar");
}
finally
{
    if (Directory.Exists(injDir)) Directory.Delete(injDir, true);
}

// 16. GameLogEntry level detection
Assert(GameLogEntry.ParseLevel("[12:00:00] [main/INFO]: Sound engine started") == GameLogLevel.Info, "GameLogEntry parses INFO");
Assert(GameLogEntry.ParseLevel("[12:00:00] [main/WARN]: Missing sound") == GameLogLevel.Warn, "GameLogEntry parses WARN");
Assert(GameLogEntry.ParseLevel("[12:00:00] [main/ERROR]: Failed to load") == GameLogLevel.Error, "GameLogEntry parses ERROR");
Assert(GameLogEntry.ParseLevel("Some native stderr line", isErrorStream: true) == GameLogLevel.Error, "GameLogEntry flags stderr as ERROR");

Console.WriteLine(failures == 0 ? "\nALL CORE UNIT CHECKS PASSED" : $"\n{failures} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;

sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        fn(request, cancellationToken);
}
