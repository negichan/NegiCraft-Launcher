using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NegiCraftLauncher.App.Controls;
using NegiCraftLauncher.Pet;
using NegiCraftLauncher.Raster;
using NegiCraftLauncher.ViewModels;
using Forms = System.Windows.Forms;

namespace NegiCraftLauncher.App;

/// <summary>
/// 主窗口里所有会弹文件框、或接收拖放的地方：背景图片/视频、javaw.exe、
/// 整合包与资源包、游戏目录，以及窗口级的 DragOver/Drop。
///
/// <para>统一放一处的好处是「允许拖什么」只在一个文件里判断，不用满项目找
/// <c>AllowDrop</c>。从 <c>MainWindow.xaml.cs</c> 原样搬来。</para>
/// </summary>
public partial class MainWindow
{
    // ==========================================================
    // 文件选择
    // ==========================================================

    /// <summary>
    /// 选背景图片。设置页那颗按钮和背景调节窗里那颗走的是同一个方法 ——
    /// 文件框的 owner 始终是主窗口（调节窗只是替它转发动作，不该抢这个位置）。
    /// </summary>
    /// <remarks>internal：那颗按钮挂在 <c>Styles/LauncherStyles.xaml</c> 的设置卡片模板里，
    /// 由那边的 code-behind 转发进来（字典自己不知道 VM 怎么调）。</remarks>
    internal void PickBackground()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.bgImageTitle"),
            Filter = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.bgImageFilter"),
            Multiselect = false,
        };

        if (dialog.ShowDialog(this) == true) _vm?.SetBackgroundCommand.Execute(dialog.FileName);
    }

    /// <summary>选视频背景。同上，两个入口共用。</summary>
    internal void PickVideo()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.bgVideoTitle"),
            Filter = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.bgVideoFilter"),
            Multiselect = false,
        };

        if (dialog.ShowDialog(this) == true) _vm?.SetVideoBackgroundCommand.Execute(dialog.FileName);
    }

    /// <summary>
    /// 选 javaw.exe。<b>设置页</b>那颗「浏览 javaw.exe…」挂在样式字典的模板里，由
    /// <c>LauncherStyles.xaml.cs</c> 转发到这里；实例页那颗走 <see cref="OnPickInstJavaClick"/>，
    /// 落的是另一个 VM 命令（实例级覆盖，不是全局设置）。
    /// </summary>
    internal void PickJava()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.javaTitle"),
            Filter = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.javaFilter"),
            Multiselect = false,
        };

        if (dialog.ShowDialog(this) == true) _vm?.SetJavaPathCommand.Execute(dialog.FileName);
    }

    private void OnPickInstJavaClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.javaTitle"),
            Filter = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.javaFilter"),
            Multiselect = false,
        };

        if (dialog.ShowDialog(this) == true) _vm?.SetInstJavaPathCommand.Execute(dialog.FileName);
    }

    private void OnRequestAddModFile()
    {
        var vm = _vm;
        if (vm is null) return;

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.modTitle"),
            Filter = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.modFilter"),
            Multiselect = true
        };
        if (dlg.ShowDialog(this) == true && dlg.FileNames.Length > 0)
        {
            var targetDir = vm.EditingModsDirectory;
            try
            {
                Directory.CreateDirectory(targetDir);
                foreach (var file in dlg.FileNames)
                {
                    var dest = Path.Combine(targetDir, Path.GetFileName(file));
                    File.Copy(file, dest, overwrite: true);
                }
                vm.RefreshInstanceManageDataCommand.Execute(null);
            }
            catch (Exception ex)
            {
                vm.ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.addModFailed"), ex.Message));
            }
        }
    }

    private void OnRequestAddResourcePackFile()
    {
        var vm = _vm;
        if (vm is null) return;

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.rpTitle"),
            Filter = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.rpFilter"),
            Multiselect = true
        };
        if (dlg.ShowDialog(this) == true && dlg.FileNames.Length > 0)
        {
            var targetDir = vm.EditingResourcePacksDirectory;
            try
            {
                Directory.CreateDirectory(targetDir);
                foreach (var file in dlg.FileNames)
                {
                    var dest = Path.Combine(targetDir, Path.GetFileName(file));
                    File.Copy(file, dest, overwrite: true);
                }
                vm.RefreshInstanceManageDataCommand.Execute(null);
            }
            catch (Exception ex)
            {
                vm.ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.addRpFailed"), ex.Message));
            }
        }
    }

    private void OnRequestAddShaderPackFile()
    {
        var vm = _vm;
        if (vm is null) return;

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.spTitle"),
            Filter = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.spFilter"),
            Multiselect = true
        };
        if (dlg.ShowDialog(this) == true && dlg.FileNames.Length > 0)
        {
            var targetDir = vm.EditingShaderPacksDirectory;
            try
            {
                Directory.CreateDirectory(targetDir);
                foreach (var file in dlg.FileNames)
                {
                    var dest = Path.Combine(targetDir, Path.GetFileName(file));
                    File.Copy(file, dest, overwrite: true);
                }
                vm.RefreshInstanceManageDataCommand.Execute(null);
            }
            catch (Exception ex)
            {
                vm.ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.addSpFailed"), ex.Message));
            }
        }
    }

    // ==========================================================
    // 实例页：游戏目录与整合包
    // ==========================================================

    /// <summary>点外面 = 取消。导入这条路一旦跑起来就在任务列表里，不必靠这张对话框盯。</summary>
    private void OnPackBackdropMouseDown(object sender, MouseButtonEventArgs e) =>
        _vm?.ClosePackImportCommand.Execute(null);

    private void OnAddFolderBackdropMouseDown(object sender, MouseButtonEventArgs e) =>
        _vm?.CloseAddFolderCommand.Execute(null);

    private void OnFolderDetailBackdropMouseDown(object sender, MouseButtonEventArgs e) =>
        _vm?.CloseFolderDetailCommand.Execute(null);

    private void OnPickPackFileClick(object sender, MouseButtonEventArgs e) => PickPackFile();

    private void OnPickPackFileButtonClick(object sender, RoutedEventArgs e) => PickPackFile();

    private void OnPickInstanceIconClick(object sender, RoutedEventArgs e)
    {
        var vm = _vm;
        if (vm is null) return;

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.iconTitle"),
            Filter = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.iconFilter"),
            Multiselect = false,
        };

        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var path = dialog.FileName;
            byte[] pngBytes;
            if (Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase) &&
                new FileInfo(path).Length <= 512 * 1024)
            {
                pngBytes = File.ReadAllBytes(path);
            }
            else
            {
                using var stream = File.OpenRead(path);
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                BitmapSource frame = decoder.Frames[0];
                var maxDim = Math.Max(frame.PixelWidth, frame.PixelHeight);
                if (maxDim > 256)
                {
                    var scale = 256.0 / maxDim;
                    frame = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
                }
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(frame));
                using var ms = new MemoryStream();
                encoder.Save(ms);
                pngBytes = ms.ToArray();
            }

            vm.SetInstanceCustomIconPngCommand.Execute(pngBytes);
        }
        catch (Exception ex)
        {
            vm.ShowBanner(string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("banner.readImageFailed"), ex.Message));
        }
    }

    private void PickPackFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.packTitle"),
            Filter = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.packFilter"),
            Multiselect = false,
        };

        if (dialog.ShowDialog(this) == true) _vm?.OfferPackFile(dialog.FileName);
    }

    /// <summary>导出实例：先选保存位置，再交给 VM 跑长活；任务列表里能看到进度与取消。</summary>
    private void OnRequestExportInstance(InstanceModel instance)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.exportPackTitle"),
            Filter = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.exportPackFilter"),
            DefaultExt = ".mrpack",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = instance.ExportFileName,
        };

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (desktop.Length > 0) dialog.InitialDirectory = desktop;

        if (dialog.ShowDialog(this) == true && _vm is { } vm) _ = vm.ExportInstanceAsync(instance, dialog.FileName);
    }

    private void OnRequestImportDatapack(string worldFolder)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.datapackTitle"),
            Filter = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.datapackFilter"),
            Multiselect = true,
        };

        if (dialog.ShowDialog(this) == true && _vm is { } vm)
        {
            foreach (var file in dialog.FileNames)
            {
                vm.ImportWorldDatapackFile(worldFolder, file);
            }
        }
    }

    private void OnRequestUpgradeModpack(InstanceModel instance)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.upgradePackTitle"),
            Filter = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.upgradePackFilter"),
            Multiselect = false,
        };

        if (dialog.ShowDialog(this) == true && _vm is { } vm)
        {
            _ = vm.UpgradeInstanceModpackAsync(instance, dialog.FileName);
        }
    }

    private void OnRequestExportSelectedMods(string defaultFileName)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = NegiCraftLauncher.Core.Localization.Loc.Current.Get("instManage.mods.exportTitle"),
            Filter = "ZIP (*.zip)|*.zip",
            DefaultExt = ".zip",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = defaultFileName,
        };

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (desktop.Length > 0) dialog.InitialDirectory = desktop;

        if (dialog.ShowDialog(this) == true && _vm is { } vm)
        {
            _ = vm.ExportSelectedModsToZipAsync(dialog.FileName);
        }
    }

    private void OnRequestExportDiagnostics(string defaultFileName)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = NegiCraftLauncher.Core.Localization.Loc.Current.Get("crash.exportDiag"),
            Filter = "ZIP (*.zip)|*.zip",
            DefaultExt = ".zip",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = defaultFileName,
        };

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (desktop.Length > 0) dialog.InitialDirectory = desktop;

        if (dialog.ShowDialog(this) == true && _vm is { } vm) _ = vm.ExportDiagnosticBundleAsync(dialog.FileName);
    }

    /// <summary>.NET 8 起 WPF 自己有目录选择框，不必再拼 SHBrowseForFolder。</summary>
    private void OnPickGameFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = NegiCraftLauncher.Core.Localization.Loc.Current.Get("picker.gameFolderTitle") };
        if (dialog.ShowDialog(this) == true) _vm?.OfferNewFolder(dialog.FolderName);
    }

    private void OnCopyFolderPath(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: GameFolderModel folder }) return;

        try
        {
            Clipboard.SetText(folder.Path);
        }
        catch (Exception)
        {
            // 剪贴板被别的进程占住是 Windows 上的常事，复制不成不值得弹一句错。
        }
    }

    /// <summary>
    ///     拖文件进窗口：管理页里 .jar 是加模组、资源包页里 .zip 是加资源包，其余才是导整合包。
    ///
    ///     <para><b>DragOver 每动一下就来一次</b>，所以遮罩只在该亮的时候亮着写；真正判"离开了"要看
    ///     指针是不是出了窗口边界 —— 子元素之间穿来穿去也会发 DragLeave，直接熄就会一路闪。
    ///     文案只在遮罩从暗转亮那一次算，不跟着鼠标每个 move 算一遍。</para>
    /// </summary>
    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        if (PageSettings.Visibility == Visibility.Visible)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        if (_vm is not { } vm) return;

        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        if (!vm.IsDropOverlayVisible) UpdateDropOverlayText(vm, e.Data);

        vm.IsDropOverlayVisible = true;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    /// <summary>拖的是什么、在哪一页，决定遮罩上那句「松手会发生什么」。</summary>
    private static void UpdateDropOverlayText(MainWindowViewModel vm, IDataObject data)
    {
        if (vm.CurrentPage == "instance_manage" &&
            data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } dragged)
        {
            if (dragged.Any(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
            {
                vm.DropOverlayText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("drop.mod.title");
                vm.DropOverlaySubtext = NegiCraftLauncher.Core.Localization.Loc.Current.Get("drop.mod.sub");
                return;
            }
            if (vm.ConfigTab == "资源包" && dragged.Any(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
            {
                vm.DropOverlayText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("drop.rp.title");
                vm.DropOverlaySubtext = NegiCraftLauncher.Core.Localization.Loc.Current.Get("drop.rp.sub");
                return;
            }
        }

        vm.DropOverlayText = NegiCraftLauncher.Core.Localization.Loc.Current.Get("drop.pack.title");
        vm.DropOverlaySubtext = string.Format(NegiCraftLauncher.Core.Localization.Loc.Current.Get("drop.pack.sub"), vm.ActiveFolderName);
    }

    private void OnWindowDragLeave(object sender, DragEventArgs e)
    {
        if (_vm is not { } vm) return;

        var point = e.GetPosition(this);
        if (point.X < 0 || point.Y < 0 || point.X > ActualWidth || point.Y > ActualHeight)
        {
            vm.IsDropOverlayVisible = false;
        }
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (PageSettings.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            return;
        }
        if (_vm is not { } vm) return;

        vm.IsDropOverlayVisible = false;

        // 只接第一个文件：一次拖进来五个包，串行导入要排十分钟，不如让人再拖一次。
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;

        // 管理页里拖 .jar / （资源包页）.zip 是往实例里加东西，不走整合包导入。
        if (vm.CurrentPage == "instance_manage")
        {
            if (files.Any(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
            {
                vm.AddModFilesFromDrop(files.Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)));
                e.Handled = true;
                return;
            }
            if (vm.ConfigTab == "资源包" && files.Any(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
            {
                vm.AddResourcePackFilesFromDrop(files.Where(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)));
                e.Handled = true;
                return;
            }
        }

        vm.OfferPackFile(files[0]);
        e.Handled = true;
    }

}
