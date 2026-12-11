using Branches.App.Git;

namespace Branches.App.Services;

public sealed partial class GitService
{
    internal sealed record RecursiveCheckoutParentRecovery(string Index, string OriginalIndex, string PreparedIndex,
        string SourceReference, string SourceCommit, string DestinationReference, string DestinationCommit,
        string? CommonDirectory = null, WorkingTreeFile.FileIdentity? IndexLockIdentity = null, bool HardReset = false,
        string? OriginalOrigHead = null);

    private sealed class RecursiveChildPublication(PreparedRecursiveCheckoutLeaf leaf)
    {
        public PreparedRecursiveCheckoutLeaf Leaf { get; } = leaf;
        public bool IndexPublished { get; set; }
        public bool RefCommitted { get; set; }
    }

    /// <summary>Publishes metadata while the enclosing worktree publications still retain their originals.</summary>
    internal async Task PublishRecursiveCheckoutStateAsync(string root, IReadOnlyList<PreparedRecursiveCheckoutLeaf> children,
        Func<Task> publishRoot, string failure, RecursiveCheckoutParentRecovery? parentRecovery = null)
        => await PublishRecursiveCheckoutStateCoreAsync(root, children, publishRoot, failure, parentRecovery, null);

    private async Task PublishRecursiveCheckoutStateCoreAsync(string root, IReadOnlyList<PreparedRecursiveCheckoutLeaf> children,
        Func<Task> publishRoot, string failure, RecursiveCheckoutParentRecovery? parentRecovery, RecursiveCheckoutStateJournal? existingJournal)
    {
        if (children.Count == 0)
        {
            await publishRoot();
            return;
        }

        using var createdJournal = existingJournal is null ? await BeginRecursiveCheckoutStateJournalAsync(root, parentRecovery, children) : null;
        var journal = existingJournal ?? createdJournal!;
        var states = children.Select(leaf => new RecursiveChildPublication(leaf)).ToArray();
        try
        {
            foreach (var state in states)
            {
                var child = state.Leaf;
                var after = child.Removal is null ? (child.Destination, "HEAD") : child.Head;
                await PublishRecursiveChildStateAsync(child, child.Head, after,
                    child.OriginalIndex, child.PreparedIndex, child.IndexLock, () =>
                    {
                        child.MarkIndexPublished();
                        state.IndexPublished = true;
                    }, verifyHeadOnly: child.Removal is not null, failure);
                state.RefCommitted = child.Removal is null;
            }
            foreach (var child in children) child.Removal?.TakeEmptyDirectories();
            await publishRoot();
        }
        catch (SwitchPublicationUncertainException error)
        {
            // The parent may already have committed. Leave every reachable recovery copy in place.
            throw RetainRecovery(error);
        }
        catch (Exception error)
        {
            var restoreErrors = new List<Exception>();
            foreach (var state in states.Reverse())
            {
                try { state.Leaf.Removal?.RestoreDirectories(); }
                catch (Exception restore) { restoreErrors.Add(restore); }
                try { await RestoreRecursiveChildStateAsync(state, failure); }
                catch (Exception restore) { restoreErrors.Add(restore); }
            }
            if (restoreErrors.Count != 0) throw RetainRecovery(new AggregateException([error, .. restoreErrors]));
            throw;
        }

        SwitchPublicationUncertainException RetainRecovery(Exception error)
        {
            foreach (var child in children) child.RetainRecovery();
            journal.Retain();
            return new SwitchPublicationUncertainException(journal.Path, error);
        }
    }

    private async Task<RecursiveCheckoutStateJournal> BeginRecursiveCheckoutStateJournalAsync(string root,
        RecursiveCheckoutParentRecovery? parentRecovery, IReadOnlyList<PreparedRecursiveCheckoutLeaf> children)
    {
        var git = await GitDirAsync(root, CancellationToken.None);
        var hashes = children.Any(child => child.Removal is not null || child.Reconnect) ? null :
            await TryCaptureRecursiveCheckoutIndexHashesAsync(root, git.Windows, parentRecovery, children);
        return new(root, git.Windows, parentRecovery, children, hashes);
    }

    private async Task RestoreRecursiveChildStateAsync(RecursiveChildPublication state, string failure)
    {
        var child = state.Leaf;
        var token = CancellationToken.None;
        var current = await ReadCommitTargetAsync(child.CommandDirectory, token);
        if (!state.IndexPublished)
        {
            if (current != child.Head || !await IndexMatchesAsync(child.Index, child.OriginalIndex, token))
                throw CheckoutWorktreeChanged();
            return;
        }

        // A command can fail after publishing the index but before committing HEAD, or lose the
        // acknowledgement after commit. Check both possible states before restoring anything.
        var indexOnly = current == child.Head && (!state.RefCommitted || current == (child.Destination, "HEAD"));
        if (!indexOnly && current != (child.Destination, "HEAD")) throw CheckoutWorktreeChanged();
        var indexLock = File.Open(child.Index + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var consumed = false;
        try
        {
            await PublishRecursiveChildStateAsync(child, current, child.Head, child.PreparedIndex, child.OriginalIndex,
                indexLock, () => consumed = true, verifyHeadOnly: indexOnly, failure, restoreRemoval: true);
        }
        finally
        {
            indexLock.Dispose();
            if (!consumed) File.Delete(indexLock.Name);
        }
    }

    private async Task PublishRecursiveChildStateAsync(PreparedRecursiveCheckoutLeaf child,
        (string? Commit, string Reference) before, (string? Commit, string Reference) after,
        string expectedIndex, string replacementIndex, FileStream indexLock, Action indexPublished,
        bool verifyHeadOnly, string failure, bool restoreRemoval = false)
    {
        var token = CancellationToken.None;
        var branch = child.Head.Reference;
        var commandDirectory = child.CommandDirectory;
        if ((child.Removal is not null || child.Reconnect) &&
            !PathUtil.SameLocation(child.GitDirectory, (await GitDirAsync(commandDirectory, token)).Windows))
            throw CheckoutWorktreeChanged();
        // Git rejects a transaction that mentions both a symbolic HEAD and its current referent.
        // Lock that branch separately for files. Reftable locks the entire stack during prepare.
        var lockBranchSeparately = before.Reference != "HEAD";
        await using var branchLock = lockBranchSeparately && !child.Reftable
            ? LockChildBranch(child.GitDirectory, before.Reference) : null;
        var generations = child.Reftable ? await ReadReftableGenerationsAsync(child.GitDirectory, child.GitDirectory) : [];
        if (before.Commit is null || after.Commit is null || await ReadCommitTargetAsync(commandDirectory, token) != before ||
            !await IndexMatchesAsync(child.Index, expectedIndex, token)) throw CheckoutWorktreeChanged();

        var immediate = await RunAsync(commandDirectory, ["symbolic-ref", "--quiet", "--no-recurse", "HEAD"], _timeout, token);
        if (before.Reference == "HEAD" ? !IsQuietMissing(immediate) :
            !immediate.Success || GitRecords.RemoveFinalLineFeed(immediate.StandardOutput) != before.Reference)
            throw CheckoutWorktreeChanged();

        if (branch != "HEAD")
        {
            var symref = await RunAsync(commandDirectory, ["symbolic-ref", "--quiet", "--no-recurse", branch], _timeout, token);
            if (!IsQuietMissing(symref)) throw CheckoutWorktreeChanged();
        }
        var updates = verifyHeadOnly
            ? before.Reference == "HEAD" ? $"verify HEAD {before.Commit}\n" : $"symref-verify HEAD {before.Reference}\n"
            : after.Reference == "HEAD" ? $"update HEAD {after.Commit} {before.Commit}\n" :
                $"symref-update HEAD {after.Reference} oid {before.Commit}\n";
        if (branch != "HEAD" && !lockBranchSeparately) updates += $"verify {branch} {child.Head.Commit}\n";

        var result = await _runnerFor(commandDirectory).RunPreparedReferenceTransactionAsync(commandDirectory, updates, async checkToken =>
        {
            // Git already holds the ref locks. WSL cannot run another Git command here.
            if (!await GitFilesMatchAsync(generations, checkToken)) return false;
            if (!child.Reftable)
            {
                var headPath = Path.Combine(child.GitDirectory, "HEAD");
                if (new FileInfo(headPath).LinkTarget is not null) return false;
                var headText = await File.ReadAllTextAsync(headPath, checkToken);
                var expectedHead = before.Reference == "HEAD" ? before.Commit : "ref: " + before.Reference;
                if (GitRecords.RemoveFinalLineFeed(headText) != expectedHead) return false;
                if (branch != "HEAD" && await ReadGitFileAsync(Path.Combine(child.GitDirectory, branch), checkToken) is { } loose &&
                    loose.AsSpan().StartsWith("ref:"u8)) return false;
            }
            if (HasResetState(child.GitDirectory) || !await child.MetadataMatchesAsync(checkToken) ||
                !await IndexMatchesAsync(child.Index, expectedIndex, checkToken)) return false;
            await PublishIndexAsync(replacementIndex, child.Index, indexLock);
            indexPublished();
            if (child.Removal is { } removal) await removal.PublishConfigAsync(restoreRemoval);
            return true;
        }, LongTimeout, token);

        if (result is { Success: true, StandardOutput: "commit: ok" }) return;
        Check(result, failure);
        throw CheckoutWorktreeChanged();
    }

    private static GitFileLock LockChildBranch(string gitDirectory, string branch)
    {
        var path = Path.Combine(gitDirectory, branch);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new GitFileLock(path);
    }

    private static async Task<bool> IndexMatchesAsync(string index, string expected, CancellationToken token) =>
        await GitFileMatchesAsync(index, await File.ReadAllBytesAsync(expected, token), token);
}
