using System.Runtime.InteropServices;
using System.Windows;
using NegiCraftLauncher.Core.Launch;

namespace NegiCraftLauncher.App.Services;

/// <summary>
/// 读主屏的物理尺寸与缩放，交给 <c>GameWindowSize</c> 给游戏窗口的默认值封顶。
/// 与 Avalonia 侧的 <c>PrimaryScreenProbe</c> 一一对应。
///
/// <para>只在 UI 线程上调（VM 的启动命令里就是）。</para>
/// </summary>
public static class PrimaryScreenProbe
{
    /// <summary>读不到（远程会话、无头环境）就是 <c>null</c>，启动那边不封顶。</summary>
    public static ScreenSize? Read()
    {
        try
        {
            // 主屏的物理像素：本进程是 PerMonitorV2（见 app.manifest），GetSystemMetrics 给的就是物理像素。
            var width = GetSystemMetrics(SmCxScreen);
            var height = GetSystemMetrics(SmCyScreen);

            // WPF 的 SystemParameters 报的是 DIP（物理像素 ÷ 系统缩放），两者一除就是缩放。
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

    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
