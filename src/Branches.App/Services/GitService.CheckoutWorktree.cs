using System.Security.Cryptography;
using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

public sealed partial class GitService
{
    private sealed record CheckoutPathState(string Path, FileAttributes Attributes, string? Content,
        DateTime Modified, WorkingTreeFile.FileIdentity? Identity);

    private sealed record CheckoutWorktreePath(string OriginalPath, string ResultPath, List<CheckoutPathState> Original,
        bool RemoveOnly = false, bool TrackSpelling = false)
    {
        public string? Prepared { get; set; }
        public string? Backup { get; set; }
        public List<CheckoutPathState>? Replacement { get; set; }

        public bool MatchesOriginal(IReadOnlyList<CheckoutPathState> prepared) =>
            Original.Count == prepared.Count && Original.Zip(prepared).All(pair =>
                pair.First.Path == pair.Second.Path && pair.First.Content == pair.Second.Content &&
                pair.First.Attributes == pair.Second.Attributes && pair.First.Identity?.Mode == pair.Second.Identity?.Mode);
    }

    private sealed record SparseCheckoutState(string Settings, string Patterns, byte[]? Contents);

    private async Task<SparseCheckoutState?> ReadSparseCheckoutStateAsync(string root, string failure, CancellationToken token)
    {
        if (!await IsSparseCheckoutAsync(root, failure, token)) return null;
        var settings = await ReadSparseCheckoutSettingsAsync(root, failure, token);
        var path = await RequireAsync(root, ["rev-parse", "--path-format=absolute", "--git-path", "info/sparse-checkout"], failure, token);
        var patterns = ToWindowsPath(root, GitRecords.RemoveFinalLineFeed(path.StandardOutput));
        return new(settings, patterns, await ReadGitFileAsync(patterns, token));
    }

    private async Task<string> ReadSparseCheckoutSettingsAsync(string root, string failure, CancellationToken token)
    {
        var result = await RunAsync(root, ["config", "--null", "--get-regexp", @"^(core\.sparsecheckout(cone)?|index\.sparse)$"], _timeout, token);
        if (!IsQuietMissing(result)) Check(result, failure);
        return result.StandardOutput;
    }

    private async Task<bool> SparseCheckoutStateMatchesAsync(string root, SparseCheckoutState? sparse, string failure, CancellationToken token) =>
        await IsSparseCheckoutAsync(root, failure, token) == (sparse is not null) &&
        (sparse is null || await ReadSparseCheckoutSettingsAsync(root, failure, token) == sparse.Settings &&
            await SparseCheckoutPatternsMatchAsync(sparse, token));

    private static Task<bool> SparseCheckoutPatternsMatchAsync(SparseCheckoutState? sparse, CancellationToken token) =>
        sparse is null ? Task.FromResult(true) : GitFileMatchesAsync(sparse.Patterns, sparse.Contents, token);

    private static async Task<(string Path, byte[]? Contents)[]> ReadSparseCheckoutMetadataAsync(SparseCheckoutState? sparse,
        string commonDirectory, string gitDirectory, CancellationToken token)
    {
        if (sparse is null) return [];
        var config = Path.Combine(commonDirectory, "config");
        var worktree = Path.Combine(gitDirectory, "config.worktree");
        return [(sparse.Patterns, sparse.Contents), (config, await ReadGitFileAsync(config, token)),
            (worktree, await ReadGitFileAsync(worktree, token))];
    }

    private async Task PrepareSparseSwitchAsync(string root, string scratch, string nativeScratch, string workingIndex,
        (string? Commit, string Reference) source, string destination, IEnumerable<string> paths, bool force, string failure,
        Func<Task> publish, CancellationToken token, IReadOnlyDictionary<string, string> replacedSubmodules, bool privateBackups = false,
        List<Func<Task>>? deferredCleanup = null)
    {
        // A checkout can update skip-worktree bits and files outside the source/target tree diff.
        var shadow = Path.Combine(scratch, "worktree");
        var worktree = "--work-tree=" + nativeScratch + "/worktree";
        var captured = await CapturePublicationPathsAsync(root, shadow, paths, token);
        await VerifyReplacedSubmodulesAsync(root, replacedSubmodules, failure, token);
        var untracked = new Dictionary<string, List<CheckoutPathState>>(StringComparer.Ordinal);
        if (!force)
        {
            var records = await ReadShelfPathOutputAsync(root, [worktree, "ls-files", "--others", "-z"], failure, token, workingIndex);
            foreach (var record in records.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                var path = record.TrimEnd('/');
                RequireShelfDirectoryParents(shadow, path);
                untracked.Add(path, await InspectCheckoutPathAsync(ProjectFilesService.FullPath(shadow, path), null));
            }
        }

        var runner = _runnerFor(root);
        var filters = await CheckoutFilterCommandsAsync(root, failure, token);
        filters.AddRange(["-c", "core.hooksPath=" + nativeScratch + "/no-hooks", "-c", "hook.post-index-change.enabled=false"]);
        // Expand sparse directories in the private index before applying the current cone.
        // A stale sparse directory can still cover files the current cone has since included.
        var refreshed = await runner.RunAsync(root, [worktree, .. filters, "-c", "index.sparse=false", "update-index", "-q",
            .. (force ? ["--unmerged"] : Array.Empty<string>()), "--refresh", "--ignore-missing", "--ignore-submodules", "--force-write-index"],
            LongTimeout, token, indexFile: workingIndex);
        Check(refreshed, failure);
        string[] trees = force ? ["--reset", "-u", "--no-recurse-submodules", destination]
            : ["-m", "-u", "--no-recurse-submodules", source.Commit!, destination];
        var prepared = await runner.RunAsync(root, [worktree, .. filters, "read-tree", .. trees], LongTimeout, token, indexFile: workingIndex);
        Check(SwitchPreflightDetails(prepared), failure);

        // The ordinary switch protects ignored paths too, including children of a replaced directory.
        foreach (var (path, prior) in untracked)
        {
            if (ParentPaths(path).All(parent => ShelfFileAttributes(shadow, parent) is { } attributes &&
                (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory) &&
                await CheckoutPathMatchesAsync(ProjectFilesService.FullPath(shadow, path), prior)) continue;
            throw new GitOperationException(failure,
                new GitResult(false, "", $"Untracked working tree files would be overwritten by checkout:\n\t{path}", 1));
        }
        token.ThrowIfCancellationRequested();
        await PublishOperationWorktreeAsync(root, shadow, source, captured, publish, privateBackups, deferredCleanup);
    }

    private async Task CleanCheckoutWorktreeAsync(string root, string scratch, string nativeScratch, string workingIndex,
        string workingTree, (string? Commit, string Reference) target, CommitIndexChange[] changes, string failure,
        IReadOnlyDictionary<string, CheckoutPathState> archives, Func<Task> publishIndex, string? destinationCommit = null,
        CancellationToken preparationToken = default, bool force = false, IReadOnlyDictionary<string, string>? replacedSubmodules = null,
        bool privateBackups = false, List<Func<Task>>? deferredCleanup = null, RecursiveCheckoutPlan? recursive = null)
    {
        var runner = _runnerFor(root);
        var comparer = CheckoutPathComparer(root);
        const string gitlink = "160000";
        // An initialized submodule stays in place during a nonrecursive gitlink update.
        var affected = changes.Where(change => (!change.Before.IsDeleted && change.Before.Mode != gitlink) ||
            (!change.After.IsDeleted && change.After.Mode != gitlink) || destinationCommit is not null &&
            (change.Before.Mode == gitlink || change.After.Mode == gitlink) && NeedsGitlinkPublication(root, change.Path) &&
            recursive?.PublishesDirectory(root, change.Path) != true)
            .GroupBy(change => change.Path, comparer)
            .ToDictionary(group => group.Key, comparer);
        var prepareIndex = affected.Count > 0 || destinationCommit is not null && changes.Length > 0;
        if (!prepareIndex && archives.Count == 0)
        {
            if (recursive is not null)
            {
                await recursive.MaterializeAsync(preparationToken);
                await recursive.VerifyAsync(preparationToken);
            }
            preparationToken.ThrowIfCancellationRequested();
            await publishIndex();
            return;
        }
        var parents = affected.Keys.SelectMany(ParentPaths).ToHashSet(comparer);
        // An archived file can occupy the path of a directory that Git will restore.
        var paths = new HashSet<string>(affected.Keys, comparer);
        paths.UnionWith(archives.Keys.Where(parents.Contains));

        var writes = changes.Where(change => !change.Before.IsDeleted && paths.Contains(change.Path))
            .Select(change => change.Path).ToHashSet(comparer);
        if (force)
        {
            // A forced switch may replace an untracked file or link that blocks an entire directory.
            // Capture the blocker as one path without following it to another part of the filesystem.
            const FileAttributes kind = FileAttributes.Directory | FileAttributes.ReparsePoint;
            foreach (var path in parents.OrderBy(path => path.Length))
            {
                if (ParentPaths(path).Any(paths.Contains)) continue;
                if (ShelfFileAttributes(root, path) is { } attributes && (attributes & kind) != FileAttributes.Directory)
                    paths.Add(path);
            }
        }
        else
        {
            await CheckShelfUntrackedObstructionsAsync(root, writes, preparationToken, workingIndex,
                archives.Keys.ToHashSet(StringComparer.Ordinal), checkoutFailure: destinationCommit is null ? null : failure,
                suppressFsMonitor: recursive is not null);
        }
        var expectedFiles = changes.Where(change => !change.After.IsDeleted && change.After.Mode != gitlink)
            .Select(change => change.Path).ToHashSet(comparer);
        var missingFiles = new HashSet<string>(expectedFiles, comparer);

        var shadow = Path.Combine(scratch, "worktree");
        Directory.CreateDirectory(shadow);
        var worktree = "--work-tree=" + nativeScratch + "/worktree";
        var publication = new List<CheckoutWorktreePath>();
        var archivedDescendants = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths.Where(path => !ParentPaths(path).Any(paths.Contains)).Order(StringComparer.Ordinal))
        {
            preparationToken.ThrowIfCancellationRequested();
            // A case-only rename can have two Git paths for one filesystem entry.
            affected.TryGetValue(path, out var group);
            var originalPath = group?.FirstOrDefault(change => !change.After.IsDeleted).Path ?? path;
            var resultPath = group?.FirstOrDefault(change => !change.Before.IsDeleted).Path ?? path;
            RequireShelfDirectoryParents(root, originalPath);
            var original = ProjectFilesService.FullPath(root, originalPath);
            var shadowPath = ProjectFilesService.FullPath(shadow, originalPath);
            var before = await InspectCheckoutPathAsync(original, shadowPath, child =>
            {
                if (force) return true;
                var member = originalPath + child;
                if (replacedSubmodules is not null && ParentPaths(member).Any(replacedSubmodules.ContainsKey)) return true;
                if (archives.ContainsKey(member)) return false;
                if (!missingFiles.Remove(member)) throw CheckoutWorktreeChanged();
                return true;
            });
            foreach (var state in before)
            {
                var child = originalPath + state.Path;
                if (!archives.TryGetValue(child, out var archived)) continue;
                if (!SameCheckoutPathState(archived, state with { Path = "" }, afterRename: false)) throw CheckoutWorktreeChanged();
                archivedDescendants.Add(child);
            }
            publication.Add(new(originalPath, resultPath, before));
        }
        if (replacedSubmodules is not null)
            await VerifyReplacedSubmodulesAsync(root, replacedSubmodules, failure, preparationToken);

        if (destinationCommit is null && missingFiles.Count != 0)
        {
            // Sparse-index entries can be deliberately absent from the real worktree.
            var flags = await ReadShelfPathOutputAsync(root, ["ls-files", "-t", "-z"], failure, CancellationToken.None);
            foreach (var record in flags.Split('\0', StringSplitOptions.RemoveEmptyEntries))
                if (record.StartsWith("S ", StringComparison.Ordinal)) missingFiles.Remove(record[2..]);
            if (missingFiles.Count != 0) throw CheckoutWorktreeChanged();
        }

        // Git checks the resulting index before falling back to physical .gitattributes in the checkout.
        // Copy attributes from ancestors outside the paths being replaced, including ignored local rules.
        var directories = publication.SelectMany(item => ParentPaths(item.OriginalPath)).Append("").Distinct(comparer);
        foreach (var directory in directories)
        {
            var attributes = directory.Length == 0 ? ".gitattributes" : directory + "/.gitattributes";
            RequireShelfDirectoryParents(root, attributes);
            var source = ProjectFilesService.FullPath(root, attributes);
            var shadowPath = ProjectFilesService.FullPath(shadow, attributes);
            if (!archives.ContainsKey(attributes) && !File.Exists(shadowPath) && File.Exists(source))
                await InspectCheckoutPathAsync(source, shadowPath);
        }

        // Filters in any repository can write to the live files of another repository.
        // Materialize only after the same snapshots used for installation exist for every participant.
        if (recursive is not null) await recursive.MaterializeAsync(preparationToken);

        if (prepareIndex)
        {
            var filters = await CheckoutFilterCommandsAsync(root, failure, preparationToken);
            if (destinationCommit is not null)
                filters.AddRange(["-c", "core.hooksPath=" + nativeScratch + "/no-hooks", "-c", "hook.post-index-change.enabled=false",
                    "-c", "core.sparseCheckout=false"]);
            var sourceTree = workingTree;
            var attributePaths = parents.Select(directory => directory + "/.gitattributes").Append(".gitattributes");
            var archivedAttributes = attributePaths.Where(archives.ContainsKey).ToArray();
            if (archivedAttributes.Length > 0)
            {
                // Verify the captured blobs with their original attributes. Include the archived rules in the
                // private source tree so Git can remove them before it writes the checkout result.
                foreach (var attributes in archivedAttributes)
                {
                    RequireShelfDirectoryParents(root, attributes);
                    var source = ProjectFilesService.FullPath(root, attributes);
                    var destination = ProjectFilesService.FullPath(shadow, attributes);
                    var copied = await InspectCheckoutPathAsync(source, destination, descend: false);
                    if (copied.Count != 1 || !SameCheckoutPathState(archives[attributes], copied[0], afterRename: false))
                        throw CheckoutWorktreeChanged();
                }
                await RunCommitIndexInputAsync(runner, root, workingIndex,
                    [worktree, .. filters, "--literal-pathspecs", "add", "--force", "--sparse", "--pathspec-from-file=-", "--pathspec-file-nul"],
                    JoinPaths(archivedAttributes), CancellationToken.None);
                var tree = await runner.RunAsync(root, [worktree, "write-tree"], LongTimeout, CancellationToken.None, indexFile: workingIndex);
                Check(tree, failure);
                sourceTree = tree.StandardOutput.Trim();
            }
            var refreshed = await runner.RunAsync(root,
                [worktree, .. filters, "update-index", "-q", .. (force ? ["--unmerged"] : Array.Empty<string>()),
                    "--refresh", "--ignore-missing", "--ignore-submodules"],
                LongTimeout, preparationToken, indexFile: workingIndex);
            Check(refreshed, failure);
            string[] trees = force ? ["--reset", "-u", "--no-recurse-submodules", destinationCommit!] :
                ["-m", "-u", "--no-recurse-submodules", sourceTree, destinationCommit ?? target.Commit!];
            var clean = await runner.RunAsync(root, [worktree, .. filters, "read-tree", .. trees],
                LongTimeout, preparationToken, indexFile: workingIndex);
            Check(destinationCommit is null ? clean : SwitchPreflightDetails(clean), failure);
        }
        foreach (var (file, archived) in archives)
        {
            if (archivedDescendants.Contains(file)) continue;
            if (paths.Contains(file) || ParentPaths(file).Any(paths.Contains)) throw CheckoutWorktreeChanged();
            publication.Add(new(file, file, [archived], RemoveOnly: true));
        }

        if (recursive is not null)
        {
            await VerifyCheckoutOriginalsAsync(root, publication, preparationToken);
            await recursive.VerifyAsync(preparationToken);
            await recursive.PrepareRegistrationAsync(shadow, publication, preparationToken);
        }

        if (destinationCommit is not null)
        {
            for (var i = publication.Count - 1; i >= 0; i--)
            {
                var item = publication[i];
                if (item.OriginalPath != item.ResultPath) continue;
                var prepared = await InspectCheckoutPathAsync(ProjectFilesService.FullPath(shadow, item.ResultPath), null);
                if (item.MatchesOriginal(prepared))
                    publication.RemoveAt(i);
            }
        }

        preparationToken.ThrowIfCancellationRequested();
        await PublishCheckoutWorktreeAsync(root, shadow, target, publication, publishIndex, privateBackups, deferredCleanup);
    }

    private async Task VerifyReplacedSubmodulesAsync(string root, IReadOnlyDictionary<string, string> replacedSubmodules,
        string failure, CancellationToken token)
    {
        foreach (var (relative, expectedCommit) in replacedSubmodules)
        {
            var path = ProjectFilesService.FullPath(root, relative);
            if (!PathUtil.SameLocation(path, await GetRepositoryRootAsync(path, token))) throw WouldOverwrite();
            var git = await GitDirAsync(path, token);
            if (PathUtil.RelativeWithin(PathUtil.Canonical(path), PathUtil.Canonical(git.Windows)) is not null ||
                await ReadCommitHeadAsync(path, token) != expectedCommit) throw WouldOverwrite();
            // Status can suppress dirty files marked assume-unchanged or skip-worktree.
            var indexed = await ReadShelfPathOutputAsync(path, ["ls-files", "-v", "-z"], failure, token);
            if (indexed.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Any(record => record[0] == 'S' || char.IsAsciiLetterLower(record[0]))) throw WouldOverwrite();
            var changes = await RequireAsync(path, ["--no-optional-locks", "status", "--porcelain=v1", "-z",
                "--untracked-files=all", "--ignored=matching", "--ignore-submodules=none"], failure, token);
            if (changes.StandardOutput.Length != 0) throw WouldOverwrite();

            GitOperationException WouldOverwrite() => new(failure,
                new GitResult(false, "", $"Your local changes to the following files would be overwritten by checkout:\n\t{relative}", 1));
        }
    }

    private async Task PublishCheckoutWorktreeAsync(string root, string shadow, (string? Commit, string Reference) target,
        List<CheckoutWorktreePath> publication, Func<Task> publishState, bool privateBackups = false, List<Func<Task>>? deferredCleanup = null,
        string? referenceDirectory = null)
    {
        var journal = await BeginWorktreeRecoveryJournalAsync(root, publication, privateBackups);
        try
        {
            await InstallCheckoutWorktreeAsync(root, shadow, target, publication, publishState, journal,
                propagateUncertain: deferredCleanup is not null, referenceDirectory ?? root);
            if (deferredCleanup is null)
                await CleanupPublishedCheckoutWorktreeAsync(publication, journal);
            else
            {
                var ownedJournal = journal;
                deferredCleanup.Add(async () =>
                {
                    using (ownedJournal) await CleanupPublishedCheckoutWorktreeAsync(publication, ownedJournal);
                });
                journal = null;
            }
        }
        finally { journal?.Dispose(); }
    }

    private async Task InstallCheckoutWorktreeAsync(string root, string shadow, (string? Commit, string Reference) target,
        List<CheckoutWorktreePath> publication, Func<Task> publishState, WorktreeRecoveryJournal? journal, bool propagateUncertain,
        string referenceDirectory)
    {
        try
        {
            foreach (var item in publication)
            {
                if (item.RemoveOnly) continue;
                RequireShelfDirectoryParents(root, item.ResultPath);
                var live = ProjectFilesService.FullPath(root, item.ResultPath);
                var result = ProjectFilesService.FullPath(shadow, item.ResultPath);
                if (ShelfFileAttributes(shadow, item.ResultPath) is null) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(live)!);
                item.Prepared = CheckoutSibling(live);
                await InspectCheckoutPathAsync(result, item.Prepared);
                item.Replacement = await InspectCheckoutPathAsync(item.Prepared, null);
            }

            // Take ownership of the actual current paths before installing any replacements. A writer
            // arriving between verification and rename is compared against the files that were moved.
            if (await ReadCommitTargetAsync(referenceDirectory, CancellationToken.None) != target) throw CheckoutWorktreeChanged();
            foreach (var item in publication)
            {
                RequireShelfDirectoryParents(root, item.OriginalPath);
                var live = ProjectFilesService.FullPath(root, item.OriginalPath);
                if (item.Original.Count == 0)
                {
                    if (ShelfFileAttributes(root, item.OriginalPath) is not null) throw CheckoutWorktreeChanged();
                    continue;
                }
                var backup = journal!.BackupPath(item.OriginalPath);
                WorkingTreeFile.MoveWithoutReplacing(live, backup);
                item.Backup = backup;
                if (!await CheckoutPathMatchesAsync(backup, item.Original)) throw CheckoutWorktreeChanged();
            }

            if (await ReadCommitTargetAsync(referenceDirectory, CancellationToken.None) != target) throw CheckoutWorktreeChanged();
            foreach (var item in publication)
            {
                if (item.Prepared is not { } prepared) continue;
                RequireShelfDirectoryParents(root, item.ResultPath);
                WorkingTreeFile.MoveWithoutReplacing(prepared, ProjectFilesService.FullPath(root, item.ResultPath));
                item.Prepared = null;
            }

            foreach (var item in publication)
            {
                if (item.Backup is { } backup && !await CheckoutPathMatchesAsync(backup, item.Original))
                    throw CheckoutWorktreeChanged();
            }
            await publishState();
        }
        catch (Exception error)
        {
            if (error is SwitchPublicationUncertainException uncertain)
            {
                var originals = publication.Where(item => item.Backup is not null).Select(item => item.OriginalPath + " → " + item.Backup);
                var paths = string.Join(Environment.NewLine, originals);
                if (paths.Length == 0) throw;
                if (propagateUncertain)
                    throw new SwitchPublicationUncertainException(uncertain.RecoveryPaths + Environment.NewLine + paths, uncertain);
                throw new IOException(error.Message + Environment.NewLine + L.T("stash.shelfRecovery", paths), error);
            }
            journal?.VerifyBackupDirectory();
            var retained = new List<string>();
            foreach (var item in publication.AsEnumerable().Reverse())
            {
                try
                {
                    var removed = item.Prepared is not null || item.Replacement is not { } replacement ||
                        await RemovePublishedCheckoutPathAsync(root, item.ResultPath, replacement, retained);
                    if (item.Backup is not { } backup) continue;
                    if (!removed)
                    {
                        retained.Add(item.OriginalPath + " → " + backup);
                        continue;
                    }
                    RequireShelfDirectoryParents(root, item.OriginalPath);
                    WorkingTreeFile.MoveWithoutReplacing(backup, ProjectFilesService.FullPath(root, item.OriginalPath));
                    item.Backup = null;
                }
                catch (Exception recovery) when (recovery is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    if (item.Backup is { } backup) retained.Add(item.OriginalPath + " → " + backup);
                }
            }
            if (retained.Count != 0) throw new IOException(L.T("stash.shelfRecovery", string.Join(Environment.NewLine, retained)), error);
            throw;
        }
        finally
        {
            foreach (var item in publication)
            {
                if (item.Prepared is not { } prepared) continue;
                try { RemoveCheckoutTemporary(prepared); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write(ex); }
            }
        }
    }

    private static async Task CleanupPublishedCheckoutWorktreeAsync(List<CheckoutWorktreePath> publication, WorktreeRecoveryJournal? journal)
    {
        journal?.VerifyBackupDirectory();
        // Keep the original reachable if a late writer still holds its descriptor.
        var cleanupErrors = new List<Exception>();
        var remaining = new List<string>();
        foreach (var item in publication)
        {
            if (item.Backup is not { } backup) continue;
            try { await RemoveVerifiedCheckoutBackupAsync(backup, item.Original); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                remaining.Add(item.OriginalPath + " → " + backup);
                cleanupErrors.Add(error);
            }
        }
        if (remaining.Count != 0)
            throw new IOException(L.T("stash.shelfRecovery", string.Join(Environment.NewLine, remaining)), new AggregateException(cleanupErrors));
    }

    private static async Task FinishCheckoutCleanupAsync(List<Func<Task>> deferredCleanup)
    {
        var failures = new List<IOException>();
        foreach (var cleanup in deferredCleanup)
        {
            try { await cleanup(); }
            catch (IOException error) { failures.Add(error); }
        }
        if (failures.Count != 0)
            throw new IOException(string.Join(Environment.NewLine, failures.Select(error => error.Message)), new AggregateException(failures));
    }

    private static async Task<bool> RemovePublishedCheckoutPathAsync(string root, string relative, List<CheckoutPathState> expected,
        List<string> retained)
    {
        RequireShelfDirectoryParents(root, relative);
        var live = ProjectFilesService.FullPath(root, relative);
        if (!await CheckoutPathMatchesAsync(live, expected)) return false;

        var removed = CheckoutSibling(live);
        WorkingTreeFile.MoveWithoutReplacing(live, removed);
        try
        {
            if (await CheckoutPathMatchesAsync(removed, expected))
            {
                await RemoveVerifiedCheckoutBackupAsync(removed, expected);
                return true;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Keep the displaced path if verification or removal fails.
        }

        try { WorkingTreeFile.MoveWithoutReplacing(removed, live); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            retained.Add(relative + " → " + removed);
        }
        return false;
    }

    private async Task<List<string>> CheckoutFilterCommandsAsync(string root, string failure, CancellationToken token)
    {
        var config = await RunAsync(root, ["config", "--null", "--get-regexp", @"^filter\..*\.(clean|smudge|process)$"],
            _timeout, token);
        if (IsQuietMissing(config)) return [];
        Check(config, failure);
        var directory = RepositoryLocation.Parse(root).LinuxPath ?? (OperatingSystem.IsWindows() ? root.Replace('\\', '/') : root);
        var quoted = GitHookScript.Literal(directory);
        var arguments = new List<string>();
        foreach (var record in config.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = record.IndexOf('\n');
            if (separator <= 0) continue;
            var key = record[..separator];
            var command = record[(separator + 1)..];
            arguments.Add("-c");
            if (command.Length == 0)
            {
                // An empty higher-precedence entry disables an earlier filter command.
                arguments.Add(key + "=");
                continue;
            }
            // Git expands percent escapes only in one-shot filters. Keep the configured command intact.
            var cwd = key.EndsWith(".process", StringComparison.Ordinal) ? quoted : quoted.Replace("%", "%%", StringComparison.Ordinal);
            arguments.Add(key + "=cd " + cwd + " || exit $?; export GIT_WORK_TREE=" + cwd + "; " + command);
        }
        return arguments;
    }

    private static InvalidOperationException CheckoutWorktreeChanged() => new(L.T("stash.shelfChanged"));

    private static StringComparer CheckoutPathComparer(string root)
    {
        // Compare spellings on the actual working volume. A macOS worktree can live on a case-sensitive volume.
        if (ShelfFileAttributes(root, ".git") is null || ShelfFileAttributes(root, ".GIT") is null) return StringComparer.Ordinal;
        var options = new EnumerationOptions { AttributesToSkip = 0, MatchCasing = MatchCasing.CaseInsensitive };
        return Directory.EnumerateFileSystemEntries(root, ".git", options).Take(2).Count() == 1
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    }

    private static string CheckoutSibling(string path) =>
        Path.Combine(Path.GetDirectoryName(path)!, CheckoutBackupPrefix + Guid.NewGuid().ToString("N"));

    private static void RemoveCheckoutTemporary(string path)
    {
        var attributes = ShelfFileAttributes(Path.GetDirectoryName(path)!, Path.GetFileName(path));
        if (attributes is null) return;
        if (attributes.Value.HasFlag(FileAttributes.Directory))
            Directory.Delete(path, recursive: !attributes.Value.HasFlag(FileAttributes.ReparsePoint));
        else File.Delete(path);
    }

    private static async Task RemoveVerifiedCheckoutBackupAsync(string backup, List<CheckoutPathState> expected)
    {
        // Do not recursively delete the backup. A new, unshelved child must stop the cleanup.
        foreach (var state in expected.AsEnumerable().Reverse())
        {
            var relative = state.Path.TrimStart('/');
            if (relative.Length > 0) RequireShelfDirectoryParents(backup, relative);
            var path = relative.Length == 0 ? backup : ProjectFilesService.FullPath(backup, relative);
            var stamped = state with { Path = "" };
            const FileAttributes kind = FileAttributes.Directory | FileAttributes.ReparsePoint;
            if ((state.Attributes & kind) == FileAttributes.Directory)
            {
                var actual = WorkingTreeFile.CapturePathIdentity(path);
                if ((File.GetAttributes(path) & kind) != FileAttributes.Directory ||
                    state.Identity is { } original && (actual?.Inode != original.Inode || actual?.Device != original.Device))
                    throw CheckoutWorktreeChanged();
                Directory.Delete(path);
                continue;
            }
            if (OperatingSystem.IsLinux() && (state.Attributes & kind) == 0)
            {
                using var file = WorkingTreeFile.OpenRead(path, followLinks: false);
                var removed = LinuxFileLease.Run(file, () =>
                {
                    var identity = WorkingTreeFile.CaptureIdentity(file);
                    if (state.Identity is not { } original || identity is not { } actual || !original.MatchesAfterRename(actual) ||
                        state.Content != Convert.ToHexString(SHA256.HashData(file))) throw CheckoutWorktreeChanged();
                    WorkingTreeFile.VerifyUnchanged(path, file, identity);
                    if (!LinuxFileLease.IsIntact(file)) throw CheckoutWorktreeChanged();
                    File.Delete(path);
                });
                if (removed != LinuxFileLease.Result.Acquired) throw CheckoutWorktreeChanged();
                continue;
            }
            if (!await CheckoutPathMatchesAsync(path, [stamped], descend: false)) throw CheckoutWorktreeChanged();
            if (state.Attributes.HasFlag(FileAttributes.Directory)) Directory.Delete(path);
            else File.Delete(path);
        }
    }

    private static async Task VerifyCheckoutOriginalsAsync(string root, List<CheckoutWorktreePath> paths, CancellationToken token)
    {
        foreach (var item in paths)
        {
            token.ThrowIfCancellationRequested();
            RequireShelfDirectoryParents(root, item.OriginalPath);
            var path = ProjectFilesService.FullPath(root, item.OriginalPath);
            if (!await CheckoutPathMatchesAsync(path, item.Original, afterRename: false)) throw CheckoutWorktreeChanged();
        }
    }

    private static async Task<bool> CheckoutPathMatchesAsync(string path, List<CheckoutPathState> expected, bool descend = true,
        bool afterRename = true)
    {
        var actual = await InspectCheckoutPathAsync(path, null, descend: descend);
        return expected.Count == actual.Count && expected.Zip(actual).All(pair => SameCheckoutPathState(pair.First, pair.Second, afterRename));
    }

    private static bool SameCheckoutPathState(CheckoutPathState expected, CheckoutPathState actual, bool afterRename) =>
        !afterRename ? expected == actual :
        expected == (actual with { Identity = expected.Identity }) &&
        (expected.Identity is not { } before || actual.Identity is { } after && before.MatchesAfterRename(after));

    private static async Task<List<CheckoutPathState>> InspectCheckoutPathAsync(string source, string? destination,
        Func<string, bool>? copyFile = null, bool descend = true)
    {
        var states = new List<CheckoutPathState>();
        await InspectAsync(source, destination, "");
        return states;

        async Task InspectAsync(string path, string? copy, string relative)
        {
            var attributes = ShelfFileAttributes(Path.GetDirectoryName(path)!, Path.GetFileName(path));
            if (attributes is null) return;
            var identity = WorkingTreeFile.CapturePathIdentity(path);
            var isDirectory = attributes.Value.HasFlag(FileAttributes.Directory);
            var isLink = attributes.Value.HasFlag(FileAttributes.ReparsePoint);
            if ((!isDirectory || isLink) && copyFile is not null && !copyFile(relative)) copy = null;
            if (copy is not null) Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            string? content = null;
            var modified = File.GetLastWriteTimeUtc(path);
            if (isLink)
            {
                content = (isDirectory ? (FileSystemInfo)new DirectoryInfo(path) : new FileInfo(path)).LinkTarget;
                if (content is null) throw CheckoutWorktreeChanged();
                if (copy is not null)
                {
                    if (isDirectory) Directory.CreateSymbolicLink(copy, content);
                    else File.CreateSymbolicLink(copy, content);
                }
            }
            else if (isDirectory)
            {
                if (copy is not null) Directory.CreateDirectory(copy);
            }
            else
            {
                await using var input = WorkingTreeFile.OpenRead(path, followLinks: false);
                using var digest = SHA256.Create();
                await using var output = copy is null ? Stream.Null : WorkingTreeFile.CreatePrivate(copy);
                await using var hashing = new CryptoStream(output, digest, CryptoStreamMode.Write, leaveOpen: true);
                await input.CopyToAsync(hashing);
                await hashing.FlushFinalBlockAsync();
                WorkingTreeFile.VerifyUnchanged(path, input, identity);
                if (copy is not null && !OperatingSystem.IsWindows()) File.SetUnixFileMode(copy, File.GetUnixFileMode(path));
                content = Convert.ToHexString(digest.Hash!);
            }

            // On Unix, a dot-prefixed name changes Hidden and whether the aggregate Normal flag is returned.
            var recordedAttributes = OperatingSystem.IsWindows() ? attributes.Value
                : attributes.Value & ~(FileAttributes.Hidden | FileAttributes.Normal);
            states.Add(new(relative, recordedAttributes, content, modified, identity));
            if (descend && isDirectory && !isLink)
                foreach (var child in Directory.EnumerateFileSystemEntries(path).Order(StringComparer.Ordinal))
                {
                    var name = Path.GetFileName(child);
                    await InspectAsync(child, copy is null ? null : Path.Combine(copy, name), relative + "/" + name);
                }
        }
    }
}
