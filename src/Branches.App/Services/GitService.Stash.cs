using System.Globalization;
using System.Text;
using System.Text.Json;
using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

/// <summary>
/// Stash (git stash) and Shelf, as in IDEA. Git stores stashes; the application stores shelf patches in <c>.git/branches-shelf</c>:
/// they can be restored to any branch at any time (<c>git apply --3way</c>) without interfering with stashes.
/// </summary>
public sealed partial class GitService
{
    private const string ShelfFolder = "branches-shelf";
    internal const int MaxShelfPatchCharacters = 16 * 1024 * 1024;

    public Task<IReadOnlyList<StashEntry>> GetStashesAsync(string path, CancellationToken cancellationToken = default) =>
        ReadStashesAsync(path, [], cancellationToken);

    private async Task<IReadOnlyList<StashEntry>> ReadStashesAsync(string path, string[] scope, CancellationToken cancellationToken)
    {
        var result = await RequireAsync(path, [.. scope, "stash", "list", "-z", "--format=%H%x00%gd%x00%gs%x00%ct"],
            L.T("git.failedReadStashes"), cancellationToken);
        var entries = new List<StashEntry>();
        foreach (var fields in GitRecords.Read(result.StandardOutput, 4))
        {
            var reference = fields[1];
            var open = reference.IndexOf('{');
            if (open < 0 || !reference.EndsWith('}') ||
                !int.TryParse(reference.AsSpan()[(open + 1)..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var index)) continue;
            var date = DateTimeOffset.FromUnixTimeSeconds(long.Parse(fields[3], CultureInfo.InvariantCulture));
            entries.Add(new StashEntry(index, fields[0], fields[2], date));
        }
        return entries;
    }

    /// <summary>Creates a stash with a message and options; false if there was nothing to stash.</summary>
    public async Task<bool> StashAsync(string path, StashRequest request, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "stash", "push" };
        if (request.IncludeUntracked) args.Add("--include-untracked");
        if (request.KeepIndex) args.Add("--keep-index");
        if (!string.IsNullOrWhiteSpace(request.Message))
        {
            args.Add("-m");
            args.Add(request.Message.Trim());
        }
        if (request.Paths is { Count: > 0 } paths)
        {
            args.Add("--");
            args.AddRange(paths.Select(file => ":(literal)" + file));
        }
        var result = await RequireAsync(path, args, L.T("git.failedStashLocalChanges"), cancellationToken, LongTimeout);
        return StashCreated(result);
    }

    private static bool StashCreated(GitResult result) =>
        !string.Equals(result.StandardOutput.Trim(), "No local changes to save", StringComparison.Ordinal);

    /// <summary>Apply or Pop; <paramref name="restoreIndex"/> also restores staged changes (<c>--index</c>). Conflicts are not errors.</summary>
    public async Task<OperationOutcome> ApplyStashAsync(string path, string hash, bool pop, bool restoreIndex, CancellationToken cancellationToken = default)
    {
        var entry = await RequireStashAsync(path, hash, cancellationToken);
        return await RestoreSelectedStashAsync(path, entry.Hash, pop, [restoreIndex ? "--index" : "--no-index"], cancellationToken);
    }

    public async Task<OperationOutcome> StashPopAsync(string path, CancellationToken cancellationToken = default)
    {
        var entries = await GetStashesAsync(path, cancellationToken);
        var latest = entries.FirstOrDefault() ?? throw new InvalidOperationException(L.T("stash.noStashes"));
        var entry = SelectStash(entries, latest.Hash);
        return await RestoreSelectedStashAsync(path, entry.Hash, pop: true, [], cancellationToken);
    }

    private async Task<OperationOutcome> RestoreSelectedStashAsync(string path, string hash, bool pop, string[] options,
        CancellationToken cancellationToken)
    {
        string[] args = ["stash", "apply", .. options, hash];
        var outcome = await RunStashRestoreAsync(path, args, L.T("git.failedRestoreStashedChanges"), cancellationToken);
        if (pop && !outcome.HasConflicts) await DropStashAsync(path, hash, cancellationToken);
        return outcome;
    }

    private async Task<StashEntry> RequireStashAsync(string path, string hash, CancellationToken cancellationToken)
    {
        RequireHash(hash);
        return SelectStash(await GetStashesAsync(path, cancellationToken), hash);
    }

    private static StashEntry SelectStash(IReadOnlyList<StashEntry> entries, string hash)
    {
        var matches = entries.Where(entry => string.Equals(entry.Hash, hash, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        if (matches.Count != 1) throw new InvalidOperationException(L.T("stash.selectionChanged"));
        return matches[0];
    }

    public async Task ClearStashesAsync(string path, CancellationToken cancellationToken = default) =>
        await RequireAsync(path, ["stash", "clear"], L.T("git.failedDropStash"), cancellationToken);

    /// <summary>Unstash as branch: creates a branch from the stash's original commit and applies its changes.</summary>
    public async Task StashToBranchAsync(string path, string hash, string branch, CancellationToken cancellationToken = default)
    {
        await RequireValidNameAsync(path, branch, cancellationToken);
        var entry = await RequireStashAsync(path, hash, cancellationToken);
        await RequireAsync(path, ["stash", "branch", branch, entry.Hash], L.T("git.failedCreateBranch"), cancellationToken, LongTimeout);
        await DropStashAsync(path, entry.Hash, cancellationToken);
    }

    private async Task<OperationOutcome> RunStashRestoreAsync(string path, IReadOnlyList<string> args, string failure, CancellationToken token,
        string? indexFile = null)
    {
        var runner = _runnerFor(path);
        var before = await ReadQuotedIndexRecordsAsync(runner, path, "--unmerged", indexFile, token);
        var result = await runner.RunAsync(path, args, LongTimeout, token, indexFile: indexFile);
        if (result.Success) return OperationOutcome.Done(result.StandardOutput);

        if (result.ExitCode == 1 && !result.TimedOut && !result.OutputTruncated)
        {
            try
            {
                var after = await ReadQuotedIndexRecordsAsync(runner, path, "--unmerged", indexFile, token);
                if (after.Except(before, StringComparer.Ordinal).Any())
                    return new OperationOutcome(true, (result.StandardOutput + "\n" + result.StandardError).Trim());
            }
            catch (GitOperationException) { /* Keep the original restore error if Git cannot read the index afterward. */ }
        }
        throw new GitOperationException(failure, result);
    }

    private async Task<string[]> ReadQuotedIndexRecordsAsync(IGitRunner runner, string path, string mode, string? index, CancellationToken token)
    {
        // Quoted paths preserve the exact filename bytes for comparison and round-trip through update-index.
        var result = await runner.RunAsync(path, ["--no-optional-locks", "-c", "core.quotePath=true", "ls-files", mode],
            LongTimeout, token, indexFile: index);
        Check(result, L.T("git.failedReadWorkingTree"));
        return result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    // ---- Shelf ----

    public async Task<IReadOnlyList<ShelfEntry>> GetShelvesAsync(string path, CancellationToken cancellationToken = default)
    {
        var folder = Path.Combine((await GitDirAsync(path, cancellationToken)).Windows, ShelfFolder);
        var entries = new List<ShelfEntry>();
        foreach (var directory in Directory.Exists(folder) ? Directory.GetDirectories(folder) : [])
        {
            var meta = Path.Combine(directory, "meta.json");
            if (!File.Exists(meta)) continue;
            try
            {
                var info = JsonSerializer.Deserialize<ShelfMeta>(await File.ReadAllTextAsync(meta, cancellationToken));
                if (info is not null && (info is { SnapshotOnly: true, Snapshot: not null } || File.Exists(Path.Combine(directory, "changes.patch"))))
                    entries.Add(new ShelfEntry(Path.GetFileName(directory), info.Name, info.Date, info.Files ?? [], info.BaseCommit));
            }
            catch (JsonException) { }
        }
        await AddRecoveredMergeAutostashesAsync(path, entries, cancellationToken);
        return entries.OrderByDescending(e => e.Date).ToList();
    }

    private sealed record ShelfMeta(string Name, DateTimeOffset Date, List<string>? Files, string? BaseCommit,
        string? Snapshot = null, bool SnapshotOnly = false);

    private sealed record ShelfCapture(string? Head, byte[] WorkingPatch, byte[] IndexPatch, byte[] TrackedPatch, byte[] UntrackedPatch);

    /// <summary>
    /// Captures selected working changes and preserves a separate index revision when one exists.
    /// </summary>
    public async Task<ShelfEntry> ShelveAsync(string path, string name, IReadOnlyList<WorkingChange> changes, CancellationToken cancellationToken = default)
    {
        if (changes.Count == 0) throw new ArgumentException(L.T("changes.nothingSelected"));
        var files = CommitCommands.PathsIncludingRenameSources(changes).ToHashSet(StringComparer.Ordinal);
        var selected = changes.Select(ShelfPathIdentity).ToHashSet();
        var gitDir = await GitDirAsync(path, cancellationToken);
        var id = Guid.NewGuid().ToString("N");
        var root = Path.Combine(gitDir.Windows, ShelfFolder);
        var (scratch, nativeScratch) = OperationScratchPaths(gitDir, "branches-shelf-" + id);
        var draft = Path.Combine(scratch, "entry");
        var runner = _runnerFor(path);
        var realIndex = Path.Combine(gitDir.Windows, "index");
        FileStream? indexLock = null;
        var indexPublished = false;
        string? pinned = null;
        var published = false;
        try
        {
            Directory.CreateDirectory(draft);
            var current = await ReadSelectedChangesAsync();
            var first = await CaptureShelfAsync(runner, path, gitDir.Windows, scratch, nativeScratch, current, files, cancellationToken);
            if (first.WorkingPatch.Length == 0 && first.IndexPatch.Length == 0) throw new InvalidOperationException(L.T("stash.shelfChanged"));
            var firstWorktree = await ReadShelfWorktreeAsync(path, files, cancellationToken);

            await File.WriteAllBytesAsync(Path.Combine(draft, "changes.patch"), first.WorkingPatch, cancellationToken);
            if (first.IndexPatch.Length > 0)
                await File.WriteAllBytesAsync(Path.Combine(draft, "index.patch"), first.IndexPatch, cancellationToken);
            if (first.UntrackedPatch.Length > 0)
            {
                await File.WriteAllBytesAsync(Path.Combine(scratch, "tracked.patch"), first.TrackedPatch, cancellationToken);
                await File.WriteAllBytesAsync(Path.Combine(scratch, "untracked.patch"), first.UntrackedPatch, cancellationToken);
            }
            var snapshot = await CreateShelfSnapshotAsync(runner, path, nativeScratch, first, cancellationToken);

            var entry = new ShelfEntry(id, string.IsNullOrWhiteSpace(name) ? L.T("stash.defaultShelfName") : name.Trim(),
                DateTimeOffset.Now, changes.Select(c => c.Path).Distinct(StringComparer.Ordinal).ToList(), first.Head);
            var meta = new ShelfMeta(entry.Name, entry.Date, entry.Files.ToList(), first.Head, snapshot);
            await File.WriteAllTextAsync(Path.Combine(draft, "meta.json"), JsonSerializer.Serialize(meta), cancellationToken);
            Directory.CreateDirectory(root);
            cancellationToken.ThrowIfCancellationRequested();
            await RequireAsync(path, ["update-ref", ShelfRef(id), snapshot, new string('0', snapshot.Length)],
                L.T("git.failedGetFileChanges"), CancellationToken.None);
            pinned = snapshot;

            indexLock = new FileStream(realIndex + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None);
            current = await ReadSelectedChangesAsync();
            var latest = await CaptureShelfAsync(runner, path, gitDir.Windows, scratch, nativeScratch, current, files, cancellationToken);
            if (first.Head != latest.Head || !first.WorkingPatch.AsSpan().SequenceEqual(latest.WorkingPatch)
                || !first.IndexPatch.AsSpan().SequenceEqual(latest.IndexPatch)
                || !first.TrackedPatch.AsSpan().SequenceEqual(latest.TrackedPatch)
                || !first.UntrackedPatch.AsSpan().SequenceEqual(latest.UntrackedPatch))
                throw new InvalidOperationException(L.T("stash.shelfChanged"));
            if (await ReadCommitHeadAsync(path, cancellationToken) != first.Head)
                throw new InvalidOperationException(L.T("stash.shelfChanged"));

            const string rollbackName = "rollback-index";
            var rollbackIndex = Path.Combine(scratch, rollbackName);
            if (File.Exists(realIndex)) File.Copy(realIndex, rollbackIndex);
            var shared = await RequireAsync(path, ["rev-parse", "--shared-index-path"], L.T("git.failedReadWorkingTree"), cancellationToken);
            var latestWorktree = await ReadShelfWorktreeAsync(path, files, cancellationToken);
            if (!firstWorktree.SequenceEqual(latestWorktree)) throw new InvalidOperationException(L.T("stash.shelfChanged"));

            // A failed rollback may have removed some changes, so retain the shelf once rollback begins.
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(draft, Path.Combine(root, id));
            published = true;
            var untracked = current.Where(change => change.IsUntracked).Select(change => change.Path).ToHashSet(StringComparer.Ordinal);
            foreach (var (file, version) in latestWorktree.Where(file => untracked.Contains(file.Path)))
                await RemoveArchivedUntrackedFileAsync(path, file, version, cancellationToken);

            var tracked = CommitCommands.PathsIncludingRenameSources(current.Where(change => !change.IsUntracked))
                .Distinct(StringComparer.Ordinal).ToList();
            if (tracked.Count > 0)
            {
                var nativeRollback = nativeScratch + "/" + rollbackName;
                var command = first.Head is { } head
                    ? new[] { "restore", "--source=" + head, "--staged", "--worktree" }
                    : new[] { "rm", "--quiet", "--force" };
                await RunCommitIndexInputAsync(runner, path, nativeRollback,
                    ["--literal-pathspecs", .. command, "--pathspec-from-file=-", "--pathspec-file-nul"], JoinPaths(tracked), cancellationToken);
                if (!string.IsNullOrWhiteSpace(shared.StandardOutput)) await RestoreSplitIndexAsync(runner, path, nativeRollback);
                await PublishIndexAsync(rollbackIndex, realIndex, indexLock);
                indexPublished = true;
            }
            return entry;
        }
        finally
        {
            await CleanupShelfCreationAsync(path, id, scratch, indexLock, indexPublished, published ? null : pinned);
        }

        async Task<IReadOnlyList<WorkingChange>> ReadSelectedChangesAsync()
        {
            var live = (await GetWorkingChangesAsync(path, cancellationToken)).Where(change =>
                files.Contains(change.Path) || change.OldPath is { } old && files.Contains(old)).ToList();
            if (live.Any(change => change.IsConflicted) || !selected.SetEquals(live.Select(ShelfPathIdentity)))
                throw new InvalidOperationException(L.T("stash.shelfChanged"));

            var capturedUntracked = live.Where(change => change.IsUntracked).Select(change => change.Path).ToHashSet(StringComparer.Ordinal);
            var removedFromIndex = live.Where(change => change.Index == 'D').Select(change => change.Path)
                .Concat(live.Where(change => change.Index == 'R').Select(change => change.OldPath).OfType<string>());
            if (removedFromIndex.Any(file => !capturedUntracked.Contains(file) && ShelfFileAttributes(path, file) is not null))
                throw new InvalidOperationException(L.T("stash.shelfChanged"));
            return live;
        }
    }

    private static (string Path, string? OldPath, bool Untracked) ShelfPathIdentity(WorkingChange change) =>
        (change.Path, change.OldPath, change.IsUntracked);

    private async Task CleanupShelfCreationAsync(string path, string id, string scratch, FileStream? indexLock,
        bool indexPublished, string? unpublishedSnapshot)
    {
        try
        {
            if (indexLock is not null)
            {
                indexLock.Dispose();
                if (!indexPublished) File.Delete(indexLock.Name);
            }
            if (unpublishedSnapshot is not null)
            {
                // A transient ref lock can outlive cancellation. Never delete a replacement snapshot.
                string[] remove = ["update-ref", "-d", ShelfRef(id), unpublishedSnapshot];
                var result = await RunAsync(path, remove, _timeout, CancellationToken.None);
                if (!result.Success && !result.TimedOut)
                    result = await RunAsync(path, remove, _timeout, CancellationToken.None);
                if (!result.Success) AppLog.Write($"Could not remove {ShelfRef(id)} in {path}: {result.StandardError}");
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or GitOperationException)
        {
            AppLog.Write(error);
        }
        finally
        {
            DeleteOperationScratch(scratch);
        }
    }

    private static string ShelfRef(string id) => "refs/branches/shelves/" + id;

    private async Task<ShelfCapture> CaptureShelfAsync(IGitRunner runner, string path, string gitDir, string scratch,
        string nativeScratch, IReadOnlyList<WorkingChange> changes, IReadOnlyCollection<string> files, CancellationToken token)
    {
        var head = await ReadCommitHeadAsync(path, token);
        var baseline = head ?? await ShelfEmptyTreeAsync(runner, path, token);
        var originalIndex = Path.Combine(gitDir, "index");
        var temporary = Path.Combine(scratch, "capture-index");
        File.Delete(temporary);
        if (File.Exists(originalIndex)) File.Copy(originalIndex, temporary);
        var nativeIndex = nativeScratch + "/capture-index";
        var index = await ReadShelfDiffAsync(runner, path, nativeIndex, ["--cached"], baseline, files, token);
        var tracked = await ReadShelfDiffAsync(runner, path, nativeIndex, [], baseline, files, token);
        var untracked = changes.Where(change => change.IsUntracked).Select(change => change.Path).ToList();
        if (untracked.Count == 0) return new ShelfCapture(head, tracked, index, tracked, []);

        await RunCommitIndexInputAsync(runner, path, nativeIndex,
            ["--literal-pathspecs", "add", "--intent-to-add", "--pathspec-from-file=-", "--pathspec-file-nul"], JoinPaths(untracked), token);
        var working = await ReadShelfDiffAsync(runner, path, nativeIndex, [], baseline, files, token);
        var emptyTree = head is null ? baseline : await ShelfEmptyTreeAsync(runner, path, token);
        var newFiles = await ReadShelfDiffAsync(runner, path, nativeIndex, [], emptyTree, untracked, token);
        return new ShelfCapture(head, working, index, tracked, newFiles);
    }

    private async Task<byte[]> ReadShelfDiffAsync(IGitRunner runner, string path, string index, string[] mode,
        string baseline, IReadOnlyCollection<string> files, CancellationToken token)
    {
        var result = await runner.RunBinaryAsync(path,
            ["--literal-pathspecs", "-c", "core.quotepath=false", "diff", .. mode, "--binary", "--no-color", "--no-ext-diff",
                "--no-textconv", "--no-renames", "--src-prefix=a/", "--dst-prefix=b/", baseline, "--", .. files],
            LongTimeout, token, MaxShelfPatchCharacters, indexFile: index);
        if (result.OutputTruncated) throw new InvalidOperationException(L.T("git.patchTooLarge"));
        Check(result.AsTextResult(), L.T("git.failedGetFileChanges"));
        return result.StandardOutput;
    }

    private static FileAttributes? ShelfFileAttributes(string root, string file)
    {
        try { return File.GetAttributes(ProjectFilesService.FullPath(root, file)); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private async Task<IReadOnlyList<(string Path, string? Version)>> ReadShelfWorktreeAsync(string path,
        IEnumerable<string> files, CancellationToken token)
    {
        var versions = new List<(string, string?)>();
        var regularFiles = new List<string>();
        foreach (var file in files.Order(StringComparer.Ordinal))
        {
            RequireShelfDirectoryParents(path, file);
            var attributes = ShelfFileAttributes(path, file);
            if (attributes is null) versions.Add((file, null));
            else if (attributes.Value.HasFlag(FileAttributes.ReparsePoint))
                versions.Add((file, "link:" + new FileInfo(ProjectFilesService.FullPath(path, file)).LinkTarget));
            else if (attributes.Value.HasFlag(FileAttributes.Directory))
                throw new InvalidOperationException(L.T("stash.shelfChanged"));
            else regularFiles.Add(file);
        }

        foreach (var batch in regularFiles.Chunk(32))
        {
            var hashes = await RequireAsync(path, ["hash-object", "--no-filters", "--", .. batch], L.T("stash.shelfChanged"), token);
            var values = hashes.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (values.Length != batch.Length) throw new InvalidOperationException(L.T("stash.shelfChanged"));
            versions.AddRange(batch.Zip(values, (file, value) => (file, (string?)value)));
        }
        return versions;
    }

    private async Task RemoveArchivedUntrackedFileAsync(string root, string file, string? version, CancellationToken token)
    {
        var original = ProjectFilesService.FullPath(root, file);
        var backup = Path.Combine(Path.GetDirectoryName(original)!, ".branches-shelf-" + Guid.NewGuid().ToString("N"));
        token.ThrowIfCancellationRequested();
        if (version is null || ShelfFileAttributes(root, file) is not { } attributes ||
            attributes.HasFlag(FileAttributes.Directory) && !attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException(L.T("stash.shelfChanged"));
        File.Move(original, backup);
        try
        {
            var relative = Path.GetRelativePath(root, backup).Replace(Path.DirectorySeparatorChar, '/');
            var archived = (await ReadShelfWorktreeAsync(root, [relative], token))[0];
            if (archived.Version != version) throw new InvalidOperationException(L.T("stash.shelfChanged"));
            File.Delete(backup);
        }
        catch (Exception ex)
        {
            try { File.Move(backup, original); }
            catch (Exception recoveryError) when (recoveryError is IOException or UnauthorizedAccessException)
            {
                throw new IOException(L.T("stash.shelfRecovery", backup), ex);
            }
            throw;
        }
    }

    private async Task<string> ShelfEmptyTreeAsync(IGitRunner runner, string path, CancellationToken token)
    {
        var result = await runner.RunWithInputAsync(path, ["hash-object", "-w", "-t", "tree", "--stdin"], "", _timeout, token);
        Check(result, L.T("git.failedGetFileChanges"));
        return result.StandardOutput.Trim();
    }

    private async Task<string> CreateShelfSnapshotAsync(IGitRunner runner, string path, string scratch,
        ShelfCapture capture, CancellationToken token)
    {
        var baseline = capture.Head ?? await CommitTreeAsync(await ShelfEmptyTreeAsync(runner, path, token), [], "Shelf base");
        var staged = await SnapshotTreeAsync("entry/index.patch", "staged-tree", capture.IndexPatch.Length > 0, baseline);
        var hasUntracked = capture.UntrackedPatch.Length > 0;
        var working = await SnapshotTreeAsync(hasUntracked ? "tracked.patch" : "entry/changes.patch", "working-tree", capture.TrackedPatch.Length > 0, baseline);
        var stagedCommit = await CommitTreeAsync(staged, [baseline], "Shelf index");
        // stash apply --index restores the working tree from this commit and the index from its second parent.
        var parents = new List<string> { baseline, stagedCommit };
        if (hasUntracked)
        {
            // Stash's third parent represents untracked files, including on an unborn branch.
            var newFiles = await SnapshotTreeAsync("untracked.patch", "untracked-tree", hasChanges: true, basis: "--empty");
            parents.Add(await CommitTreeAsync(newFiles, [], "Shelf untracked files"));
        }
        return await CommitTreeAsync(working, parents, "Shelf working tree");

        async Task<string> SnapshotTreeAsync(string patch, string indexName, bool hasChanges, string basis)
        {
            var index = scratch + "/" + indexName;
            await RunIndexAsync(["read-tree", basis], index);
            if (hasChanges) await RunIndexAsync(["apply", "--cached", "--whitespace=nowarn", scratch + "/" + patch], index);
            return (await RunIndexAsync(["write-tree"], index)).StandardOutput.Trim();
        }

        Task<string> CommitTreeAsync(string tree, IReadOnlyList<string> parents, string message) =>
            CommitShelfTreeAsync(runner, path, tree, parents, message, token);

        async Task<GitResult> RunIndexAsync(IReadOnlyList<string> args, string? index)
        {
            var result = await runner.RunAsync(path, args, LongTimeout, token, indexFile: index);
            Check(result, L.T("git.failedGetFileChanges"));
            return result;
        }
    }

    private async Task<string> CommitShelfTreeAsync(IGitRunner runner, string path, string tree,
        IReadOnlyList<string> parents, string message, CancellationToken token)
    {
        var args = new List<string> { "-c", "user.name=Branches", "-c", "user.email=branches@localhost", "commit-tree", tree };
        foreach (var parent in parents) args.AddRange(["-p", parent]);
        args.AddRange(["-m", message]);
        var result = await runner.RunAsync(path, args, LongTimeout, token);
        Check(result, L.T("git.failedGetFileChanges"));
        return result.StandardOutput.Trim();
    }

    /// <summary>
    /// Unshelve restores both index and working-tree versions from a snapshot when present.
    /// Patch-only entries use the original unstaged restoration behavior.
    /// </summary>
    public async Task<OperationOutcome> UnshelveAsync(string path, string id, bool remove, CancellationToken cancellationToken = default)
    {
        if (TryParseMergeAutostashShelf(id, out var operation, out var retained))
            return await RestoreMergeAutostashAsync(path, id, operation, retained, remove, cancellationToken);
        var gitDir = await GitDirAsync(path, cancellationToken);
        var folder = ShelfPath(gitDir.Windows, id);
        var meta = await ReadShelfMetaAsync(folder, cancellationToken);
        var patch = Path.Combine(folder, "changes.patch");
        if (meta is not { SnapshotOnly: true, Snapshot: not null })
        {
            if (!File.Exists(patch)) throw new InvalidOperationException(L.T("stash.shelfNotFound", id));
            // Check the size before applying: rejection must not leave a partially restored shelf entry.
            await ReadShelfPatchAsync(patch, cancellationToken);
        }
        if (meta?.Snapshot is { } snapshot)
            return await RestoreShelfSnapshotAsync(path, folder, id, snapshot, remove, ["--index"], cancellationToken);

        var applied = await ApplyLegacyShelfAsync(path, gitDir, NativeShelfPatch(gitDir.Native, id), cancellationToken);
        if (remove && !applied.HasConflicts && !cancellationToken.IsCancellationRequested)
            await DeleteShelfEntryAsync(path, folder, id, snapshot: null, CancellationToken.None);
        return applied;
    }

    private async Task<OperationOutcome> RestoreShelfSnapshotAsync(string path, string folder, string id, string snapshot,
        bool remove, string[] options, CancellationToken token)
    {
        await RequirePinnedShelfAsync(path, id, snapshot, token);
        var outcome = await ApplyShelfSnapshotWithPublicationAsync(path, id, snapshot, options, token);
        if (remove && !outcome.HasConflicts)
            await DeleteShelfEntryAsync(path, folder, id, snapshot, token);
        return outcome;
    }

    private async Task<OperationOutcome> ApplyShelfSnapshotWithPublicationAsync(string path, string id, string snapshot, string[] options,
        CancellationToken token)
    {
        var failure = L.T("stash.failedUnshelve");
        var git = await GitDirAsync(path, token);
        var name = "branches-shelf-restore-" + Guid.NewGuid().ToString("N");
        var (scratch, native) = OperationScratchPaths(git, name);
        var (shadow, privateIndex, nativeIndex) = PrivateWorktreePaths(scratch, native);
        var index = Path.Combine(git.Windows, "index");
        var indexLock = File.Open(index + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var published = false;
        try
        {
            Directory.CreateDirectory(scratch);
            if (File.Exists(index)) File.Copy(index, privateIndex);
            var head = await ReadCommitTargetAsync(path, token);
            var (writes, deletes, untracked) = await ReadShelfRestorePathsAsync(path, snapshot, failure, token);
            await CheckShelfRestorePathsAsync(path, writes, deletes, untracked, token);
            var tracked = await ReadPublicationIndexPathsAsync(path, nativeIndex, failure, token);
            var captured = await CapturePublicationPathsAsync(path, shadow, writes.Concat(deletes).Concat(untracked).Concat(tracked), token);
            await CheckShelfRestorePathsAsync(path, writes, deletes, untracked, token);
            var filters = await CheckoutFilterCommandsAsync(path, failure, token);
            var outcome = await RunStashRestoreAsync(path,
                ["--work-tree=" + native + "/worktree", .. filters, "-c", "submodule.recurse=false", "stash", "apply", .. options, snapshot],
                failure, token, nativeIndex);
            var changedIndex = File.Exists(privateIndex) && await IndexChangedAsync(index, privateIndex);
            if (changedIndex)
            {
                var shared = await RequireAsync(path, ["rev-parse", "--shared-index-path"], failure, token);
                if (GitRecords.RemoveFinalLineFeed(shared.StandardOutput).Length > 0)
                    await RestoreSplitIndexAsync(_runnerFor(path), path, nativeIndex);
            }
            token.ThrowIfCancellationRequested();
            await PublishOperationWorktreeAsync(path, shadow, head, captured, async () =>
            {
                await RequirePinnedShelfAsync(path, id, snapshot, CancellationToken.None);
                if (!changedIndex) return;
                await PublishIndexAsync(privateIndex, index, indexLock);
                published = true;
            });
            return outcome;
        }
        finally
        {
            indexLock.Dispose();
            if (!published) File.Delete(indexLock.Name);
            DeleteOperationScratch(scratch);
        }
    }

    private async Task RequirePinnedShelfAsync(string path, string id, string snapshot, CancellationToken token)
    {
        if (TryParseMergeAutostashShelf(id, out var operation, out var retained) && retained == snapshot)
        {
            await RequireRetainedMergeAutostashAsync(path, id, operation, snapshot, token);
            return;
        }
        RequireHash(snapshot);
        var pinned = await RequireAsync(path, ["rev-parse", "--verify", ShelfRef(id)], L.T("stash.shelfNotFound", id), token);
        if (!string.Equals(snapshot, pinned.StandardOutput.Trim(), StringComparison.Ordinal))
            throw new InvalidOperationException(L.T("stash.shelfNotFound", id));
    }

    private async Task<(HashSet<string> Writes, HashSet<string> Deletes, string[] Untracked)> ReadShelfRestorePathsAsync(
        string path, string snapshot, string failure, CancellationToken token)
    {
        var basis = snapshot + "^1";
        var staged = snapshot + "^2";
        var writes = (await ChangedPathsAsync(basis, snapshot, "AMT"))
            .Concat(await ChangedPathsAsync(basis, staged, "AMT")).ToHashSet(CheckoutPathComparer(path));
        var deletes = (await ChangedPathsAsync(basis, snapshot, "D")).ToHashSet(StringComparer.Ordinal);
        var ancestry = await RequireAsync(path, ["rev-list", "--parents", "-n", "1", snapshot], failure, token);
        var commits = ancestry.StandardOutput.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var incoming = commits.Length < 4 ? Array.Empty<string>() : await ReadShelfTreePathsAsync(path, commits[3], failure, token);
        return (writes, deletes, incoming);

        async Task<string[]> ChangedPathsAsync(string from, string to, string filter) =>
            (await ReadShelfPathOutputAsync(path, ["diff-tree", "-r", "--no-commit-id", "--no-renames", "--name-only",
                "--diff-filter=" + filter, "-z", from, to], failure, token)).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private async Task<string[]> ReadShelfTreePathsAsync(string path, string commit, string failure, CancellationToken token) =>
        (await ReadShelfPathOutputAsync(path, ["ls-tree", "-r", "-z", "--name-only", commit], failure, token))
        .Split('\0', StringSplitOptions.RemoveEmptyEntries);

    private async Task CheckShelfRestorePathsAsync(string path, HashSet<string> writes, HashSet<string> deletes, string[] incoming,
        CancellationToken token)
    {
        HashSet<string>? tracked = null;
        var cleanRemovals = new Dictionary<string, bool>(StringComparer.Ordinal);
        await CheckShelfUntrackedObstructionsAsync(path, writes, token);
        foreach (var file in writes) await HasParentToReplaceAsync(file);
        foreach (var file in incoming)
        {
            if (await HasParentToReplaceAsync(file)) continue;
            if (ShelfFileAttributes(path, file) is not { } attributes) continue;
            // A clean tracked file may be removed by the tracked patch and recreated by the third parent.
            if (!attributes.HasFlag(FileAttributes.Directory) && await WillRemoveCleanFileAsync(file)) continue;
            throw new InvalidOperationException(L.T("stash.shelfObstruction", file));
        }

        async Task<bool> HasParentToReplaceAsync(string file)
        {
            foreach (var parent in ParentPaths(file).Reverse())
            {
                if (ShelfFileAttributes(path, parent) is not { } attributes ||
                    (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory) continue;
                if (await WillRemoveCleanFileAsync(parent)) return true;
                throw new InvalidOperationException(L.T("stash.shelfObstruction", parent));
            }
            return false;
        }

        async Task<bool> WillRemoveCleanFileAsync(string file)
        {
            if (cleanRemovals.TryGetValue(file, out var checkedPath)) return checkedPath;
            // Match a deletion exactly even on hosts with case-insensitive filesystem comparisons.
            if (!deletes.Contains(file)) return false;
            if (tracked is null)
            {
                var head = await ReadCommitHeadAsync(path, token);
                tracked = head is null ? new HashSet<string>(StringComparer.Ordinal)
                    : (await ReadShelfTreePathsAsync(path, head, L.T("stash.failedUnshelve"), token)).ToHashSet(StringComparer.Ordinal);
            }
            if (!tracked.Contains(file)) return false;
            var clean = await RunAsync(path, ["--literal-pathspecs", "diff", "--quiet", "HEAD", "--", file], _timeout, token);
            cleanRemovals.Add(file, clean.Success);
            return clean.Success;
        }
    }

    private async Task CheckShelfUntrackedObstructionsAsync(string path, HashSet<string> writes, CancellationToken token,
        string? indexFile = null, IReadOnlySet<string>? archived = null, string? checkoutFailure = null, bool suppressFsMonitor = false)
    {
        if (writes.Count == 0) return;
        var directories = writes.SelectMany(ParentPaths).ToHashSet(writes.Comparer);
        // Include ignored files and nested repositories. Git's directory transition may remove ignored files.
        string[] listUntracked = suppressFsMonitor ? ["-c", "core.fsmonitor=false", "ls-files", "--others", "-z"] :
            ["ls-files", "--others", "-z"];
        var local = await ReadShelfPathOutputAsync(path, listUntracked, L.T("stash.failedUnshelve"), token, indexFile);
        foreach (var record in local.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var file = record.TrimEnd('/');
            if (!record.EndsWith('/') && archived?.Contains(file) == true) continue;
            if (!writes.Contains(file) && !directories.Contains(file) && !ParentPaths(file).Any(writes.Contains)) continue;
            if (checkoutFailure is not null)
                throw new GitOperationException(checkoutFailure,
                    new GitResult(false, "", $"Untracked working tree files would be overwritten by checkout:\n\t{file}", 1));
            throw new InvalidOperationException(L.T("stash.shelfObstruction", file));
        }
    }

    private static void RequireShelfDirectoryParents(string path, string file)
    {
        foreach (var parent in ParentPaths(file).Reverse())
        {
            if (ShelfFileAttributes(path, parent) is { } attributes &&
                (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new InvalidOperationException(L.T("stash.shelfObstruction", parent));
        }
    }

    public async Task DeleteShelfAsync(string path, string id, CancellationToken cancellationToken = default)
    {
        if (TryParseMergeAutostashShelf(id, out var operation, out var retained))
        {
            await DeleteMergeAutostashAsync(path, id, operation, retained, cancellationToken);
            return;
        }
        var folder = ShelfPath((await GitDirAsync(path, cancellationToken)).Windows, id);
        if (!Directory.Exists(folder)) return;
        var meta = await ReadShelfMetaAsync(folder, cancellationToken);
        await DeleteShelfEntryAsync(path, folder, id, meta?.Snapshot, cancellationToken);
    }

    private async Task DeleteShelfEntryAsync(string path, string folder, string id, string? snapshot, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var shelfRoot = Path.GetDirectoryName(folder)!;
        var pending = Path.Combine(Path.GetDirectoryName(shelfRoot)!, "branches-shelf-delete-" + Guid.NewGuid().ToString("N"));
        Directory.Move(folder, pending);
        try
        {
            if (snapshot is not null)
            {
                RequireHash(snapshot);
                var reference = ShelfRef(id);
                var result = await RunAsync(path, ["update-ref", "-d", reference, snapshot], _timeout, CancellationToken.None);
                if (!result.Success)
                {
                    var remaining = await RunAsync(path, ["rev-parse", "--verify", "--quiet", reference], _timeout, CancellationToken.None);
                    if (remaining.ExitCode != 1 || remaining.TimedOut || remaining.StandardError.Length != 0)
                        Check(result, L.T("stash.shelfNotFound", id));
                }
            }
        }
        catch
        {
            Directory.Move(pending, folder);
            throw;
        }
        Directory.Delete(pending, recursive: true);
    }

    private static async Task<ShelfMeta?> ReadShelfMetaAsync(string folder, CancellationToken token)
    {
        var file = Path.Combine(folder, "meta.json");
        return File.Exists(file) ? JsonSerializer.Deserialize<ShelfMeta>(await File.ReadAllTextAsync(file, token)) : null;
    }

    /// <summary>Per-file changes in a shelf entry for preview.</summary>
    public async Task<IReadOnlyList<(ChangedFile File, DiffDocument Diff)>> GetShelfChangesAsync(string path, string id, CancellationToken cancellationToken = default)
    {
        if (TryParseMergeAutostashShelf(id, out var operation, out var retained))
        {
            var common = await GetMergeAutostashCommonDirectoryAsync(path, cancellationToken);
            if (!TryOpenMergeAutostashLease(common, operation, create: false, out var lease))
                throw new InvalidOperationException(L.T("stash.shelfNotFound", id));
            using (lease)
                return await GetCheckoutShelfChangesAsync(path, id, retained, cancellationToken);
        }
        var gitDir = await GitDirAsync(path, cancellationToken);
        var folder = ShelfPath(gitDir.Windows, id);
        if (await ReadShelfMetaAsync(folder, cancellationToken) is { SnapshotOnly: true, Snapshot: { } snapshot })
            return await GetCheckoutShelfChangesAsync(path, id, snapshot, cancellationToken);
        var patch = Path.Combine(folder, "changes.patch");
        if (!File.Exists(patch)) throw new InvalidOperationException(L.T("stash.shelfNotFound", id));
        var result = await ReadShelfChangesAsync(path, patch, NativeShelfPatch(gitDir.Native, id), cancellationToken);
        var stagedPatch = Path.Combine(folder, "index.patch");
        if (File.Exists(stagedPatch))
        {
            var staged = await ReadShelfChangesAsync(path, stagedPatch, NativeShelfPatch(gitDir.Native, id, "index.patch"), cancellationToken);
            var shown = result.Select(file => file.File.Path).ToHashSet(StringComparer.Ordinal);
            result.AddRange(staged.Where(file => !shown.Contains(file.File.Path)));
        }
        return result;
    }

    private async Task<List<(ChangedFile File, DiffDocument Diff)>> ReadShelfChangesAsync(string path, string patch, string nativePatch,
        CancellationToken cancellationToken)
    {
        var text = await ReadShelfPatchAsync(patch, cancellationToken, MaxDiffCharacters);
        var blocks = SplitPatch(text).ToList();
        if (blocks.Count == 0) return [];
        var files = await GetShelfPatchFilesAsync(path, nativePatch, cancellationToken);
        if (files.Count != blocks.Count) throw new InvalidOperationException(L.T("git.failedGetFileChanges"));

        var result = new List<(ChangedFile, DiffDocument)>();
        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            var kind = block.Contains("\nnew file mode", StringComparison.Ordinal) ? ChangeKind.Added
                : block.Contains("\ndeleted file mode", StringComparison.Ordinal) ? ChangeKind.Deleted
                : ChangeKind.Modified;
            result.Add((new ChangedFile(kind, files[i]), UnifiedDiffParser.Parse(block)));
        }
        return result;
    }

    private static string NativeShelfPatch(string gitDir, string id, string name = "changes.patch") =>
        gitDir.TrimEnd('/', '\\') + "/" + ShelfFolder + "/" + id + "/" + name;

    private async Task<IReadOnlyList<string>> GetShelfPatchFilesAsync(string path, string nativePatch, CancellationToken token)
    {
        // Git reports the path of each patch entry in file order, using NUL so names can contain tabs and newlines.
        var stats = await RequireAsync(path, ["apply", "--numstat", "-z", "--", nativePatch], L.T("git.failedGetFileChanges"), token, LongTimeout);
        return stats.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(record => record.Split('\t', 3)[2]).ToList();
    }

    private static async Task<string> ReadShelfPatchAsync(string path, CancellationToken token, int maxCharacters = MaxShelfPatchCharacters)
    {
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = new StringBuilder();
        var buffer = new char[8192];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token)) > 0)
        {
            if (count > maxCharacters - text.Length)
                throw new InvalidOperationException(L.T("git.patchTooLarge"));
            text.Append(buffer, 0, count);
        }
        return text.ToString();
    }

    /// <summary>A shelf identifier must be a directory name without path components to prevent escaping .git.</summary>
    private static string ShelfPath(string gitDir, string id)
    {
        if (id.Length == 0 || id.IndexOfAny(['/', '\\', ':']) >= 0 || id.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException(L.T("stash.shelfNotFound", id));
        return Path.Combine(gitDir, ShelfFolder, id);
    }

    private static IEnumerable<string> SplitPatch(string text)
    {
        var start = text.IndexOf("diff --git ", StringComparison.Ordinal);
        while (start >= 0)
        {
            var next = text.IndexOf("\ndiff --git ", start + 1, StringComparison.Ordinal);
            yield return next < 0 ? text[start..] : text[start..(next + 1)];
            start = next < 0 ? -1 : next + 1;
        }
    }
}
