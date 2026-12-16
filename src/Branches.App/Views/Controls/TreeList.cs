using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Branches.App.ViewModels;

namespace Branches.App.Views.Controls;

/// <summary>Projects an already built tree onto a single virtualizing list, including deep folders.</summary>
public sealed class TreeList : ListBox
{
    public static readonly StyledProperty<IEnumerable<ITreeRow>?> RootsProperty =
        AvaloniaProperty.Register<TreeList, IEnumerable<ITreeRow>?>(nameof(Roots));

    public IEnumerable<ITreeRow>? Roots
    {
        get => GetValue(RootsProperty);
        set => SetValue(RootsProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(ListBox);
    private readonly BulkObservableCollection<ITreeRow> _rows = [];
    private readonly List<ITreeRow> _groups = [];

    public TreeList()
    {
        ItemsSource = _rows;
        AddHandler(KeyDownEvent, Navigate, RoutingStrategies.Tunnel);
        AddHandler(Button.ClickEvent, Toggle);
        AddHandler(DoubleTappedEvent, (_, e) =>
        {
            if (e.Source is Control { DataContext: ITreeRow row } && row.Children.Count > 0)
            {
                row.IsExpanded = !row.IsExpanded;
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != RootsProperty) return;
        if (change.OldValue is INotifyCollectionChanged old) old.CollectionChanged -= Rebuild;
        if (Roots is INotifyCollectionChanged current) current.CollectionChanged += Rebuild;
        Rebuild(null, null);
    }

    private void Rebuild(object? sender, NotifyCollectionChangedEventArgs? e)
    {
        foreach (var group in _groups) group.PropertyChanged -= Expand;
        _groups.Clear();
        var visible = new List<ITreeRow>();
        void Visit(ITreeRow row, ITreeRow? parent, bool show)
        {
            row.Parent = parent;
            if (show) visible.Add(row);
            if (row.Children.Count == 0) return;
            _groups.Add(row);
            row.PropertyChanged += Expand;
            foreach (var child in row.Children) Visit(child, row, show && row.IsExpanded);
        }
        foreach (var root in Roots ?? []) Visit(root, null, true);
        _rows.ReplaceAll(visible);
    }

    private void Expand(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ITreeRow.IsExpanded) || sender is not ITreeRow row) return;
        var index = _rows.IndexOf(row);
        if (index < 0) return;
        var next = index + 1;
        if (!row.IsExpanded)
        {
            var end = next;
            while (end < _rows.Count && _rows[end].Depth > row.Depth) end++;
            _rows.RemoveRange(next, end - next);
            return;
        }

        var children = new List<ITreeRow>();
        void Append(ITreeRow node)
        {
            children.Add(node);
            if (node.IsExpanded)
                foreach (var child in node.Children) Append(child);
        }
        foreach (var child in row.Children) Append(child);
        _rows.InsertRange(next, children);
    }

    private void Toggle(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not Button { Name: "TreeExpander", DataContext: ITreeRow row }) return;
        row.IsExpanded = !row.IsExpanded;
        e.Handled = true;
    }

    private void Navigate(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right) || SelectedItem is not ITreeRow row) return;
        var right = e.Key == Key.Right;
        if (row.Children.Count > 0 && row.IsExpanded != right) row.IsExpanded = right;
        else if ((right ? row.Children.FirstOrDefault() : row.Parent) is { } target)
        {
            SelectedItem = target;
            ScrollIntoView(target);
        }
        e.Handled = true;
    }
}
