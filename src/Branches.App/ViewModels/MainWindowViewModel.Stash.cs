using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.ViewModels;

/// <summary>Stash/Shelf window actions and the Commit window's Stash…/Shelve… actions.</summary>
public partial class MainWindowViewModel
{
    /// <summary>
    /// Stash selected files by repository, or, without a selection, all changes in each project repository containing changes.
    /// </summary>
    public async Task StashChangesAsync(StashRequest request, IReadOnlyList<ChangeNodeViewModel>? files = null)
    {
        // A path-limited stash of the destination leaves the staged deletion behind.
        if (files?.FirstOrDefault(file => file.Change is { Index: 'R' } or { WorkTree: 'R' })?.Change is { } rename)
        {
            ShowError(L.T("stash.selectedRename"), rename.Path);
            return;
        }
        var targets = files is { Count: > 0 }
            ? files.Where(f => f.Change is not null).GroupBy(f => f.RepositoryPath)
                .Select(g => (Member: MemberOf(g.Key), Request: request with { Paths = g.Select(f => f.Change!.Path).ToList() }))
                .Where(t => t.Member is not null).Select(t => (t.Member!, t.Request)).ToList()
            : LoadedMembers.Select(m => (m, request)).ToList();
        await RunOnMembersAsync(L.T("stash.stashing"), targets, async (member, item, ct) =>
            await _git.StashAsync(member.Path, item, ct) ? null : ProjectOperationExecutor.Skip(L.T("stash.nothingToStash")),
            results => results.All(r => r.Skipped) ? L.T("stash.nothingToStash") : L.T("stash.stashed"));
        await RefreshPanelsAfterStashAsync();
    }

    /// <summary>Apply (retain the stash) or Pop (remove it if applied without conflicts).</summary>
    public async Task ApplyStashAsync(StashItemViewModel item, bool pop, bool restoreIndex)
    {
        if (item.Stash is not { } stash) return;
        await RunOnMembersAsync(pop ? L.T("stash.popping", stash.Ref) : L.T("stash.applying", stash.Ref), [(item.Member, stash.Hash)],
            async (member, hash, ct) => (OperationOutcome?)await _git.ApplyStashAsync(member.Path, hash, pop, restoreIndex, ct),
            _ => pop ? L.T("stash.popped", stash.Title) : L.T("stash.applied", stash.Title));
        await RefreshPanelsAfterStashAsync();
    }

    public async Task DropStashAsync(StashItemViewModel item)
    {
        if (item.Stash is not { } stash) return;
        await RunOnMembersAsync(L.T("stash.dropping", stash.Ref), [(item.Member, stash.Hash)], async (member, hash, ct) =>
        {
            await _git.DropStashAsync(member.Path, hash, ct);
            return null;
        }, _ => L.T("stash.dropped", stash.Title));
        await StashPanel.RefreshAsync();
    }

    public async Task StashToBranchAsync(StashItemViewModel item, string branch)
    {
        if (item.Stash is not { } stash) return;
        await RunOnMembersAsync(L.T("stash.toBranch", branch), [(item.Member, stash.Hash)], async (member, hash, ct) =>
        {
            await _git.StashToBranchAsync(member.Path, hash, branch, ct);
            return null;
        }, _ => L.T("main.branchCreated", branch));
        await RefreshPanelsAfterStashAsync();
    }

    /// <summary>Shelve selected files: move changes to the shelf and revert them in the working copy.</summary>
    public async Task ShelveAsync(string name, IReadOnlyList<ChangeNodeViewModel> files)
    {
        var targets = GroupFileChanges(files);
        await RunOnMembersAsync(L.T("stash.shelving"), targets, async (member, changes, ct) =>
        {
            await _git.ShelveAsync(member.Path, name, changes, ct);
            return null;
        }, _ => L.T("stash.shelved", name));
        await RefreshPanelsAfterStashAsync();
    }

    public async Task UnshelveAsync(StashItemViewModel item, bool remove)
    {
        if (item.Shelf is not { } shelf) return;
        await RunOnMembersAsync(L.T("stash.unshelving", shelf.Name), [(item.Member, shelf.Id)],
            async (member, id, ct) => (OperationOutcome?)await _git.UnshelveAsync(member.Path, id, remove, ct),
            _ => L.T("stash.unshelved", shelf.Name));
        await RefreshPanelsAfterStashAsync();
    }

    public async Task DeleteShelfAsync(StashItemViewModel item)
    {
        if (item.Shelf is not { } shelf) return;
        await RunOnMembersAsync(L.T("stash.deletingShelf", shelf.Name), [(item.Member, shelf.Id)], async (member, id, ct) =>
        {
            await _git.DeleteShelfAsync(member.Path, id, ct);
            return null;
        }, _ => L.T("stash.shelfDeleted", shelf.Name));
        await StashPanel.RefreshAsync();
    }

    private async Task RefreshPanelsAfterStashAsync()
    {
        await StashPanel.RefreshAsync();
        await CommitPanel.RefreshAsync();
    }
}
