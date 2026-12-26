using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace NegiCraftLauncher.ViewModels;

/// <summary>
/// Supports replacing all items with a single Reset notification so large list updates
/// do not trigger hundreds of incremental layout/container updates in WPF or Avalonia.
/// </summary>
public class BatchObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        CheckReentrancy();
        Items.Clear();
        if (items is ICollection<T> collection && Items is List<T> list && list.Capacity < collection.Count)
        {
            list.Capacity = collection.Count;
        }
        foreach (var item in items)
        {
            Items.Add(item);
        }
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
