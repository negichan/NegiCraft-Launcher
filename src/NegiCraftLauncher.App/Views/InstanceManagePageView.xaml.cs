using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NegiCraftLauncher.ViewModels;

namespace NegiCraftLauncher.App.Views;

public partial class InstanceManagePageView : UserControl
{
    public InstanceManagePageView()
    {
        InitializeComponent();

        // 图标浮层挂在头部左侧实例图标磁贴下方，左沿对齐图标、往下让 8。
        IconPickerPopup.CustomPopupPlacementCallback = (popupSize, targetSize, _) => new[]
        {
            new CustomPopupPlacement(
                new Point(0, targetSize.Height + 8),
                PopupPrimaryAxis.Horizontal),
        };
    }

    private MainWindow? HostWindow => Window.GetWindow(this) as MainWindow;
    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    private void OnPickInstJavaClick(object sender, RoutedEventArgs e) =>
        HostWindow?.PickInstJava();

    private void OnPickInstanceIconClick(object sender, RoutedEventArgs e) =>
        HostWindow?.PickInstanceIcon();

    private void OnModRowMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Vm is not { } vm || sender is not FrameworkElement { DataContext: ModItemModel item }) return;
        for (var cur = e.OriginalSource as DependencyObject; cur is not null && !ReferenceEquals(cur, sender); cur = VisualTreeHelper.GetParent(cur))
        {
            if (cur is ButtonBase) return;
        }
        vm.ToggleModSelection(item, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
        e.Handled = true;
    }

    private void OnInstRenameVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is TextBox tb)
        {
            Dispatcher.BeginInvoke(() =>
            {
                tb.Focus();
                tb.SelectAll();
            });
        }
    }

    private void OnInstRenameLostFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        Vm?.CommitRenameInstanceCommand.Execute(null);

    private void OnInstRenameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Vm?.CommitRenameInstanceCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Vm?.CancelRenameInstanceCommand.Execute(null);
            e.Handled = true;
        }
    }
}
