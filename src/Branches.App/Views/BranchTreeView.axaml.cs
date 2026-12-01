using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.App.Views;

public partial class BranchTreeView : UserControl
{
    private MainWindowViewModel _viewModel = null!;
    private MainWindow _owner = null!;
    private HashSet<string> _selectionBeforeRebuild = [];

    public BranchTreeView()
    {
        InitializeComponent();
        BranchTree.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Delete || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            await DeleteSelectionAsync();
        };
    }

    internal void Attach(MainWindowViewModel viewModel, MainWindow owner)
    {
        _viewModel = viewModel;
        _owner = owner;
        SearchBox.KeyDown += OnSearchKeyDown;
        viewModel.BranchTreeChanging += (_, _) => _selectionBeforeRebuild = SelectedRows().Select(n => n.Key).ToHashSet();
        viewModel.BranchTreeChanged += (_, _) =>
        {
            if (_selectionBeforeRebuild.Count == 0) return;
            foreach (var node in MainWindowViewModel.Flatten(viewModel.BranchTree))
            {
                if (_selectionBeforeRebuild.Contains(node.Key) && !BranchTree.SelectedItems.Contains(node))
                    BranchTree.SelectedItems.Add(node);
            }
            _selectionBeforeRebuild.Clear();
        };
    }

    internal void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    internal void ApplyKeyHints() => PushItem.InputGesture = _viewModel.Keys.Gesture(KeyCommand.Push);

    internal bool HandleEnter(KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !BranchTree.IsKeyboardFocusWithin || _viewModel.SelectedBranch is not { } node)
            return false;

        if (node.IsGroup && SelectedRows().Count <= 1) node.IsExpanded = !node.IsExpanded;
        else
        {
            UpdateBranchMenuState();
            if (BranchMenu.Items.OfType<MenuItem>().Any(item => item.IsVisible))
                OpenBranchMenuForSelection(node);
        }
        return true;
    }

    internal bool HandleEscape(KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !BranchMenu.IsOpen) return false;
        BranchMenu.Close();
        return true;
    }

    private void CreateBranch_Click(object? sender, RoutedEventArgs e) => _owner.CreateBranch_Click(sender, e);

    private async void BranchAction_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Name: { } name } && name.EndsWith("Item", StringComparison.Ordinal) &&
            SelectedRows().Count <= 1 && _viewModel.SelectedBranch is { Branch: not null } node)
            await _owner.GuardAsync(() => _owner.RunBranchActionAsync(name[..^"Item".Length], node));
    }

    private List<BranchNodeViewModel> SelectedRows() => BranchTree.SelectedItems.OfType<BranchNodeViewModel>().ToList();

    private async void DeleteBranches_Click(object? sender, RoutedEventArgs e) => await DeleteSelectionAsync();

    private Task DeleteSelectionAsync()
    {
        if (_viewModel.IsBusy) return Task.CompletedTask;
        var rows = SelectedRows();
        return rows.Count > 1
            ? _owner.GuardAsync(() => _owner.DeleteNodesAsync(rows))
            : rows.FirstOrDefault() is { Branch.Kind: BranchKind.Local, IsCurrent: false } node
                ? _owner.GuardAsync(() => _owner.RunBranchActionAsync("Delete", node))
                : Task.CompletedTask;
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(_viewModel.SearchText))
        {
            _viewModel.SearchText = "";
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            _viewModel.FlushBranchSearch();
            FocusFirstBranch();
            e.Handled = true;
        }
    }

    private void FocusFirstBranch()
    {
        _viewModel.SelectedBranch ??= FirstBranchNode(_viewModel.BranchTree);
        BranchTree.Focus();
    }

    private static BranchNodeViewModel? FirstBranchNode(IEnumerable<BranchNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.IsBranch) return node;
            if (FirstBranchNode(node.Children) is { } found) return found;
        }
        return null;
    }

    private void BranchMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        UpdateBranchMenuState();
        if (!BranchMenu.Items.OfType<MenuItem>().Any(item => item.IsVisible)) e.Cancel = true;
    }

    /// <summary>Applies action state to the tree's context menu items (defined in markup with names "{Id}Item").</summary>
    internal void UpdateBranchMenuState()
    {
        var rows = SelectedRows();
        var multiple = rows.Count > 1;
        foreach (var action in _owner.BranchActionsFor(multiple ? null : _viewModel.SelectedBranch))
        {
            if (action.Id == "-" || this.FindControl<MenuItem>(action.Id + "Item") is not { } item) continue;
            item.IsVisible = action.IsVisible;
            item.IsEnabled = action.IsEnabled;
            // Checkout, Rename…, and similar labels stay as defined in markup; only branch-dependent labels change.
            if (action.Id is "Compare" or "Merge" or "RebaseOnto") item.Header = action.Header;
            if (action.Id == "Push") item.InputGesture = action.Gesture;
        }
        DeleteBranchesItem.IsVisible = multiple && rows.Any(n => n.IsLocal);
        DeleteBranchesItem.IsEnabled = !_viewModel.IsBusy && rows.Any(n => n.IsLocal && !n.IsCurrent && n.Branches.Any(b => b.WorktreePath is null));

        // A separator is meaningful only between two visible groups of actions.
        var hasItem = false;
        Separator? pending = null;
        foreach (var control in BranchMenu.Items.OfType<Control>())
        {
            if (control is Separator separator)
            {
                separator.IsVisible = false;
                pending = hasItem ? separator : null;
            }
            else if (control.IsVisible)
            {
                if (pending is not null) pending.IsVisible = true;
                pending = null;
                hasItem = true;
            }
        }
    }

    private void OpenBranchMenuForSelection(BranchNodeViewModel node)
    {
        var item = BranchTree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(i => ReferenceEquals(i.DataContext, node));
        // A ContextMenu can open only on its attached control, so target the tree and set its position with PlacementRect.
        if (item?.TranslatePoint(new Point(0, 0), BranchTree) is { } origin)
        {
            BranchMenu.Placement = PlacementMode.Bottom;
            BranchMenu.PlacementRect = new Rect(origin, new Size(Math.Min(item.Bounds.Width, 240), item.Bounds.Height));
        }

        void Restore(object? s, RoutedEventArgs e)
        {
            BranchMenu.Closed -= Restore;
            BranchMenu.Placement = PlacementMode.Pointer;
            BranchMenu.PlacementRect = null;
        }
        BranchMenu.Closed += Restore;
        BranchMenu.Open(BranchTree);
    }
}
