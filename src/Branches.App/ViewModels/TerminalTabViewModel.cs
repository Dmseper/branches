using Avalonia.Layout;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Branches.App.ViewModels;

/// <summary>
/// Terminal tab: a split tree, as in IDEA and Windows Terminal. Any terminal can split right or down; closing
/// the last terminal in a split collapses it. The view rebuilds its layout on <see cref="LayoutChanged"/>.
/// </summary>
public sealed partial class TerminalTabViewModel : ObservableObject
{
    /// <param name="root">A terminal or a split restored from settings; the first terminal becomes active.</param>
    public TerminalTabViewModel(TerminalNode root)
    {
        _root = root;
        _activePane = FirstPane(root);
    }

    private static TerminalPaneViewModel FirstPane(TerminalNode node) =>
        node as TerminalPaneViewModel ?? FirstPane(((TerminalSplitNode)node).Children[0]);

    [ObservableProperty]
    private TerminalNode _root;

    /// <summary>Focused terminal: split buttons act on it and its shell supplies the tab title.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Description))]
    private TerminalPaneViewModel _activePane;

    public string Title => ActivePane.Title;
    public string Description => ActivePane.Description;

    public event Action? LayoutChanged;

    /// <summary>Tab terminals in layout traversal order (left to right, top to bottom).</summary>
    public IReadOnlyList<TerminalPaneViewModel> Panes
    {
        get
        {
            var result = new List<TerminalPaneViewModel>();
            Collect(Root, result);
            return result;
        }
    }

    public bool HasSplits => Root is TerminalSplitNode;

    private static void Collect(TerminalNode node, List<TerminalPaneViewModel> result)
    {
        if (node is TerminalPaneViewModel pane) result.Add(pane);
        else if (node is TerminalSplitNode split)
            foreach (var child in split.Children) Collect(child, result);
    }

    /// <summary>
    /// Places <paramref name="added"/> next to <paramref name="target"/>: to the right (<see cref="Orientation.Horizontal"/>) or below.
    /// Extends a split in the same direction and shares the original terminal's space equally; otherwise creates a nested split.
    /// </summary>
    public void Split(TerminalPaneViewModel target, Orientation orientation, TerminalPaneViewModel added)
    {
        if (target.Parent is { } parent && parent.Orientation == orientation)
        {
            var index = parent.Children.IndexOf(target);
            var half = parent.Ratios[index] / 2;
            parent.Ratios[index] = half;
            parent.Insert(index + 1, added, half);
        }
        else
        {
            var split = new TerminalSplitNode(orientation);
            if (target.Parent is { } outer) outer.Replace(target, split);
            else Root = split;
            split.Insert(0, target, 0.5);
            split.Insert(1, added, 0.5);
        }
        ActivePane = added;
        OnPropertyChanged(nameof(HasSplits));
        LayoutChanged?.Invoke();
    }

    /// <summary>Removes a terminal from the layout; false means it was the last terminal and the tab is now empty.</summary>
    public bool Remove(TerminalPaneViewModel pane)
    {
        if (pane.Parent is not { } parent) return false;

        var neighbours = Panes;
        var index = parent.Children.IndexOf(pane);
        parent.Children.RemoveAt(index);
        parent.Ratios.RemoveAt(index);
        pane.Parent = null;
        parent.NormalizeRatios();

        if (parent.Children.Count == 1)
        {
            var only = parent.Children[0];
            if (parent.Parent is { } grand) grand.Replace(parent, only);
            else
            {
                only.Parent = null;
                Root = only;
            }
        }

        if (ActivePane == pane)
        {
            // Move focus to a neighbor, as in Windows Terminal: the previous terminal, or the next for the first terminal.
            var position = neighbours.ToList().IndexOf(pane);
            var remaining = Panes;
            ActivePane = remaining[Math.Clamp(position - 1, 0, remaining.Count - 1)];
        }
        OnPropertyChanged(nameof(HasSplits));
        LayoutChanged?.Invoke();
        return true;
    }

    /// <summary>Focuses the next terminal in the tab, wrapping around.</summary>
    public void FocusNext()
    {
        var panes = Panes;
        var next = panes[(panes.ToList().IndexOf(ActivePane) + 1) % panes.Count];
        ActivePane = next;
        next.RequestFocus();
    }

    /// <summary>Notifies the view that split ratios changed (for layout persistence).</summary>
    public void NotifyRatiosChanged() => RatiosChanged?.Invoke();

    public event Action? RatiosChanged;
}
