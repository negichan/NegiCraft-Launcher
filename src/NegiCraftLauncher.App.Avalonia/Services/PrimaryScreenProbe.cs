using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using NegiCraftLauncher.Core.Launch;

namespace NegiCraftLauncher.App.Avalonia.Services;

/// <summary>
/// 读主屏的物理尺寸与缩放，交给 <c>GameWindowSize</c> 给游戏窗口的默认值封顶。
/// WPF 侧有对应的实现（<c>GetSystemMetrics</c> + <c>SystemParameters</c>）。
///
/// <para>只能在 UI 线程上调（VM 的启动命令里就是）。</para>
/// </summary>
public static class PrimaryScreenProbe
{
    /// <summary>读不到（无头环境、平台没给屏幕服务）就是 <c>null</c>，启动那边不封顶。</summary>
    public static ScreenSize? Read()
    {
        try
        {
            // Screen 的 Bounds 是物理像素，Scaling 是这块屏的缩放。Screens 挂在顶层窗口上，没有静态入口。
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime
                {
                    MainWindow: { } window,
                })
            {
                return null;
            }

            var primary = window.Screens.Primary;
            if (primary is null) return null;

            var bounds = primary.Bounds;
            var scale = primary.Scaling;

            return bounds.Width > 0 && bounds.Height > 0 && double.IsFinite(scale) && scale > 0
                ? new ScreenSize(bounds.Width, bounds.Height, scale)
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
