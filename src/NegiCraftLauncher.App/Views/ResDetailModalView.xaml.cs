using System.Windows.Controls;
using System.Windows.Input;
using NegiCraftLauncher.ViewModels;

namespace NegiCraftLauncher.App.Views;

public partial class ResDetailModalView : UserControl
{
    public ResDetailModalView()
    {
        InitializeComponent();
    }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    public RichTextBox MarkdownViewer => ResDetailMarkdownViewer;
    public ItemsControl VersionList => ResDetailVersionList;

    private void OnResDetailBackdropMouseDown(object sender, MouseButtonEventArgs e) =>
        Vm?.CloseResDetailCommand.Execute(null);

    private void OnResGalleryBackdropMouseDown(object sender, MouseButtonEventArgs e) =>
        Vm?.CloseResGalleryPreviewCommand.Execute(null);
}
