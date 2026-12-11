using System.Text;
using System.Text.Json;
using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

public sealed partial class GitService
{
    private sealed record CheckoutTrees(string Working, string Index, string? Untracked);

    /// <summary>Archives a worktree without creating or consuming an entry in the shared stash.</summary>
    public async Task<ShelfEntry?> CreateCheckoutShelfAsync(string path, string name, CancellationToken token = default)
    {
        var gitDir = await GitDirAsync(path, token);
        var id = Guid.NewGuid().ToString("N");
        var root = Path.Combine(gitDir.Windows, ShelfFolder);
        var scratch = Path.Combine(gitDir.Windows, "branches-checkout-" + id);
        var nativeScratch = gitDir.Native.TrimEnd('/', '\\') + "/branches-checkout-" + id;
        var draft = Path.Combine(scratch, "entry");
        var index = Path.Combine(gitDir.Windows, "index");
        var runner = _runnerFor(path);
        var failure = L.T("git.failedStashLocalChanges");
        FileStream? indexLock = null;
        string? pinned = null;
        var published = false;
        var indexPublished = false;
        try
        {
            Directory.CreateDirectory(draft);
            indexLock = new FileStream(index + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var target = await ReadCommitTargetAsync(path, token);
            var head = target.Commit ?? throw new InvalidOperationException(failure);
            var baseTree = await ResolveTreeAsync(head);
            var shared = await GitAsync(["rev-parse", "--shared-index-path"]);
            var checkoutIndex = nativeScratch + "/checkout-index";
            var checkoutIndexFile = Path.Combine(scratch, "checkout-index");

            var untracked = await ReadUntrackedAsync();
            // Git filters may map different raw versions to the same blob. Record the raw original before a filter can run.
            var archives = new Dictionary<string, CheckoutPathState>(StringComparer.Ordinal);
            foreach (var file in untracked)
            {
                token.ThrowIfCancellationRequested();
                RequireShelfDirectoryParents(path, file);
                var fullPath = ProjectFilesService.FullPath(path, file);
                var version = await InspectCheckoutPathAsync(fullPath, null, descend: false);
                if (version.Count != 1 || (version[0].Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory)
                    throw CheckoutWorktreeChanged();
                archives.Add(file, version[0]);
            }
            var useIndexCapture = false;
            foreach (var links in archives.Where(item => item.Value.Attributes.HasFlag(FileAttributes.ReparsePoint))
                .Select(item => item.Key).Chunk(32))
            {
                var directories = await ReadShelfPathOutputAsync(path,
                    ["--literal-pathspecs", "ls-tree", "-d", "-z", "--name-only", head, "--", .. links], failure, token);
                if (directories.Length == 0) continue;
                useIndexCapture = true;
                break;
            }
            var first = await CaptureTreesAsync();
            var staged = await ReadCheckoutTreeChangesAsync(path, baseTree, first.Index, token);
            if (!useIndexCapture)
            {
                var removed = staged.Where(change => change.After.IsDeleted)
                    .Select(change => change.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (staged.Any(change => change.Before.IsDeleted && removed.Contains(change.Path)))
                {
                    // Stash can read the old spelling through its alias and add it back alongside the new one.
                    useIndexCapture = true;
                    var recaptured = await CaptureTreesAsync();
                    if (recaptured.Index != first.Index) throw CheckoutWorktreeChanged();
                    first = recaptured;
                }
            }
            var working = await ReadCheckoutTreeChangesAsync(path, baseTree, first.Working, token);
            if (staged.Length == 0 && working.Length == 0 && untracked.Length == 0) return null;

            var trackedPaths = staged.Concat(working).Select(change => change.Path).Distinct(StringComparer.Ordinal).ToArray();
            var second = await CaptureTreesAsync();
            var latestUntracked = await ReadUntrackedAsync();
            if (first != second || !untracked.SequenceEqual(latestUntracked, StringComparer.Ordinal) ||
                await ReadCommitTargetAsync(path, token) != target)
                throw new InvalidOperationException(L.T("stash.shelfChanged"));

            var workingIndex = nativeScratch + "/working-index";
            if (working.Length > 0)
                await GitAsync(["read-tree", first.Working], workingIndex);
            if (staged.Length > 0)
            {
                await WriteCommitIndexEntriesAsync(runner, path, checkoutIndex,
                    staged.Select(change => (change.Path, change.Before)), token);
                if (shared.Length > 0) await RestoreSplitIndexAsync(runner, path, checkoutIndex);
            }

            var parents = new List<string> { head,
                await CommitShelfTreeAsync(runner, path, first.Index, [head], "Smart Checkout index", token) };
            if (first.Untracked is { } untrackedTree)
                parents.Add(await CommitShelfTreeAsync(runner, path, untrackedTree, [], "Smart Checkout untracked files", token));
            var snapshot = await CommitShelfTreeAsync(runner, path, first.Working, parents, name, token);
            var entry = new ShelfEntry(id, name, DateTimeOffset.Now, [.. trackedPaths.Union(untracked, StringComparer.Ordinal)], head);
            var meta = new ShelfMeta(entry.Name, entry.Date, entry.Files.ToList(), head, snapshot, SnapshotOnly: true);
            await File.WriteAllTextAsync(Path.Combine(draft, "meta.json"), JsonSerializer.Serialize(meta), token);
            Directory.CreateDirectory(root);
            token.ThrowIfCancellationRequested();
            await RequireAsync(path, ["update-ref", ShelfRef(id), snapshot, new string('0', snapshot.Length)], failure, CancellationToken.None);
            pinned = snapshot;
            if (await ReadCommitTargetAsync(path, token) != target)
                throw new InvalidOperationException(L.T("stash.shelfChanged"));

            token.ThrowIfCancellationRequested();
            Directory.Move(draft, Path.Combine(root, id));
            published = true;
            if (await ReadCommitTargetAsync(path, CancellationToken.None) != target)
                throw new InvalidOperationException(L.T("stash.shelfChanged"));
            if (working.Length > 0 || archives.Count > 0)
                await CleanCheckoutWorktreeAsync(path, scratch, nativeScratch, workingIndex, first.Working, target, working, failure,
                    archives, PublishCheckoutIndexAsync);
            else await PublishCheckoutIndexAsync();
            return entry;

            async Task PublishCheckoutIndexAsync()
            {
                if (await ReadCommitTargetAsync(path, CancellationToken.None) != target) throw CheckoutWorktreeChanged();
                if (staged.Length == 0) return;
                await PublishIndexAsync(checkoutIndexFile, index, indexLock);
                indexPublished = true;
            }

            async Task<string[]> ReadUntrackedAsync()
            {
                var output = await ReadShelfPathOutputAsync(path, ["ls-files", "--others", "--exclude-standard", "-z"], failure, token);
                var files = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
                // Git's clean step also leaves nested repositories alone.
                return files.Where(file => !file.EndsWith('/')).ToArray();
            }

            async Task<CheckoutTrees> CaptureTreesAsync()
            {
                File.Delete(checkoutIndexFile);
                if (File.Exists(index)) File.Copy(index, checkoutIndexFile);
                string stagedTree;
                string workingTree;
                if (useIndexCapture)
                {
                    // Update only the tracked paths of the staged index when deleted HEAD paths cannot be visited safely.
                    stagedTree = await GitAsync(["write-tree"], checkoutIndex);
                    const string captureName = "capture-index";
                    var captureIndex = nativeScratch + "/" + captureName;
                    File.Copy(checkoutIndexFile, Path.Combine(scratch, captureName), overwrite: true);
                    await GitAsync(["add", "--update", "--sparse"], captureIndex);
                    workingTree = await GitAsync(["write-tree"], captureIndex);
                }
                else
                {
                    var stash = await GitAsync(["-c", "user.name=Branches", "-c", "user.email=branches@localhost", "stash", "create"], checkoutIndex);
                    // Git can report no tracked changes when only the staged submodule pointer changed.
                    stagedTree = stash.Length == 0 ? await GitAsync(["write-tree"], checkoutIndex) : await ResolveTreeAsync(stash + "^2");
                    workingTree = stash.Length == 0 ? stagedTree : await ResolveTreeAsync(stash);
                }
                if (untracked.Length == 0) return new CheckoutTrees(workingTree, stagedTree, null);

                var untrackedIndex = nativeScratch + "/untracked-index";
                await GitAsync(["read-tree", "--empty"], untrackedIndex);
                await RunCommitIndexInputAsync(runner, path, untrackedIndex,
                    ["--literal-pathspecs", "add", "--force", "--sparse", "--pathspec-from-file=-", "--pathspec-file-nul"],
                    JoinPaths(untracked), token);
                return new CheckoutTrees(workingTree, stagedTree, await GitAsync(["write-tree"], untrackedIndex));
            }

            Task<string> ResolveTreeAsync(string revision) => GitAsync(["rev-parse", "--verify", revision + "^{tree}"]);

            async Task<string> GitAsync(IReadOnlyList<string> args, string? alternateIndex = null)
            {
                var result = await runner.RunAsync(path, args, LongTimeout, token, indexFile: alternateIndex);
                Check(result, failure);
                return result.StandardOutput.Trim();
            }
        }
        catch (Exception ex) when (published)
        {
            var detail = ex is GitOperationException git ? GitErrorFormatter.Describe(git).Details : ex.Message;
            throw new InvalidOperationException(L.T("operations.smartCheckoutShelfRecovery", name) + "\n\n" + detail, ex);
        }
        finally
        {
            try
            {
                if (indexLock is not null)
                {
                    indexLock.Dispose();
                    if (!indexPublished) File.Delete(indexLock.Name);
                }
                if (!published && pinned is not null)
                    await RunAsync(path, ["update-ref", "-d", ShelfRef(id), pinned], _timeout, CancellationToken.None);
            }
            finally
            {
                try { Directory.Delete(scratch, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    public async Task<OperationOutcome> RestoreCheckoutShelfAsync(string path, ShelfEntry entry, bool forceIndexRestore, CancellationToken token = default)
    {
        var folder = ShelfPath((await GitDirAsync(path, token)).Windows, entry.Id);
        var meta = await ReadShelfMetaAsync(folder, token);
        if (meta is not { Snapshot: { } snapshot, SnapshotOnly: true })
            throw new InvalidOperationException(L.T("stash.shelfNotFound", entry.Id));
        return await RestoreShelfSnapshotAsync(path, folder, entry.Id, snapshot, remove: true,
            forceIndexRestore ? ["--index"] : [], token);
    }

    private async Task<CommitIndexChange[]> ReadCheckoutTreeChangesAsync(string path, string from, string to, CancellationToken token)
    {
        var output = await ReadShelfPathOutputAsync(path,
            ["diff-tree", "-r", "--no-commit-id", "--raw", "--no-abbrev", "--no-renames", "--ignore-submodules=none", "-z", from, to],
            L.T("git.failedGetFileChanges"), token);
        return CommitIndexEntries.ReadChanges(output).ToArray();
    }

    private static readonly UTF8Encoding ShelfPathEncoding = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private async Task<string> ReadShelfPathOutputAsync(string path, IReadOnlyList<string> args, string failure,
        CancellationToken token, string? indexFile = null)
    {
        const int pathOutputLimit = 64 * 1024 * 1024;
        var result = await _runnerFor(path).RunBinaryAsync(path, args, LongTimeout, token, pathOutputLimit, indexFile);
        if (!result.Success) Check(result.AsTextResult(), failure);
        try { return ShelfPathEncoding.GetString(result.StandardOutput); }
        catch (DecoderFallbackException ex) { throw new InvalidOperationException(L.T("stash.shelfInvalidPathEncoding"), ex); }
    }

    private async Task<IReadOnlyList<(ChangedFile File, DiffDocument Diff)>> GetCheckoutShelfChangesAsync(
        string path, string id, string snapshot, CancellationToken token)
    {
        await RequirePinnedShelfAsync(path, id, snapshot, token);
        var ancestry = await RequireAsync(path, ["rev-list", "--parents", "-n", "1", snapshot], L.T("git.failedGetFileChanges"), token);
        var commits = ancestry.StandardOutput.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (commits.Length is not (3 or 4)) throw new InvalidOperationException(L.T("stash.shelfNotFound", id));
        var result = new List<(ChangedFile, DiffDocument)>();
        var shown = new HashSet<string>(StringComparer.Ordinal);
        await AddChangesAsync(commits[1], snapshot);
        await AddChangesAsync(commits[1], commits[2]);
        if (commits.Length == 4)
        {
            var empty = await ShelfEmptyTreeAsync(_runnerFor(path), path, token);
            await AddChangesAsync(empty, commits[3]);
        }
        return result;

        async Task AddChangesAsync(string from, string to)
        {
            foreach (var change in await ReadCheckoutTreeChangesAsync(path, from, to, token))
            {
                if (!shown.Add(change.Path)) continue;
                var kind = change.Before.IsDeleted ? ChangeKind.Added : change.After.IsDeleted ? ChangeKind.Deleted : ChangeKind.Modified;
                var file = new ChangedFile(kind, change.Path);
                // A pathspec for a file may also match its descendants during a file/directory transition.
                var filter = kind == ChangeKind.Added ? "A" : kind == ChangeKind.Deleted ? "D" : "MT";
                var patch = await RequireLimitedAsync(path,
                    ["--literal-pathspecs", "-c", "core.quotepath=false", "diff", "--no-color", "--no-ext-diff", "--no-textconv",
                        "--no-renames", "--submodule=short", "--diff-filter=" + filter, from, to, "--", file.Path],
                    MaxDiffCharacters, L.T("git.failedGetFileChanges"), token);
                var diff = patch.OutputTruncated ? new DiffDocument(false, [], IsTooLarge: true) : UnifiedDiffParser.Parse(patch.StandardOutput);
                result.Add((file, diff));
            }
        }
    }
}
