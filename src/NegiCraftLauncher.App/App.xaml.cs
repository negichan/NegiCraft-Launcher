using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using NegiCraftLauncher.App.Probe;
using NegiCraftLauncher.Core;
using NegiCraftLauncher.Theme;
using NegiCraftLauncher.ViewModels;

namespace NegiCraftLauncher.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        Controls.DragScroll.Register();
        Controls.ScrollBarEffects.Register();
        Controls.ProgressBarEffects.Register();

        // --selftest：无头跑完风险探针就退出，结果写到 %TEMP%\ncl-wpf-selftest.txt。
        // 这是 P1 阶段的验证入口，等真正的主窗口接进来之后可以删掉。
        if (Array.IndexOf(e.Args, "--selftest") >= 0)
        {
            SelfTest.Run();
            Shutdown();
            return;
        }

        // --bench：跑软件光栅化器的 ms/帧 实测，结果写到 %TEMP%\ncl-wpf-bench.txt。
        if (Array.IndexOf(e.Args, "--bench") >= 0)
        {
            Bench.Run();
            Shutdown();
            return;
        }

        // --gpu3d：WPF 3D 探针（材质 / 相机 / 分层透明窗）。它自己开窗、自己抓屏、自己 Shutdown，
        // 所以这里**不能**跟着 Shutdown —— 窗口得活着等合成器把帧推出去。
        // 加 --opaque 跑"不透明窗"那一组，用来隔离 AllowsTransparency 这个变量。
        if (Array.IndexOf(e.Args, "--gpu3d") >= 0)
        {
            Gpu3dProbe.Run(e.Args);
            return;
        }

        // --skin <png>：不启窗口，直接出一张软件光栅化的皮肤预览，用来和 GL 版截图对齐。
        // --compare <a.png> --with <b.png>：逐像素比两张预览图。
        if (Array.IndexOf(e.Args, "--skin") >= 0 || Array.IndexOf(e.Args, "--compare") >= 0)
        {
            SkinPreview.Run(e.Args);
            Shutdown();
            return;
        }

        // --theme：把主题画廊摆出来截一张图 + 逐控件检查样式有没有命中。
        if (Array.IndexOf(e.Args, "--theme") >= 0)
        {
            ThemeGallery.Run();
            Shutdown();
            return;
        }

        // 共享层不依赖任何 UI 框架：调度器与主题都得由平台侧注入。
        // 必须赶在构造 VM 之前 —— VM 初始化时就会去拉皮肤与版本列表。
        ViewModels.AppDispatcher.Current = new Services.WpfUiDispatcher(Dispatcher);

        if (Array.IndexOf(e.Args, "--ui-performance") >= 0)
        {
            UiPerformance.Run(e.Args);
            return;
        }

        // --ui：把真正的主窗口摆在屏幕外逐页出图（自己收尾，不在这里 Shutdown）。
        if (Array.IndexOf(e.Args, "--ui") >= 0)
        {
            UiShot.Run(e.Args);
            return;
        }

        // 必须在启动独立启动卡之前读取已保存的「界面动画」偏好：
        // 否则当系统关闭了「显示动画」而应用内选了「总是开」时，启动卡会误判为关闭动画并保持静止。
        ApplySavedMotionPreference();

        // 启动独立 STA 线程的轻量启动卡：20ms 内即呈现跳动狐狸，主线程加载 VM 与 XAML 时动画依然流畅不卡顿。
        var splash = Views.SplashHandle.ShowOnDedicatedThread();

        // 壁纸的解码器也在这里注入：VM 只能持有平台中立的像素，调色才有唯一一份实现
        // （见 ViewModels/IBitmapDecoder.cs）。必须赶在构造 VM 之前定好 —— 构造里就会去解背景图。
        var vm = new ViewModels.MainWindowViewModel(new Services.WpfBitmapDecoder());

        // 游戏窗口的默认大小要按主屏封顶，而问屏幕只能在这边问。
        vm.PrimaryScreenProvider = Services.PrimaryScreenProbe.Read;

        var window = new MainWindow { DataContext = vm };
        MainWindow = window;

        var launchInstanceId = ReadLaunchArg(e.Args);

        // 只在 --debug 启动时开本地控制通道（%TEMP%\ncl-debug）。
        // 必须在 Show 之后：桥要拿窗口的 HWND，也要能读到已经建好的可视树。
        // 等首次背景解码与首帧布局全部完成后再平滑关闭启动卡并显现主窗口。
        _ = window.RevealWhenReadyAsync(vm, () =>
        {
            Services.DebugBridge.StartIfNeeded(window);
            _ = vm.CheckLauncherUpdateOnStartupAsync();
            if (!string.IsNullOrWhiteSpace(launchInstanceId))
            {
                _ = vm.LaunchInstanceByIdAsync(launchInstanceId);
            }
        }, splash);
    }

    private static string? ReadLaunchArg(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--launch", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(args[i + 1]))
            {
                return args[i + 1].Trim();
            }
        }
        return null;
    }

    /// <summary>
    /// 照 <c>Pet.App/App.xaml.cs</c> 的做法：崩溃前把异常落到工作目录的 <c>crash.log</c>。
    /// 故意不置 <c>e.Handled</c> —— 异常照常终结进程，只是从此有据可查，
    /// 不必再去翻 %LOCALAPPDATA%\CrashDumps 里几十兆的转储。
    /// </summary>
    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        WriteCrashLog("DispatcherUnhandledException", e.Exception);
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            WriteCrashLog("AppDomain.UnhandledException", ex);
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        WriteCrashLog("TaskScheduler.UnobservedTaskException", e.Exception);
        e.SetObserved();
    }

    private static void ApplySavedMotionPreference()
    {
        try
        {
            var path = NclPaths.SettingsFile;
            if (!File.Exists(path)) return;

            using var stream = File.OpenRead(path);
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (string.Equals(prop.Name, "motionPreference", StringComparison.OrdinalIgnoreCase) &&
                    prop.Value.ValueKind == JsonValueKind.String)
                {
                    MotionEngine.Override = MotionPreferenceExtensions.Parse(prop.Value.GetString()).Override();
                    return;
                }
            }
        }
        catch
        {
            // Ignore unreadable/corrupt settings here; LauncherSettings.Load will fall back to defaults.
        }
    }

    private static void WriteCrashLog(string source, Exception ex)
    {
        var entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{source}]\r\n{ex}\r\n\r\n";
        try
        {
            var appDataLog = Path.Combine(Core.NclPaths.AppDataRoot, "crash.log");
            Directory.CreateDirectory(Core.NclPaths.AppDataRoot);
            File.AppendAllText(appDataLog, entry);
        }
        catch
        {
        }

        try
        {
            File.WriteAllText("crash.log", entry);
        }
        catch
        {
        }
    }
}
