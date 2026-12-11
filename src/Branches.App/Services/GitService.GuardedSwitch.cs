using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

public sealed partial class GitService
{
    private sealed class SwitchPublicationUncertainException(string recoveryPath, Exception cause)
        : IOException(L.T("stash.shelfRecovery", recoveryPath), cause)
    {
        public string RecoveryPaths { get; } = recoveryPath;
    }

    private sealed record SwitchBranchCreation(string StartPoint, bool Track = false);

    // Prepare the Git merge in a scratch worktree and publish HEAD without running
    // another checkout against live files.
    private async Task<bool> TrySwitchAsync(string root, string destination, string? targetRef, bool force, string failure,
        CancellationToken token, SwitchBranchCreation? creation = null)
    {
        var runner = _runnerFor(root);
        // Abort before preparing, so checking command support can never change HEAD.
        var protocol = await runner.RunWithInputAsync(root, ["update-ref", "--no-deref", "--stdin"],
            "start\nsymref-update HEAD refs/heads/branches-capability-probe\nabort\n", _timeout, token);
        if (!protocol.Success && !protocol.TimedOut && protocol.StandardError.Contains("unknown command: symref-update", StringComparison.Ordinal))
            return false;
        Check(protocol, failure);

        var source = await ReadCommitTargetAsync(root, token);
        if (source.Commit is not { } sourceCommit) return false;
        var sameBranch = source.Reference == targetRef;
        if (sameBranch && (!force || creation is not null)) return false;
        if (source.Reference != "HEAD")
        {
            var immediate = await RequireAsync(root, ["symbolic-ref", "--quiet", "--no-recurse", "HEAD"], failure, token);
            if (immediate.StandardOutput.Trim() != source.Reference) return false;
        }
        if (targetRef is not null && creation is null)
        {
            var symbolicTarget = await RunAsync(root, ["symbolic-ref", "--quiet", targetRef], _timeout, token);
            if (symbolicTarget.Success) return false;
            if (symbolicTarget.TimedOut) Check(symbolicTarget, failure);
        }
        var start = creation is null ? null : await ReadGuardedCreationStartAsync(root, creation.StartPoint, token);
        if (creation is not null && start is null) return false;
        var targetRevision = start ?? targetRef ?? destination;
        var targetResult = await RunAsync(root, ["rev-parse", "--verify", "--quiet", "--end-of-options", targetRevision + "^{commit}"],
            _timeout, token);
        if (IsQuietMissing(targetResult)) return false;
        Check(targetResult, failure);
        var targetCommit = targetResult.StandardOutput.Trim();
        RequireHash(targetCommit);
        var sameHead = sameBranch || targetRef is null && source.Reference == "HEAD" && sourceCommit == targetCommit;
        if (sameHead && !force) return false;
        var changes = await ReadCheckoutTreeChangesAsync(root, targetCommit, sourceCommit, token);

        var gitDir = await GitDirAsync(root, token);
        if (HasSwitchOperationFiles(gitDir.Windows)) return false;
        var indexHook = await HasSwitchIndexHookAsync(root, failure, token);

        var common = await RequireAsync(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], failure, token);
        var commonDirectory = ToWindowsPath(root, GitRecords.RemoveFinalLineFeed(common.StandardOutput));
        var sparse = await ReadSparseCheckoutStateAsync(root, failure, token);
        var storage = await RequireAsync(root, ["rev-parse", "--show-ref-format"], failure, token);
        var reftable = storage.StandardOutput.Trim() switch
        {
            "files" => false,
            "reftable" => true,
            _ => throw new InvalidOperationException(failure)
        };
        if (reftable && await HasSwitchOperationRefsAsync(root, failure, token)) return false;
        if (targetRef is not null && !sameBranch)
            await RequireUnusedCheckoutBranchAsync(root, commonDirectory, targetRef, failure, token);
        var folder = "branches-switch-" + Guid.NewGuid().ToString("N");
        var scratch = Path.Combine(gitDir.Windows, folder);
        var nativeScratch = gitDir.Native.TrimEnd('/') + "/" + folder;
        var index = Path.Combine(gitDir.Windows, "index");
        var copiedIndex = Path.Combine(scratch, "index");
        var originalIndex = Path.Combine(scratch, "original-index");
        var nativeIndex = nativeScratch + "/index";
        var indexInstalled = false;
        var keepScratch = false;
        var headCommitted = false;
        Exception? commitError = null;
        FileStream? indexLock = null;

        try
        {
            indexLock = File.Open(index + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None);
            Directory.CreateDirectory(scratch);
            CopyIndexForPublication(index, originalIndex, copiedIndex);

            // These index reads precede the worktree snapshots. Avoid executing an external fsmonitor hook here.
            var unmerged = await ReadShelfPathOutputAsync(root,
                ["-c", "core.fsmonitor=false", "ls-files", "--unmerged", "-z"], failure, token, nativeIndex);
            if (!force && unmerged.Length != 0)
                throw new GitOperationException(failure, new GitResult(false, "", "You need to resolve your current index first.", 1));

            var entries = await ReadCheckoutIndexAsync(root, nativeIndex, failure, token);
            var tree = force || sparse is not null ? await ReadSwitchTreeAsync(root, targetCommit, failure, token) : null;
            var hasGitlinks = entries.Values.Any(entry => entry.Entry.Mode == "160000") ||
                changes.Any(change => change.Before.Mode == "160000" || change.After.Mode == "160000") ||
                tree?.Values.Any(entry => entry.Mode == "160000") == true;
            var recurse = hasGitlinks && await RecursesIntoSubmodulesAsync(root, failure, token);
            using var recursive = recurse ? await PrepareRecursiveCheckoutAsync(root, sourceCommit, targetCommit, entries, force, failure, token) : null;
            if (recurse && recursive is null) return false;
            List<Func<Task>>? deferredCleanup = recursive?.Leaves.Count > 0 ? [] : null;

            // Stash conflicts can leave AUTO_MERGE without an active merge. Git clears it on switch.
            var autoMerge = force ? await ReadSwitchAutoMergeAsync(root, failure, token) : null;
            if (autoMerge is not null &&
                (!IsQuietMissing(await RunAsync(root, ["symbolic-ref", "--quiet", "--no-recurse", "AUTO_MERGE"], _timeout, token)) ||
                 await HasSwitchHookAsync(root, "reference-transaction", failure, token))) return false;

            IOException? cleanupError = null;
            try
            {
                if (recursive is not null) await recursive.VerifyAsync(token);
                await PrepareWorktreeAsync();
                if (deferredCleanup is not null) await FinishCheckoutCleanupAsync(deferredCleanup);
            }
            catch (SwitchPublicationUncertainException uncertain) when (deferredCleanup is not null)
            {
                keepScratch = true;
                throw new IOException(uncertain.Message, uncertain);
            }
            catch (IOException cleanup) when (headCommitted) { cleanupError = cleanup; }
            if (commitError is { } error) throw error;
            try
            {
                await RequireAsync(root, ["hook", "run", "--ignore-missing", "post-checkout", "--", sourceCommit, targetCommit, "1"],
                    failure, CancellationToken.None, LongTimeout);
            }
            catch (GitOperationException hookError) when (cleanupError is not null)
            {
                throw new IOException(cleanupError.Message + Environment.NewLine + hookError.Message, new AggregateException(cleanupError, hookError));
            }
            if (cleanupError is not null) throw cleanupError;
            return true;

            async Task PrepareWorktreeAsync()
            {
                var replacedSubmodules = FindReplacedSubmodules(root, !force && hasGitlinks, changes, entries);
                if (sparse is not null)
                {
                    var paths = tree!.Where(entry => entry.Value.Mode != "160000" || NeedsGitlinkPublication(root, entry.Key)).Select(entry => entry.Key)
                        .Concat(entries.Where(entry => entry.Value.Entry.Mode != "160000" || NeedsGitlinkPublication(root, entry.Key)).Select(entry => entry.Key));
                    await PrepareSparseSwitchAsync(root, scratch, nativeScratch, nativeIndex, source, targetCommit,
                        paths, force, failure, PublishStateAsync, token, replacedSubmodules, privateBackups: indexHook,
                        deferredCleanup: deferredCleanup);
                    return;
                }

                var missing = new CommitIndexEntry("000000", "");
                var input = force
                    ? tree!.Keys.Union(entries.Keys, StringComparer.Ordinal).Select(path => new CommitIndexChange(path,
                        tree.GetValueOrDefault(path, missing), StagedEntry(path))).ToArray()
                    : changes.Select(change => change with { After = StagedEntry(change.Path) }).ToArray();
                token.ThrowIfCancellationRequested();
                await CleanCheckoutWorktreeAsync(root, scratch, nativeScratch, nativeIndex, sourceCommit, source, input,
                    failure, new Dictionary<string, CheckoutPathState>(), PublishStateAsync, targetCommit, token, force, replacedSubmodules,
                    privateBackups: indexHook, deferredCleanup: deferredCleanup, recursive: recursive);

                CommitIndexEntry StagedEntry(string path) => entries.TryGetValue(path, out var entry) ? entry.Entry : missing;
            }

            Task PublishStateAsync() => deferredCleanup is null ? PublishAsync() :
                PublishRecursiveWorktreesAsync(root, recursive!, PublishAsync, failure, deferredCleanup,
                    new(index, originalIndex, copiedIndex, source.Reference, sourceCommit, targetRef ?? "HEAD", targetCommit,
                        creation is null && !indexHook && autoMerge is null && sparse is null ? commonDirectory : null,
                        WorkingTreeFile.CaptureIdentity(indexLock)));

            async Task PublishAsync()
            {
                await VerifySwitchSetupAsync(checkIndexHook: true);
                if (!indexHook)
                {
                    await PublishRefsAsync();
                    return;
                }

                if (await ReadCommitTargetAsync(root, CancellationToken.None) != source ||
                    targetRef is not null && creation is null &&
                        await ReadCommitHeadAsync(root, CancellationToken.None, targetRef) != targetCommit)
                    throw CheckoutWorktreeChanged();
                if (creation is not null) await VerifyCreationStartAsync();
                await PublishIndexAsync(copiedIndex, index, indexLock);
                indexInstalled = true;
                try
                {
                    await RunIndexHookThenPublishRefsAsync(root, index, originalIndex, copiedIndex, scratch, source, failure, async () =>
                    {
                        await VerifySwitchSetupAsync(checkIndexHook: false);
                        await PublishRefsAsync();
                    });
                }
                catch (SwitchPublicationUncertainException)
                {
                    keepScratch = true;
                    throw;
                }
            }

            async Task VerifySwitchSetupAsync(bool checkIndexHook)
            {
                if (targetRef is not null && !sameBranch)
                    await RequireUnusedCheckoutBranchAsync(root, commonDirectory, targetRef, failure, CancellationToken.None);
                if (!await SparseCheckoutStateMatchesAsync(root, sparse, failure, CancellationToken.None) ||
                    checkIndexHook && await HasSwitchIndexHookAsync(root, failure, CancellationToken.None) != indexHook ||
                    HasSwitchOperationFiles(gitDir.Windows) ||
                    hasGitlinks && await RecursesIntoSubmodulesAsync(root, failure, CancellationToken.None) != recurse ||
                    autoMerge is not null && await HasSwitchHookAsync(root, "reference-transaction", failure, CancellationToken.None))
                    throw CheckoutWorktreeChanged();
            }

            async Task PublishRefsAsync()
            {
                await using var sourceLock = !reftable && !sameBranch && source.Reference != "HEAD"
                    ? LockReference(source.Reference) : null;
                await using var startLock = !reftable && start is not null && start.StartsWith("refs/", StringComparison.Ordinal) &&
                    !CheckoutPathComparer(root).Equals(start, source.Reference) ? LockReference(start) : null;
                if (await ReadCommitTargetAsync(root, CancellationToken.None) != source) throw CheckoutWorktreeChanged();

                if (creation is null)
                {
                    await PublishHeadAsync();
                    return;
                }

                await VerifyCreationStartAsync();
                var before = await ReadTrackingCheckoutStateAsync(root, destination, CancellationToken.None);
                var branchStart = creation.StartPoint;
                var branchArgs = new List<string> { "-c", "submodule.recurse=false", "branch" };
                if (creation.Track) branchArgs.Add("--track");
                branchArgs.AddRange(["--", destination, branchStart]);
                await RequireAsync(root, branchArgs, failure, CancellationToken.None, LongTimeout);
                try
                {
                    var after = await ReadTrackingCheckoutStateAsync(root, destination, CancellationToken.None);
                    var log = after.LocalReflog?.Split('\0');
                    var canRollback = log is { Length: 3 } && log[0] == targetCommit &&
                        log[2] == $"branch: Created from {branchStart}\n";
                    try
                    {
                        await RequireUnusedCheckoutBranchAsync(root, commonDirectory, targetRef!, failure, CancellationToken.None);
                        await PublishHeadAsync();
                    }
                    catch (Exception error) when (canRollback && error is not SwitchPublicationUncertainException)
                    {
                        try { await RemoveCreatedTrackingBranchAsync(root, destination, targetCommit, before, after, CancellationToken.None); }
                        catch (Exception rollback) when (rollback is GitOperationException or IOException or InvalidOperationException or UnauthorizedAccessException)
                        {
                            throw new IOException(L.T("project.trackingCheckoutChanged", destination), new AggregateException(error, rollback));
                        }
                        throw;
                    }
                }
                catch (Exception error) when (error is not SwitchPublicationUncertainException)
                {
                    if (await ReadCommitHeadAsync(root, CancellationToken.None, targetRef!) is null) throw;
                    throw new IOException(L.T("project.trackingCheckoutChanged", destination), error);
                }
            }

            async Task VerifyCreationStartAsync()
            {
                if (await ReadGuardedCreationStartAsync(root, creation!.StartPoint, CancellationToken.None) != start)
                    throw CheckoutWorktreeChanged();
                var startCommit = await RequireAsync(root, ["rev-parse", "--verify", "--end-of-options", start + "^{commit}"],
                    failure, CancellationToken.None);
                var symbolicStart = start!.StartsWith("refs/", StringComparison.Ordinal) && start != source.Reference
                    ? await RunAsync(root, ["symbolic-ref", "--quiet", "--no-recurse", start], _timeout, CancellationToken.None) : null;
                if (startCommit.StandardOutput.Trim() != targetCommit || symbolicStart is not null && !IsQuietMissing(symbolicStart))
                    throw CheckoutWorktreeChanged();
            }

            GitFileLock LockReference(string reference)
            {
                var file = Path.Combine(commonDirectory, reference);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                return new GitFileLock(file);
            }

            async Task PublishHeadAsync()
            {
                var generations = reftable ? await ReadReftableGenerationsAsync(commonDirectory, gitDir.Windows) : [];
                // Reftable locks its stacks during preparation. Recheck the selector against the same
                // generation, then require the newly created branch to contain the prepared commit.
                if (creation is not null) await VerifyCreationStartAsync();
                var sparseMetadata = await ReadSparseCheckoutMetadataAsync(sparse, commonDirectory, gitDir.Windows, CancellationToken.None);
                if (sparse is not null && !await SparseCheckoutStateMatchesAsync(root, sparse, failure, CancellationToken.None))
                    throw CheckoutWorktreeChanged();
                if (reftable && await HasSwitchOperationRefsAsync(root, failure, CancellationToken.None)) throw CheckoutWorktreeChanged();
                if (await ReadCommitTargetAsync(root, CancellationToken.None) != source) throw CheckoutWorktreeChanged();
                if (source.Reference != "HEAD")
                {
                    var immediate = await RequireAsync(root, ["symbolic-ref", "--quiet", "--no-recurse", "HEAD"], failure, CancellationToken.None);
                    if (immediate.StandardOutput.Trim() != source.Reference) throw CheckoutWorktreeChanged();
                }
                if (targetRef is not null && !IsQuietMissing(await RunAsync(root, ["symbolic-ref", "--quiet", "--no-recurse", targetRef],
                    _timeout, CancellationToken.None))) throw CheckoutWorktreeChanged();

                var oldArgument = source.Reference == "HEAD" ? "oid " + sourceCommit : "ref " + source.Reference;
                var oldName = source.Reference.StartsWith("refs/heads/", StringComparison.Ordinal) ? source.Reference[11..] : sourceCommit;
                var updates = targetRef is not null
                    ? $"verify {targetRef} {targetCommit}\nsymref-update HEAD {targetRef} {oldArgument}\n"
                    : $"update HEAD {targetCommit} {sourceCommit}\n";
                if (force) updates += autoMerge is null
                    ? $"option no-deref\nverify AUTO_MERGE {new string('0', sourceCommit.Length)}\n"
                    : $"option no-deref\ndelete AUTO_MERGE {autoMerge}\n";
                var authorized = false;
                try
                {
                    var result = await runner.RunPreparedReferenceTransactionAsync(root, updates, async checkToken =>
                    {
                        // WSL serializes Git processes per distribution. Only read the locked files here.
                        if (!await GitFilesMatchAsync(generations, checkToken)) return false;
                        if (HasSwitchOperationFiles(gitDir.Windows)) return false;
                        if (!await GitFilesMatchAsync(sparseMetadata, checkToken)) return false;
                        if (!reftable)
                        {
                            var rawHead = await File.ReadAllTextAsync(Path.Combine(gitDir.Windows, "HEAD"), checkToken);
                            var expected = source.Reference == "HEAD" ? sourceCommit : "ref: " + source.Reference;
                            if (GitRecords.RemoveFinalLineFeed(rawHead) != expected) return false;
                            if (targetRef is not null && await ReadGitFileAsync(Path.Combine(commonDirectory, targetRef), checkToken) is { } loose &&
                                !loose.AsSpan().SequenceEqual(System.Text.Encoding.ASCII.GetBytes(targetCommit + "\n"))) return false;
                        }
                        if (!indexInstalled && File.Exists(copiedIndex))
                        {
                            await PublishIndexAsync(copiedIndex, index, indexLock);
                            indexInstalled = true;
                        }
                        return authorized = true;
                    }, LongTimeout, CancellationToken.None, $"checkout: moving from {oldName} to {destination}");

                    if (result is { Success: true, StandardOutput: "commit: ok" })
                    {
                        headCommitted = true;
                        return;
                    }
                    Check(result, failure);
                    throw CheckoutWorktreeChanged();
                }
                catch (Exception error) when (authorized && error is GitOperationException or IOException or InvalidOperationException
                    or UnauthorizedAccessException or OperationCanceledException)
                {
                    if (sameHead)
                    {
                        keepScratch = true;
                        throw new SwitchPublicationUncertainException(scratch, error);
                    }
                    (string? Commit, string Reference) actual;
                    string? actualAutoMerge;
                    try
                    {
                        actual = await ReadCommitTargetAsync(root, CancellationToken.None);
                        actualAutoMerge = force ? await ReadSwitchAutoMergeAsync(root, failure, CancellationToken.None) : null;
                    }
                    catch (Exception inspection) when (inspection is GitOperationException or IOException or InvalidOperationException or UnauthorizedAccessException)
                    {
                        keepScratch = true;
                        throw new SwitchPublicationUncertainException(scratch, new AggregateException(error, inspection));
                    }
                    if (actual == (targetCommit, targetRef ?? "HEAD") && actualAutoMerge is null)
                    {
                        commitError = error;
                        return;
                    }
                    if (actual != source || actualAutoMerge != autoMerge)
                    {
                        keepScratch = true;
                        throw new SwitchPublicationUncertainException(scratch, error);
                    }
                    if (indexInstalled && !indexHook)
                    {
                        try { await RestoreSwitchIndexAsync(index, originalIndex, copiedIndex); }
                        catch (Exception restore) when (restore is IOException or UnauthorizedAccessException or InvalidOperationException)
                        {
                            keepScratch = true;
                            throw new IOException(L.T("stash.shelfRecovery", originalIndex), new AggregateException(error, restore));
                        }
                    }
                    throw;
                }
            }
        }
        finally
        {
            if (indexLock is not null)
            {
                indexLock.Dispose();
                if (!indexInstalled) File.Delete(indexLock.Name);
            }
            try { if (!keepScratch && Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { AppLog.Write(error); }
        }
    }

    private static Dictionary<string, string> FindReplacedSubmodules(string root, bool search,
        IReadOnlyList<CommitIndexChange> changes, Dictionary<string, CommitIndexStatus> entries)
    {
        var replaced = new Dictionary<string, string>(CheckoutPathComparer(root));
        if (!search) return replaced;

        var writes = changes.Where(change => !change.Before.IsDeleted && change.Before.Mode != "160000")
            .Select(change => change.Path).ToHashSet(replaced.Comparer);
        var parents = writes.SelectMany(ParentPaths).ToHashSet(replaced.Comparer);
        foreach (var (path, entry) in entries)
        {
            if (entry.Entry.Mode == "160000" &&
                (writes.Contains(path) || parents.Contains(path) || ParentPaths(path).Any(writes.Contains)) &&
                !NeedsGitlinkPublication(root, path))
                replaced.Add(path, entry.Entry.ObjectId);
        }
        return replaced;
    }

    private async Task<string?> ReadGuardedCreationStartAsync(string root, string startPoint, CancellationToken token)
    {
        var result = await RunAsync(root, ["rev-parse", "--symbolic-full-name", "--verify", "--quiet", "--end-of-options", startPoint],
            _timeout, token);
        if (result.TimedOut) Check(result, L.T("git.failedCreateBranch"));
        if (!result.Success || result.StandardError.Length > 0) return null;
        var reference = result.StandardOutput.Trim();
        if (reference == "HEAD") return reference;
        if (reference.StartsWith("refs/", StringComparison.Ordinal)) return reference;
        return reference.Length == 0 && HashPattern.IsMatch(startPoint) ? startPoint : null;
    }

    private async Task<Dictionary<string, CommitIndexEntry>> ReadSwitchTreeAsync(string root, string commit, string failure,
        CancellationToken token)
    {
        var output = await ReadShelfPathOutputAsync(root, ["ls-tree", "--full-tree", "-r", "-z", commit], failure, token);
        var entries = new Dictionary<string, CommitIndexEntry>(StringComparer.Ordinal);
        foreach (var record in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = record.IndexOf('\t');
            var fields = tab < 0 ? [] : record[..tab].Split(' ');
            if (fields.Length != 3) throw new InvalidOperationException(failure);
            entries.Add(record[(tab + 1)..], new(fields[0], fields[2]));
        }
        return entries;
    }

    private async Task<bool> IsSparseCheckoutAsync(string root, string failure, CancellationToken token)
    {
        var sparse = await RunAsync(root, ["config", "--type=bool", "--get", "core.sparseCheckout"], _timeout, token);
        if (!IsQuietMissing(sparse)) Check(sparse, failure);
        return sparse.StandardOutput.Trim() == "true";
    }

    private async Task RequireUnusedCheckoutBranchAsync(string root, string common, string reference, string failure, CancellationToken token)
    {
        var output = await ReadShelfPathOutputAsync(root, ["worktree", "list", "--porcelain", "-z"], failure, token);
        string? folder = null;
        string? main = null;
        foreach (var field in output.Split('\0'))
        {
            if (field.StartsWith("worktree ", StringComparison.Ordinal))
            {
                folder = field[9..];
                main ??= folder;
            }
            if (field == "branch " + reference) throw InUse(folder ?? root);
        }

        // During a rebase or bisect Git detaches HEAD but still reserves the branch.
        var linked = Path.Combine(common, "worktrees");
        var directories = Directory.Exists(linked) ? Directory.EnumerateDirectories(linked).Prepend(common) : [common];
        foreach (var gitDirectory in directories)
        {
            var names = new[] { "rebase-merge/head-name", "rebase-apply/head-name", "rebase-merge/update-refs", "BISECT_START" };
            foreach (var name in names)
            {
                var state = await ReadOptionalAsync(Path.Combine(gitDirectory, name));
                if (state is null || !state.Split('\n').Any(line => line == reference ||
                    name == "BISECT_START" && "refs/heads/" + line == reference)) continue;
                if (gitDirectory == common) throw InUse(main ?? root);
                var gitfile = await ReadOptionalAsync(Path.Combine(gitDirectory, "gitdir"));
                throw InUse(gitfile is null ? gitDirectory : Path.GetDirectoryName(GitRecords.RemoveFinalLineFeed(gitfile)) ?? gitDirectory);
            }
        }

        GitOperationException InUse(string worktree) => new(failure,
            new GitResult(false, "", $"Branch {reference} is used by worktree at '{worktree}'.", 1));

        async Task<string?> ReadOptionalAsync(string file)
        {
            try { return await File.ReadAllTextAsync(file, token); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }
    }

    private static bool HasSwitchOperationFiles(string gitDirectory) =>
        DetectOperation(gitDirectory) != RepositoryOperation.None || Directory.Exists(Path.Combine(gitDirectory, "sequencer")) ||
        new[] { "SQUASH_MSG", "MERGE_MSG", "MERGE_MODE", "MERGE_RR", "MERGE_AUTOSTASH" }
            .Any(file => File.Exists(Path.Combine(gitDirectory, file)));

    private async Task<bool> HasSwitchOperationRefsAsync(string root, string failure, CancellationToken token)
    {
        var result = await RequireAsync(root, ["for-each-ref", "--include-root-refs", "--format=%(refname)", "CHERRY_PICK_HEAD",
            "REVERT_HEAD", "MERGE_AUTOSTASH"], failure, token);
        return result.StandardOutput.Length != 0;
    }

    private async Task<string?> ReadSwitchAutoMergeAsync(string root, string failure, CancellationToken token)
    {
        var result = await RunAsync(root, ["show-ref", "--verify", "--hash", "AUTO_MERGE"], _timeout, token);
        if (!result.TimedOut && result.ExitCode == 128 &&
            result.StandardError.TrimEnd() == "fatal: 'AUTO_MERGE' - not a valid ref") return null;
        Check(result, failure);
        var hash = result.StandardOutput.Trim();
        RequireHash(hash);
        return hash;
    }

    private Task<bool> HasSwitchIndexHookAsync(string root, string failure, CancellationToken token) =>
        HasSwitchHookAsync(root, "post-index-change", failure, token, checkExecutable: true);

    private async Task<bool> RecursesIntoSubmodulesAsync(string root, string failure, CancellationToken token)
    {
        var result = await RunAsync(root, ["config", "--type=bool", "--get", "submodule.recurse"], _timeout, token);
        if (IsQuietMissing(result)) return false;
        Check(result, failure);
        return result.StandardOutput.Trim() == "true";
    }

    private async Task<bool> HasSwitchHookAsync(string root, string name, string failure, CancellationToken token,
        bool checkExecutable = false)
    {
        var hook = await RequireAsync(root, ["rev-parse", "--path-format=absolute", "--git-path", "hooks/" + name], failure, token);
        var path = ToWindowsPath(root, GitRecords.RemoveFinalLineFeed(hook.StandardOutput));
        if (File.Exists(path) && (!checkExecutable || await CanRunSwitchHookAsync(root, path, name, failure, token))) return true;
        var configured = await RunAsync(root, ["config", "--null", "--get-regexp", @"^hook\..*\.event$"], _timeout, token);
        if (IsQuietMissing(configured)) return false;
        Check(configured, failure);
        return configured.StandardOutput.Split('\0').Any(entry => entry.EndsWith("\n" + name, StringComparison.Ordinal));
    }

    private async Task<bool> CanRunSwitchHookAsync(string root, string path, string name, string failure, CancellationToken token)
    {
        var listed = await RunAsync(root, ["hook", "list", "-z", name], _timeout, token);
        if (listed.Success) return true;
        if (!listed.TimedOut && listed.ExitCode == 1 && listed.StandardOutput.Length == 0 &&
            listed.StandardError.Contains("no hooks found for event", StringComparison.Ordinal)) return false;
        if (listed.TimedOut || listed.ExitCode != 129 ||
            !listed.StandardError.Contains("unknown subcommand", StringComparison.Ordinal)) Check(listed, failure);

        // Older Git cannot list hooks. On Windows, the host cannot inspect execute bits inside WSL.
        if (OperatingSystem.IsWindows()) return true;
        const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        try { return (File.GetUnixFileMode(path) & execute) != 0; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    private static GitResult SwitchPreflightDetails(GitResult result)
    {
        if (result.Success || result.TimedOut) return result;
        const string prefix = "error: Entry '";
        const string suffix = "' not uptodate.";
        var blocked = result.StandardError.Split('\n').Where(line => line.StartsWith(prefix, StringComparison.Ordinal) &&
            line.Contains(suffix, StringComparison.Ordinal)).Select(line => line[prefix.Length..line.LastIndexOf(suffix, StringComparison.Ordinal)]);
        var files = string.Join('\n', blocked.Select(path => "\t" + path));
        return files.Length == 0 ? result : result with
        {
            StandardError = result.StandardError + "\nLocal changes would be overwritten by checkout:\n" + files
        };
    }

    private static async Task RestoreSwitchIndexAsync(string index, string original, string published)
    {
        var rollback = File.Open(index + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var restored = false;
        try
        {
            if (!await GitFileMatchesAsync(index, await File.ReadAllBytesAsync(published), CancellationToken.None))
                throw CheckoutWorktreeChanged();
            if (File.Exists(original)) await PublishIndexAsync(original, index, rollback);
            else File.Delete(index);
            restored = File.Exists(original);
        }
        finally
        {
            rollback.Dispose();
            if (!restored) File.Delete(rollback.Name);
        }
    }
}
