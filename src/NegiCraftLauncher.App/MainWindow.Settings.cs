using System.Windows;
using System.Windows.Controls;
using NegiCraftLauncher.ViewModels;

namespace NegiCraftLauncher.App;

public partial class MainWindow
{
    private bool _settingsViewsInitialized;
    private Panel SettingsNavPanel => (Panel)PageSettingsNavHost.Content;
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
