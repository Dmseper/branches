using System.Security.Cryptography;
using System.Text.Json;
using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

public sealed partial class GitService
{
    private const string RecursiveCheckoutJournalPrefix = "branches-recursive-publication-";

    private sealed record RecursiveCheckoutIndexRecovery(string Worktree, string GitDirectory, string Index,
        string OriginalIndex, string PreparedIndex, string? SourceCommit, string SourceReference, string Destination,
        WorkingTreeFile.FileIdentity? IndexLockIdentity = null, string? RemovedOriginalConfig = null, string? RemovedPreparedConfig = null,
        WorktreeRecoveryEntry[]? RemovedDirectories = null, bool Reconnect = false);

    private sealed record RecursiveCheckoutStatePlan(string Root, RecursiveCheckoutParentRecovery? Parent,
        RecursiveCheckoutIndexRecovery[] Children, string[]? SavedIndexHashes = null);

    private sealed class RecursiveCheckoutStateJournal : IDisposable
    {
        private readonly string _prefix;
        private readonly FileStream _lease;
        private bool _retain;

        public RecursiveCheckoutStateJournal(string root, string gitDirectory, RecursiveCheckoutParentRecovery? parentRecovery,
            IReadOnlyList<PreparedRecursiveCheckoutLeaf> children, string[]? savedIndexHashes)
        {
            _prefix = System.IO.Path.Combine(gitDirectory, RecursiveCheckoutJournalPrefix + Guid.NewGuid().ToString("N"));
            _lease = WorkingTreeFile.CreatePrivate(_prefix + ".lease");
            try
            {
                var plan = new RecursiveCheckoutStatePlan(PathUtil.Canonical(root), parentRecovery, children.Select(child =>
                    new RecursiveCheckoutIndexRecovery(PathUtil.Canonical(child.Path), child.GitDirectory, child.Index, child.OriginalIndex,
                        child.PreparedIndex, child.Head.Commit, child.Head.Reference, child.Destination,
                        WorkingTreeFile.CaptureIdentity(child.IndexLock), child.Removal?.OriginalConfig, child.Removal?.PreparedConfig,
                        child.Removal?.Directories.Select(directory => new WorktreeRecoveryEntry(directory.Path, directory.Backup)).ToArray(),
                        child.Reconnect)).ToArray(), savedIndexHashes);
                using (var file = WorkingTreeFile.CreatePrivate(_prefix + ".new"))
                {
                    JsonSerializer.Serialize(file, plan);
                    file.Flush(flushToDisk: true);
                }
                WorkingTreeFile.MoveWithoutReplacing(_prefix + ".new", Path);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public string Path => _prefix + ".json";

        public void Retain()
        {
            _retain = true;
            try
            {
                // Failures reported to the user require explicit review, even if the process later exits.
                using var marker = WorkingTreeFile.CreatePrivate(_prefix + ".manual");
                marker.Flush(flushToDisk: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { AppLog.Write(error); }
        }

        public void Dispose()
        {
            try
            {
                if (_retain) return;
                File.Delete(_prefix + ".new");
                File.Delete(Path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { AppLog.Write(error); return; }
            finally { _lease.Dispose(); }
            try { File.Delete(_prefix + ".lease"); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { AppLog.Write(error); }
        }
    }

    private async Task<bool> RecoverInterruptedRecursiveCheckoutAsync(string root, string gitDirectory, CancellationToken token)
    {
        string[] manifests;
        try { manifests = Directory.GetFiles(gitDirectory, RecursiveCheckoutJournalPrefix + "*.json"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        var refreshHead = false;
        foreach (var manifest in manifests)
        {
            var name = Path.GetFileNameWithoutExtension(manifest);
            if (!Guid.TryParseExact(name.AsSpan(RecursiveCheckoutJournalPrefix.Length), "N", out _) ||
                _reportedWorktreeRecovery.ContainsKey(manifest)) continue;
            var leasePath = Path.Combine(gitDirectory, name + ".lease");
            FileStream lease;
            try
            {
                if (!WorkingTreeFile.IsRegular(leasePath)) continue;
                lease = File.Open(leasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }

            using (lease)
            {
                try
                {
                    RecursiveCheckoutStatePlan? plan;
                    using (var file = WorkingTreeFile.OpenRead(manifest, followLinks: false))
                    {
                        if (file.Length > 16 * 1024 * 1024) throw new IOException("Recursive checkout journal is too large.");
                        plan = await JsonSerializer.DeserializeAsync<RecursiveCheckoutStatePlan>(file, cancellationToken: token);
                    }
                    if (!PathUtil.SameLocation(root, plan?.Root)) continue;
                    var prefix = Path.Combine(gitDirectory, name);
                    if (manifests.Length == 1 && !EntryExists(prefix + ".manual") &&
                        plan is { Parent.CommonDirectory: not null, SavedIndexHashes: not null, Children: not null } &&
                        plan.Children.All(child => child is { RemovedOriginalConfig: null, Reconnect: false }))
                    {
                        refreshHead = true;
                        await CompleteInterruptedRecursiveCheckoutAsync(gitDirectory, plan, token);
                        WorkingTreeFile.MoveWithoutReplacing(manifest, prefix + ".recovered");
                        AppLog.Write($"Completed interrupted recursive checkout in {root}. Recovery copies remain available in {prefix}.recovered.");
                        continue;
                    }
                    if (_reportedWorktreeRecovery.TryAdd(manifest, 0))
                    {
                        AppLog.Write($"Interrupted recursive checkout in {root}. Review the saved index and ref state in {manifest}.");
                        await ReportInterruptedSubmoduleGitfileChangesAsync(plan, token);
                    }
                }
                catch (FileNotFoundException) when (!File.Exists(manifest)) { }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or GitOperationException
                    or ArgumentException or InvalidOperationException)
                {
                    if (_reportedWorktreeRecovery.TryAdd(manifest, 0))
                        AppLog.Write($"Could not complete interrupted recursive checkout in {root}. Review {manifest}. {error.Message}");
                }
            }
        }
        return refreshHead;
    }

    private async Task ReportInterruptedSubmoduleGitfileChangesAsync(RecursiveCheckoutStatePlan? plan, CancellationToken token)
    {
        if (plan?.Children is not { } children || !children.Any(ChangesGitfile)) return;
        var common = await RequireAsync(plan.Root, ["rev-parse", "--path-format=absolute", "--git-common-dir"],
            L.T("git.failedCheckOutBranch"), token);
        var directory = ToWindowsPath(plan.Root, GitRecords.RemoveFinalLineFeed(common.StandardOutput));
        var modules = Path.Combine(directory, "modules");
        foreach (var child in children)
        {
            if (!ChangesGitfile(child) || child is null ||
                RelativePath(plan.Root, child.Worktree) is not { Length: > 0 } ||
                RelativePath(modules, child.GitDirectory) is not { Length: > 0 } relative) continue;
            RequireShelfDirectoryParents(directory, "modules/" + relative + "/config");
            ReportInterruptedWorktreePublication(child.Worktree, child.GitDirectory);
            if (child.RemovedDirectories is not { } removed) continue;
            var backups = removed.Where(entry => entry is not null && RelativePath(child.Worktree, entry.Original) is not null &&
                RelativePath(child.GitDirectory, entry.Backup) is { Length: > 0 } && EntryExists(entry.Backup));
            foreach (var entry in backups)
                AppLog.Write($"Saved submodule directory in {plan.Root}: {entry.Original} → {entry.Backup}.");
        }

        static bool ChangesGitfile(RecursiveCheckoutIndexRecovery? child) => child is { RemovedOriginalConfig: not null } or { Reconnect: true };

        static string? RelativePath(string root, string? path) => string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)
            ? null : PathUtil.RelativeWithin(PathUtil.Normalize(root), PathUtil.Normalize(path));
    }

    private async Task CompleteInterruptedRecursiveCheckoutAsync(string gitDirectory, RecursiveCheckoutStatePlan plan,
        CancellationToken token)
    {
        var root = plan.Root;
        var description = plan.Parent!;
        if (plan.Children is not { Length: > 0 } || plan.Children.Any(child => child?.SourceCommit is null))
            throw CheckoutWorktreeChanged();
        var hashes = plan.SavedIndexHashes!;
        if (hashes.Length != 2L * (plan.Children.Length + 1L) || hashes.Any(string.IsNullOrEmpty)) throw CheckoutWorktreeChanged();

        var parent = new RecursiveCheckoutReplayRepository(root, gitDirectory, description.CommonDirectory!, description.Index,
            description.OriginalIndex, description.PreparedIndex, description.SourceReference, description.SourceCommit,
            description.DestinationReference, description.DestinationCommit, description.IndexLockIdentity, description.HardReset,
            description.OriginalOrigHead, hashes[^2], hashes[^1]);
        var children = plan.Children.Select((child, index) => new RecursiveCheckoutReplayRepository(child.Worktree, child.GitDirectory,
            child.GitDirectory, child.Index, child.OriginalIndex, child.PreparedIndex, child.SourceReference, child.SourceCommit!,
            "HEAD", child.Destination, child.IndexLockIdentity, OriginalIndexHash: hashes[index * 2],
            PreparedIndexHash: hashes[index * 2 + 1])).ToArray();

        // This journal is created inside the innermost worktree callback, after every file has been placed.
        // Reopening completes only Git metadata. The live working files and all displaced originals stay available.
        await VerifyRecursiveCheckoutReplayWorktreesAsync(root, gitDirectory, parent, children, token);
        if (!await CanReplayRecursiveCheckoutAsync(root, gitDirectory, parent.HardReset, token) ||
            !await RecursesIntoSubmodulesAsync(root, "Recursive checkout recovery", token)) throw CheckoutWorktreeChanged();
        foreach (var child in children)
            if (!await CanReplayRecursiveCheckoutAsync(child.Worktree, child.GitDirectory, hardReset: false, token))
                throw CheckoutWorktreeChanged();

        var repositories = children.Append(parent).ToArray();
        var participants = new List<PreparedRecursiveCheckoutReplayMetadata>(repositories.Length);
        try
        {
            foreach (var repository in repositories)
                participants.Add(await PrepareRecursiveCheckoutReplayMetadataAsync(repository, token));
            await VerifyTargetBranchAsync(token);
            foreach (var participant in participants) await participant.VerifyAsync(token);
            token.ThrowIfCancellationRequested();

            // Publish the parent last, once every child still matches the metadata we expect to publish together.
            for (var index = 0; index < children.Length; index++) await participants[index].CompleteAsync();
            for (var index = 0; index < children.Length; index++) await participants[index].VerifyAsync(CancellationToken.None);
            await VerifyTargetBranchAsync(CancellationToken.None);
            await participants[^1].CompleteAsync();
        }
        finally
        {
            foreach (var participant in participants) participant.Dispose();
        }

        async Task VerifyTargetBranchAsync(CancellationToken checkToken)
        {
            if (parent.DestinationReference == "HEAD" || parent.DestinationReference == parent.SourceReference) return;
            if (await ReadCommitTargetAsync(root, checkToken) != (parent.DestinationCommit, parent.DestinationReference))
                await RequireUnusedCheckoutBranchAsync(root, parent.CommonDirectory, parent.DestinationReference,
                    "Recursive checkout recovery", checkToken);
        }
    }

    private async Task<bool> CanReplayRecursiveCheckoutAsync(string root, string gitDirectory, bool hardReset, CancellationToken token)
    {
        const string failure = "Recursive checkout recovery";
        return !HasSwitchOperationFiles(gitDirectory) && !HasResetState(gitDirectory) &&
            !await HasSwitchOperationRefsAsync(root, failure, token) &&
            !await HasSwitchIndexHookAsync(root, failure, token) &&
            !await HasSwitchHookAsync(root, "reference-transaction", failure, token) &&
            (hardReset || !await HasSwitchHookAsync(root, "post-checkout", failure, token)) &&
            !await IsSparseCheckoutAsync(root, failure, token) &&
            await ReadSwitchAutoMergeAsync(root, failure, token) is null;
    }

    private async Task<string[]?> TryCaptureRecursiveCheckoutIndexHashesAsync(string root, string gitDirectory,
        RecursiveCheckoutParentRecovery? parent, IReadOnlyList<PreparedRecursiveCheckoutLeaf> children)
    {
        if (parent?.CommonDirectory is null) return null;
        try
        {
            var token = CancellationToken.None;
            if (!await CanReplayRecursiveCheckoutAsync(root, gitDirectory, parent.HardReset, token)) return null;
            var paths = children.SelectMany(child => new[] { child.OriginalIndex, child.PreparedIndex })
                .Concat([parent.OriginalIndex, parent.PreparedIndex]);
            return await HashRecursiveCheckoutIndexesAsync(paths, token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or GitOperationException or InvalidOperationException)
        {
            // The running publication can still use its own preflight and report a manual recovery journal.
            AppLog.Write(error);
            return null;
        }
    }

    private static async Task<string[]> HashRecursiveCheckoutIndexesAsync(IEnumerable<string> paths, CancellationToken token)
    {
        var hashes = new List<string>();
        foreach (var path in paths)
        {
            using var file = WorkingTreeFile.OpenRead(path, followLinks: false);
            var identity = WorkingTreeFile.CaptureIdentity(file);
            hashes.Add(Convert.ToHexString(await SHA256.HashDataAsync(file, token)));
            WorkingTreeFile.VerifyUnchanged(path, file, identity);
        }
        return hashes.ToArray();
    }
}
