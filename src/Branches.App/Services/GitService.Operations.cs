using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Localization;

namespace Branches.App.Services;

/// <summary>Branch operations: pull, push, merge, rebase, stash, continuing and aborting unfinished operations, and comparison.</summary>
public sealed partial class GitService
{
    /// <summary>The maximum commits shown in push, comparison, and unmerged-commit lists; additional commits are omitted.</summary>
    private const int ListLimit = 300;

    private const string SummaryFormat = "%H%x00%an%x00%at%x00%s";

    /// <summary>A reference suitable for git: HEAD or a full <c>refs/…</c> name without revision operators.</summary>
    [GeneratedRegex(@"^(HEAD|refs/[^\s~^:?*\[\\]+|[0-9a-fA-F]{4,64})$")]
    private static partial Regex ReferencePattern();

    private static void RequireReference(string reference)
    {
        if (!ReferencePattern().IsMatch(reference) || reference.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException(L.T("git.invalidReference", reference));
    }

    private TimeSpan LongTimeout => _fetchTimeout;

    public async Task<IReadOnlyList<string>> GetRemotesAsync(string path, CancellationToken cancellationToken = default)
    {
        var result = await RequireAsync(path, ["remote"], L.T("git.failedReadListRemotes"), cancellationToken);
        return result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    public async Task<OperationOutcome> PullAsync(string path, PullMode mode, bool autoStash, string? remote = null,
        string? branch = null, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "pull", mode == PullMode.Rebase ? "--rebase" : "--no-rebase" };
        if (mode == PullMode.Merge) args.Add("--no-edit");
        args.Add(autoStash ? "--autostash" : "--no-autostash");

        if (remote is not null || branch is not null)
        {
            if (remote is null || branch is null) throw new ArgumentException(L.T("git.pullingSpecificBranchNeeds"));
            var remotes = await GetRemotesAsync(path, cancellationToken);
            if (!remotes.Contains(remote, StringComparer.Ordinal)) throw new ArgumentException(L.T("git.noRemoteNamed", remote));
            await RequireValidNameAsync(path, branch, cancellationToken);
            args.Add(remote);
            args.Add(branch);
        }

        return await RunOperationAsync(path, args, L.T("git.failedPull"), cancellationToken);
    }

    public async Task FastForwardBranchAsync(string path, string name, CancellationToken cancellationToken = default)
    {
        await RequireValidNameAsync(path, name, cancellationToken);
        var target = "refs/heads/" + name;
        var upstream = await RequireAsync(path, ["rev-parse", "--symbolic-full-name", name + "@{upstream}"],
            L.T("git.failedPull"), cancellationToken);
        var source = upstream.StandardOutput.Trim();
        RequireReference(source);
        // If already ahead (or equal), leave local commits intact.
        var contained = await RunAsync(path, ["merge-base", "--is-ancestor", source, target], _timeout, cancellationToken);
        if (contained.Success) return;
        // A non-forced fetch refuses divergence and branches checked out in any worktree, including this one.
        await RequireAsync(path, ["fetch", "--no-tags", "--no-write-fetch-head", ".", source + ":" + target],
            L.T("git.failedPull"), cancellationToken, LongTimeout);
    }

    public async Task PushAsync(string path, PushRequest request, CancellationToken cancellationToken = default)
    {
        var remotes = await GetRemotesAsync(path, cancellationToken);
        if (!remotes.Contains(request.Remote, StringComparer.Ordinal)) throw new ArgumentException(L.T("git.noRemoteNamed", request.Remote));
        await RequireValidNameAsync(path, request.LocalBranch, cancellationToken);
        await RequireValidNameAsync(path, request.RemoteBranch, cancellationToken);

        var args = new List<string> { "push" };
        if (request.SetUpstream) args.Add("--set-upstream");
        // Use --force-with-lease: reject the push if the server contains unseen commits from others.
        if (request.ForceWithLease) args.Add("--force-with-lease");
        args.Add(request.Remote);
        // Full reference names avoid ambiguity when a new remote branch has no known type yet.
        args.Add($"refs/heads/{request.LocalBranch}:refs/heads/{request.RemoteBranch}");
        await RequireAsync(path, args, L.T("git.failedPushChanges"), cancellationToken, LongTimeout);
    }

    public async Task<PushPreview> GetPushPreviewAsync(string path, BranchInfo branch, CancellationToken cancellationToken = default)
    {
        if (branch.Kind != BranchKind.Local) throw new ArgumentException(L.T("git.onlyLocalBranchPushed"));
        var remotes = await GetRemotesAsync(path, cancellationToken);
        var upstream = branch.HasRemoteUpstream && branch.Upstream is { } upstreamName ? RemoteNames.Split(upstreamName, remotes) : null;

        // With an upstream, show commits ahead of it; otherwise, show everything absent from all remote branches.
        var range = upstream is { } u
            ? new[] { $"refs/remotes/{u.Remote}/{u.Branch}..{branch.FullRef}" }
            : new[] { branch.FullRef, "--not", "--remotes" };
        var commits = await ReadSummariesAsync(path, range, cancellationToken);
        return new PushPreview(remotes, upstream?.Remote, upstream?.Branch, commits.Take(ListLimit).ToList(), commits.Count > ListLimit);
    }

    public async Task<OperationOutcome> MergeAsync(string path, string reference, MergeMode mode, CancellationToken cancellationToken = default)
    {
        RequireReference(reference);
        var args = new List<string> { "merge", "--no-edit" };
        if (mode == MergeMode.NoFastForward) args.Add("--no-ff");
        else if (mode == MergeMode.Squash) args.Add("--squash");
        if (mode != MergeMode.Squash && await MergeMessageAsync(path, reference, cancellationToken) is { } message) args.AddRange(["-m", message]);
        args.Add(reference);
        var failure = L.T("git.failedMerge");
        if (await TryPrepareMergeAsync(path, args, reference, failure, cancellationToken) is { } prepared)
            return prepared;
        return await RunOperationAsync(path, args, failure, cancellationToken);
    }

    /// <summary>
    /// Uses the conventional merge commit message ("Merge branch 'feature' into release"). Pass git the full reference name
    /// because a short name could match a tag; git would otherwise put "Merge branch 'refs/heads/feature'" in the message.
    /// </summary>
    private async Task<string?> MergeMessageAsync(string path, string reference, CancellationToken cancellationToken)
    {
        string? subject = reference switch
        {
            _ when reference.StartsWith("refs/heads/", StringComparison.Ordinal) => $"Merge branch '{reference["refs/heads/".Length..]}'",
            _ when reference.StartsWith("refs/remotes/", StringComparison.Ordinal) => $"Merge remote-tracking branch '{reference["refs/remotes/".Length..]}'",
            _ when reference.StartsWith("refs/tags/", StringComparison.Ordinal) => $"Merge tag '{reference["refs/tags/".Length..]}'",
            _ => null
        };
        if (subject is null) return null;

        // As in git's default behavior, omit "into …" when merging into main or master.
        var head = await RunAsync(path, ["symbolic-ref", "--quiet", "--short", "HEAD"], _timeout, cancellationToken);
        var current = head.Success ? head.StandardOutput.Trim() : "";
        return current.Length == 0 || current is "main" or "master" ? subject : $"{subject} into {current}";
    }

    public async Task<OperationOutcome> RebaseAsync(string path, string onto, CancellationToken cancellationToken = default)
    {
        RequireReference(onto);
        return await RunOperationAsync(path, ["rebase", onto], L.T("git.failedRebase"), cancellationToken);
    }

    private static string OperationCommand(RepositoryOperation operation) => operation switch
    {
        RepositoryOperation.Merge => "merge",
        RepositoryOperation.Rebase => "rebase",
        RepositoryOperation.CherryPick => "cherry-pick",
        RepositoryOperation.Revert => "revert",
        _ => throw new InvalidOperationException(L.T("git.noOperationProgress"))
    };

    public Task<OperationOutcome> ContinueOperationAsync(string path, RepositoryOperation operation, CancellationToken cancellationToken = default) =>
        RunOperationAsync(path, [OperationCommand(operation), "--continue"], L.T("git.failedContinueOperation"), cancellationToken);

    public Task<OperationOutcome> SkipOperationAsync(string path, RepositoryOperation operation, CancellationToken cancellationToken = default)
    {
        if (operation == RepositoryOperation.Merge) throw new InvalidOperationException(L.T("git.mergeCannotSkippedOnly"));
        return RunOperationAsync(path, [OperationCommand(operation), "--skip"], L.T("git.failedSkipCommit"), cancellationToken);
    }

    public async Task AbortOperationAsync(string path, RepositoryOperation operation, CancellationToken cancellationToken = default)
    {
        string[] args = [OperationCommand(operation), "--abort"];
        var failure = L.T("git.failedAbortOperation");
        if (operation == RepositoryOperation.Merge &&
            await TryPrepareMergeAsync(path, args, null, failure, cancellationToken) is not null) return;
        await RequireAsync(path, args, failure, cancellationToken, LongTimeout);
    }

    public async Task<IReadOnlyList<string>> GetConflictedFilesAsync(string path, CancellationToken cancellationToken = default)
    {
        var result = await RequireAsync(path, ["diff", "--name-only", "--diff-filter=U", "-z"], L.T("git.failedGetConflictedFiles"), cancellationToken);
        return result.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToList();
    }

    public async Task StageFileAsync(string path, string filePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException(L.T("git.noFilePathSpecified"));
        await RequireAsync(path, ["--literal-pathspecs", "add", "--", filePath], L.T("git.failedMarkFileResolved"), cancellationToken);
    }

    public async Task<bool> StashPushAsync(string path, string message, CancellationToken cancellationToken = default)
    {
        var result = await RequireAsync(path, ["stash", "push", "--include-untracked", "-m", message],
            L.T("git.failedStashLocalChanges"), cancellationToken, LongTimeout);
        return StashCreated(result);
    }

    public async Task ForceDeleteBranchAsync(string path, string name, CancellationToken cancellationToken = default) =>
        await RequireAsync(path, ["branch", "--delete", "--force", "--", name], L.T("git.failedDeleteBranch"), cancellationToken);

    public async Task<IReadOnlyList<CommitSummary>> GetUnmergedCommitsAsync(string path, string name, CancellationToken cancellationToken = default)
    {
        await RequireValidNameAsync(path, name, cancellationToken);
        var commits = await ReadSummariesAsync(path, [$"HEAD..refs/heads/{name}"], cancellationToken);
        return commits.Take(ListLimit).ToList();
    }

    public async Task DeleteRemoteBranchAsync(string path, string remoteBranch, CancellationToken cancellationToken = default)
    {
        var remotes = await GetRemotesAsync(path, cancellationToken);
        var split = RemoteNames.Split(remoteBranch, remotes) ?? throw new ArgumentException(L.T("common.failedDetermineRemote", remoteBranch));
        await RequireValidNameAsync(path, split.Branch, cancellationToken);
        await RequireAsync(path, ["push", split.Remote, "--delete", split.Branch], L.T("git.failedDeleteBranchRemote"),
            cancellationToken, LongTimeout);
    }

    public async Task<CompareResult> CompareAsync(string path, string leftRef, string rightRef, CancellationToken cancellationToken = default)
    {
        var leftHash = await ResolveCommitAsync(path, leftRef, cancellationToken);
        var rightHash = await ResolveCommitAsync(path, rightRef, cancellationToken);

        var onlyLeft = await ReadSummariesAsync(path, [$"{rightHash}..{leftHash}"], cancellationToken);
        var onlyRight = await ReadSummariesAsync(path, [$"{leftHash}..{rightHash}"], cancellationToken);

        // Unrelated histories may have no common ancestor; compare against the empty tree in that case.
        var baseResult = await RunAsync(path, ["merge-base", leftHash, rightHash], _timeout, cancellationToken);
        string baseHash;
        if (baseResult.Success && baseResult.StandardOutput.Trim() is { Length: > 0 } mergeBase)
        {
            baseHash = mergeBase;
        }
        else
        {
            var empty = await RequireAsync(path, ["hash-object", "-t", "tree", "--stdin"], L.T("git.failedDetermineEmptyTree"), cancellationToken);
            baseHash = empty.StandardOutput.Trim();
        }
        RequireHash(baseHash);

        var changes = await RequireAsync(path, ["diff-tree", "-r", "-M", "--name-status", "-z", "--no-commit-id", baseHash, rightHash],
            L.T("git.failedGetFilesChanged"), cancellationToken);
        var truncated = onlyLeft.Count > ListLimit || onlyRight.Count > ListLimit;
        return new CompareResult(leftRef, rightRef, leftHash, rightHash, baseHash,
            onlyLeft.Take(ListLimit).ToList(), onlyRight.Take(ListLimit).ToList(), NameStatusParser.Parse(changes.StandardOutput), truncated);
    }

    public async Task<(IReadOnlyList<ChangedFile> Files, string Hash)> GetWorkingTreeChangesAsync(string path, string reference, CancellationToken cancellationToken = default)
    {
        var hash = await ResolveCommitAsync(path, reference, cancellationToken);
        var changes = await RequireAsync(path, ["diff", "--name-status", "-z", "-M", hash],
            L.T("git.failedCompareWorkingTree"), cancellationToken);
        return (NameStatusParser.Parse(changes.StandardOutput), hash);
    }

    // ---- M6: commit actions ----

    public async Task CheckoutRevisionAsync(string path, string hash, bool force, CancellationToken cancellationToken = default)
    {
        RequireHash(hash);
        var failure = L.T("git.failedCheckOutRevision");
        if (await TrySwitchAsync(path, hash, null, force, failure, cancellationToken)) return;
        var policy = force ? "--discard-changes" : "--no-overwrite-ignore";
        await RequireAsync(path, ["switch", policy, "--detach", hash], failure, cancellationToken);
    }

    public Task<OperationOutcome> CherryPickAsync(string path, IReadOnlyList<string> hashes, bool mainlineParent, CancellationToken cancellationToken = default)
    {
        RequireHashes(hashes);
        var args = new List<string> { "cherry-pick" };
        // A merge has two history paths: without -m, git cannot choose the parent against which to calculate changes.
        if (mainlineParent) args.AddRange(["-m", "1"]);
        args.AddRange(hashes);
        return RunOperationAsync(path, args, L.T("git.failedCherryPick"), cancellationToken);
    }

    public Task<OperationOutcome> RevertAsync(string path, IReadOnlyList<string> hashes, bool mainlineParent, CancellationToken cancellationToken = default)
    {
        RequireHashes(hashes);
        var args = new List<string> { "revert", "--no-edit" };
        if (mainlineParent) args.AddRange(["-m", "1"]);
        args.AddRange(hashes);
        return RunOperationAsync(path, args, L.T("git.failedRevert"), cancellationToken);
    }

    private static IReadOnlyList<string> RequireHashes(IReadOnlyList<string> hashes)
    {
        if (hashes.Count == 0) throw new ArgumentException(L.T("git.noCommitsSelected"));
        foreach (var hash in hashes) RequireHash(hash);
        return hashes;
    }

    public async Task ResetAsync(string path, string hash, ResetMode mode, CancellationToken cancellationToken = default, ResetPreview? preview = null)
    {
        RequireHash(hash);
        if (mode == ResetMode.Hard)
        {
            await ResetHardWithPublicationAsync(path, hash, preview, cancellationToken);
            return;
        }

        var flag = mode switch { ResetMode.Soft => "--soft", ResetMode.Mixed => "--mixed", _ => "--keep" };
        await RequireAsync(path, ["reset", flag, hash, "--"], L.T("git.failedResetBranchCommit"), cancellationToken, LongTimeout);
    }

    public async Task<ResetPreview> GetResetPreviewAsync(string path, string hash, CancellationToken cancellationToken = default)
    {
        RequireHash(hash);
        var target = await ReadResetTargetAsync(path, hash, cancellationToken);
        var head = await ReadHeadAsync(path, L.T("git.failedReadCommit"), cancellationToken);
        var dropped = await ReadSummariesAsync(path, [$"{target}..{head.Commit}"], cancellationToken);
        var (files, changes) = await ReadResetChangesAsync(path, target, cancellationToken);
        return new ResetPreview(dropped.Take(ListLimit).ToList(), files, dropped.Count > ListLimit)
        {
            State = new ResetPreviewState(target, head.Commit, head.Reference, changes)
        };
    }

    private async Task<string> ReadResetTargetAsync(string path, string hash, CancellationToken token) =>
        (await RequireAsync(path, ["rev-parse", "--verify", hash + "^{commit}"], L.T("git.failedReadCommit"), token)).StandardOutput.Trim();

    private async Task<(IReadOnlyList<string> Files, string Fingerprint)> ReadResetChangesAsync(string path, string target, CancellationToken token)
    {
        var message = L.T("git.failedReadWorkingTree");
        var status = await RequireAsync(path, ["--no-optional-locks", "status", "--porcelain=v1", "-z", "-uno"], message, token);
        var records = status.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var files = new List<string>();
        var worktreePaths = new SortedSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < records.Length; i++)
        {
            var record = records[i];
            if (record.Length < 4) continue;
            files.Add($"{record[..2].Trim()} {record[3..]}");
            if (record[1] is not (' ' or 'D')) worktreePaths.Add(record[3..]);
            // For renames and copies, the next record is the old path.
            if (record[0] is 'R' or 'C' || record[1] is 'R' or 'C') i++;
        }

        // Even ignored untracked paths are overwritten if they obstruct files in the target tree.
        var untracked = await RequireAsync(path, ["ls-files", "--others", "-z"], message, token);
        var candidates = untracked.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (candidates.Length > 0)
        {
            var comparer = CheckoutPathComparer(path);
            var targetFiles = (await GetRevisionFilesAsync(path, target, token)).ToHashSet(comparer);
            var targetDirectories = targetFiles.SelectMany(ParentPaths).ToHashSet(comparer);
            foreach (var candidate in candidates)
            {
                // Git reports a nested untracked repository as a directory with a trailing slash.
                var file = candidate.TrimEnd('/');
                if (targetFiles.Contains(file) || targetDirectories.Contains(file) || ParentPaths(file).Any(targetFiles.Contains))
                {
                    files.Add("?? " + candidate);
                    worktreePaths.Add(file);
                }
            }
        }

        // Status alone misses changes to already listed files and changes within the staged blobs.
        using var fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var index = await RequireAsync(path, ["ls-files", "--stage", "-z"], message, token);
        AppendResetFingerprint(fingerprint, index.StandardOutput);
        AppendResetFingerprint(fingerprint, status.StandardOutput);
        if (worktreePaths.Count > 0)
        {
            // The raw diff records worktree modes, including when Git runs under WSL.
            var diff = await RequireAsync(path, ["--no-optional-locks", "diff", "--raw", "--no-renames", "--no-ext-diff", "--no-textconv", "-z", "--"],
                message, token);
            AppendResetFingerprint(fingerprint, diff.StandardOutput);
            foreach (var file in worktreePaths)
            {
                AppendResetFingerprint(fingerprint, file);
                await AppendResetPathAsync(fingerprint, Path.Combine(path, file), token);
            }
        }
        return (files, Convert.ToHexString(fingerprint.GetHashAndReset()));
    }

    private static void AppendResetFingerprint(IncrementalHash fingerprint, string value) =>
        fingerprint.AppendData(Encoding.UTF8.GetBytes(value + "\0"));

    private static async Task AppendResetPathAsync(IncrementalHash fingerprint, string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var file = new FileInfo(path);
        if (file.LinkTarget is { } target)
        {
            AppendResetFingerprint(fingerprint, "link");
            AppendResetFingerprint(fingerprint, target);
        }
        else if (Directory.Exists(path))
        {
            AppendResetFingerprint(fingerprint, "directory");
            foreach (var child in Directory.EnumerateFileSystemEntries(path).Order(StringComparer.Ordinal))
            {
                AppendResetFingerprint(fingerprint, Path.GetFileName(child));
                await AppendResetPathAsync(fingerprint, child, token);
            }
            AppendResetFingerprint(fingerprint, "");
        }
        else
        {
            try
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 4096, useAsync: true);
                var digest = await SHA256.HashDataAsync(stream, token);
                AppendResetFingerprint(fingerprint, "file");
                fingerprint.AppendData(digest);
            }
            catch (FileNotFoundException) { AppendResetFingerprint(fingerprint, "missing"); }
            catch (DirectoryNotFoundException) { AppendResetFingerprint(fingerprint, "missing"); }
        }
    }

    private static IEnumerable<string> ParentPaths(string path)
    {
        for (var i = path.LastIndexOf('/'); i > 0; i = path.LastIndexOf('/', i - 1)) yield return path[..i];
    }

    public async Task<string?> ValidateTagNameAsync(string path, string name, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return L.T("git.tagNameCannotEmpty");
        if (name.StartsWith('-')) return L.T("git.tagNameMustNot");
        if (name.Any(char.IsWhiteSpace)) return L.T("git.tagNameMustNotContain");
        var result = await RunAsync(path, ["check-ref-format", "refs/tags/" + name], _timeout, cancellationToken);
        if (!result.Success) return L.T("git.notValidGitTag", name);

        var existing = await RunAsync(path, ["rev-parse", "--verify", "--quiet", "refs/tags/" + name], _timeout, cancellationToken);
        return existing.Success ? L.T("git.tagAlreadyExists", name) : null;
    }

    public async Task CreateTagAsync(string path, string name, string hash, string? message, CancellationToken cancellationToken = default)
    {
        RequireHash(hash);
        if (await ValidateTagNameAsync(path, name, cancellationToken) is { } error) throw new ArgumentException(error);
        var args = string.IsNullOrWhiteSpace(message) ? new[] { "tag", name, hash } : ["tag", "--annotate", "--message", message.Trim(), name, hash];
        await RequireAsync(path, args, L.T("git.failedCreateTag"), cancellationToken);
    }

    public async Task<string> CreatePatchAsync(string path, IReadOnlyList<string> hashes, CancellationToken cancellationToken = default)
    {
        RequireHashes(hashes);
        var builder = new System.Text.StringBuilder();
        foreach (var hash in hashes)
        {
            // A merge has no single set of changes: git would produce an email without a diff that cannot be applied.
            var parents = await RequireAsync(path, ["rev-list", "--parents", "-n", "1", hash], L.T("git.failedReadCommit"), cancellationToken);
            if (parents.StandardOutput.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length > 2)
                throw new InvalidOperationException(L.T("git.cannotCreatePatchCommit", hash[..Math.Min(8, hash.Length)]));

            var result = await RequireAsync(path, ["format-patch", "--stdout", "--no-signature", "-1", hash], L.T("git.failedCreatePatch"), cancellationToken);
            if (string.IsNullOrWhiteSpace(result.StandardOutput))
                throw new InvalidOperationException(L.T("git.cannotCreatePatchCommitNo", hash[..Math.Min(8, hash.Length)]));
            builder.Append(result.StandardOutput);
            if (!result.StandardOutput.EndsWith('\n')) builder.Append('\n');
        }
        return builder.ToString();
    }

    public async Task<IReadOnlyList<string>> GetRevisionFilesAsync(string path, string hash, CancellationToken cancellationToken = default)
    {
        RequireHash(hash);
        var result = await RequireAsync(path, ["ls-tree", "-r", "-z", "--name-only", hash], L.T("git.failedReadFileTree"), cancellationToken);
        return result.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    // ---- M9 ----

    [GeneratedRegex(@"^checkout: moving from (.+) to (.+)$")]
    private static partial Regex CheckoutReflog();

    public async Task<IReadOnlyList<string>> GetRecentBranchesAsync(string path, int count = 10, CancellationToken cancellationToken = default)
    {
        // An empty repository has no reflog; this simply means there is no checkout history.
        var result = await RunAsync(path, ["reflog", "show", "-z", "--format=%H%x00%gs", "-n", "500", "HEAD", "--"], _timeout, cancellationToken);
        if (!result.Success) return [];

        var names = new List<string>();
        foreach (var fields in GitRecords.Read(result.StandardOutput, 2))
        {
            var match = CheckoutReflog().Match(fields[1]);
            if (!match.Success) continue;
            // Records run newest first: the destination was visited later than the source.
            foreach (var name in new[] { match.Groups[2].Value, match.Groups[1].Value })
            {
                // Detached checkouts use full object IDs in the repository's own hash format.
                var isObjectId = name.Length == fields[0].Length && name.All(char.IsAsciiHexDigit);
                if (isObjectId || names.Contains(name, StringComparer.Ordinal)) continue;
                names.Add(name);
            }
            if (names.Count >= count) break;
        }
        return names.Take(count).ToList();
    }

    [GeneratedRegex(@"^[^\x00-\x20\x7f:?*\[\\]+$")]
    private static partial Regex RevisionText();

    public async Task<string?> ResolveRevisionAsync(string path, string revision, CancellationToken cancellationToken = default)
    {
        revision = revision.Trim();
        if (revision.Length == 0 || revision.StartsWith('-') || revision.Contains("..", StringComparison.Ordinal) || !RevisionText().IsMatch(revision))
            throw new ArgumentException(L.T("git.invalidRevision", revision));
        var result = await RunAsync(path, ["rev-parse", "--verify", "--quiet", "--end-of-options", revision + "^{commit}"], _timeout, cancellationToken);
        var hash = result.StandardOutput.Trim();
        return result.Success && HashPattern.IsMatch(hash) ? hash : null;
    }

    private async Task<string> ResolveCommitAsync(string path, string reference, CancellationToken cancellationToken)
    {
        RequireReference(reference);
        var result = await RequireAsync(path, ["rev-parse", "--verify", "--quiet", reference + "^{commit}"],
            L.T("git.failedResolveRevision", reference), cancellationToken);
        var hash = result.StandardOutput.Trim();
        RequireHash(hash);
        return hash;
    }

    /// <summary>Commits selected by revision arguments, with one extra to detect truncation.</summary>
    private async Task<List<CommitSummary>> ReadSummariesAsync(string path, IEnumerable<string> revisions, CancellationToken cancellationToken)
    {
        var args = new List<string> { "log", "-z", $"--format={SummaryFormat}", $"--max-count={ListLimit + 1}" };
        args.AddRange(revisions);
        args.Add("--");
        var result = await RequireAsync(path, args, L.T("git.failedReadListCommits"), cancellationToken);
        return ParseSummaries(result.StandardOutput);
    }

    internal static List<CommitSummary> ParseSummaries(string output)
    {
        var commits = new List<CommitSummary>();
        foreach (var parts in GitRecords.Read(output, 4))
        {
            if (!long.TryParse(parts[2], out var seconds)) continue;
            commits.Add(new CommitSummary(parts[0], parts[3], parts[1], DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime()));
        }
        return commits;
    }

    /// <summary>
    /// Runs an operation that can stop on conflicts. If git returns an error but the index contains unresolved files,
    /// this is an expected stop rather than a failure: the repository remains in an unfinished-operation state.
    /// </summary>
    private async Task<OperationOutcome> RunOperationAsync(string path, IReadOnlyList<string> args, string failure, CancellationToken token)
    {
        var result = await RunAsync(path, args, LongTimeout, token);
        if (result.Success) return OperationOutcome.Done(result.StandardOutput);
        if (!result.TimedOut && (await GetConflictedFilesAsync(path, token)).Count > 0)
            return new OperationOutcome(true, (result.StandardOutput + "\n" + result.StandardError).Trim());
        throw new GitOperationException(failure, result);
    }
}
