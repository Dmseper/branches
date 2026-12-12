using Branches.App.Git;

namespace Branches.App.Services;

public sealed partial class GitService
{
    // File APIs use the host path. Git in WSL needs the corresponding Linux path.
    private static (string Scratch, string Native) OperationScratchPaths((string Windows, string Native) git, string name) =>
        (Path.Combine(git.Windows, name), git.Native.TrimEnd('/', '\\') + "/" + name);

    private static (string Worktree, string Index, string NativeIndex) PrivateWorktreePaths(string scratch, string native) =>
        (Path.Combine(scratch, "worktree"), Path.Combine(scratch, "index"), native + "/index");

    private static void CopyIndexForPublication(string index, string originalIndex, string preparedIndex)
    {
        if (!File.Exists(index)) return;
        File.Copy(index, originalIndex);
        File.Copy(originalIndex, preparedIndex);
    }

    private async Task<Dictionary<string, CommitIndexStatus>> ReadCheckoutIndexAsync(string root, string nativeIndex,
        string failure, CancellationToken token)
    {
        // Read before snapshots without allowing an external fsmonitor hook to change the worktree.
        var stage = await ReadShelfPathOutputAsync(root, ["-c", "core.fsmonitor=false", "ls-files", "--stage", "-v", "-z"],
            failure, token, nativeIndex);
        return CommitIndexEntries.ReadCheckoutIndex(stage);
    }

    private static async Task<List<(string Path, byte[]? Contents)>> ReadReftableGenerationsAsync(string commonDirectory, string gitDirectory)
    {
        var generations = new List<(string Path, byte[]? Contents)>();
        foreach (var directory in new[] { commonDirectory, gitDirectory }.Distinct(PathUtil.Comparer))
        {
            var generation = Path.Combine(directory, "reftable", "tables.list");
            generations.Add((generation, await File.ReadAllBytesAsync(generation)));
        }
        return generations;
    }

    private static async Task<byte[]?> ReadGitFileAsync(string file, CancellationToken token)
    {
        try
        {
            await using var input = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var bytes = new MemoryStream();
            await input.CopyToAsync(bytes, token);
            return bytes.ToArray();
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static async Task<bool> GitFileMatchesAsync(string file, byte[]? expected, CancellationToken token)
    {
        var actual = await ReadGitFileAsync(file, token);
        return expected is null ? actual is null : actual is not null && expected.AsSpan().SequenceEqual(actual);
    }

    private static async Task<bool> GitFilesMatchAsync(IEnumerable<(string Path, byte[]? Contents)> snapshots, CancellationToken token)
    {
        foreach (var (path, contents) in snapshots)
            if (!await GitFileMatchesAsync(path, contents, token)) return false;
        return true;
    }

    private async Task<string[]> ReadPublicationIndexPathsAsync(string root, string nativeIndex, string failure, CancellationToken token)
    {
        var records = await ReadShelfPathOutputAsync(root, ["ls-files", "--stage", "-z"], failure, token, nativeIndex);
        return records.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(record => !record.StartsWith("160000 ", StringComparison.Ordinal))
            .Select(record => record[(record.IndexOf('\t') + 1)..]).ToArray();
    }

    private static async Task<List<CheckoutWorktreePath>> CapturePublicationPathsAsync(string root, string shadow,
        IEnumerable<string> candidates, CancellationToken token)
    {
        var comparer = CheckoutPathComparer(root);
        var paths = new HashSet<string>(comparer);
        var aliases = new HashSet<string>(comparer);
        Directory.CreateDirectory(shadow);
        foreach (var candidate in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (candidate.Split('/').Any(part => part is "" or "." or ".." || part.Equals(".git", StringComparison.OrdinalIgnoreCase)))
                throw CheckoutWorktreeChanged();
            var path = candidate;
            foreach (var parent in ParentPaths(candidate).Reverse())
            {
                if (ShelfFileAttributes(root, parent) is { } attributes &&
                    (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory) continue;
                // Capture the entire missing or obstructing parent so the result can install its replacement as one path.
                path = parent;
                break;
            }
            if (paths.TryGetValue(path, out var previous) && previous != path) aliases.Add(path);
            paths.Add(path);
        }

        var publication = new List<CheckoutWorktreePath>();
        foreach (var path in paths.Where(path => !ParentPaths(path).Any(paths.Contains)).Order(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            RequireShelfDirectoryParents(root, path);
            var trackSpelling = aliases.Contains(path);
            var spelling = trackSpelling ? CheckoutSpelling(root, path) : path;
            var original = ProjectFilesService.FullPath(root, spelling);
            var prepared = ProjectFilesService.FullPath(shadow, spelling);
            publication.Add(new(spelling, spelling, await InspectCheckoutPathAsync(original, prepared), TrackSpelling: trackSpelling));
        }

        foreach (var directory in publication.SelectMany(item => ParentPaths(item.OriginalPath)).Append("").Distinct(comparer))
        {
            token.ThrowIfCancellationRequested();
            var attributes = directory.Length == 0 ? ".gitattributes" : directory + "/.gitattributes";
            RequireShelfDirectoryParents(root, attributes);
            var source = ProjectFilesService.FullPath(root, attributes);
            var prepared = ProjectFilesService.FullPath(shadow, attributes);
            if (File.Exists(source) && !File.Exists(prepared)) await InspectCheckoutPathAsync(source, prepared, descend: false);
        }
        return publication;
    }

    private async Task PublishOperationWorktreeAsync(string root, string shadow, (string? Commit, string Reference) head,
        List<CheckoutWorktreePath> captured, Func<Task> publishState, bool privateBackups = false, List<Func<Task>>? deferredCleanup = null,
        string? referenceDirectory = null)
    {
        var changes = new List<CheckoutWorktreePath>();
        foreach (var item in captured)
        {
            var resultPath = item.TrackSpelling ? CheckoutSpelling(shadow, item.ResultPath) : item.ResultPath;
            var prepared = await InspectCheckoutPathAsync(ProjectFilesService.FullPath(shadow, resultPath), null);
            if (item.OriginalPath == resultPath && item.MatchesOriginal(prepared))
                continue;
            changes.Add(item with { ResultPath = resultPath });
        }
        await PublishCheckoutWorktreeAsync(root, shadow, head, changes, publishState, privateBackups, deferredCleanup, referenceDirectory);
    }

    private static string CheckoutSpelling(string root, string relative)
    {
        RequireShelfDirectoryParents(root, relative);
        var full = ProjectFilesService.FullPath(root, relative);
        var directory = Path.GetDirectoryName(full)!;
        if (!Directory.Exists(directory)) return relative;
        var name = Path.GetFileName(full);
        var spelling = Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName)
            .FirstOrDefault(entry => string.Equals(entry, name, StringComparison.OrdinalIgnoreCase));
        return spelling is null ? relative : relative[..^name.Length] + spelling;
    }

    private async Task PublishRecursiveWorktreesAsync(string root, RecursiveCheckoutPlan plan, Func<Task> publishRoot,
        string failure, List<Func<Task>> deferredCleanup, RecursiveCheckoutParentRecovery parentRecovery)
    {
        await plan.VerifyParentMetadataAsync(CancellationToken.None);
        // A gitfile change can prevent looking up the child's worktree journal through its normal path.
        var gitfileJournal = plan.ChangesGitfile
            ? await BeginRecursiveCheckoutStateJournalAsync(root, parentRecovery, plan.Leaves) : null;
        var childCleanupStart = deferredCleanup.Count;
        var cleanupOwnsJournal = false;
        Func<Task> next = () => PublishRecursiveCheckoutStateCoreAsync(root, plan.Leaves, async () =>
        {
            await plan.VerifyParentMetadataAsync(CancellationToken.None);
            await publishRoot();
        }, failure, parentRecovery, gitfileJournal);
        foreach (var child in plan.Leaves.Reverse())
        {
            var publishRemaining = next;
            next = () => child.PublishWorktreeAsync(publishRemaining, deferredCleanup);
        }
        try
        {
            await next();
            if (gitfileJournal is null) return;
            var childCleanup = deferredCleanup.GetRange(childCleanupStart, deferredCleanup.Count - childCleanupStart);
            deferredCleanup.RemoveRange(childCleanupStart, childCleanup.Count);
            deferredCleanup.Add(async () =>
            {
                using (gitfileJournal)
                {
                    try { await FinishCheckoutCleanupAsync(childCleanup); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        RetainGitfileRecovery();
                        throw new IOException(error.Message + Environment.NewLine + gitfileJournal.Path, error);
                    }
                }
            });
            cleanupOwnsJournal = true;
        }
        catch (IOException error) when (gitfileJournal is not null && error is not SwitchPublicationUncertainException &&
            plan.Leaves.Any(child => child.Reconnect || child.Removal is not null && !EntryExists(Path.Combine(child.Path, ".git"))))
        {
            RetainGitfileRecovery();
            throw new SwitchPublicationUncertainException(gitfileJournal.Path, error);
        }
        finally { if (!cleanupOwnsJournal) gitfileJournal?.Dispose(); }

        void RetainGitfileRecovery()
        {
            foreach (var child in plan.Leaves) child.RetainRecovery();
            gitfileJournal!.Retain();
        }
    }

    private static void DeleteOperationScratch(string scratch)
    {
        try { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { AppLog.Write(error); }
    }
}
