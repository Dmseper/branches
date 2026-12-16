using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace Branches.App.ViewModels;

/// <summary>
/// A collection that adds and replaces items in batches with a single notification. A thousand separate Add calls
/// would force the list to recalculate its layout a thousand times.
/// </summary>
public sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    public void AddRange(IReadOnlyList<T> items) => InsertRange(Count, items);

    public void InsertRange(int index, IReadOnlyList<T> items)
    {
        if (items.Count == 0) return;
        ((List<T>)Items).InsertRange(index, items);
        NotifyRange(NotifyCollectionChangedAction.Add, index, items);
    }

    public void RemoveRange(int index, int count)
    {
        if (count == 0) return;
        var list = (List<T>)Items;
        var removed = list.GetRange(index, count);
        list.RemoveRange(index, count);
        NotifyRange(NotifyCollectionChangedAction.Remove, index, removed);
    }

    private void NotifyRange(NotifyCollectionChangedAction action, int index, IReadOnlyList<T> items)
    {
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(action, items.ToList(), index));
    }

    public void ReplaceAll(IReadOnlyList<T> items)
    {
        Items.Clear();
        foreach (var item in items) Items.Add(item);
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
