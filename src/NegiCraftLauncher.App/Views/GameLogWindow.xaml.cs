using System;
using System.Collections.Specialized;
using System.Windows;
using NegiCraftLauncher.ViewModels;

namespace NegiCraftLauncher.App.Views;

public partial class GameLogWindow : Window
{
    private INotifyCollectionChanged? _subscribedCollection;

    public GameLogWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Closed += OnClosed;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_subscribedCollection is not null)
        {
            _subscribedCollection.CollectionChanged -= OnLogCollectionChanged;
            _subscribedCollection = null;
        }

        if (DataContext is MainWindowViewModel vm)
        {
            _subscribedCollection = vm.FilteredGameLogLines;
            _subscribedCollection.CollectionChanged += OnLogCollectionChanged;
            ScrollToEnd();
        }
    }

    private void OnLogCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add)
        {
            Dispatcher.BeginInvoke(ScrollToEnd);
        }
    }

    private void ScrollToEnd()
    {
        if (LogListBox.Items.Count > 0)
        {
            LogListBox.ScrollIntoView(LogListBox.Items[^1]);
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_subscribedCollection is not null)
        {
            _subscribedCollection.CollectionChanged -= OnLogCollectionChanged;
            _subscribedCollection = null;
        }
    }
}
