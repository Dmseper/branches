using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

public sealed partial class GitService
{
    private async Task ResetHardWithPublicationAsync(string path, string hash, ResetPreview? preview, CancellationToken token)
    {
        var failure = L.T("git.failedResetBranchCommit");
        var changed = L.T("git.resetPreviewChanged");
        var target = await ReadResetTargetAsync(path, hash, token);
        await VerifyPreviewAsync(checkWorktree: false);
        var git = await GitDirAsync(path, token);
        if (HasResetState(git.Windows))
        {
            await NativeResetAsync();
            return;
        }
        var recurse = await RecursesIntoSubmodulesAsync(path, failure, token);
        var indexHook = await HasSwitchIndexHookAsync(path, failure, token);
        var storage = await RequireAsync(path, ["rev-parse", "--show-ref-format"], failure, token);
        var format = storage.StandardOutput.Trim();
        // Older Git may omit a loose AUTO_MERGE from show-ref and echo the unknown --show-ref-format option.
        if (format is not ("files" or "reftable") && File.Exists(Path.Combine(git.Windows, "AUTO_MERGE")))
        {
            await NativeResetAsync();
            return;
        }
        var autoMerge = await ReadSwitchAutoMergeAsync(path, failure, token);
        var referenceHook = await HasSwitchHookAsync(path, "reference-transaction", failure, token);
        if (autoMerge is not null && (referenceHook ||
            !IsQuietMissing(await RunAsync(path, ["symbolic-ref", "--quiet", "--no-recurse", "AUTO_MERGE"], _timeout, token))))
        {
            await NativeResetAsync();
            return;
        }

        var runner = _runnerFor(path);
        var common = await RequireAsync(path, ["rev-parse", "--path-format=absolute", "--git-common-dir"], failure, token);
        var commonDirectory = ToWindowsPath(path, GitRecords.RemoveFinalLineFeed(common.StandardOutput));
        var sparse = await ReadSparseCheckoutStateAsync(path, failure, token);
        var reftable = format == "reftable";
        var name = "branches-reset-" + Guid.NewGuid().ToString("N");
        var scratch = Path.Combine(git.Windows, name);
        var native = git.Native.TrimEnd('/', '\\') + "/" + name;
        var shadow = Path.Combine(scratch, "worktree");
        var index = Path.Combine(git.Windows, "index");
        var privateIndex = Path.Combine(scratch, "index");
        var originalIndex = Path.Combine(scratch, "original-index");
        var nativeIndex = native + "/index";
        var indexLock = File.Open(index + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var ownsIndexLock = true;
        var installed = false;
        var keepScratch = false;
        Exception? commitError = null;
        try
        {
            Directory.CreateDirectory(scratch);
            CopyIndexForPublication(index, originalIndex, privateIndex);
            var head = await ReadCommitTargetAsync(path, token);
            var destination = await ReadShelfPathOutputAsync(path, ["ls-tree", "-r", "-z", target], failure, token);
            var tracked = await ReadCheckoutIndexAsync(path, nativeIndex, failure, token);
            var entries = destination.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Select(record => (Gitlink: record.StartsWith("160000 ", StringComparison.Ordinal), Path: record[(record.IndexOf('\t') + 1)..]))
                .Concat(tracked.Select(entry => (Gitlink: entry.Value.Entry.Mode == "160000", Path: entry.Key)))
                .Distinct().ToArray();
            var hasGitlinks = entries.Any(entry => entry.Gitlink);
            using var recursive = recurse && hasGitlinks && head.Commit is { } source
                ? await PrepareRecursiveCheckoutAsync(path, source, target, tracked, force: true, failure, token)
                : null;
            if (recurse && hasGitlinks && recursive is null)
            {
                indexLock.Dispose();
                ownsIndexLock = false;
                File.Delete(indexLock.Name);
                await NativeResetAsync();
                return;
            }
            List<Func<Task>>? deferredCleanup = recursive?.Leaves.Count > 0 ? [] : null;
            var candidates = entries
                .Where(entry => !entry.Gitlink || NeedsGitlinkPublication(path, entry.Path) &&
                    recursive?.PublishesDirectory(path, entry.Path) != true)
                .Select(entry => entry.Path);
            var captured = await CapturePublicationPathsAsync(path, shadow, candidates, token);
            await VerifyPreviewAsync();
            if (recursive is not null) await recursive.MaterializeAsync(token);
            var filters = await CheckoutFilterCommandsAsync(path, failure, token);
            filters.AddRange(["-c", "core.hooksPath=" + native + "/no-hooks", "-c", "hook.post-index-change.enabled=false"]);
            if (sparse is not null)
            {
                // Expand a copied sparse index before read-tree applies the current cone.
                var expanded = await runner.RunAsync(path, ["--work-tree=" + native + "/worktree", .. filters,
                    "-c", "index.sparse=false", "update-index", "--force-write-index"], LongTimeout, token, indexFile: nativeIndex);
                Check(expanded, failure);
            }
            var prepared = await runner.RunAsync(path, ["--work-tree=" + native + "/worktree", .. filters,
                "read-tree", "--reset", "-u", "--no-recurse-submodules", target], LongTimeout, token, indexFile: nativeIndex);
            Check(prepared, failure);
            var shared = await RequireAsync(path, ["rev-parse", "--shared-index-path"], failure, token);
            if (GitRecords.RemoveFinalLineFeed(shared.StandardOutput).Length > 0)
                await RestoreSplitIndexAsync(runner, path, nativeIndex);

            if (preview is not null || recursive is not null) await VerifyCheckoutOriginalsAsync(path, captured, token);
            if (recursive is not null)
            {
                await recursive.VerifyAsync(token);
                await recursive.PrepareRegistrationAsync(shadow, captured, token);
            }
            token.ThrowIfCancellationRequested();
            try
            {
                await PublishOperationWorktreeAsync(path, shadow, head, captured,
                    deferredCleanup is null ? PublishAsync : PublishRecursiveAsync,
                    privateBackups: indexHook, deferredCleanup: deferredCleanup);
            }
            catch (SwitchPublicationUncertainException uncertain) when (deferredCleanup is not null)
            {
                keepScratch = true;
                throw new IOException(uncertain.Message, uncertain);
            }
            if (deferredCleanup is not null) await FinishCheckoutCleanupAsync(deferredCleanup);
            if (commitError is not null) throw new IOException(failure, commitError);

            async Task PublishRecursiveAsync()
            {
                var replay = !indexHook && !referenceHook && autoMerge is null && sparse is null;
                var oldOrig = replay ? await ReadCommitHeadAsync(path, CancellationToken.None, "ORIG_HEAD") : null;
                await PublishRecursiveWorktreesAsync(path, recursive!, PublishAsync, failure, deferredCleanup!,
                    new(index, originalIndex, privateIndex, head.Reference, head.Commit!, head.Reference, target,
                        replay ? commonDirectory : null, WorkingTreeFile.CaptureIdentity(indexLock), HardReset: true, oldOrig));
            }

            async Task PublishAsync()
            {
                if (!indexHook)
                {
                    await PublishRefsAsync();
                    return;
                }

                await VerifyResetSetupAsync(checkIndexHook: true);
                await PublishIndexAsync(privateIndex, index, indexLock);
                installed = true;
                try
                {
                    await RunIndexHookThenPublishRefsAsync(path, index, originalIndex, privateIndex, scratch, head, failure, PublishRefsAsync);
                }
                catch (SwitchPublicationUncertainException)
                {
                    keepScratch = true;
                    throw;
                }
            }

            async Task VerifyResetSetupAsync(bool checkIndexHook)
            {
                if (!await SparseCheckoutStateMatchesAsync(path, sparse, failure, CancellationToken.None) ||
                    checkIndexHook && await HasSwitchIndexHookAsync(path, failure, CancellationToken.None) != indexHook ||
                    HasResetState(git.Windows) ||
                    hasGitlinks && await RecursesIntoSubmodulesAsync(path, failure, CancellationToken.None) != recurse ||
                    await HasSwitchHookAsync(path, "reference-transaction", failure, CancellationToken.None) != referenceHook ||
                    referenceHook && await ReadSwitchAutoMergeAsync(path, failure, CancellationToken.None) is not null) throw new InvalidOperationException(changed);
                if (await ReadCommitTargetAsync(path, CancellationToken.None) != head)
                    throw new InvalidOperationException(changed);
            }

            async Task PublishRefsAsync()
            {
                var generations = reftable
                    ? await ReadReftableGenerationsAsync(commonDirectory, git.Windows)
                    : [];
                var sparseMetadata = await ReadSparseCheckoutMetadataAsync(sparse, commonDirectory, git.Windows, CancellationToken.None);
                await VerifyResetSetupAsync(checkIndexHook: !indexHook);
                var immediate = await RunAsync(path, ["symbolic-ref", "--quiet", "--no-recurse", "HEAD"], _timeout, CancellationToken.None);
                if (head.Reference == "HEAD" ? !IsQuietMissing(immediate) : !immediate.Success || immediate.StandardOutput.Trim() != head.Reference)
                    throw new InvalidOperationException(changed);
                var oldOrig = await ReadCommitHeadAsync(path, CancellationToken.None, "ORIG_HEAD");
                var zero = new string('0', target.Length);
                var orig = head.Commit is { } oldHead ? $"update ORIG_HEAD {oldHead} {oldOrig ?? zero}\n"
                    : oldOrig is null ? "" : $"delete ORIG_HEAD {oldOrig}\n";
                var updates = orig + $"update {head.Reference} {target} {head.Commit ?? zero}\n";
                // A verification would appear as a zero-to-zero update in reference hooks.
                if (!referenceHook)
                    updates += "option no-deref\n" + (autoMerge is null ? $"verify AUTO_MERGE {zero}\n" : $"delete AUTO_MERGE {autoMerge}\n");
                var before = (Head: head, OrigHead: oldOrig, AutoMerge: autoMerge);
                var after = (Head: (Commit: (string?)target, head.Reference), OrigHead: head.Commit, AutoMerge: (string?)null);
                try
                {
                    var result = await runner.RunPreparedReferenceTransactionAsync(path, updates, async checkToken =>
                    {
                        // Git holds the ref locks. Read the locked state directly, including when the WSL runner is busy.
                        if (HasResetState(git.Windows) ||
                            referenceHook && !reftable && File.Exists(Path.Combine(git.Windows, "AUTO_MERGE"))) return false;
                        if (!await GitFilesMatchAsync(generations, checkToken)) return false;
                        if (!await GitFilesMatchAsync(sparseMetadata, checkToken)) return false;
                        if (!reftable)
                        {
                            var rawHead = await File.ReadAllTextAsync(Path.Combine(git.Windows, "HEAD"), checkToken);
                            var expected = head.Reference == "HEAD" ? head.Commit : "ref: " + head.Reference;
                            if (rawHead.TrimEnd('\r', '\n') != expected) return false;
                            if (head.Reference != "HEAD" && await ReadGitFileAsync(Path.Combine(commonDirectory, head.Reference), checkToken) is { } loose &&
                                loose.AsSpan().StartsWith("ref:"u8)) return false;
                        }
                        if (!installed)
                        {
                            await PublishIndexAsync(privateIndex, index, indexLock);
                            installed = true;
                        }
                        return true;
                    }, LongTimeout, CancellationToken.None, $"reset: moving to {target}");
                    if (result is { Success: true, StandardOutput: "commit: ok" }) return;
                    if (result.StandardOutput == "abort: ok") throw new InvalidOperationException(changed);
                    Check(result, failure);
                    throw new InvalidOperationException(changed);
                }
                catch (Exception error) when (installed && error is IOException or UnauthorizedAccessException or GitOperationException or InvalidOperationException or OperationCanceledException)
                {
                    try
                    {
                        var actual = (await ReadCommitTargetAsync(path, CancellationToken.None),
                            await ReadCommitHeadAsync(path, CancellationToken.None, "ORIG_HEAD"),
                            await ReadSwitchAutoMergeAsync(path, failure, CancellationToken.None));
                        if (actual != before && actual == after)
                        {
                            commitError = error;
                            return;
                        }
                        if (actual != before || actual == after)
                            throw new InvalidOperationException(changed);
                        if (!indexHook) await RestoreSwitchIndexAsync(index, originalIndex, privateIndex);
                    }
                    catch (Exception restore) when (restore is IOException or UnauthorizedAccessException or GitOperationException or InvalidOperationException)
                    {
                        keepScratch = true;
                        throw new SwitchPublicationUncertainException(scratch, new AggregateException(error, restore));
                    }
                    throw;
                }
            }
        }
        finally
        {
            if (ownsIndexLock)
            {
                indexLock.Dispose();
                if (!installed) File.Delete(indexLock.Name);
            }
            if (!keepScratch) DeleteOperationScratch(scratch);
        }

        async Task NativeResetAsync()
        {
            await VerifyPreviewAsync();
            await RequireAsync(path, ["reset", "--hard", target, "--"], failure, token, LongTimeout);
        }

        async Task VerifyPreviewAsync(bool checkWorktree = true)
        {
            if (preview is null) return;
            var head = await ReadHeadAsync(path, changed, token);
            if (preview.State is not { } state || state.Target != target || state.Head != head.Commit || state.HeadReference != head.Reference)
                throw new InvalidOperationException(changed);
            // A live status read can run clean filters. Do that only after taking the guarded worktree snapshots.
            if (!checkWorktree) return;
            var (_, changes) = await ReadResetChangesAsync(path, target, token);
            if (state.Changes != changes || head != await ReadHeadAsync(path, changed, token))
                throw new InvalidOperationException(changed);
        }
    }

    private static bool NeedsGitlinkPublication(string root, string path)
    {
        // A nonrecursive operation leaves populated submodule directories alone unless an ordinary path replaces them.
        const FileAttributes kind = FileAttributes.Directory | FileAttributes.ReparsePoint;
        foreach (var part in ParentPaths(path).Reverse().Append(path))
            if (ShelfFileAttributes(root, part) is not { } attributes || (attributes & kind) != FileAttributes.Directory)
                return true;
        return !Directory.EnumerateFileSystemEntries(ProjectFilesService.FullPath(root, path)).Any();
    }

    private static bool HasResetState(string gitDir) => DetectOperation(gitDir) != RepositoryOperation.None ||
        Directory.Exists(Path.Combine(gitDir, "sequencer")) ||
        new[] { "SQUASH_MSG", "MERGE_MSG", "MERGE_MODE", "MERGE_RR", "MERGE_AUTOSTASH" }
            .Any(file => File.Exists(Path.Combine(gitDir, file)));
}
