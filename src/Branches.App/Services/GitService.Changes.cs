using System.Text;
using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

/// <summary>
/// Local changes and commits, as in IDEA's Commit window: lists modified and new files, commits selected files
/// and hunks, rolls back changes, and adds files to git or .gitignore.
/// </summary>
public sealed partial class GitService
{
    public async Task<IReadOnlyList<WorkingChange>> GetWorkingChangesAsync(string path, CancellationToken cancellationToken = default)
    {
        var result = await RequireAsync(path, ["-c", "core.quotepath=false", "status", "--porcelain=v2", "-z", "--untracked-files=all"],
            L.T("git.failedReadWorkingTree"), cancellationToken);
        return ParseStatus(result.StandardOutput);
    }

    public static IReadOnlyList<WorkingChange> ParseStatus(string output) => WorkingStatusParser.Parse(output);

    public async Task<DiffDocument> GetWorkingFilePreviewDiffAsync(string path, string filePath, CancellationToken cancellationToken = default)
    {
        var change = await GetWorkingFileChangeAsync(path, filePath, cancellationToken).ConfigureAwait(false);
        if (change is null) return DiffDocument.Empty;
        if (change.IsUntracked || change.Kind == ChangeKind.Added)
            return await GetUntrackedFileDiffAsync(path, filePath, cancellationToken).ConfigureAwait(false);

        string[] paths = change.OldPath is { } oldPath && oldPath != filePath ? [filePath, oldPath] : [filePath];
        var result = await RequireLimitedAsync(path,
            ["--literal-pathspecs", "diff", "HEAD", "--no-color", "--no-ext-diff", "--no-textconv", "-U0", "--inter-hunk-context=0",
                "--find-renames=1%", "--diff-filter=d", "--", .. paths],
            MaxDiffCharacters, L.T("git.failedGetFileChanges"), cancellationToken).ConfigureAwait(false);
        return result.OutputTruncated ? new DiffDocument(false, [], IsTooLarge: true) : UnifiedDiffParser.Parse(result.StandardOutput);
    }

    private async Task<WorkingChange?> GetWorkingFileChangeAsync(string path, string filePath, CancellationToken cancellationToken)
    {
        var status = await RequireAsync(path,
            ["--no-optional-locks", "--literal-pathspecs", "status", "--porcelain=v2", "-z", "--untracked-files=all", "--no-renames", "--", filePath],
            L.T("git.failedReadWorkingTree"), cancellationToken).ConfigureAwait(false);
        var changes = ParseStatus(status.StandardOutput);
        var change = changes.FirstOrDefault(c => c.Path == filePath && c.IsUntracked)
            ?? changes.FirstOrDefault(c => c.Path == filePath);
        // Scoped status sees a staged rename as an addition because its source is outside the pathspec.
        if (change is { Index: 'A', IsConflicted: false })
            change = (await GetWorkingChangesAsync(path, cancellationToken).ConfigureAwait(false)).FirstOrDefault(c => c.Path == filePath) ?? change;
        return change;
    }

    /// <summary>The raw working-tree diff against HEAD, including staged changes, used to extract hunks for partial commits.</summary>
    public async Task<byte[]> GetWorkingFilePatchAsync(string path, string file, CancellationToken cancellationToken = default)
    {
        var result = await ReadPatchAsync(path, ["--literal-pathspecs", "-c", "core.quotepath=false", "diff", "HEAD", "--no-color",
            "--no-ext-diff", "--no-textconv", "-M", "-U3", "--", file], cancellationToken);
        if (result.OutputTruncated) throw new InvalidOperationException(L.T("git.patchTooLarge"));
        return result.StandardOutput;
    }

    /// <summary>A diff for a new, untracked file, showing all content as added.</summary>
    public async Task<DiffDocument> GetUntrackedFileDiffAsync(string path, string file, CancellationToken cancellationToken = default)
    {
        // --no-index returns 1 when differences exist; this is not an error.
        var result = await RunAsync(path, ["-c", "core.quotepath=false", "diff", "--no-index", "--no-color", "--no-ext-diff", "--", "/dev/null", file],
            _timeout, cancellationToken, MaxDiffCharacters);
        if (result.OutputTruncated) return new DiffDocument(false, [], IsTooLarge: true);
        if (result.ExitCode is not (0 or 1)) throw new GitOperationException(L.T("git.failedGetFileChanges"), result);
        return UnifiedDiffParser.Parse(result.StandardOutput);
    }

    /// <summary>
    /// Commit preparation uses a private index. A rejected commit leaves the caller's index untouched.
    /// Unselected staged entries are merged back into the index after Git and its hooks finish.
    /// </summary>
    public async Task CommitAsync(string path, CommitSelection selection, string message, bool amend, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(message)) throw new ArgumentException(L.T("history.emptyMessage"));
        if (selection.IsEmpty && !amend) throw new ArgumentException(L.T("changes.nothingSelected"));

        var gitDir = await GitDirAsync(path, cancellationToken);
        var index = Path.Combine(gitDir.Windows, "index");
        var scratchName = "branches-commit-" + Guid.NewGuid().ToString("N");
        var folder = Path.Combine(gitDir.Windows, scratchName);
        var nativeFolder = gitDir.Native.TrimEnd('/', '\\') + "/" + scratchName;
        var workingIndex = Path.Combine(folder, "index");
        var nativeIndex = nativeFolder + "/index";
        var runner = _runnerFor(path);
        // Git recognizes this lock from other clients, including from inside WSL.
        var indexLock = new FileStream(index + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var keepRecoveryIndex = false;
        var published = false;
        try
        {
            Directory.CreateDirectory(folder);
            if (File.Exists(index)) File.Copy(index, workingIndex);
            var previous = await ReadCommitTargetAsync(path, cancellationToken);
            var previousHead = previous.Commit;
            var shared = await runner.RunAsync(path, ["rev-parse", "--shared-index-path"], _timeout, cancellationToken);
            Check(shared, L.T("git.failedReadWorkingTree"));
            var selected = CommitCommands.PathsIncludingRenameSources(selection.WholeFiles)
                .Concat(selection.PartialFiles.Select(partial => partial.File.Path)).ToHashSet(StringComparer.Ordinal);
            var partial = selection.PartialFiles.Select(item => item.File.Path).ToHashSet(StringComparer.Ordinal);
            var original = await ReadCommitIndexChangesAsync(runner, path, nativeIndex, previousHead, cancellationToken);
            var excluded = original.Where(change => !selected.Contains(change.Path)).ToArray();
            var originalEntries = excluded.Length == 0 ? null : await ReadCommitIndexAsync(runner, path, nativeIndex, cancellationToken);
            var stagedPartial = await SaveStagedPartialPatchesAsync(runner, path, nativeIndex, nativeFolder, previousHead,
                original.Where(change => partial.Contains(change.Path)), cancellationToken);
            var stage = CommitCommands.WholePathsToStage(selection);
            var stagedPaths = stage.ToHashSet(StringComparer.Ordinal);
            var stagedDirectories = stage.SelectMany(ParentPaths).ToHashSet(StringComparer.Ordinal);
            if (excluded.Any(change => !change.After.IsDeleted &&
                (stagedDirectories.Contains(change.Path) || ParentPaths(change.Path).Any(stagedPaths.Contains))))
                throw new InvalidOperationException(L.T("git.commitPathsOverlap"));

            await WriteCommitIndexEntriesAsync(runner, path, nativeIndex,
                original.Where(change => !selected.Contains(change.Path) || partial.Contains(change.Path))
                    .Select(change => (change.Path, change.Before)), cancellationToken);

            for (var i = 0; i < selection.PartialFiles.Count; i++)
            {
                var name = $"partial-{i}.patch";
                await File.WriteAllBytesAsync(Path.Combine(folder, name), selection.PartialFiles[i].Patch, cancellationToken);
                Check(await runner.RunAsync(path, ["apply", "--cached", "--recount", "--whitespace=nowarn", nativeFolder + "/" + name],
                    _timeout, cancellationToken, indexFile: nativeIndex), L.T("git.failedStageChanges"));
            }

            var deletions = CommitCommands.WholePathsToDelete(selection);
            await RunCommitIndexInputAsync(runner, path, nativeIndex, ["update-index", "--force-remove", "-z", "--stdin"],
                JoinPaths(deletions), cancellationToken);
            await RunCommitIndexInputAsync(runner, path, nativeIndex,
                ["--literal-pathspecs", "add", "--all", "--pathspec-from-file=-", "--pathspec-file-nul"], JoinPaths(stage), cancellationToken);

            var prepared = await ReadCommitIndexChangesAsync(runner, path, nativeIndex, previousHead, cancellationToken);
            if (prepared.Any(change => !selected.Contains(change.Path)))
                throw new InvalidOperationException(L.T("git.commitPathsOverlap"));
            var stagedRemainder = await PrepareUnselectedHunksAsync(runner, path, workingIndex, nativeIndex, nativeFolder,
                stagedPartial, cancellationToken);

            const string messageFile = "commit-message";
            await File.WriteAllTextAsync(Path.Combine(folder, messageFile), message.Replace("\r\n", "\n"), new UTF8Encoding(false), cancellationToken);
            await PrepareCommitGuardAsync(path, folder, nativeFolder, previous, cancellationToken);
            if (await ReadCommitTargetAsync(path, cancellationToken) != previous)
                throw new InvalidOperationException(L.T("git.commitHeadChanged"));

            string[] args = ["-c", CommitHeadGuard.ConfigArgument(nativeFolder), .. CommitCommands.BuildCommitArguments(nativeFolder + "/" + messageFile, amend)];
            // Once Git starts the commit, finish publishing its index even if the caller cancels.
            cancellationToken.ThrowIfCancellationRequested();
            var result = await runner.RunAsync(path, args, LongTimeout, CancellationToken.None, indexFile: nativeIndex);
            if (!result.Success && CommitHeadGuard.WasRejected(folder))
                throw new InvalidOperationException(L.T("git.commitHeadChanged"));
            keepRecoveryIndex = result.Success || result.TimedOut;
            if (!result.Success)
            {
                if (!result.TimedOut) Check(result, L.T("git.failedCommitChanges"));
                var target = await ReadCommitTargetAsync(path, CancellationToken.None);
                var next = target.Commit;
                // An identical amend can run its hooks without changing HEAD's object ID.
                if (target.Reference != previous.Reference || next == previousHead || next is null || !File.Exists(workingIndex))
                    Check(result, L.T("git.failedCommitChanges"));
                var check = await runner.RunAsync(path, ["diff", "--cached", "--quiet", next!], _timeout,
                    CancellationToken.None, indexFile: nativeIndex);
                if (!check.Success) Check(result, L.T("git.failedCommitChanges"));
            }

            if (originalEntries is not null)
                await RestoreExcludedIndexEntriesAsync(runner, path, nativeIndex, excluded, originalEntries);
            if (stagedRemainder is not null)
                await ApplyStagedPatchAsync(runner, path, nativeIndex, stagedRemainder, CancellationToken.None);
            if (!string.IsNullOrWhiteSpace(shared.StandardOutput))
                await RestoreSplitIndexAsync(runner, path, nativeIndex);
            await PublishIndexAsync(workingIndex, index, indexLock);
            published = true;
        }
        catch (Exception ex) when (keepRecoveryIndex && !published && File.Exists(workingIndex) &&
                                  ex is IOException or UnauthorizedAccessException or GitOperationException)
        {
            throw new IOException(L.T("git.commitIndexRecovery", workingIndex), ex);
        }
        finally
        {
            indexLock.Dispose();
            if (!published) File.Delete(indexLock.Name);
            if (!keepRecoveryIndex || published)
            {
                try { Directory.Delete(folder, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static string JoinPaths(IReadOnlyCollection<string> paths) => paths.Count == 0 ? "" : string.Join('\0', paths) + '\0';

    private async Task PrepareCommitGuardAsync(string path, string folder, string nativeFolder,
        (string? Commit, string Reference) target, CancellationToken token)
    {
        var hooks = await CommitHeadGuard.WriteAsync(folder, nativeFolder, target.Reference, target.Commit, token);
        if (RepositoryLocation.Parse(path).IsWsl)
            await RequireAsync(path, ["-c", "alias.branches-hook-permissions=!chmod +x --", "branches-hook-permissions", .. hooks],
                L.T("git.failedCommitChanges"), token);
    }

    private async Task<(string? Commit, string Reference)> ReadCommitTargetAsync(string path, CancellationToken token)
    {
        var result = await RunAsync(path, ["symbolic-ref", "--quiet", "HEAD"], _timeout, token);
        var reference = "HEAD";
        if (result.Success) reference = result.StandardOutput.Trim();
        else if (result.TimedOut || result.ExitCode != 1) Check(result, L.T("git.failedReadCommit"));
        return (await ReadCommitHeadAsync(path, token, reference), reference);
    }

    private async Task<string?> ReadCommitHeadAsync(string path, CancellationToken token, string reference = "HEAD")
    {
        var result = await RunAsync(path, ["rev-parse", "--verify", "--quiet", reference], _timeout, token);
        if (!result.Success && !result.TimedOut && result.ExitCode == 1 && result.StandardError.Length == 0) return null;
        Check(result, L.T("git.failedReadCommit"));
        return result.StandardOutput.Trim();
    }

    private async Task<CommitIndexChange[]> ReadCommitIndexChangesAsync(IGitRunner runner, string path, string index,
        string? head, CancellationToken token)
    {
        var args = new List<string> { "diff", "--cached", "--raw", "--no-renames", "--no-abbrev", "--ignore-submodules=none", "-z" };
        if (head is not null) args.Add(head);
        args.Add("--");
        var result = await runner.RunAsync(path, args, _timeout, token, indexFile: index);
        Check(result, L.T("git.failedReadWorkingTree"));
        return CommitIndexEntries.ReadChanges(result.StandardOutput).ToArray();
    }

    private async Task RunCommitIndexInputAsync(IGitRunner runner, string path, string index, IReadOnlyList<string> args,
        string input, CancellationToken token)
    {
        if (input.Length == 0) return;
        var result = await runner.RunWithInputAsync(path, args, input, _timeout, token, indexFile: index);
        Check(result, L.T("git.failedStageChanges"));
    }

    private Task WriteCommitIndexEntriesAsync(IGitRunner runner, string path, string index,
        IEnumerable<(string Path, CommitIndexEntry Entry)> updates, CancellationToken token) =>
        RunCommitIndexInputAsync(runner, path, index, ["update-index", "-z", "--index-info"], CommitIndexEntries.WriteUpdates(updates), token);

    private async Task<List<string>> SaveStagedPartialPatchesAsync(IGitRunner runner, string path, string index,
        string nativeFolder, string? head, IEnumerable<CommitIndexChange> changes, CancellationToken token)
    {
        var patches = new List<string>();
        foreach (var change in changes)
        {
            var patch = $"{nativeFolder}/staged-partial-{patches.Count}.patch";
            var args = new List<string> { "--literal-pathspecs", "diff", "--cached", "--binary", "--no-color", "--no-ext-diff",
                "--no-textconv", "--no-renames", "--output=" + patch };
            if (head is not null) args.Add(head);
            args.AddRange(["--", change.Path]);
            Check(await runner.RunAsync(path, args, LongTimeout, token, indexFile: index), L.T("git.failedGetFileChanges"));
            patches.Add(patch);
        }
        return patches;
    }

    private async Task<string?> PrepareUnselectedHunksAsync(IGitRunner runner, string path, string workingIndex,
        string nativeIndex, string nativeFolder, IReadOnlyList<string> patches, CancellationToken token)
    {
        if (patches.Count == 0) return null;
        // Preview the merge in a disposable index and save only the hunks missing from the selected tree.
        // Applying the entire original patch after the commit would undo some changes made by hooks.
        var selectedTree = await WriteTreeAsync(nativeIndex);
        const string preflight = "partial-preflight";
        var preflightIndex = nativeFolder + "/" + preflight;
        File.Copy(workingIndex, Path.Combine(Path.GetDirectoryName(workingIndex)!, preflight));
        foreach (var patch in patches)
            await ApplyStagedPatchAsync(runner, path, preflightIndex, patch, token);
        var mergedTree = await WriteTreeAsync(preflightIndex);
        if (mergedTree == selectedTree) return null;

        var remainder = nativeFolder + "/staged-remainder.patch";
        var args = new[] { "diff", "--binary", "--no-color", "--no-ext-diff", "--no-textconv", "--no-renames",
            "--output=" + remainder, selectedTree, mergedTree, "--" };
        Check(await runner.RunAsync(path, args, LongTimeout, token, indexFile: preflightIndex), L.T("git.failedGetFileChanges"));
        return remainder;

        async Task<string> WriteTreeAsync(string index)
        {
            var result = await runner.RunAsync(path, ["write-tree"], LongTimeout, token, indexFile: index);
            Check(result, L.T("git.failedStageChanges"));
            return result.StandardOutput.Trim();
        }
    }

    private async Task ApplyStagedPatchAsync(IGitRunner runner, string path, string index, string patch, CancellationToken token)
    {
        var result = await runner.RunAsync(path, ["apply", "--cached", "--3way", "--whitespace=nowarn", patch],
            LongTimeout, token, indexFile: index);
        Check(result, L.T("git.failedStageChanges"));
    }

    private async Task<Dictionary<string, CommitIndexStatus>> ReadCommitIndexAsync(IGitRunner runner, string path, string index,
        CancellationToken token)
    {
        var result = await runner.RunAsync(path, ["ls-files", "--stage", "-v", "-z"], _timeout, token, indexFile: index);
        Check(result, L.T("git.failedStageChanges"));
        return CommitIndexEntries.ReadStageIndex(result.StandardOutput);
    }

    private async Task RestoreExcludedIndexEntriesAsync(IGitRunner runner, string path, string index,
        IReadOnlyCollection<CommitIndexChange> excluded, IReadOnlyDictionary<string, CommitIndexStatus> original)
    {
        var token = CancellationToken.None;
        var current = await ReadCommitIndexAsync(runner, path, index, token);

        // Post-commit hooks can stage further changes. Preserve any entry a hook updated explicitly.
        var restore = excluded.Where(change => current.TryGetValue(change.Path, out var status) ? status.Entry == change.Before : change.Before.IsDeleted).ToArray();
        var removed = restore.Where(change => change.After.IsDeleted).Select(change => change.Path).ToHashSet(StringComparer.Ordinal);
        var retained = current.Keys.Where(file => !removed.Contains(file)).ToHashSet(StringComparer.Ordinal);
        var directories = retained.SelectMany(ParentPaths).ToHashSet(StringComparer.Ordinal);
        if (restore.Any(change => !change.After.IsDeleted && (directories.Contains(change.Path) || ParentPaths(change.Path).Any(retained.Contains))))
            throw new IOException(L.T("git.commitPathsOverlap"));

        await WriteCommitIndexEntriesAsync(runner, path, index, restore.Select(change => (change.Path, change.After)), token);
        var flags = restore.Select(change => (change.Path, Original: original.GetValueOrDefault(change.Path).Flag,
            Current: current.GetValueOrDefault(change.Path).Flag)).ToArray();
        var skip = flags.Where(item => char.ToUpperInvariant(item.Original) == 'S' || char.ToUpperInvariant(item.Current) == 'S')
            .Select(item => item.Path).ToList();
        var assume = flags.Where(item => char.IsLower(item.Original) || char.IsLower(item.Current)).Select(item => item.Path).ToList();
        await RunCommitIndexInputAsync(runner, path, index, ["update-index", "--skip-worktree", "-z", "--stdin"], JoinPaths(skip), token);
        await RunCommitIndexInputAsync(runner, path, index, ["update-index", "--assume-unchanged", "-z", "--stdin"], JoinPaths(assume), token);
    }

    private async Task RestoreSplitIndexAsync(IGitRunner runner, string path, string nativeIndex)
    {
        // Keep the user's split-index format without expiring the original backing file before publication.
        var result = await runner.RunAsync(path, ["-c", "core.splitIndex=true", "-c", "splitIndex.sharedIndexExpire=never",
            "update-index", "--split-index"], _timeout, CancellationToken.None, indexFile: nativeIndex);
        Check(result, L.T("git.failedStageChanges"));
    }

    private static async Task PublishIndexAsync(string sourceIndex, string targetIndex, FileStream indexLock)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(indexLock.Name, File.GetUnixFileMode(sourceIndex));
        await using (var source = File.OpenRead(sourceIndex)) await source.CopyToAsync(indexLock, CancellationToken.None);
        indexLock.Flush(flushToDisk: true);
        indexLock.Dispose();
        File.Move(indexLock.Name, targetIndex, overwrite: true);
    }

    private static void Check(GitResult result, string message)
    {
        if (!result.Success) throw new GitOperationException(message, result);
    }

    private async Task<bool> HasHeadAsync(string path, CancellationToken token) =>
        (await RunAsync(path, ["rev-parse", "--verify", "--quiet", "HEAD"], _timeout, token)).Success;

    /// <summary>
    /// Rollback: restore tracked files to HEAD in both the index and working tree, and delete new files from disk.
    /// </summary>
    public async Task RollbackAsync(string path, IReadOnlyList<WorkingChange> changes, CancellationToken cancellationToken = default)
    {
        var tracked = CommitCommands.PathsIncludingRenameSources(changes.Where(c => !c.IsUntracked))
            .Distinct(StringComparer.Ordinal).ToList();
        var untracked = changes.Where(c => c.IsUntracked).Select(c => c.Path).ToList();
        if (tracked.Count > 0)
        {
            if (await HasHeadAsync(path, cancellationToken))
                await RequireAsync(path, ["--literal-pathspecs", "restore", "--source=HEAD", "--staged", "--worktree", "--", .. tracked],
                    L.T("git.failedRollback"), cancellationToken);
            else
                await RequireAsync(path, ["--literal-pathspecs", "rm", "--quiet", "--force", "--", .. tracked],
                    L.T("git.failedRollback"), cancellationToken);
        }
        await DeleteUntrackedFilesAsync(path, untracked, cancellationToken);
    }

    /// <summary>Git removes only the selected paths that are still untracked; tracked and ignored files stay intact.</summary>
    public async Task DeleteUntrackedFilesAsync(string path, IReadOnlyList<string> files, CancellationToken cancellationToken = default)
    {
        if (files.Count == 0) return;
        await RequireAsync(path, ["--literal-pathspecs", "clean", "--force", "--", .. files.Distinct(StringComparer.Ordinal)],
            L.T("changes.failedDeleteUntracked"), cancellationToken);
    }

    public async Task AddToVcsAsync(string path, IReadOnlyList<string> files, CancellationToken cancellationToken = default) =>
        await RequireAsync(path, ["--literal-pathspecs", "add", "--", .. files], L.T("git.failedStageChanges"), cancellationToken);

    /// <summary>Appends paths to .gitignore at the repository root, like Add to .gitignore in IDEA.</summary>
    public async Task IgnoreAsync(string path, IReadOnlyList<string> files, CancellationToken cancellationToken = default)
    {
        if (files.Count == 0) return;
        var rules = files.Select(LiteralIgnoreRule).Distinct(StringComparer.Ordinal).ToList();
        await _ignoreGate.WaitAsync(cancellationToken);
        try
        {
            await using var stream = WorkingTreeFile.OpenOrCreateForEdit(Path.Combine(path, ".gitignore"));
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            var existing = (await reader.ReadToEndAsync(cancellationToken)).TrimStart('\uFEFF');
            var lines = existing.Split('\n').Select(line => line.TrimEnd('\r')).ToHashSet(StringComparer.Ordinal);
            rules.RemoveAll(lines.Contains);
            if (rules.Count == 0) return;

            var newline = existing.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var prefix = existing.Length > 0 && !existing.EndsWith('\n') ? newline : "";
            var append = Encoding.UTF8.GetBytes(prefix + string.Join(newline, rules) + newline);
            stream.Position = stream.Length;
            await stream.WriteAsync(append, cancellationToken);
        }
        finally { _ignoreGate.Release(); }
    }

    private readonly SemaphoreSlim _ignoreGate = new(1);

    private static string LiteralIgnoreRule(string path)
    {
        if (path.AsSpan().ContainsAny('\0', '\n') || path.Split('/').Any(part => part is "" or "." or ".."))
            throw new ArgumentException(L.T("changes.invalidIgnorePath"));

        var rule = new StringBuilder("/");
        foreach (var character in path)
        {
            if (character == '\r') { rule.Append("[\r]"); continue; }
            if (character is '\\' or '*' or '?' or '[' or ']' or ' ') rule.Append('\\');
            rule.Append(character);
        }
        return rule.ToString();
    }

    /// <summary>The latest commit message for Amend, or null if no commits exist.</summary>
    public async Task<string?> GetHeadMessageAsync(string path, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(path, ["log", "-1", "--format=%B"], _timeout, cancellationToken);
        return result.Success ? result.StandardOutput.TrimEnd() : null;
    }
}
