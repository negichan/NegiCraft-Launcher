using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NegiCraftLauncher.Core.Auth;
using NegiCraftLauncher.Core.Instances;
using NegiCraftLauncher.Core.Java;
using NegiCraftLauncher.Core.Multiplayer;
using NegiCraftLauncher.Core.Net;
using NegiCraftLauncher.Core.Settings;
using NegiCraftLauncher.Core.Versions;

namespace NegiCraftLauncher.Core.Launch;

/// <summary>
/// Turns an instance plus an account into a running game process: completes the files, picks a Java
/// runtime, extracts natives, builds the command line and starts the JVM.
/// </summary>
public sealed class GameLauncher
{
    /// <summary>Install work occupies most of the bar; the local steps at the end are near-instant.</summary>
    private const double InstallShare = 0.94;

    private readonly LauncherSettings _settings;
    private readonly InstanceManager _instances;
    private readonly VersionInstaller _installer;
    private readonly IDownloadSource _source;
    private readonly string _launcherVersion;

    public GameLauncher(LauncherSettings settings, InstanceManager instances, IDownloadSource source,
        string launcherVersion = "1.0.0")
    {
        _settings = settings;
        _instances = instances;
        _source = source;
        _launcherVersion = launcherVersion;
        _installer = new VersionInstaller(instances.GameRoot, concurrency: settings.DownloadThreads);
    }

    /// <summary>
    /// 主屏大小，给默认窗口封顶用。界面层在 UI 线程上读好交进来；<c>null</c> ＝ 读不到，不封顶。
    /// </summary>
    public ScreenSize? PrimaryScreen { get; set; }

    public VersionInstaller Installer => _installer;

    public async Task<GameSession> LaunchAsync(
        Instance instance,
        GameAccount account,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default,
        string? quickPlayServer = null)
    {
        var scaled = progress is null
            ? null
            : new CallbackProgress<InstallProgress>(p =>
                progress.Report(new InstallProgress(p.Stage, p.Fraction * InstallShare, p.Detail)));

        ResolvedVersion? resolved = null;
        var existingJson = NclPaths.InstanceVersionJson(_instances.GameRoot, instance.Id);
        if (!instance.VerifyIntegrity && File.Exists(existingJson))
        {
            progress?.Report(new InstallProgress("读取版本信息", InstallShare * 0.6));
            try
            {
                var candidate = new VersionRepository(_instances.GameRoot).Load(instance.Id);
                // 兼容 inheritsFrom 共享父版本核心的实例（如 NeoForge / Forge 整合包），
                // 必须校验解析后的真实 ClientJarPath 而非仅看 versions/<id>/<id>.jar。
                if (File.Exists(candidate.ClientJarPath)) resolved = candidate;
            }
            catch
            {
                resolved = null;
            }
        }

        resolved ??= await _installer.InstallAsync(
            instance.Id, instance.VersionId, _source, scaled, ct).ConfigureAwait(false);

        progress?.Report(new InstallProgress("检查 Java", InstallShare));
        var preferredJava = instance.JavaMode switch
        {
            "auto" => null,
            "specific" => instance.JavaPath,
            _ => instance.JavaPath ?? _settings.JavaPath,
        };
        var java = JavaRuntimeLocator.FindSuitable(
                       resolved.RequiredJavaMajor,
                       preferredJava)
                   ?? JavaRuntimeLocator.FindSuitable(
                       resolved.RequiredJavaMajor,
                       preferredJava,
                       refresh: true);

        if (java is null)
        {
            throw new MissingJavaException(
                resolved.RequiredJavaMajor,
                resolved.Profile.JavaVersion?.Component,
                $"没有找到 Java {resolved.RequiredJavaMajor} 或更新的运行时。请在「设置 → Java」中选择或下载后重试。");
        }

        var gameDirectory = _instances.GameDirectoryFor(instance);
        NclPaths.EnsureDirectory(gameDirectory);

        progress?.Report(new InstallProgress("准备原生库", InstallShare + 0.03));
        var nativesDirectory = NclPaths.NativesDirectory(_instances.GameRoot, instance.Id);
        var resolution = LibraryResolver.Resolve(resolved.Profile.Libraries, resolved.LibrariesRoot, _source);
        NativeLibraryExtractor.Extract(resolution.Natives, nativesDirectory);

        var classpath = BuildClasspath(resolved, resolution);
        var windowMode = instance.WindowMode ?? (instance.WindowWidth.HasValue || instance.WindowHeight.HasValue ? "custom" : "default");
        var window = windowMode switch
        {
            "maximized" when PrimaryScreen is { Width: > 0, Height: > 0 } scr => (scr.Width, scr.Height),
            "custom" => GameWindowSize.Resolve(instance.WindowWidth, instance.WindowHeight, PrimaryScreen, java.MajorVersion),
            _ => GameWindowSize.Resolve(null, null, PrimaryScreen, java.MajorVersion),
        };
        SeedLanguage(instance, gameDirectory, resolved);

        var loggingConfig = ResolveLoggingConfig(resolved);
        var memSnap = SystemMemory.Read();
        var rawMemoryMb = instance.MaxMemoryMb
            ?? (_settings.AutoMemory
                ? SystemMemory.ComputeRecommendedMb(memSnap)
                : _settings.MaxMemoryMb);
        var maxMemoryMb = Math.Min(rawMemoryMb, (int)Math.Max(512, memSnap.AvailableMb));

        var effectiveGc = !string.IsNullOrWhiteSpace(instance.GcStrategy) && instance.GcStrategy != "global"
            ? instance.GcStrategy
            : _settings.GcStrategy;
        var jvmRaw = !string.IsNullOrWhiteSpace(instance.ExtraJvmArguments)
            ? instance.ExtraJvmArguments
            : _settings.GlobalJvmArguments;
        var jvmArgs = new List<string>();
        if (account.Type == GameAccountType.External && !string.IsNullOrWhiteSpace(account.AuthServerUrl))
        {
            progress?.Report(new InstallProgress("准备 authlib-injector", InstallShare + 0.01));
            var injector = new AuthlibInjectorManager();
            var jarPath = await injector.EnsureJarAsync(
                progress is null ? null : new CallbackProgress<string>(msg => progress.Report(new InstallProgress(msg, InstallShare + 0.01))),
                ct).ConfigureAwait(false);
            var prefetched = await injector.TryFetchPrefetchedMetadataAsync(account.AuthServerUrl, ct)
                .ConfigureAwait(false);
            jvmArgs.AddRange(AuthlibInjectorManager.BuildJvmArguments(jarPath, account.AuthServerUrl, prefetched));
        }
        jvmArgs.AddRange(BuildGcArguments(effectiveGc, java.MajorVersion));
        jvmArgs.AddRange(SplitArguments(jvmRaw));

        var gameRaw = !string.IsNullOrWhiteSpace(instance.ExtraGameArguments)
            ? instance.ExtraGameArguments
            : _settings.GlobalGameArguments;
        var gameArgs = new List<string>();
        gameArgs.AddRange(SplitArguments(gameRaw));
        if (windowMode == "fullscreen")
        {
            gameArgs.Add("--fullscreen");
        }
        else
        {
            gameArgs.AddRange(WindowArguments(window));
        }

        if (!string.IsNullOrWhiteSpace(quickPlayServer))
        {
            gameArgs.AddRange(QuickPlayArguments(quickPlayServer, instance.VersionId));
        }

        if (_settings.AutoBackupWorldsOnLaunch)
        {
            progress?.Report(new InstallProgress("自动备份存档", InstallShare + 0.02));
            var maxBytes = _settings.AutoBackupMaxSizeMb > 0
                ? _settings.AutoBackupMaxSizeMb * 1024L * 1024L
                : 0;
            await WorldBackupManager.BackupAllWorldsAsync(gameDirectory, _settings.AutoBackupMaxCount, maxBytes, ct)
                .ConfigureAwait(false);
        }

        var plan = ArgumentBuilder.Build(new LaunchContext
        {
            Version = resolved,
            Account = account,
            Java = java,
            GameDirectory = gameDirectory,
            NativesDirectory = nativesDirectory,
            LibrariesRoot = resolved.LibrariesRoot,
            Classpath = classpath,
            MaxMemoryMb = maxMemoryMb,
            LoggingConfigPath = loggingConfig?.Path,
            LoggingArgument = loggingConfig?.Argument,
            LauncherVersion = _launcherVersion,
            PreallocateMemory = instance.PreallocateMemory,
            ExtraJvmArguments = jvmArgs,
            ExtraGameArguments = gameArgs,
        });

        var preCmd = !string.IsNullOrWhiteSpace(instance.PreLaunchCommand)
            ? instance.PreLaunchCommand
            : _settings.GlobalPreLaunchCommand;
        if (!string.IsNullOrWhiteSpace(preCmd))
        {
            progress?.Report(new InstallProgress("执行启动前命令", InstallShare + 0.04));
            await RunHookCommandAsync(preCmd, gameDirectory, failOnNonZero: true, ct)
                .ConfigureAwait(false);
        }

        progress?.Report(new InstallProgress("启动进程", 1));
        var session = Start(plan, instance, _settings.ProcessPriority, account.Name);
        if (!string.IsNullOrWhiteSpace(instance.PostExitCommand))
        {
            var postCmd = instance.PostExitCommand;
            session.Exited += exitCode =>
            {
                _ = RunHookCommandAsync(postCmd, gameDirectory, failOnNonZero: false, CancellationToken.None);
            };
        }

        _instances.Touch(instance);
        return session;
    }

    private IReadOnlyList<string> BuildClasspath(ResolvedVersion resolved, LibraryResolution resolution)
    {
        var missing = resolution.Classpath.Where(l => !File.Exists(l.LocalPath)).ToList();
        if (missing.Count > 0)
        {
            throw new LaunchException(
                $"有 {missing.Count} 个库文件缺失（例如 {Path.GetFileName(missing[0].RelativePath)}），请重新下载该实例。");
        }

        if (!File.Exists(resolved.ClientJarPath))
        {
            throw new LaunchException($"找不到游戏核心 {Path.GetFileName(resolved.ClientJarPath)}，请重新下载该实例。");
        }

        var classpath = new List<string>(resolution.Classpath.Count + 1);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var lib in resolution.Classpath)
        {
            var full = Path.GetFullPath(lib.LocalPath);
            if (seen.Add(full)) classpath.Add(lib.LocalPath);
        }

        // 对 classpath 做路径去重（保留首次出现的版本），避免父子 JSON 重复声明同一 jar 触发模块冲突。
        if (seen.Add(Path.GetFullPath(resolved.ClientJarPath)))
        {
            classpath.Add(resolved.ClientJarPath);
        }
        return classpath;
    }

    private static (string Path, string Argument)? ResolveLoggingConfig(ResolvedVersion resolved)
    {
        if (resolved.Profile.Logging is not { } logging || !logging.TryGetValue("client", out var entry))
        {
            return null;
        }

        if (string.IsNullOrEmpty(entry.Argument) || string.IsNullOrEmpty(entry.File.Id)) return null;

        var path = Path.Combine(resolved.AssetsRoot, entry.File.Id);
        return File.Exists(path) ? (path, entry.Argument) : null;
    }

    /// <summary>
    ///     实例那行手写参数按空白切 token（<c>-XX:+UseG1GC -XX:MaxGCPauseMillis=200</c>）。
    ///     <b>不吃引号</b> —— 值里带空格的 <c>-D</c> 会被切开，但那是脚本该管的事，配置框给的就是命令行参数。
    /// </summary>
    private static IReadOnlyList<string> SplitArguments(string? raw) =>
        string.IsNullOrWhiteSpace(raw)
            ? Array.Empty<string>()
            : raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    ///     <c>--width</c> / <c>--height</c>。不走版本元数据里那条 <c>has_custom_resolution</c> 规则：它只存在于
    ///     1.13 起的新格式里，而这两个参数所有支持的版本都认 —— 自己接在末尾，新老版本一视同仁。
    /// </summary>
    private static IReadOnlyList<string> WindowArguments((int Width, int Height) window) =>
    [
        "--width", window.Width.ToString(CultureInfo.InvariantCulture),
        "--height", window.Height.ToString(CultureInfo.InvariantCulture),
    ];

    private static IReadOnlyList<string> QuickPlayArguments(string serverAddress, string? versionId)
    {
        var (host, port) = ServerListReader.ParseAddress(serverAddress);
        if (string.IsNullOrWhiteSpace(host)) return Array.Empty<string>();

        if (SupportsQuickPlay(versionId))
        {
            var formatted = host.Contains(':') && !host.StartsWith('[')
                ? $"[{host}]:{port}"
                : port == 25565 ? host : $"{host}:{port}";
            return ["--quickPlayMultiplayer", formatted];
        }

        return ["--server", host, "--port", port.ToString(CultureInfo.InvariantCulture)];
    }

    private static bool SupportsQuickPlay(string? versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId)) return true;
        var match = System.Text.RegularExpressions.Regex.Match(versionId, @"(\d+)\.(\d+)");
        if (!match.Success) return true;
        var major = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var minor = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        return major > 1 || (major == 1 && minor >= 20);
    }

    /// <summary>
    ///     替用户定下游戏语言：<c>options.txt</c> 里还没有 <c>lang</c>，或者还是游戏自己写的默认值 <c>en_us</c>，
    ///     就按系统语言写一行。<b>用户在游戏里选过的语言不动。</b>
    ///
    ///     <para>难点在 <c>lang:en_us</c>：它既可能是游戏第一次启动时写的默认值（这个功能上线前就在用的实例全是
    ///     这样），也可能是用户亲手选的英语，文件上分不出来。所以靠 <see cref="Instance.LanguageSeeded"/> 认
    ///     启动器插没插过手：没插过，就当它是默认值，替用户定这一次；插过之后，再出现的 <c>en_us</c> 才算
    ///     用户的选择。</para>
    ///
    ///     <para>写不上就算了（文件被占用、只读、资源索引读不出来）：这一行只是省一次手选，
    ///     不该拦住启动。</para>
    /// </summary>
    private static void SeedLanguage(Instance instance, string gameDirectory, ResolvedVersion resolved)
    {
        try
        {
            var path = OptionsFile.PathIn(gameDirectory);
            var current = OptionsFile.Read(path, "lang");

            // 不是默认值的语言，一定是用户选的。
            if (current is not null && !IsGameDefault(current)) return;
            if (current is not null && instance.LanguageSeeded) return;

            var supported = GameLanguage.ReadSupported(resolved.AssetIndexPath);
            if (GameLanguage.Resolve(CultureInfo.CurrentUICulture, supported) is not { } code) return;

            OptionsFile.SetKey(path, "lang", code);

            // 落盘靠启动成功之后的 Touch()：起不来就不记，下次启动再试。
            instance.LanguageSeeded = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // 见上：失败就跳过。
        }
    }

    /// <summary>游戏的默认语言。哪个版本都是英语，老版本的写法首字母大写（<c>en_US</c>）。</summary>
    private static bool IsGameDefault(string code) =>
        string.Equals(code, "en_us", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 按行解析自定义环境变量（<c>KEY=VALUE</c>），跳过空行、注释行（<c>#</c>）以及无等号/空键名行。
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParseEnvironmentVariables(string? raw)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(raw)) return map;

        foreach (var line in raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;

            var sep = trimmed.IndexOf('=');
            if (sep <= 0) continue;

            var key = trimmed[..sep].Trim();
            if (key.Length == 0) continue;

            var value = trimmed[(sep + 1)..].Trim();
            map[key] = value;
        }

        return map;
    }

    private static async Task RunHookCommandAsync(
        string command,
        string workingDirectory,
        bool failOnNonZero,
        CancellationToken ct)
    {
        var startInfo = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", $"/c {command}")
            : new ProcessStartInfo("/bin/sh", $"-c \"{command.Replace("\"", "\\\"")}\"");
        startInfo.WorkingDirectory = workingDirectory;
        startInfo.UseShellExecute = false;
        startInfo.CreateNoWindow = true;

        try
        {
            using var proc = Process.Start(startInfo);
            if (proc is null)
            {
                if (failOnNonZero) throw new LaunchException($"无法启动钩子命令：{command}");
                return;
            }

            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            if (failOnNonZero && proc.ExitCode != 0)
            {
                throw new LaunchException($"启动前命令执行失败（退出码 {proc.ExitCode}）。");
            }
        }
        catch (LaunchException)
        {
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (failOnNonZero)
            {
                throw new LaunchException($"启动前命令执行异常：{ex.Message}", ex);
            }
        }
    }

    public static IReadOnlyList<string> BuildGcArguments(string? strategy, int javaMajor) => strategy switch
    {
        "g1gc" =>
        [
            "-XX:+UseG1GC",
            "-XX:+UnlockExperimentalVMOptions",
            "-XX:G1NewSizePercent=20",
            "-XX:G1ReservePercent=20",
            "-XX:MaxGCPauseMillis=50",
            "-XX:G1HeapRegionSize=32M",
        ],
        "zgc" when javaMajor >= 15 => javaMajor >= 21
            ? ["-XX:+UseZGC", "-XX:+ZGenerational"]
            : ["-XX:+UseZGC"],
        _ => Array.Empty<string>(),
    };

    private static GameSession Start(LaunchPlan plan, Instance instance, string processPriority, string playerName)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = plan.JavaExecutable,
            WorkingDirectory = plan.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };

        foreach (var (key, value) in ParseEnvironmentVariables(instance.EnvironmentVariables))
        {
            startInfo.Environment[key] = value;
        }

        // ArgumentList rather than a pre-joined string: game directories routinely contain spaces and
        // non-ASCII characters, and hand-rolled quoting gets both wrong.
        foreach (var argument in plan.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
            {
                throw new LaunchException("无法启动 Java 进程。");
            }

            try
            {
                process.PriorityClass = processPriority switch
                {
                    "high" => ProcessPriorityClass.High,
                    "aboveNormal" => ProcessPriorityClass.AboveNormal,
                    "belowNormal" => ProcessPriorityClass.BelowNormal,
                    "low" => ProcessPriorityClass.Idle,
                    _ => ProcessPriorityClass.Normal,
                };
            }
            catch
            {
                // Setting priority may fail under restricted permissions; ignore gracefully.
            }
        }
        catch (LaunchException)
        {
            process.Dispose();
            throw;
        }
        catch (Exception ex)
        {
            process.Dispose();
            throw new LaunchException($"启动 Java 失败：{ex.Message}", ex);
        }

        var logFile = Path.Combine(NclPaths.LogDirectory, "game",
            $"{instance.Id}_{DateTime.Now:yyyyMMdd-HHmmss}-{process.Id}.log");

        var session = new GameSession(process, instance.Id, logFile, playerName);
        session.BeginReading();
        return session;
    }
}
