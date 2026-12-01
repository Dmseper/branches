using Avalonia;
using Avalonia.Threading;
using Branches.App.Styles;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Localization;

namespace Branches.App.Views;

/// <summary>Branch widget (current branch button in the top toolbar, Ctrl+Shift+`): contents, item execution, and settings.</summary>
public partial class MainWindow : IBranchWidgetHost
{
    private readonly Dictionary<string, bool> _widgetCollapsed = [];
    private IReadOnlyDictionary<ProjectMember, IReadOnlyList<BranchInfo>> _widgetRecent = new Dictionary<ProjectMember, IReadOnlyList<BranchInfo>>();

    private BranchWidgetContext WidgetContext() => new()
    {
        Members = _viewModel.LoadedMembers.ToList(),
        IsFavorite = _viewModel.IsFavorite,
        Recent = _widgetRecent,
        Collapsed = _widgetCollapsed,
        ShowRecent = _viewModel.ShowRecentBranches,
        Gesture = id => _viewModel.Keys.Describe(id)
    };

    private void OpenBranchWidget()
    {
        if (!_viewModel.HasCommits) return;
        UpdateBranchWidgetSize();
        BranchWidgetView.Attach(this);
        BranchWidgetPopup.IsOpen = true;
        BranchWidgetView.Open();
        _ = LoadRecentBranchesAsync();
    }

    private void UpdateBranchWidgetSize()
    {
        var gap = DesignResources.Get<double>("GapActions");
        var buttonBottom = BranchButton.TranslatePoint(new Point(0, BranchButton.Bounds.Height), this)?.Y ?? 0;
        BranchWidgetView.MaxWidth = Math.Max(0, ClientSize.Width - 2 * gap);
        BranchWidgetView.MaxHeight = Math.Max(0, ClientSize.Height - buttonBottom - BranchWidgetPopup.VerticalOffset - gap);
    }

    /// <summary>Read recent branches from the reflog after opening so the widget appears immediately.</summary>
    private async Task LoadRecentBranchesAsync()
    {
        if (!_viewModel.ShowRecentBranches) return;
        var recent = new Dictionary<ProjectMember, IReadOnlyList<BranchInfo>>();
        foreach (var member in _viewModel.LoadedMembers.ToList())
            recent[member] = await _viewModel.LoadRecentBranchesAsync(member);
        _widgetRecent = recent;
        if (BranchWidgetPopup.IsOpen) BranchWidgetView.Refresh();
    }

    public IReadOnlyList<WidgetItem> RootItems(string query) => BranchWidgetBuilder.Root(WidgetContext(), query);

    public IReadOnlyList<WidgetItem> SubmenuItems(WidgetItem owner)
    {
        if (owner is { Kind: WidgetItemKind.Repository, Member: { } member }) return BranchWidgetBuilder.Repository(WidgetContext(), member);
        if (owner is not { Kind: WidgetItemKind.Branch, Node: { } node }) return [];

        // Build the branch submenu from the same action model as the tree's context menu.
        var items = new List<WidgetItem>();
        foreach (var action in BranchActionsFor(node))
        {
            if (action.Id == "-")
            {
                if (items.Count > 0 && items[^1].Kind != WidgetItemKind.Separator) items.Add(new WidgetItem { Kind = WidgetItemKind.Separator });
                continue;
            }
            if (!action.IsVisible) continue;
            items.Add(new WidgetItem
            {
                Kind = WidgetItemKind.Action,
                ActionId = "branch:" + action.Id,
                Title = action.Header,
                Gesture = action.Gesture?.ToString() ?? "",
                IsEnabled = action.IsEnabled,
                Node = node
            });
        }
        while (items.Count > 0 && items[^1].Kind == WidgetItemKind.Separator) items.RemoveAt(items.Count - 1);
        return items;
    }

    public void Activate(WidgetItem item)
    {
        CloseWidget();
        // Execute the item after closing the widget: dialogs should not open over the flyout panel.
        Dispatcher.UIThread.Post(() => _ = GuardAsync(() => ActivateAsync(item)));
    }

    private Task ActivateAsync(WidgetItem item)
    {
        if (item.Kind == WidgetItemKind.Branch && item.Node is { } branchNode) return CheckoutNodeAsync(branchNode);
        var members = item.Member is { } member ? [member] : _viewModel.LoadedMembers.ToList();
        switch (item.ActionId)
        {
            case "update":
                if (_viewModel.UpdateCommand.CanExecute(null)) return _viewModel.UpdateCommand.ExecuteAsync(null);
                return Task.CompletedTask;
            case "push":
                return PushBranchesAsync(_viewModel.CurrentBranches());
            case "newBranch":
                return NewBranchFromCurrentAsync(item.Member is null ? null : members);
            case "checkoutRevision":
                return CheckoutTagOrRevisionAsync(members);
            case { } id when id.StartsWith("branch:", StringComparison.Ordinal) && item.Node is { } node:
                return RunBranchActionAsync(id["branch:".Length..], node);
            default:
                return Task.CompletedTask;
        }
    }

    public void ToggleSection(WidgetItem section)
    {
        if (section.SectionKey is { } key) _widgetCollapsed[key] = section.IsExpanded;
    }

    public IReadOnlyList<(string Header, bool IsChecked, Action Toggle)> Options() =>
    [
        (L.T("widget.synchronousBranchControl"), _viewModel.SyncBranches, () => _viewModel.SyncBranches = !_viewModel.SyncBranches),
        (L.T("common.groupBranchesRepository"), _viewModel.GroupByRepository, () => _viewModel.GroupByRepository = !_viewModel.GroupByRepository),
        (L.T("widget.showRecentBranches"), _viewModel.ShowRecentBranches, () =>
        {
            _viewModel.ShowRecentBranches = !_viewModel.ShowRecentBranches;
            if (_viewModel.ShowRecentBranches) _ = LoadRecentBranchesAsync();
        })
    ];

    public void CloseWidget() => BranchWidgetPopup.IsOpen = false;
}
