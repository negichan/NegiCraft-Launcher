using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NegiCraftLauncher.ViewModels;

namespace NegiCraftLauncher.App.Views;

public partial class InstancesPageView : UserControl
{
    public InstancesPageView()
    {
        InitializeComponent();
    }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    public FrameworkElement FolderButton => FolderPillBtn;
    public FrameworkElement SortButton => InstSortBtn;
    public FrameworkElement VersionButton => VersionFilterBtn;
    public FrameworkElement LoaderButton => LoaderFilterBtn;
    public FrameworkElement SearchInput => SearchBox;
    public FrameworkElement ListHost => InstListHost;
    public TranslateTransform ListHostShift => InstListHostShift;
    public ListBox GridListBox => InstGridListBox;
    public ListBox RowListBox => InstListListBox;

    private void OnRowMoreClick(object sender, RoutedEventArgs e)
    {
        for (FrameworkElement? node = sender as FrameworkElement; node is not null; node = node.Parent as FrameworkElement)
        {
            if (node is not Button { ContextMenu: { } } card) continue;

            card.ContextMenu.PlacementTarget = card;
            card.ContextMenu.IsOpen = true;
            e.Handled = true;
            return;
        }

        // 网格卡片的「⋯」放在外层 Grid 覆盖层中，此时与卡片 Button 是兄弟节点。
        if (sender is FrameworkElement { Parent: Panel host })
        {
            foreach (var child in host.Children)
            {
                if (child is Button { ContextMenu: { } } card)
                {
                    card.ContextMenu.PlacementTarget = card;
                    card.ContextMenu.IsOpen = true;
                    e.Handled = true;
                    return;
                }
            }
        }
    }

    private void OnInstanceRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: InstanceModel instance } && Vm is { } vm)
        {
            vm.LaunchInstanceCommand.Execute(instance);
            e.Handled = true;
        }
    }
}
