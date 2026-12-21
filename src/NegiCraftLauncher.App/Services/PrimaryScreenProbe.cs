using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using NegiCraftLauncher.Core.Launch;

namespace NegiCraftLauncher.App.Services;

/// <summary>
/// 读当前启动器窗口所在显示器的物理尺寸与缩放，交给 <c>GameWindowSize</c> 作为默认游戏窗口尺寸。
/// 与 Avalonia 侧的 <c>PrimaryScreenProbe</c> 一一对应。
///
/// <para>只在 UI 线程上调（VM 的启动命令与实例配置里就是）。</para>
/// </summary>
public static class PrimaryScreenProbe
{
    /// <summary>读不到（远程会话、无头环境）就是 <c>null</c>，启动那边回退到 1280×720。</summary>
    public static ScreenSize? Read()
    {
        try
        {
            if (TryReadCurrentWindowMonitor() is { } current) return current;

            // 窗口尚未创建句柄时退回主屏物理像素。
            var width = GetSystemMetrics(SmCxScreen);
            var height = GetSystemMetrics(SmCyScreen);
            var scale = SystemParameters.PrimaryScreenWidth > 0
                ? width / SystemParameters.PrimaryScreenWidth
                : 1.0;

            return width > 0 && height > 0 && double.IsFinite(scale) && scale > 0
                ? new ScreenSize(width, height, scale)
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static ScreenSize? TryReadCurrentWindowMonitor()
    {
        var window = Application.Current?.MainWindow;
        if (window is null) return null;

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return null;

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return null;

        var info = new MonitorInfo { CbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(monitor, ref info)) return null;

        var width = info.RcMonitor.Right - info.RcMonitor.Left;
        var height = info.RcMonitor.Bottom - info.RcMonitor.Top;
        if (width <= 0 || height <= 0) return null;

        var scale = 1.0;
        try
        {
            if (GetDpiForMonitor(monitor, MdtEffectiveDpi, out var dpiX, out _) == 0 && dpiX > 0)
            {
                scale = dpiX / 96.0;
            }
        }
        catch (Exception)
        {
            // 老系统或缺失 shcore.dll 时退回 1.0，避免影响分辨率读取本身。
        }

        return double.IsFinite(scale) && scale > 0
            ? new ScreenSize(width, height, scale)
            : null;
    }

    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;
    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct RectStruct
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int CbSize;
        public RectStruct RcMonitor;
        public RectStruct RcWork;
        public uint DwFlags;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MonitorInfo lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);
}
