using System.Text;
using Branches.App.Git;
using Branches.App.Models;

namespace Branches.App.Services;

public sealed partial class GitService
{
    private const string MergeFolder = "branches-merge";
    private const string MergeStashRef = "refs/stash";

    private static readonly string[] MergeStateFiles = ["MERGE_HEAD", "MERGE_RR", "MERGE_MSG", "MERGE_MODE", "SQUASH_MSG"];

    private static readonly string[] MergeHooks =
        ["reference-transaction", "post-index-change", "post-merge", "pre-merge-commit", "prepare-commit-msg", "commit-msg"];

    private readonly record struct MergeRefs(string? OrigHead, string? AutoMerge, string? Autostash);

    /// <summary>Run native merge in a private Git directory, then conditionally publish its worktree and Git state.</summary>
    private async Task<OperationOutcome?> TryPrepareMergeAsync(string root, IReadOnlyList<string> args, string? reference,
        string failure, CancellationToken token)
    {
        var abort = reference is null;
        if (reference is not null && !reference.StartsWith("refs/heads/", StringComparison.Ordinal) &&
            !reference.StartsWith("refs/remotes/", StringComparison.Ordinal) &&
            !reference.StartsWith("refs/tags/", StringComparison.Ordinal)) return null;

        var git = await GitDirAsync(root, token);
        if (DetectOperation(git.Windows) != (abort ? RepositoryOperation.Merge : RepositoryOperation.None) ||
            !abort && MergeStateFiles.Any(file => File.Exists(Path.Combine(git.Windows, file))) ||
            Directory.Exists(Path.Combine(git.Windows, "sequencer")) ||
            File.Exists(Path.Combine(git.Windows, "CHERRY_PICK_HEAD")) || File.Exists(Path.Combine(git.Windows, "REVERT_HEAD")) ||
            await IsSparseCheckoutAsync(root, failure, token)) return null;

        var head = await ReadCommitTargetAsync(root, token);
        if (head.Commit is not { } current || head.Reference != "HEAD" && !head.Reference.StartsWith("refs/heads/", StringComparison.Ordinal))
            return null;
        var immediateHead = await RunAsync(root, ["symbolic-ref", "--quiet", "--no-recurse", "HEAD"], _timeout, token);
        if (head.Reference == "HEAD" ? !IsQuietMissing(immediateHead) :
            !immediateHead.Success || immediateHead.StandardOutput.Trim() != head.Reference) return null;

        var beforeRefs = await ReadMergeRefsAsync(token);
        if (!abort && beforeRefs.Autostash is not null) return null;
        if (await ReadMergeConfigurationAsync(root, head.Reference, abort, failure, token) is not { } configured) return null;

        string? incomingRef = null;
        var fullWorktree = beforeRefs.Autostash is not null || configured ||
            args.Contains("--no-ff") || args.Contains("--squash");
        var changes = new List<CommitIndexChange>();
        if (reference is not null)
        {
            var symbolic = await RunAsync(root, ["symbolic-ref", "--quiet", "--no-recurse", reference], _timeout, token);
            if (!IsQuietMissing(symbolic) || await ReadExactMergeRefAsync(root, reference, failure, token) is not { } incoming)
                return null;
            incomingRef = incoming;
            var target = await ReadCommitHeadAsync(root, token, reference + "^{commit}");
            if (target is null) return null;
            if (!fullWorktree)
            {
                var ancestor = await RunAsync(root, ["merge-base", "--is-ancestor", current, target], _timeout, token);
                if (!ancestor.Success && !IsQuietMissing(ancestor)) Check(ancestor, failure);
                fullWorktree = !ancestor.Success;
            }
            changes.AddRange(await ReadCheckoutTreeChangesAsync(root, current, target, token));
        }
        if (beforeRefs.Autostash is { } stash)
            changes.AddRange(await ReadCheckoutTreeChangesAsync(root, current, stash, token));
        if (changes.Any(change => change.Before.Mode == "160000" || change.After.Mode == "160000")) return null;

        var common = await RequireAsync(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], failure, token);
        var nativeCommon = GitRecords.RemoveFinalLineFeed(common.StandardOutput);
        var commonDirectory = ToWindowsPath(root, nativeCommon);
        var objects = await RequireAsync(root, ["rev-parse", "--path-format=absolute", "--git-path", "objects"], failure, token);
        var nativeObjects = GitRecords.RemoveFinalLineFeed(objects.StandardOutput);
        if (new[] { "ORIG_HEAD", "AUTO_MERGE", "MERGE_AUTOSTASH" }.Any(name =>
            File.Exists(Path.Combine(commonDirectory, "logs", name)) || File.Exists(Path.Combine(git.Windows, "logs", name))))
            return null;
        var storage = await RequireAsync(root, ["rev-parse", "--show-ref-format"], failure, token);
        var reftable = storage.StandardOutput.Trim() == "reftable";

        var name = MergeFolder + "-operation-" + Guid.NewGuid().ToString("N");
        var scratch = Path.Combine(git.Windows, name);
        var native = git.Native.TrimEnd('/', '\\') + "/" + name;
        var shadow = Path.Combine(scratch, "worktree");
        var privateGit = Path.Combine(scratch, "git");
        var index = Path.Combine(git.Windows, "index");
        var privateIndex = Path.Combine(privateGit, "index");
        var nativeIndex = native + "/git/index";
        var originalIndex = Path.Combine(scratch, "original-index");
        var runner = _runnerFor(root);
        var indexLock = File.Open(index + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var indexInstalled = false;
        var keepScratch = false;
        Exception? commitError = null;
        try
        {
            var beforeState = await ReadMergeStateAsync(git.Windows, token);
            if (abort ? beforeState["MERGE_HEAD"] is null : beforeState.Values.Any(bytes => bytes is not null))
                throw CheckoutWorktreeChanged();
            if (await ReadCommitTargetAsync(root, token) != head || await ReadMergeRefsAsync(token) != beforeRefs)
                throw CheckoutWorktreeChanged();
            Directory.CreateDirectory(privateGit);
            CopyIndexForPublication(index, originalIndex, privateIndex);
            var staged = CommitIndexEntries.ReadChanges(await ReadShelfPathOutputAsync(root,
                ["diff", "--cached", "--raw", "--no-renames", "--no-abbrev", "--ignore-submodules=none", "-z", current, "--"],
                failure, token, nativeIndex)).ToArray();
            if (staged.Any(change => change.Before.Mode == "160000" || change.After.Mode == "160000")) return null;
            var indexEntries = await ReadIndexEntriesAsync([]);
            if (indexEntries.Any(entry => entry.Unmerged && (!abort || entry.GitLink))) return null;

            var paths = changes.Concat(staged).Select(change => change.Path)
                .Concat(indexEntries.Where(entry => !entry.GitLink && (fullWorktree || entry.Unmerged)).Select(entry => entry.Path))
                .Distinct(StringComparer.Ordinal).ToArray();
            var pathComparer = CheckoutPathComparer(root);
            if (paths.Length != paths.Distinct(pathComparer).Count()) return null;
            var ignoreFiles = paths.SelectMany(ParentPaths).Select(dir => dir + "/.gitignore").Append(".gitignore")
                .Where(file => ShelfFileAttributes(root, file) is not null);
            var captured = await CapturePublicationPathsAsync(root, shadow, paths.Concat(ignoreFiles), token);

            var hooks = "core.hooksPath=" + native + "/no-hooks";
            var split = await RequireAsync(root, ["rev-parse", "--shared-index-path"], failure, token);
            var hasSplitIndex = GitRecords.RemoveFinalLineFeed(split.StandardOutput).Length != 0;
            if (hasSplitIndex)
                Check(await runner.RunAsync(root, ["-c", hooks, "update-index", "--no-split-index"], LongTimeout, token,
                    indexFile: nativeIndex), failure);

            await WriteAlternateAsync(privateGit, nativeObjects, token);
            Directory.CreateDirectory(Path.Combine(privateGit, "refs"));
            var format = current.Length == 64 ? "[core]\nrepositoryformatversion = 1\n[extensions]\nobjectformat = sha256\n" :
                "[core]\nrepositoryformatversion = 0\n";
            await File.WriteAllTextAsync(Path.Combine(privateGit, "config"), format, token);
            var info = Directory.CreateDirectory(Path.Combine(privateGit, "info"));
            foreach (var file in new[] { "attributes", "exclude", "grafts" })
                CopyMergeFile(Path.Combine(commonDirectory, "info", file), Path.Combine(info.FullName, file));
            CopyMergeFile(Path.Combine(commonDirectory, "shallow"), Path.Combine(privateGit, "shallow"));
            var expectedHead = head.Reference == "HEAD" ? current : "ref: " + head.Reference;
            await WritePrivateRefAsync("HEAD", expectedHead);
            if (head.Reference != "HEAD") await WritePrivateRefAsync(head.Reference, current);
            if (reference is not null) await WritePrivateRefAsync(reference, incomingRef!);
            await WritePrivateRefAsync("ORIG_HEAD", beforeRefs.OrigHead);
            await WritePrivateRefAsync("AUTO_MERGE", beforeRefs.AutoMerge);
            await WritePrivateRefAsync("MERGE_AUTOSTASH", beforeRefs.Autostash);
            foreach (var (file, bytes) in beforeState)
                if (bytes is not null) await File.WriteAllBytesAsync(Path.Combine(privateGit, file), bytes, token);

            var options = new List<string> { "--git-dir=" + native + "/git", "--work-tree=" + native + "/worktree",
                "-c", "include.path=" + nativeCommon.TrimEnd('/', '\\') + "/config" };
            if (File.Exists(Path.Combine(git.Windows, "config.worktree")))
                options.AddRange(["-c", "include.path=" + git.Native.TrimEnd('/', '\\') + "/config.worktree"]);
            options.AddRange(["-c", hooks, "-c", "core.fsmonitor=false", "-c", "core.logAllRefUpdates=true",
                "-c", "maintenance.auto=false", "-c", "gc.auto=0"]);
            options.AddRange(await CheckoutFilterCommandsAsync(root, failure, token));
            var prepared = await runner.RunAsync(root, [.. options, .. args], LongTimeout, token, indexFile: nativeIndex);
            if (prepared.TimedOut || prepared.OutputTruncated) Check(prepared, failure);

            var afterIndex = await ReadIndexEntriesAsync(options);
            var afterHead = await ReadPrivateRefAsync(head.Reference) ?? throw CheckoutWorktreeChanged();
            var afterRefs = new MergeRefs(await ReadPrivateRefAsync("ORIG_HEAD"), await ReadPrivateRefAsync("AUTO_MERGE"),
                await ReadPrivateRefAsync("MERGE_AUTOSTASH"));
            var savedAutostash = await ReadPrivateRefAsync(MergeStashRef);
            var recoveryRef = savedAutostash is null ? null : MergeAutostashRefPrefix + name;
            var afterState = await ReadMergeStateAsync(privateGit, token);
            var knownPaths = paths.Concat(indexEntries.Select(entry => entry.Path)).ToHashSet(pathComparer);
            var capturedPaths = captured.Select(item => item.OriginalPath).ToHashSet(pathComparer);
            // Git can synthesize a different path for a rename collision. The original obstructing path must be considered by Git.
            if (afterIndex.Any(entry => !knownPaths.Contains(entry.Path) && !ParentPaths(entry.Path).Any(capturedPaths.Contains)))
            {
                foreach (var item in captured)
                    if (!await CheckoutPathMatchesAsync(ProjectFilesService.FullPath(root, item.OriginalPath), item.Original))
                        throw CheckoutWorktreeChanged();
                if (await ReadCommitTargetAsync(root, token) != head || await ReadMergeRefsAsync(token) != beforeRefs ||
                    reference is not null && await ReadExactMergeRefAsync(root, reference, failure, token) != incomingRef)
                    throw CheckoutWorktreeChanged();
                return null;
            }

            string? reflogMessage = null;
            if (File.Exists(Path.Combine(privateGit, "logs", "HEAD")))
            {
                var reflog = await runner.RunAsync(root, [.. options, "reflog", "-1", "--format=%gs"], _timeout, token, indexFile: nativeIndex);
                Check(reflog, failure);
                reflogMessage = GitRecords.RemoveFinalLineFeed(reflog.StandardOutput);
            }
            if (hasSplitIndex) await RestoreSplitIndexAsync(runner, root, nativeIndex);
            var indexChanged = File.Exists(privateIndex) &&
                (!File.Exists(originalIndex) || !await GitFileMatchesAsync(privateIndex, await File.ReadAllBytesAsync(originalIndex, token), token));
            await InstallMergeObjectsAsync(privateGit, ToWindowsPath(root, nativeObjects), current.Length, token);
            token.ThrowIfCancellationRequested();
            using var recoveryLease = recoveryRef is null ? null : WorkingTreeFile.CreatePrivate(MergeAutostashLeasePath(commonDirectory, name));
            await PublishOperationWorktreeAsync(root, shadow, head, captured, PublishAsync);
            if (recoveryRef is not null)
            {
                await TransferSavedAutostashAsync(runner, root, commonDirectory, reftable, recoveryRef, savedAutostash!, failure);
                recoveryLease!.Dispose();
                DeleteMergeAutostashLease(commonDirectory, name);
            }
            if (commitError is not null) throw new IOException(failure, commitError);
            if (!abort && afterIndex.Any(entry => entry.Unmerged))
                return new OperationOutcome(true, (prepared.StandardOutput + "\n" + prepared.StandardError).Trim());
            if (prepared.Success) return OperationOutcome.Done(prepared.StandardOutput);
            throw new GitOperationException(failure, prepared);

            async Task<MergeIndexEntry[]> ReadIndexEntriesAsync(IReadOnlyList<string> options)
            {
                var output = await ReadShelfPathOutputAsync(root, [.. options, "ls-files", "--stage", "-z"], failure, token, nativeIndex);
                return output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(entry =>
                {
                    var separator = entry.IndexOf('\t');
                    return new MergeIndexEntry(entry[(separator + 1)..], entry[separator - 1] != '0',
                        entry.StartsWith("160000 ", StringComparison.Ordinal));
                }).ToArray();
            }

            async Task WritePrivateRefAsync(string name, string? contents)
            {
                if (contents is null) return;
                var file = Path.Combine(privateGit, name);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllTextAsync(file, contents + "\n", token);
            }

            async Task<string?> ReadPrivateRefAsync(string name)
            {
                var bytes = await ReadGitFileAsync(Path.Combine(privateGit, name), token);
                if (bytes is null) return null;
                var value = Encoding.ASCII.GetString(bytes).TrimEnd('\r', '\n');
                RequireHash(value);
                if (value.Length != current.Length) throw CheckoutWorktreeChanged();
                return value;
            }

            async Task PublishAsync()
            {
                var generations = reftable ? await ReadReftableGenerationsAsync(commonDirectory, git.Windows) : [];
                if (await ReadCommitTargetAsync(root, CancellationToken.None) != head) throw CheckoutWorktreeChanged();
                var absent = new string('0', current.Length);
                var updates = reflogMessage is null ? RefUpdate(head.Reference, current, afterHead) :
                    $"update {head.Reference} {afterHead} {current}\n";
                if (reference is not null && reference != head.Reference) updates += $"verify {reference} {incomingRef}\n";
                updates += RefUpdate("ORIG_HEAD", beforeRefs.OrigHead, afterRefs.OrigHead);
                updates += RefUpdate("AUTO_MERGE", beforeRefs.AutoMerge, afterRefs.AutoMerge);
                updates += RefUpdate("MERGE_AUTOSTASH", beforeRefs.Autostash, afterRefs.Autostash);
                if (recoveryRef is not null) updates += $"create {recoveryRef} {savedAutostash}\n";
                var removedState = new List<string>();
                var installedState = new List<string>();
                try
                {
                    var result = await runner.RunPreparedReferenceTransactionAsync(root, updates, async checkToken =>
                    {
                        // The WSL runner serializes Git commands. Check the locked state from the filesystem.
                        if (!await GitFilesMatchAsync(generations, checkToken)) return false;
                        if (!reftable)
                        {
                            if ((await File.ReadAllTextAsync(Path.Combine(git.Windows, "HEAD"), checkToken)).TrimEnd('\r', '\n') != expectedHead)
                                return false;
                            foreach (var candidate in new[] { head.Reference, reference }.OfType<string>().Where(name => name != "HEAD"))
                                if (await ReadGitFileAsync(Path.Combine(commonDirectory, candidate), checkToken) is { } loose &&
                                    loose.AsSpan().StartsWith("ref:"u8)) return false;
                        }
                        foreach (var (file, bytes) in beforeState)
                            if (!await MergeFileMatchesAsync(Path.Combine(git.Windows, file), bytes, checkToken)) return false;
                        foreach (var (file, bytes) in beforeState)
                        {
                            var next = afterState[file];
                            if (bytes is null ? next is null : next is not null && bytes.AsSpan().SequenceEqual(next)) continue;
                            var live = Path.Combine(git.Windows, file);
                            if (bytes is not null)
                            {
                                var saved = Path.Combine(scratch, file);
                                File.Move(live, saved);
                                removedState.Add(file);
                                if (!await GitFileMatchesAsync(saved, bytes, checkToken)) throw CheckoutWorktreeChanged();
                            }
                            if (next is not null)
                            {
                                File.Move(Path.Combine(privateGit, file), live);
                                installedState.Add(file);
                            }
                        }
                        if (indexChanged)
                        {
                            await PublishIndexAsync(privateIndex, index, indexLock);
                            indexInstalled = true;
                        }
                        return true;
                    }, LongTimeout, CancellationToken.None, reflogMessage);
                    if (result is { Success: true, StandardOutput: "commit: ok" }) return;
                    if (result.StandardOutput == "abort: ok") throw CheckoutWorktreeChanged();
                    Check(result, failure);
                    throw CheckoutWorktreeChanged();
                }
                catch (Exception error) when (indexInstalled || removedState.Count != 0 || installedState.Count != 0)
                {
                    try
                    {
                        var before = (head, beforeRefs, (string?)null);
                        var after = ((Commit: (string?)afterHead, head.Reference), afterRefs, savedAutostash);
                        var committedDraft = recoveryRef is null ? null : await ReadExactMergeRefAsync(root, recoveryRef, failure, CancellationToken.None);
                        var actual = (await ReadCommitTargetAsync(root, CancellationToken.None), await ReadMergeRefsAsync(CancellationToken.None), committedDraft);
                        if (actual != before && actual == after)
                        {
                            commitError = error;
                            return;
                        }
                        if (actual != before || actual == after && reflogMessage is not null) throw CheckoutWorktreeChanged();
                        if (indexInstalled) await RestoreSwitchIndexAsync(index, originalIndex, privateIndex);
                        foreach (var file in installedState.AsEnumerable().Reverse())
                        {
                            var live = Path.Combine(git.Windows, file);
                            var displaced = Path.Combine(privateGit, file);
                            File.Move(live, displaced);
                            if (!await GitFileMatchesAsync(displaced, afterState[file]!, CancellationToken.None))
                            {
                                File.Move(displaced, live);
                                throw CheckoutWorktreeChanged();
                            }
                        }
                        foreach (var file in removedState.AsEnumerable().Reverse())
                            File.Move(Path.Combine(scratch, file), Path.Combine(git.Windows, file));
                    }
                    catch (Exception restore) when (restore is IOException or UnauthorizedAccessException or GitOperationException or InvalidOperationException)
                    {
                        keepScratch = true;
                        throw new SwitchPublicationUncertainException(scratch, new AggregateException(error, restore));
                    }
                    throw;
                }

                string RefUpdate(string name, string? before, string? after) => before == after
                    ? $"verify {name} {before ?? absent}\n"
                    : after is null ? $"delete {name} {before}\n" : $"update {name} {after} {before ?? absent}\n";
            }
        }
        finally
        {
            indexLock.Dispose();
            if (!indexInstalled) File.Delete(indexLock.Name);
            if (!keepScratch) DeleteOperationScratch(scratch);
        }

        async Task<MergeRefs> ReadMergeRefsAsync(CancellationToken readToken) => new(
            await ReadExactMergeRefAsync(root, "ORIG_HEAD", failure, readToken),
            await ReadExactMergeRefAsync(root, "AUTO_MERGE", failure, readToken),
            await ReadExactMergeRefAsync(root, "MERGE_AUTOSTASH", failure, readToken));
    }

    private async Task<string?> ReadExactMergeRefAsync(string root, string name, string failure, CancellationToken token)
    {
        var result = await RunAsync(root, ["show-ref", "--verify", "--hash", name], _timeout, token);
        if (!result.TimedOut && result.ExitCode == 128 &&
            result.StandardError.TrimEnd() == $"fatal: '{name}' - not a valid ref") return null;
        Check(result, failure);
        return result.StandardOutput.Trim();
    }

    private sealed record MergeIndexEntry(string Path, bool Unmerged, bool GitLink);

    private static async Task<Dictionary<string, byte[]?>> ReadMergeStateAsync(string gitDirectory, CancellationToken token)
    {
        var state = new Dictionary<string, byte[]?>();
        foreach (var file in MergeStateFiles) state.Add(file, await ReadGitFileAsync(Path.Combine(gitDirectory, file), token));
        return state;
    }

    private static Task<bool> MergeFileMatchesAsync(string path, byte[]? expected, CancellationToken token) =>
        expected is null ? Task.FromResult(!File.Exists(path)) : GitFileMatchesAsync(path, expected, token);

    private static async Task InstallMergeObjectsAsync(string privateGit, string objects, int hashLength, CancellationToken token)
    {
        var source = Path.Combine(privateGit, "objects");
        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            var prefix = Path.GetFileName(directory);
            if (prefix.Length != 2 || !prefix.All(Uri.IsHexDigit)) continue;
            var destination = Directory.CreateDirectory(Path.Combine(objects, prefix)).FullName;
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                var name = Path.GetFileName(file);
                if (name.Length != hashLength - 2 || !name.All(Uri.IsHexDigit)) continue;
                token.ThrowIfCancellationRequested();
                var target = Path.Combine(destination, name);
                if (File.Exists(target)) continue;
                var temporary = Path.Combine(destination, "tmp_obj_branches_" + Guid.NewGuid().ToString("N"));
                try
                {
                    await using (var input = File.OpenRead(file))
                    await using (var output = File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, File.GetUnixFileMode(file));
                        await input.CopyToAsync(output, token);
                        output.Flush(flushToDisk: true);
                    }
                    try { File.Move(temporary, target); }
                    catch (IOException) when (File.Exists(target)) { }
                }
                finally { File.Delete(temporary); }
            }
        }
    }

    // The nullable result distinguishes worktree-local integrations from settings that can run privately.
    // For a real merge or autostash, Git also saves or examines the dirty files outside the incoming paths.
    private async Task<bool?> ReadMergeConfigurationAsync(string root, string head, bool abort, string failure, CancellationToken token)
    {
        var config = await RequireAsync(root, ["config", "--null", "--list"], failure, token);
        var fullWorktree = false;
        foreach (var entry in config.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = entry.IndexOf('\n');
            var key = separator < 0 ? entry : entry[..separator];
            var value = separator < 0 ? "" : entry[(separator + 1)..];
            if (key.StartsWith("includeif.", StringComparison.Ordinal) || key == "extensions.partialclone" ||
                key == "core.logallrefupdates" && value.Equals("always", StringComparison.OrdinalIgnoreCase) ||
                key == "core.sharedrepository" && value is not ("false" or "umask" or "0") ||
                key == "submodule.recurse" && value != "false" ||
                key.StartsWith("remote.", StringComparison.Ordinal) && key.EndsWith(".promisor", StringComparison.Ordinal) ||
                key.StartsWith("hook.", StringComparison.Ordinal) && key.EndsWith(".event", StringComparison.Ordinal) &&
                    MergeHooks.Contains(value) ||
                key.StartsWith("merge.", StringComparison.Ordinal) && key.EndsWith(".driver", StringComparison.Ordinal) ||
                key == "rerere.enabled" && value != "false") return null;
            if (abort) continue;
            if (key is "commit.gpgsign" or "merge.verifysignatures" && value != "false") return null;
            if (key is "pull.twohead" or "pull.octopus")
            {
                if (!IsBuiltInMergeStrategy(value)) return null;
                fullWorktree = true;
            }
            if (head.StartsWith("refs/heads/", StringComparison.Ordinal) && key == "branch." + head["refs/heads/".Length..] + ".mergeoptions")
            {
                var supportedOption = value is "--ff" or "--no-ff" or "--ff-only" or "--no-commit" or "--squash" or "--autostash" ||
                    value.StartsWith("-s ", StringComparison.Ordinal) && IsBuiltInMergeStrategy(value[3..]) ||
                    value.StartsWith("--strategy=", StringComparison.Ordinal) && IsBuiltInMergeStrategy(value["--strategy=".Length..]);
                if (!supportedOption) return null;
                fullWorktree = true;
            }
            if (key is "merge.ff" or "merge.autostash") fullWorktree = true;
        }
        var hookPath = await RequireAsync(root, ["rev-parse", "--path-format=absolute", "--git-path", "hooks"], failure, token);
        var hooks = ToWindowsPath(root, GitRecords.RemoveFinalLineFeed(hookPath.StandardOutput));
        if ((abort ? new[] { "reference-transaction", "post-index-change" } : MergeHooks).Any(hook => File.Exists(Path.Combine(hooks, hook))))
            return null;
        var rrCache = await RequireAsync(root, ["rev-parse", "--path-format=absolute", "--git-path", "rr-cache"], failure, token);
        if (Directory.Exists(ToWindowsPath(root, GitRecords.RemoveFinalLineFeed(rrCache.StandardOutput)))) return null;
        var replacements = await RequireAsync(root, ["for-each-ref", "--count=1", "--format=%(refname)", "refs/replace/"], failure, token);
        return replacements.StandardOutput.Length == 0 ? fullWorktree : null;
    }

    private static bool IsBuiltInMergeStrategy(string strategy) => strategy is "ort" or "recursive" or "ours" or "resolve" or "subtree" or "octopus";

    private static void CopyMergeFile(string source, string destination)
    {
        if (File.Exists(source)) File.Copy(source, destination);
    }
}
