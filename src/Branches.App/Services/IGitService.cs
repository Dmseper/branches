using Branches.App.Models;

namespace Branches.App.Services;

public interface IGitService
{
    Task<ImageDiffContent> GetImageDiffContentAsync(string path, DiffRequest request, CancellationToken cancellationToken = default);
    Task<ImageFileContent> GetImageFileContentAsync(string path, string hash, string filePath, bool fromParent = false,
        int parentIndex = 0, CancellationToken cancellationToken = default);

    Task<bool> IsGitAvailableAsync(CancellationToken cancellationToken = default);
    Task<bool> IsRepositoryAsync(string path, CancellationToken cancellationToken = default);
    /// <summary>The working-tree root for any nested directory, or null if it is not a repository.</summary>
    Task<string?> GetRepositoryRootAsync(string path, CancellationToken cancellationToken = default);
    Task<RepositoryState> GetStateAsync(string path, CancellationToken cancellationToken = default);
    /// <summary>A log page of <paramref name="take"/> commits after skipping <paramref name="skip"/>, in <c>--date-order</c> order.</summary>
    Task<LogPage> GetLogAsync(string path, LogQuery query, int skip, int take, CancellationToken cancellationToken = default);
    /// <summary>Commit metadata and changed files relative to parent <paramref name="parentIndex"/>, or the empty tree for a root commit.</summary>
    Task<CommitDetails> GetCommitDetailsAsync(string path, string hash, int parentIndex = 0, CancellationToken cancellationToken = default);
    /// <summary>Branches, remote branches, and tags containing a commit, using short names and excluding internal origin/HEAD references.</summary>
    Task<IReadOnlyList<string>> GetContainingRefsAsync(string path, string hash, CancellationToken cancellationToken = default);
    /// <summary>A single commit file's unified diff, parsed into hunks.</summary>
    Task<DiffDocument> GetDiffAsync(string path, DiffRequest request, CancellationToken cancellationToken = default);
    /// <summary>
    /// Combined changes from the oldest selected commit's parent to the newest commit (<c>git diff-tree base newest</c>).
    /// If the oldest commit is a root commit, compare against the empty tree. Returns files and the diff's base revision.
    /// </summary>
    Task<(IReadOnlyList<ChangedFile> Files, string BaseRevision)> GetRangeChangesAsync(string path, string oldestHash, bool oldestIsRoot, string newestHash, CancellationToken cancellationToken = default);
    /// <summary>A file at a commit revision (<c>git show hash:path</c>); <paramref name="fromParent"/> selects its pre-commit version, for example for a deleted file.</summary>
    Task<FileContent> GetFileContentAsync(string path, string hash, string filePath, bool fromParent = false, int parentIndex = 0, CancellationToken cancellationToken = default);
    /// <summary>Returns an error message, or null if the name is valid.</summary>
    Task<string?> ValidateBranchNameAsync(string path, string name, CancellationToken cancellationToken = default);
    Task CreateBranchAsync(string path, string name, string startPoint, bool checkout, CancellationToken cancellationToken = default);
    Task CheckoutAsync(string path, BranchInfo branch, string? localName = null, CancellationToken cancellationToken = default);
    Task RenameBranchAsync(string path, string oldName, string newName, CancellationToken cancellationToken = default);
    Task DeleteBranchAsync(string path, string name, CancellationToken cancellationToken = default);
    Task FetchAsync(string path, CancellationToken cancellationToken = default);

    // ---- M5: branch operations ----

    Task<IReadOnlyList<string>> GetRemotesAsync(string path, CancellationToken cancellationToken = default);
    /// <summary>
    /// Runs <c>git pull</c> for the current branch, or <paramref name="remote"/>/<paramref name="branch"/> if supplied. Returns conflicts as an outcome rather than an error.
    /// With <paramref name="autoStash"/>, git temporarily stashes local changes.
    /// </summary>
    Task<OperationOutcome> PullAsync(string path, PullMode mode, bool autoStash, string? remote = null, string? branch = null, CancellationToken cancellationToken = default);
    /// <summary>Fast-forwards an inactive local branch to its configured upstream without changing HEAD or the worktree.</summary>
    Task FastForwardBranchAsync(string path, string name, CancellationToken cancellationToken = default);
    Task PushAsync(string path, PushRequest request, CancellationToken cancellationToken = default);
    Task<PushPreview> GetPushPreviewAsync(string path, BranchInfo branch, CancellationToken cancellationToken = default);
    /// <summary>Merges <paramref name="reference"/> (<c>HEAD</c> or a full <c>refs/…</c> name) into the current branch.</summary>
    Task<OperationOutcome> MergeAsync(string path, string reference, MergeMode mode, CancellationToken cancellationToken = default);
    /// <summary>Rebases the current branch onto <paramref name="onto"/> (<c>HEAD</c> or a full <c>refs/…</c> name).</summary>
    Task<OperationOutcome> RebaseAsync(string path, string onto, CancellationToken cancellationToken = default);
    Task<OperationOutcome> ContinueOperationAsync(string path, RepositoryOperation operation, CancellationToken cancellationToken = default);
    /// <summary>Skips the current commit in rebase, cherry-pick, or revert; merge does not support skipping.</summary>
    Task<OperationOutcome> SkipOperationAsync(string path, RepositoryOperation operation, CancellationToken cancellationToken = default);
    Task AbortOperationAsync(string path, RepositoryOperation operation, CancellationToken cancellationToken = default);
    /// <summary>Files with unresolved conflicts (<c>diff --diff-filter=U</c>).</summary>
    Task<IReadOnlyList<string>> GetConflictedFilesAsync(string path, CancellationToken cancellationToken = default);
    /// <summary>Marks a conflicted file resolved (<c>git add</c>).</summary>
    Task StageFileAsync(string path, string filePath, CancellationToken cancellationToken = default);
    /// <summary>Stashes local changes, including untracked files. Returns false if there was nothing to stash.</summary>
    Task<bool> StashPushAsync(string path, string message, CancellationToken cancellationToken = default);
    /// <summary>Restores stashed changes; retains the stash if conflicts occur.</summary>
    Task<OperationOutcome> StashPopAsync(string path, CancellationToken cancellationToken = default);
    /// <summary>Switches branches while discarding local changes (<c>switch --discard-changes</c>).</summary>
    Task ForceCheckoutAsync(string path, BranchInfo branch, string? localName = null, CancellationToken cancellationToken = default);
    Task ForceDeleteBranchAsync(string path, string name, CancellationToken cancellationToken = default);
    /// <summary>Commits in a branch but absent from the current branch, which force-deleting the branch would lose.</summary>
    Task<IReadOnlyList<CommitSummary>> GetUnmergedCommitsAsync(string path, string name, CancellationToken cancellationToken = default);
    /// <summary>Deletes a remote branch; <paramref name="remoteBranch"/> is a short name such as <c>origin/feature/x</c>.</summary>
    Task DeleteRemoteBranchAsync(string path, string remoteBranch, CancellationToken cancellationToken = default);
    Task<CompareResult> CompareAsync(string path, string leftRef, string rightRef, CancellationToken cancellationToken = default);
    /// <summary>Working-tree files changed relative to <paramref name="reference"/>, and that revision's hash.</summary>
    Task<(IReadOnlyList<ChangedFile> Files, string Hash)> GetWorkingTreeChangesAsync(string path, string reference, CancellationToken cancellationToken = default);

    // ---- M6: commit actions ----

    /// <summary>Checks out a commit with detached HEAD; <paramref name="force"/> discards local changes that block checkout.</summary>
    Task CheckoutRevisionAsync(string path, string hash, bool force, CancellationToken cancellationToken = default);
    /// <summary>Cherry-picks commits in the supplied order, oldest first. Merges require <paramref name="mainlineParent"/> (<c>-m 1</c>).</summary>
    Task<OperationOutcome> CherryPickAsync(string path, IReadOnlyList<string> hashes, bool mainlineParent, CancellationToken cancellationToken = default);
    /// <summary>Reverts commits in the supplied order, newest first.</summary>
    Task<OperationOutcome> RevertAsync(string path, IReadOnlyList<string> hashes, bool mainlineParent, CancellationToken cancellationToken = default);
    Task ResetAsync(string path, string hash, ResetMode mode, CancellationToken cancellationToken = default);
    Task<ResetPreview> GetResetPreviewAsync(string path, string hash, CancellationToken cancellationToken = default);
    /// <summary>Returns an error message, or null if the tag name is valid.</summary>
    Task<string?> ValidateTagNameAsync(string path, string name, CancellationToken cancellationToken = default);
    /// <summary>Creates a tag at a commit; a nonempty <paramref name="message"/> creates an annotated tag.</summary>
    Task CreateTagAsync(string path, string name, string hash, string? message, CancellationToken cancellationToken = default);
    /// <summary>An mbox patch (<c>git format-patch</c>) for ordered commits, suitable for <c>git am</c>.</summary>
    Task<string> CreatePatchAsync(string path, IReadOnlyList<string> hashes, CancellationToken cancellationToken = default);
    /// <summary>Paths of all files in the tree at a revision.</summary>
    Task<IReadOnlyList<string>> GetRevisionFilesAsync(string path, string hash, CancellationToken cancellationToken = default);

    // ---- M9: projects with multiple repositories ----

    /// <summary>Recently checked-out branches from HEAD's reflog, newest first, without duplicates.</summary>
    Task<IReadOnlyList<string>> GetRecentBranchesAsync(string path, int count = 10, CancellationToken cancellationToken = default);
    /// <summary>The commit hash for a user-entered tag, branch, or hash; null if the revision does not exist.</summary>
    Task<string?> ResolveRevisionAsync(string path, string revision, CancellationToken cancellationToken = default);

    /// <summary>Whether history can be rewritten from a commit: current-branch membership, subsequent merges, and push status.</summary>
    Task<HistoryContext> GetHistoryContextAsync(string path, string hash, CancellationToken cancellationToken = default);
    /// <summary>Commits from <paramref name="hash"/> to HEAD, oldest first.</summary>
    Task<IReadOnlyList<HistoryCommit>> GetHistorySinceAsync(string path, string hash, CancellationToken cancellationToken = default);
    Task UndoLastCommitAsync(string path, CancellationToken cancellationToken = default);
    Task RewordHeadAsync(string path, string message, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetTrackedChangesAsync(string path, CancellationToken cancellationToken = default);
    Task<string> CommitTrackedChangesAsync(string path, string message, CancellationToken cancellationToken = default);
    Task<OperationOutcome> RewriteHistoryAsync(string path, string oldest, IReadOnlyList<RewriteStep> steps, CancellationToken cancellationToken = default);
    Task PushUpToAsync(string path, string hash, CancellationToken cancellationToken = default);
    Task<string?> GetBrowseRemoteUrlAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>Local changes from git status: modified, new, and conflicted files.</summary>
    Task<IReadOnlyList<WorkingChange>> GetWorkingChangesAsync(string path, CancellationToken cancellationToken = default);
    /// <summary>The raw working-tree file diff against HEAD, used to extract hunks for partial commits.</summary>
    Task<string> GetWorkingFileDiffAsync(string path, string file, CancellationToken cancellationToken = default);
    Task<DiffDocument> GetUntrackedFileDiffAsync(string path, string file, CancellationToken cancellationToken = default);
    Task CommitAsync(string path, CommitSelection selection, string message, bool amend, CancellationToken cancellationToken = default);
    Task RollbackAsync(string path, IReadOnlyList<WorkingChange> changes, CancellationToken cancellationToken = default);
    Task DeleteUntrackedFilesAsync(string path, IReadOnlyList<string> files, CancellationToken cancellationToken = default);
    Task AddToVcsAsync(string path, IReadOnlyList<string> files, CancellationToken cancellationToken = default);
    Task IgnoreAsync(string path, IReadOnlyList<string> files, CancellationToken cancellationToken = default);
    Task<string?> GetHeadMessageAsync(string path, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StashEntry>> GetStashesAsync(string path, CancellationToken cancellationToken = default);
    Task<bool> StashAsync(string path, StashRequest request, CancellationToken cancellationToken = default);
    Task<OperationOutcome> ApplyStashAsync(string path, int index, bool pop, bool restoreIndex, CancellationToken cancellationToken = default);
    Task DropStashAsync(string path, int index, CancellationToken cancellationToken = default);
    Task ClearStashesAsync(string path, CancellationToken cancellationToken = default);
    Task StashToBranchAsync(string path, int index, string branch, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ShelfEntry>> GetShelvesAsync(string path, CancellationToken cancellationToken = default);
    Task<ShelfEntry> ShelveAsync(string path, string name, IReadOnlyList<WorkingChange> changes, CancellationToken cancellationToken = default);
    Task<OperationOutcome> UnshelveAsync(string path, string id, bool remove, CancellationToken cancellationToken = default);
    Task DeleteShelfAsync(string path, string id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<(ChangedFile File, DiffDocument Diff)>> GetShelfChangesAsync(string path, string id, CancellationToken cancellationToken = default);

    /// <summary>Conflicted file versions and git merge-file --diff3 output for three-way merging.</summary>
    Task<MergeConflictData> GetMergeConflictAsync(string path, string file, CancellationToken cancellationToken = default);
    Task SaveMergeResultAsync(string path, string file, string text, bool withBom, CancellationToken cancellationToken = default);
    Task ResolveWithSideAsync(string path, string file, bool ours, CancellationToken cancellationToken = default);
}
