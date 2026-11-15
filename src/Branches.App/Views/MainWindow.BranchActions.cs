using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Localization;

namespace Branches.App.Views;

/// <summary>
/// Branch actions: one model for the tree context menu and the branch submenu in the branch widget, defining visibility, availability,
/// labels, and behavior. In a project with multiple repositories, an action runs in every repository containing
/// the branch (synchronized control), or in a selected repository.
/// </summary>
public partial class MainWindow
{
    /// <summary>A branch action item; an <see cref="Id"/> of "-" denotes a separator.</summary>
    internal sealed record BranchAction(string Id, string Header, bool IsVisible, bool IsEnabled, KeyGesture? Gesture = null);

    private static readonly string[] BranchActionOrder =
    [
        "Checkout", "CreateFrom", "CheckoutRebase", "-", "Compare", "WorkingTreeDiff", "-",
        "Merge", "RebaseOnto", "PullMerge", "PullRebase", "Update", "Push", "-", "Favorite", "Rename", "Delete", "DeleteRemote"
    ];

    /// <summary>Action visibility, availability, and labels for a branch node.</summary>
    internal IReadOnlyList<BranchAction> BranchActionsFor(BranchNodeViewModel? node)
    {
        var branch = node?.Branch;
        var idle = !_viewModel.IsBusy;
        var hasCommits = _viewModel.HasCommits;
        // No new operations are allowed during a merge, rebase, or similar operation; finish or abort the current one first.
        var ready = idle && hasCommits && !_viewModel.HasOperation;
        var branches = node?.Branches ?? [];
        var others = branches.Where(b => !b.IsCurrent).ToList();
        var other = others.Count > 0;
        var currents = others.Select(b => _viewModel.CurrentBranchFor(b.Repository)).OfType<string>().Distinct().ToList();
        var current = currents.Count == 1 ? L.T("common.quoted", currents[0]) : L.T("branchActions.currentBranches");
        var name = branch?.Name ?? "";
        var isLocal = branch?.Kind == BranchKind.Local;
        var isRemote = branch?.Kind == BranchKind.Remote;
        var canPull = isRemote || (isLocal && node!.IsCurrent && branches.Any(b => b is { IsCurrent: true, Upstream: not null }));
        var canDelete = isLocal && !node!.IsCurrent;

        var states = new Dictionary<string, BranchAction>
        {
            ["Checkout"] = new("Checkout", L.T("common.checkout"), branch is not null, idle && branch?.Kind != BranchKind.Tag && other),
            ["CreateFrom"] = new("CreateFrom", L.T("common.newBranchHere"), branch is not null, idle && hasCommits),
            ["CheckoutRebase"] = new("CheckoutRebase", L.T("common.checkoutRebaseOntoCurrent"), isLocal && other && currents.Count > 0,
                ready && branches.All(b => b.WorktreePath is null || b.IsCurrent)),
            ["Compare"] = new("Compare", L.T("branchActions.compareCurrent", name), branch is not null && other, idle && hasCommits),
            ["WorkingTreeDiff"] = new("WorkingTreeDiff", L.T("common.showDiffWorkingTree"), branch is not null, idle && hasCommits),
            ["Merge"] = new("Merge", L.T("branchActions.mergeInto", name, current), branch is not null && other, ready && currents.Count > 0),
            ["RebaseOnto"] = new("RebaseOnto", currents.Count == 1 ? L.T("branchActions.rebaseOnto", current, name) : L.T("branchActions.rebaseCurrentBranchesOnto", name),
                branch is not null && other, ready && currents.Count > 0),
            ["PullMerge"] = new("PullMerge", L.T("common.pullIntoCurrentUsing"), canPull, ready && (isLocal || currents.Count > 0)),
            ["PullRebase"] = new("PullRebase", L.T("common.pullIntoCurrentUsingRebase"), canPull, ready && (isLocal || currents.Count > 0)),
            ["Update"] = new("Update", "Update", isLocal && branches.Any(b => b.Upstream is not null && !b.IsGone),
                ready && branches.All(b => b.IsCurrent || b.WorktreePath is null)),
            ["Push"] = new("Push", "Push…", isLocal, ready, _viewModel.Keys.Gesture(KeyCommand.Push)),
            ["Favorite"] = new("Favorite", node?.IsFavorite == true ? L.T("branchActions.removeFavorites") : L.T("branchActions.addFavorites"), branch is not null, idle && branch is not null),
            ["Rename"] = new("Rename", L.T("common.renameEllipsis"), branch is not null, idle && isLocal),
            ["Delete"] = new("Delete", L.T("common.deleteEllipsis"), branch is not null, idle && canDelete),
            ["DeleteRemote"] = new("DeleteRemote", L.T("common.deleteServer"), isRemote, idle)
        };
        return BranchActionOrder.Select(id => id == "-" ? new BranchAction("-", "", true, false) : states[id]).ToList();
    }

    private void BranchMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        UpdateBranchMenuState();
        if (!BranchMenu.Items.OfType<MenuItem>().Any(item => item.IsVisible)) e.Cancel = true;
    }

    /// <summary>Applies action state to the tree's context menu items (defined in markup with names "{Id}Item").</summary>
    private void UpdateBranchMenuState()
    {
        foreach (var action in BranchActionsFor(_viewModel.SelectedBranch))
        {
            if (action.Id == "-" || this.FindControl<MenuItem>(action.Id + "Item") is not { } item) continue;
            item.IsVisible = action.IsVisible;
            item.IsEnabled = action.IsEnabled;
            // Checkout, Rename…, and similar labels stay as defined in markup; only branch-dependent labels change.
            if (action.Id is "Compare" or "Merge" or "RebaseOnto") item.Header = action.Header;
            if (action.Id == "Push") item.InputGesture = action.Gesture;
        }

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

    /// <summary>Branch action submenu for the branch widget, using the same model as the tree menu.</summary>
    internal MenuFlyout BuildBranchFlyout(BranchNodeViewModel node)
    {
        var flyout = new MenuFlyout { Placement = PlacementMode.RightEdgeAlignedTop };
        Separator? pending = null;
        foreach (var action in BranchActionsFor(node))
        {
            if (action.Id == "-")
            {
                pending = flyout.Items.Count > 0 ? new Separator() : null;
                continue;
            }
            if (!action.IsVisible) continue;
            if (pending is not null)
            {
                flyout.Items.Add(pending);
                pending = null;
            }
            var id = action.Id;
            var item = new MenuItem { Header = action.Header, IsEnabled = action.IsEnabled, InputGesture = action.Gesture };
            item.Click += async (_, _) => await GuardAsync(() => RunBranchActionAsync(id, node));
            flyout.Items.Add(item);
        }
        return flyout;
    }

    internal Task RunBranchActionAsync(string id, BranchNodeViewModel node) => id switch
    {
        "Checkout" => CheckoutNodeAsync(node),
        "CreateFrom" => CreateBranchFromNodeAsync(node),
        "CheckoutRebase" => CheckoutAndRebaseNodeAsync(node),
        "Compare" => CompareNodeAsync(node),
        "WorkingTreeDiff" => WorkingTreeDiffNodeAsync(node),
        "Merge" => MergeNodeAsync(node),
        "RebaseOnto" => RebaseOntoNodeAsync(node),
        "PullMerge" => PullNodeAsync(node, PullMode.Merge),
        "PullRebase" => PullNodeAsync(node, PullMode.Rebase),
        "Update" => UpdateNodeAsync(node),
        "Push" => PushBranchesAsync(node.Branches),
        "Favorite" => _viewModel.ToggleFavoriteAsync(node),
        "Rename" => RenameNodeAsync(node),
        "Delete" => DeleteNodeAsync(node),
        "DeleteRemote" => DeleteRemoteNodeAsync(node),
        _ => Task.CompletedTask
    };

    // ---- Tree menu handlers ----

    private BranchNodeViewModel? SelectedNode => _viewModel.SelectedBranch is { Branch: not null } node ? node : null;

    private Task OnSelected(Func<BranchNodeViewModel, Task> action) => SelectedNode is { } node ? action(node) : Task.CompletedTask;

    private async void Checkout_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => OnSelected(CheckoutNodeAsync));
    private async void CreateBranchFromSelected_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => OnSelected(CreateBranchFromNodeAsync));
    private async void CheckoutAndRebase_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => OnSelected(CheckoutAndRebaseNodeAsync));
    private async void Compare_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => OnSelected(CompareNodeAsync));
    private async void WorkingTreeDiff_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => OnSelected(WorkingTreeDiffNodeAsync));
    private async void Merge_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => OnSelected(MergeNodeAsync));
    private async void RebaseOnto_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => OnSelected(RebaseOntoNodeAsync));
    private async void PullMerge_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => OnSelected(n => PullNodeAsync(n, PullMode.Merge)));
    private async void PullRebase_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => OnSelected(n => PullNodeAsync(n, PullMode.Rebase)));
    private async void UpdateBranch_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => OnSelected(UpdateNodeAsync));
    private async void Push_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => OnSelected(n => PushBranchesAsync(n.Branches)));
    private async void ToggleFavorite_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => OnSelected(_viewModel.ToggleFavoriteAsync));
    private async void RenameBranch_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => OnSelected(RenameNodeAsync));
    private async void DeleteBranch_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => OnSelected(DeleteNodeAsync));
    private async void DeleteRemoteBranch_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => OnSelected(DeleteRemoteNodeAsync));

    /// <summary>New Branch button: branch from the current branch (in a project, from each checked repository's current branch).</summary>
    private async void CreateBranch_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => NewBranchFromCurrentAsync(null));

    private async void PushCurrent_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => PushBranchesAsync(_viewModel.CurrentBranches()));

    // ---- Action implementations ----

    /// <summary>
    /// Node branches to act on. With synchronized control, use all; otherwise, if the branch exists in several
    /// repositories, ask which one (or all) to use. null means the user cancelled.
    /// </summary>
    internal async Task<IReadOnlyList<BranchInfo>?> PickBranchesAsync(IReadOnlyList<BranchInfo> branches, string verb)
    {
        if (!_viewModel.IsMultiRepository || branches.Count <= 1 || _viewModel.SyncBranches) return branches;
        var names = branches.Select(b => _viewModel.MemberOf(b.Repository)?.Name ?? "?").ToList();
        var choice = await new ChoiceDialog(L.T("branchActions.chooseRepository"),
            L.T("branchActions.branchExistsSeveralRepositories", branches[0].Name, verb),
            [.. names, L.T("branchActions.allRepositories")]).ChooseAsync(this);
        if (choice < 0) return null;
        return choice == names.Count ? branches : [branches[choice]];
    }

    private async Task CheckoutNodeAsync(BranchNodeViewModel node)
    {
        if (node.Branch is not { } branch || node.IsCurrentEverywhere) return;
        if (await PickBranchesAsync(node.Branches.Where(b => !b.IsCurrent).ToList(), L.T("branchActions.where.checkout")) is not { } branches) return;
        if (branch.Kind != BranchKind.Remote)
        {
            await _viewModel.CheckoutBranchesAsync(branches);
            return;
        }

        var slash = branch.Name.IndexOf('/');
        var suggested = slash >= 0 ? branch.Name[(slash + 1)..] : branch.Name;
        var existing = _viewModel.FindTrackingLocal(branch.Name, branches[0].Repository);
        if (existing is not null)
        {
            var useExisting = await new ConfirmDialog(
                L.T("branchActions.localBranchAlreadyExists"),
                L.T("branchActions.branchAlreadyTracksCheck", existing.Name, branch.Name),
                L.T("common.checkout"), L.T("branchActions.anotherName"))
                .ShowDialog<bool>(this);
            if (useExisting)
            {
                // Use each repository's own tracking branch.
                await _viewModel.CheckoutBranchesAsync(branches, existing.Name);
                return;
            }
        }
        var dialog = new BranchInputDialog(L.T("branchActions.localTrackingBranch"), L.T("branchActions.localBranchName"), L.T("common.checkout"),
            initialText: suggested, validator: _viewModel.ValidateBranchNameAsync);
        var result = await dialog.ShowDialog<BranchInputResult?>(this);
        if (result is not null) await _viewModel.CheckoutBranchesAsync(branches, result.Value.Text);
    }

    /// <summary>New branch from the current branch: in a project, use each checked repository's current branch (all are checked by default).</summary>
    internal async Task NewBranchFromCurrentAsync(IReadOnlyList<ProjectMember>? only)
    {
        if (_viewModel.SelectedRepository is null || !_viewModel.HasCommits) return;
        var members = (only ?? _viewModel.LoadedMembers.ToList()).Where(m => m.State is { HasCommits: true }).ToList();
        if (members.Count == 0) return;
        var basis = members.Count == 1 ? members[0].CurrentBranch ?? "HEAD" : _viewModel.CurrentBranchName ?? L.T("branchActions.currentBranchesFrom");
        var dialog = new BranchInputDialog(L.T("common.newBranch"), L.T("branchActions.newBranchName", basis), L.T("common.create"),
            showCheckout: true, validator: _viewModel.ValidateBranchNameAsync,
            repositories: members.Count > 1 ? members.Select(m => (m.Name, m.CurrentLabel)).ToList() : null);
        if (await dialog.ShowDialog<BranchInputResult?>(this) is not { } result) return;
        var chosen = members.Where(m => result.Repositories is null || result.Repositories.Contains(m.Name)).ToList();
        await _viewModel.CreateBranchInAsync(result.Text, result.Checkout, chosen.Select(m => (m.Path, m.CurrentBranch ?? "HEAD")).ToList());
    }

    private async Task CreateBranchFromNodeAsync(BranchNodeViewModel node)
    {
        if (node.Branch is not { } branch || !_viewModel.HasCommits) return;
        if (await PickBranchesAsync(node.Branches, L.T("branchActions.where.createBranch")) is not { } branches) return;
        var names = branches.Select(b => (_viewModel.MemberOf(b.Repository)?.Name ?? "", "")).ToList();
        var dialog = new BranchInputDialog(L.T("common.newBranch"), L.T("branchActions.newBranchName", branch.Name), L.T("common.create"),
            showCheckout: true, validator: _viewModel.ValidateBranchNameAsync, repositories: names.Count > 1 ? names : null);
        if (await dialog.ShowDialog<BranchInputResult?>(this) is not { } result) return;
        var chosen = branches.Where(b => result.Repositories is null || result.Repositories.Contains(_viewModel.MemberOf(b.Repository)?.Name ?? "")).ToList();
        await _viewModel.CreateBranchInAsync(result.Text, result.Checkout,
            chosen.Select(b => (_viewModel.MemberOf(b.Repository)?.Path ?? _viewModel.PrimaryPath!, b.Name)).ToList());
    }

    private async Task CheckoutAndRebaseNodeAsync(BranchNodeViewModel node)
    {
        if (await PickBranchesAsync(node.Branches.Where(b => b is { Kind: BranchKind.Local, IsCurrent: false }).ToList(), L.T("branchActions.where.checkoutAndRebase")) is { } branches)
            await _viewModel.CheckoutAndRebaseAsync(branches);
    }

    /// <summary>Compare and diff run in one repository: the window shows a specific repository's history.</summary>
    private async Task<BranchInfo?> PickOneAsync(BranchNodeViewModel node, string verb)
    {
        var candidates = node.Branches.Where(b => !b.IsCurrent).ToList();
        if (candidates.Count == 0) candidates = node.Branches.ToList();
        if (candidates.Count <= 1) return candidates.FirstOrDefault();
        var names = candidates.Select(b => _viewModel.MemberOf(b.Repository)?.Name ?? "?").ToList();
        var choice = await new ChoiceDialog(L.T("branchActions.chooseRepository"), L.T("branchActions.branchExistsSeveralRepositoriesWhere", candidates[0].Name, verb), names).ChooseAsync(this);
        return choice < 0 ? null : candidates[choice];
    }

    private async Task CompareNodeAsync(BranchNodeViewModel node)
    {
        if (await PickOneAsync(node, L.T("branchActions.where.compare")) is not { } branch) return;
        var result = await _viewModel.LoadCompareAsync(branch);
        if (result is not null && _viewModel.CreateCompareView(result, branch.Repository) is { } view) new CompareWindow(view, _filePreviews).Show(this);
    }

    private async Task WorkingTreeDiffNodeAsync(BranchNodeViewModel node)
    {
        var candidates = node.Branches.ToList();
        var branch = candidates.Count <= 1 ? candidates.FirstOrDefault()
            : await new ChoiceDialog(L.T("branchActions.chooseRepository"), L.T("branchActions.branchExistsSeveralRepositoriesCompare", candidates[0].Name),
                candidates.Select(b => _viewModel.MemberOf(b.Repository)?.Name ?? "?").ToList()).ChooseAsync(this) is var i and >= 0 ? candidates[i] : null;
        if (branch is null) return;
        var changes = await _viewModel.LoadWorkingTreeChangesAsync(branch);
        if (changes is { } c && _viewModel.CreateWorkingTreeView(branch, c.Files, c.Hash) is { } view) new CompareWindow(view, _filePreviews).Show(this);
    }

    private async Task MergeNodeAsync(BranchNodeViewModel node)
    {
        if (await PickBranchesAsync(node.Branches.Where(b => !b.IsCurrent).ToList(), L.T("branchActions.where.merge")) is not { Count: > 0 } branches) return;
        var name = branches[0].Name;
        var into = string.Join(", ", branches.Select(b => _viewModel.IsMultiRepository
            ? $"{_viewModel.MemberOf(b.Repository)?.Name}: {_viewModel.CurrentBranchFor(b.Repository) ?? "HEAD"}"
            : L.T("common.quoted", _viewModel.CurrentBranchFor(b.Repository) ?? "HEAD")));
        var choice = await new ChoiceDialog(L.T("branchActions.mergeTitle"),
            L.T("branchActions.mergeIntoNNif", name, into),
            [L.T("branchActions.mergeButton"), L.T("branchActions.mergeMergeCommitNo"), L.T("branchActions.squashOneCommitWithout")]).ChooseAsync(this);
        if (choice < 0) return;
        await _viewModel.MergeAsync(branches, choice switch { 1 => MergeMode.NoFastForward, 2 => MergeMode.Squash, _ => MergeMode.Default });
    }

    private async Task RebaseOntoNodeAsync(BranchNodeViewModel node)
    {
        if (await PickBranchesAsync(node.Branches.Where(b => !b.IsCurrent).ToList(), L.T("branchActions.where.rebase")) is not { Count: > 0 } branches) return;
        var name = branches[0].Name;
        var currents = string.Join(", ", branches.Select(b => L.T("common.quoted", _viewModel.CurrentBranchFor(b.Repository) ?? "HEAD")).Distinct());
        var confirmed = await new ConfirmDialog("Rebase",
            L.T("branchActions.rebaseOntoNNthe", currents, name), L.T("branchActions.rebaseButton")).ShowDialog<bool>(this);
        if (confirmed) await _viewModel.RebaseOntoAsync(branches);
    }

    /// <summary>Updates the selected local branch from its upstream.</summary>
    private async Task UpdateNodeAsync(BranchNodeViewModel node)
    {
        var candidates = node.Branches.Where(b => b is { Kind: BranchKind.Local, Upstream: not null, IsGone: false }).ToList();
        if (await PickBranchesAsync(candidates, "Update") is { Count: > 0 } branches)
            await _viewModel.UpdateBranchesAsync(branches);
    }

    /// <summary>For a remote branch, pull from it; for the current local branch, pull from its upstream.</summary>
    private async Task PullNodeAsync(BranchNodeViewModel node, PullMode mode)
    {
        if (node.Branch is not { } branch) return;
        if (branch.Kind == BranchKind.Remote)
        {
            if (await PickBranchesAsync(node.Branches, L.T("branchActions.where.pull")) is { } branches) await _viewModel.PullIntoCurrentAsync(mode, branches);
        }
        else
        {
            await _viewModel.PullIntoCurrentAsync(mode, (IReadOnlyList<BranchInfo>?)null);
        }
    }

    /// <summary>Push for one branch uses the existing dialog; multiple repositories use a dialog listing repositories and their commits.</summary>
    internal async Task PushBranchesAsync(IReadOnlyList<BranchInfo> candidates)
    {
        var locals = candidates.Where(b => b.Kind == BranchKind.Local).ToList();
        if (locals.Count == 0 || !_viewModel.HasCommits) return;
        if (await PickBranchesAsync(locals, L.T("branchActions.where.push")) is not { Count: > 0 } branches) return;

        if (branches.Count == 1)
        {
            var branch = branches[0];
            var preview = await _viewModel.LoadPushPreviewAsync(branch);
            if (preview is null) return;
            var request = await new PushDialog(branch, preview, _viewModel.ValidateBranchNameAsync).ShowDialog<PushRequest?>(this);
            if (request is not null) await _viewModel.PushAsync(request with { Repository = branch.Repository });
            return;
        }

        var entries = new List<PushEntry>();
        foreach (var branch in branches)
        {
            if (_viewModel.MemberOf(branch.Repository) is not { } member) continue;
            var preview = await _viewModel.LoadPushPreviewAsync(branch);
            if (preview is null) return;
            entries.Add(new PushEntry(member.Path, member.Name, member.Brush, branch, preview));
        }
        var requests = await new MultiPushDialog(entries).ShowDialog<List<PushRequest>?>(this);
        if (requests is { Count: > 0 }) await _viewModel.PushManyAsync(requests);
    }

    private async Task RenameNodeAsync(BranchNodeViewModel node)
    {
        if (node.Branch is not { Kind: BranchKind.Local } branch) return;
        if (await PickBranchesAsync(node.Branches, L.T("branchActions.where.rename")) is not { } branches) return;
        var dialog = new BranchInputDialog(L.T("branchActions.renameBranch"), L.T("branchActions.newName"), L.T("branchActions.renameButton"),
            initialText: branch.Name, validator: _viewModel.ValidateBranchNameAsync);
        var result = await dialog.ShowDialog<BranchInputResult?>(this);
        if (result is not null && result.Value.Text != branch.Name) await _viewModel.RenameAsync(node, result.Value.Text, branches);
    }

    private async Task DeleteNodeAsync(BranchNodeViewModel node)
    {
        if (node.Branch is not { Kind: BranchKind.Local } branch || node.IsCurrent) return;
        if (await PickBranchesAsync(node.Branches, L.T("branchActions.where.delete")) is not { } branches) return;
        var where = _viewModel.IsMultiRepository ? L.T("branchActions.inRepositoriesSuffix", string.Join(", ", branches.Select(b => _viewModel.MemberOf(b.Repository)?.Name))) : "";
        var confirmed = await new ConfirmDialog(
            L.T("branchActions.deleteBranch"),
            L.T("branchActions.branchDeletedIfUnmerged", branch.Name, where), danger: true)
            .ShowDialog<bool>(this);
        if (confirmed) await _viewModel.DeleteAsync(node, branches);
    }

    private async Task DeleteRemoteNodeAsync(BranchNodeViewModel node)
    {
        if (node.Branch is not { Kind: BranchKind.Remote } branch) return;
        if (await PickBranchesAsync(node.Branches, L.T("branchActions.where.deleteOnServer")) is not { } branches) return;
        var confirmed = await new ConfirmDialog(L.T("branchActions.deleteBranchServer"),
            L.T("branchActions.branchDeletedRemoteRepository", branch.Name),
            L.T("branchActions.deleteOnServerButton"), danger: true).ShowDialog<bool>(this);
        if (confirmed) await _viewModel.DeleteRemoteBranchAsync(branches);
    }

    /// <summary>Checkout Tag or Revision in selected repositories (at the widget's top level, in every repository containing that tag).</summary>
    internal async Task CheckoutTagOrRevisionAsync(IReadOnlyList<ProjectMember> members)
    {
        if (members.Count == 0) return;
        // Only tags present in all selected repositories can be checked out everywhere at once.
        var tags = members.Select(m => m.State?.Branches.Where(b => b.Kind == BranchKind.Tag).Select(b => b.Name).ToHashSet() ?? [])
            .Aggregate((a, b) => { a.IntersectWith(b); return a; })
            .OrderByDescending(t => t, StringComparer.OrdinalIgnoreCase).ToList();
        var prompt = members.Count == 1
            ? (_viewModel.IsMultiRepository ? L.T("branchActions.tagOrRevisionIn", members[0].Name) : L.T("branchActions.tagOrRevision"))
            : L.T("branchActions.tagAllRepositoriesProject", string.Join(", ", members.Select(m => m.Name)));
        var resolved = new Dictionary<ProjectMember, string>();
        var revision = await new RevisionInputDialog(prompt, tags, async text =>
        {
            resolved.Clear();
            var missing = new List<string>();
            foreach (var member in members)
            {
                if (await _viewModel.ResolveRevisionAsync(text, member.Path) is { } hash) resolved[member] = hash;
                else missing.Add(member.Name);
            }
            return missing.Count == 0 ? null
                : members.Count == 1 ? L.T("branchActions.revisionNotFound", text) : L.T("branchActions.revisionMissingIn", text, string.Join(", ", missing));
        }).ShowDialog<string?>(this);
        if (revision is null || resolved.Count == 0) return;
        await _viewModel.CheckoutRevisionInAsync(resolved.Select(r => (r.Key.Path, r.Value)).ToList(), revision);
    }

    // ---- Banner and prompts ----

    private async void ContinueOperation_Click(object? sender, RoutedEventArgs e) => await GuardAsync(_viewModel.ContinueOperationAsync);

    private async void SkipOperation_Click(object? sender, RoutedEventArgs e) => await GuardAsync(_viewModel.SkipOperationAsync);

    private async void AbortOperation_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        var confirmed = await new ConfirmDialog(L.T("branchActions.abortOperation"),
            L.T("branchActions.abortingReturnsRepositoryState", _viewModel.OperationTitle),
            L.T("common.abortOperation"), L.T("branchActions.doNotAbort"), danger: true).ShowDialog<bool>(this);
        if (confirmed) await _viewModel.AbortOperationAsync();
    });

    private async Task<LocalChangesChoice> PromptLocalChangesAsync(LocalChangesRequest request)
    {
        var details = request.Files.Count > 0 ? string.Join('\n', request.Files) : null;
        var where = request.Repository is null ? "" : L.T("branchActions.inRepositorySuffix", request.Repository);
        var choice = await new ChoiceDialog(L.T("branchActions.localChangesPreventCheckout"),
            L.T("branchActions.checkOutLocalChanges", request.BranchName, where),
            ["Smart Checkout", "Force Checkout"], details).ChooseAsync(this);
        if (choice == 0) return LocalChangesChoice.Smart;
        if (choice != 1) return LocalChangesChoice.Cancel;

        var confirmed = await new ConfirmDialog(L.T("branchActions.discardLocalChanges"),
            L.T("branchActions.allUncommittedChangesPrevent", request.BranchName, where),
            L.T("branchActions.discardCheckOut"), danger: true).ShowDialog<bool>(this);
        return confirmed ? LocalChangesChoice.Force : LocalChangesChoice.Cancel;
    }

    private async Task<bool> PromptUnmergedDeleteAsync(UnmergedDeleteRequest request)
    {
        var details = request.Commits.Count > 0
            ? string.Join('\n', request.Commits.Select(c => $"{c.ShortHash}  {c.Subject}  ({c.Author})"))
            : null;
        var choice = await new ChoiceDialog(L.T("common.branchNotMerged"),
            L.T("branchActions.branchCommitsNotCurrent", request.BranchName),
            [L.T("branchActions.forceDelete")], details, danger: true).ChooseAsync(this);
        return choice == 0;
    }

    private async Task<bool> PromptRollbackAsync(string message)
    {
        var choice = await new ChoiceDialog(L.T("branchActions.notDoneAllRepositories"), message, [L.T("branchActions.rollBack"), L.T("branchActions.leaveAsIs")]).ChooseAsync(this);
        return choice == 0;
    }

    /// <summary>The keyboard opens the menu below the selected row; right-click still opens it at the pointer.</summary>
    private void OpenBranchMenuForSelection(BranchNodeViewModel node)
    {
        if (!node.IsBranch) return;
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
