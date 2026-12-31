using System.Windows;
using System.Windows.Controls;
using NegiCraftLauncher.ViewModels;

namespace NegiCraftLauncher.App;

public partial class MainWindow
{
    private bool _settingsViewsInitialized;
    // SettingsNavTemplate 根节点是 ActivePillMotion 用的 Border 外壳，按钮容器是内部的 NegiStackPanel。
    private Panel SettingsNavPanel =>
        (Panel)((FrameworkElement)PageSettingsNavHost.Content).FindName("SettingsNavList")!;
    private Panel SettingsCardsPanel => (Panel)PageSettingsCardsHost.Content;

    private void EnsureSettingsViews()
    {
        if (!_settingsViewsInitialized)
        {
            _settingsViewsInitialized = true;
            var navigation = (DataTemplate)FindResource("SettingsNavTemplate");
            var cards = (DataTemplate)FindResource("SettingsCardsTemplate");
            PageSettingsNavHost.Content = navigation.LoadContent();
            PageSettingsCardsHost.Content = cards.LoadContent();
        }

        OnDebugSectionAttach(_vm);
    }
}
