using Branches.App.Models;
using Branches.App.Services;
using Branches.App.Localization;

namespace Branches.App.ViewModels;

/// <summary>
/// Log commit actions: cherry-pick, revert, reset, checkout revision, tags, patch, and revision tree.
/// In a project with multiple repositories, actions run in the commit's repository (<c>repositoryPath</c>), or the primary repository if omitted.
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>Commits selected in the log, in log order (newest first).</summary>
    public IReadOnlyList<CommitInfo> SelectedCommits => SelectedCommitRows.Select(r => r.Commit).ToList();

    public IReadOnlyList<CommitRowViewModel> SelectedCommitRows =>
        Log.SelectedRows.Count > 0 ? Log.SelectedRows
        : Log.SelectedRow is { } row ? [row]
        : [];

    /// <summary>Repository of the selected commits; null if they belong to different project repositories.</summary>
    public string? SelectedCommitsRepository
    {
        get
        {
            var paths = SelectedCommitRows.Select(r => r.RepositoryPath ?? PrimaryPath).Distinct(PathUtil.Comparer).ToList();
            return paths.Count == 1 ? paths[0] : null;
        }
    }

    private static string Short(string hash) => hash[..Math.Min(8, hash.Length)];

    private List<(ProjectMember, T)> InRepository<T>(string? repositoryPath, T item) =>
        MemberOf(repositoryPath) is { } member ? [(member, item)] : [];

    /// <summary>
    /// Git requires a parent number (<c>-m 1</c>) for merge commits only; neither command accepts a mixture of merge and ordinary commits.
    /// Returns false and shows an error if the selection is incompatible.
    /// </summary>
    private bool TryGetMainline(IReadOnlyList<CommitInfo> commits, out bool mainline)
    {
        var merges = commits.Count(c => c.Parents.Count > 1);
        mainline = merges > 0;
        if (merges == 0 || merges == commits.Count) return true;
        ShowError(L.T("commits.mergeCommitsCannotSelected"),
            L.T("commits.mergeCommitsAppliedRelative"));
        return false;
    }

    /// <summary>Cherry-picks selected commits into the current branch, oldest to newest. Conflicts are handled in the operation banner.</summary>
    public Task CherryPickAsync(IReadOnlyList<CommitInfo> commits, string? repositoryPath = null)
    {
        if (commits.Count == 0 || !TryGetMainline(commits, out var mainline)) return Task.CompletedTask;
        // The log is newest first, but commits must be applied in chronological order.
        var hashes = commits.Reverse().Select(c => c.Hash).ToList();
        return RunOnMembersAsync(commits.Count == 1 ? $"Cherry-pick {Short(hashes[0])}…" : L.T("commits.cherryPickingCommits", commits.Count),
            InRepository(repositoryPath, hashes), async (member, list, ct) => (OperationOutcome?)await _git.CherryPickAsync(member.Path, list, mainline, ct),
            _ => commits.Count == 1 ? L.T("commits.commitApplied", Short(hashes[0])) : L.T("commits.commitsApplied", commits.Count));
    }

    /// <summary>Reverts selected commits, newest to oldest, to avoid unnecessary conflicts between reverts.</summary>
    public Task RevertAsync(IReadOnlyList<CommitInfo> commits, string? repositoryPath = null)
    {
        if (commits.Count == 0 || !TryGetMainline(commits, out var mainline)) return Task.CompletedTask;
        var hashes = commits.Select(c => c.Hash).ToList();
        return RunOnMembersAsync(commits.Count == 1 ? $"Revert {Short(hashes[0])}…" : L.T("commits.revertingCommits", commits.Count),
            InRepository(repositoryPath, hashes), async (member, list, ct) => (OperationOutcome?)await _git.RevertAsync(member.Path, list, mainline, ct),
            _ => commits.Count == 1 ? L.T("commits.commitRevertedNewCommit", Short(hashes[0])) : L.T("commits.commitsReverted", commits.Count));
    }

    public Task CheckoutRevisionAsync(string hash, string? repositoryPath = null) =>
        RunOnMembersAsync(L.T("common.checkingOut", Short(hash)), InRepository(repositoryPath, hash), async (member, revision, ct) =>
            await CheckoutRevisionAllowingLocalChangesAsync(member.Path, revision, member.Name, ct) ? null : ProjectOperationExecutor.Skip(L.T("common.checkoutCancelledLower")),
            results => results.All(r => r.Skipped) ? L.T("common.checkoutCancelled") : L.T("commits.headDetached", Short(hash)));

    /// <summary>Checks out a tag or revision in several repositories (Checkout Tag or Revision in the branch widget).</summary>
    public Task CheckoutRevisionInAsync(IReadOnlyList<(string RepositoryPath, string Hash)> targets, string title)
    {
        var members = targets.Select(t => (Member: MemberOf(t.RepositoryPath), t.Hash)).Where(t => t.Member is not null).Select(t => (t.Member!, t.Hash)).ToList();
        var previous = members.ToDictionary(t => t.Item1, t => t.Item1.CurrentBranch);
        return RunOnMembersAsync(L.T("common.checkingOut", title), members, async (member, hash, ct) =>
                await CheckoutRevisionAllowingLocalChangesAsync(member.Path, hash, member.Name, ct) ? null : ProjectOperationExecutor.Skip(L.T("common.checkoutCancelledLower")),
            results => results.All(r => r.Skipped) ? L.T("common.checkoutCancelled") : L.T("commits.headDetached", title),
            rollback: (member, ct) => previous.TryGetValue(member, out var before) && before is not null
                ? _git.CheckoutAsync(member.Path, new BranchInfo(before, BranchKind.Local), cancellationToken: ct)
                : Task.CompletedTask);
    }

    /// <summary>Commit hash for a user-entered tag, branch, or hash; null if the revision does not exist.</summary>
    public async Task<string?> ResolveRevisionAsync(string revision, string? repositoryPath = null)
    {
        if ((MemberOf(repositoryPath)?.Path ?? PrimaryPath) is not { } path) return null;
        try { return await _git.ResolveRevisionAsync(path, revision); }
        catch (ArgumentException) { return null; }
    }

    public async Task<ResetPreview?> LoadResetPreviewAsync(string hash, string? repositoryPath = null)
    {
        if ((MemberOf(repositoryPath)?.Path ?? PrimaryPath) is not { } path) return null;
        try { return await _git.GetResetPreviewAsync(path, hash); }
        catch (Exception ex)
        {
            HandleException(ex);
            return null;
        }
    }

    public Task ResetAsync(string hash, ResetMode mode, string? repositoryPath = null) =>
        RunOnMembersAsync(L.T("commits.resetting", mode.ToString().ToLowerInvariant(), Short(hash)), InRepository(repositoryPath, hash), async (member, revision, ct) =>
        {
            await _git.ResetAsync(member.Path, revision, mode, ct);
            return null;
        }, _ => L.T("commits.branchReset", Short(hash), mode.ToString().ToLowerInvariant()));

    public async Task<string?> ValidateTagNameAsync(string name, string? repositoryPath = null)
    {
        if ((MemberOf(repositoryPath)?.Path ?? PrimaryPath) is not { } path) return null;
        try { return await _git.ValidateTagNameAsync(path, name); }
        catch (Exception ex) { return ex.Message; }
    }

    public Task CreateTagAsync(string name, string hash, string? message, string? repositoryPath = null) =>
        RunOnMembersAsync(L.T("commits.creatingTag", name), InRepository(repositoryPath, hash), async (member, revision, ct) =>
        {
            await _git.CreateTagAsync(member.Path, name, revision, message, ct);
            return null;
        }, _ => L.T("commits.tagCreated", name, Short(hash)), waitForLog: true);

    /// <summary>Patch text for commits (oldest to newest), or null if creation failed; the error appears in the banner.</summary>
    public async Task<string?> CreatePatchAsync(IReadOnlyList<CommitInfo> commits, string? repositoryPath = null)
    {
        if (commits.Count == 0 || (MemberOf(repositoryPath)?.Path ?? PrimaryPath) is not { } path) return null;
        try { return await _git.CreatePatchAsync(path, commits.Reverse().Select(c => c.Hash).ToList()); }
        catch (Exception ex)
        {
            HandleException(ex);
            return null;
        }
    }

    public async Task<IReadOnlyList<string>?> LoadRevisionFilesAsync(string hash, string? repositoryPath = null)
    {
        if ((MemberOf(repositoryPath)?.Path ?? PrimaryPath) is not { } path) return null;
        try { return await _git.GetRevisionFilesAsync(path, hash); }
        catch (Exception ex)
        {
            HandleException(ex);
            return null;
        }
    }

    /// <summary>Views the file as it appeared at the revision.</summary>
    public FileViewViewModel? CreateRevisionFileView(string hash, string filePath, string? repositoryPath = null)
    {
        if ((MemberOf(repositoryPath)?.Path ?? PrimaryPath) is not { } path) return null;
        return new FileViewViewModel(_git, path, hash, new ChangedFile(ChangeKind.Modified, filePath), false, 0,
            $"{Short(hash)} · {filePath}", (file, line) => OpenFileInIde(path, file.Path, line));
    }
}
