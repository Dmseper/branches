using System.Text;
using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

/// <summary>
/// Rewrites current-branch history, as in IDEA's log: Undo Commit, Edit Commit Message, Fixup, Squash, Drop,
/// interactive rebase, Push All up to Here, and a commit link in the web interface.
/// <para>
/// Interactive rebase runs without an editor: prepare the step list in advance and supply it through
/// <c>sequence.editor = cp …</c>; new commit messages use <c>exec git commit --amend -F …</c> lines.
/// Files reside in <c>.git/branches-rewrite</c>; git sees paths in its own format (Linux paths in WSL).
/// </para>
/// </summary>
public sealed partial class GitService
{
    private const string RewriteFolder = "branches-rewrite";

    public async Task<HistoryContext> GetHistoryContextAsync(string path, string hash, CancellationToken cancellationToken = default)
    {
        RequireHash(hash);
        var symbolic = await RunAsync(path, ["symbolic-ref", "-q", "HEAD"], _timeout, cancellationToken);
        var head = (await RunAsync(path, ["rev-parse", "HEAD"], _timeout, cancellationToken)).StandardOutput.Trim();
        var inBranch = (await RunAsync(path, ["merge-base", "--is-ancestor", hash, "HEAD"], _timeout, cancellationToken)).ExitCode == 0;

        var merges = false;
        if (inBranch)
        {
            // Merges between the selected commit (inclusive) and HEAD are not preserved by rebase -i; do not rewrite such histories.
            var range = await IsRootAsync(path, hash, cancellationToken) ? new[] { "HEAD" } : [$"{hash}^..HEAD"];
            var count = await RunAsync(path, ["rev-list", "--merges", "--count", .. range], _timeout, cancellationToken);
            merges = count.Success && int.TryParse(count.StandardOutput.Trim(), out var n) && n > 0;
        }

        var pushed = await RunAsync(path, ["for-each-ref", "--count=1", "--contains", hash, "--format=%(refname)", "refs/remotes"], _timeout, cancellationToken);
        var upstream = await RunAsync(path, ["rev-parse", "--symbolic-full-name", "@{upstream}"], _timeout, cancellationToken);
        var upstreamName = ReadRemoteUpstream(upstream);
        var inUpstream = upstreamName is not null &&
                         (await RunAsync(path, ["merge-base", "--is-ancestor", hash, "@{upstream}"], _timeout, cancellationToken)).ExitCode == 0;

        return new HistoryContext(symbolic.Success, inBranch, string.Equals(head, hash, StringComparison.OrdinalIgnoreCase), merges,
            pushed.Success && pushed.StandardOutput.Trim().Length > 0, upstreamName, inUpstream)
        {
            HeadReference = symbolic.Success ? symbolic.StandardOutput.Trim() : null
        };
    }

    private async Task<bool> IsRootAsync(string path, string hash, CancellationToken token)
    {
        // A shallow boundary hides parents from revision walking even when the commit names them.
        var commit = await RequireAsync(path, ["cat-file", "commit", hash], L.T("git.failedReadCommit"), token);
        using var headers = new StringReader(commit.StandardOutput);
        while (headers.ReadLine() is { Length: > 0 } header)
            if (header.StartsWith("parent ", StringComparison.Ordinal)) return false;
        return true;
    }

    /// <summary>Commits from <paramref name="hash"/> (inclusive) to HEAD, oldest first, with full messages.</summary>
    public async Task<IReadOnlyList<HistoryCommit>> GetHistorySinceAsync(string path, string hash, CancellationToken cancellationToken = default)
    {
        RequireHash(hash);
        var range = await IsRootAsync(path, hash, cancellationToken) ? new[] { "HEAD" } : [$"{hash}^..HEAD"];
        var result = await RequireAsync(path, ["log", "-z", "--reverse", "--topo-order", "--format=%H%x00%P%x00%an%x00%at%x00%B", .. range],
            L.T("git.failedReadListCommits"), cancellationToken, LongTimeout);
        var commits = new List<HistoryCommit>();
        foreach (var fields in GitRecords.Read(result.StandardOutput, 5))
        {
            var message = fields[4].TrimEnd();
            var subject = message.Split('\n', 2)[0].Trim();
            var parents = fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            commits.Add(new HistoryCommit(fields[0], subject, message, fields[2], DateTimeOffset.FromUnixTimeSeconds(long.Parse(fields[3])), parents));
        }
        return commits;
    }

    /// <summary>Undo Commit: moves HEAD back while keeping its changes staged.</summary>
    public async Task UndoLastCommitAsync(string path, string expectedHead, CancellationToken cancellationToken = default)
    {
        RequireHash(expectedHead);
        var message = L.T("git.failedUndoCommit");
        var head = await RequireMatchingHeadAsync(path, expectedHead, cancellationToken);
        var gitDir = await GitDirAsync(path, cancellationToken);
        var unmerged = await RequireAsync(path, ["ls-files", "--unmerged", "-z"], message, cancellationToken);
        if (File.Exists(Path.Combine(gitDir.Windows, "MERGE_HEAD")) || unmerged.StandardOutput.Length != 0)
            throw new InvalidOperationException(L.T("git.cannotUndoDuringMerge"));

        if (await IsRootAsync(path, head.Commit, cancellationToken))
        {
            if (head.Reference == "HEAD") throw new InvalidOperationException(L.T("git.cannotUndoDetachedRoot"));
            await RequireAsync(path, ["update-ref", "-d", head.Reference, head.Commit], message, cancellationToken);
            return;
        }

        // Resolve the selected commit's parent before touching any ref. Git refuses shallow boundaries here.
        var parent = (await RequireAsync(path, ["rev-parse", "--verify", head.Commit + "~1"], message, cancellationToken)).StandardOutput.Trim();
        // Move HEAD and save its previous value together, conditional on HEAD still being the selected commit.
        var result = await _runnerFor(path).RunWithInputAsync(path, ["update-ref", "-m", "reset: moving to HEAD~1", "--stdin"],
            $"update ORIG_HEAD {head.Commit}\nupdate HEAD {parent} {head.Commit}\n", _timeout, cancellationToken);
        if (!result.Success) throw new GitOperationException(message, result);
    }

    /// <summary>Changes the latest commit message using amend without the index (<c>--only</c>), excluding staged changes.</summary>
    public async Task RewordHeadAsync(string path, string expectedHead, string message, CancellationToken cancellationToken = default,
        string? expectedReference = null)
    {
        RequireHash(expectedHead);
        var head = await ReadCommitTargetAsync(path, cancellationToken);
        if (!string.Equals(head.Commit, expectedHead, StringComparison.OrdinalIgnoreCase) ||
            expectedReference is not null && head.Reference != expectedReference)
            throw new InvalidOperationException(L.T("git.historyHeadChanged"));

        var gitDir = await GitDirAsync(path, cancellationToken);
        var name = "branches-reword-" + Guid.NewGuid().ToString("N");
        var folder = Path.Combine(gitDir.Windows, name);
        var nativeFolder = gitDir.Native.TrimEnd('/', '\\') + "/" + name;
        try
        {
            await PrepareCommitGuardAsync(path, folder, nativeFolder, head, cancellationToken);
            var result = await _runnerFor(path).RunWithInputAsync(path,
                ["-c", CommitHeadGuard.ConfigArgument(nativeFolder), "commit", "--amend", "--only", "--allow-empty", "--cleanup=whitespace", "-F", "-"],
                message.Replace("\r\n", "\n"), LongTimeout, cancellationToken);
            if (!result.Success && CommitHeadGuard.WasRejected(folder))
                throw new InvalidOperationException(L.T("git.historyHeadChanged"));
            if (!result.Success) throw new GitOperationException(L.T("git.failedEditMessage"), result);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private async Task<(string Commit, string Reference)> ReadHeadAsync(string path, string message, CancellationToken token)
    {
        var result = await RequireAsync(path, ["rev-parse", "HEAD", "--symbolic-full-name", "HEAD"], message, token);
        var lines = result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines is not [var commit, var reference]) throw new GitOperationException(message, result);
        return (commit, reference);
    }

    private async Task<(string Commit, string Reference)> RequireMatchingHeadAsync(string path, string expectedHead, CancellationToken token)
    {
        var message = L.T("git.historyHeadChanged");
        var head = await ReadHeadAsync(path, message, token);
        if (!string.Equals(head.Commit, expectedHead, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException(message);
        return head;
    }

    /// <summary>Local changes to tracked files, used by Fixup and Squash Into.</summary>
    public async Task<IReadOnlyList<string>> GetTrackedChangesAsync(string path, CancellationToken cancellationToken = default)
    {
        var result = await RequireAsync(path, ["status", "--porcelain=v1", "--untracked-files=no", "-z"], L.T("git.failedReadWorkingTree"), cancellationToken);
        return result.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(e => e.Length > 3).Select(e => e[3..]).ToList();
    }

    /// <summary>Commits all changes to tracked files and returns the commit hash.</summary>
    public async Task<string> CommitTrackedChangesAsync(string path, string message, CancellationToken cancellationToken = default)
    {
        var (_, nativeFolder) = await PrepareRewriteFolderAsync(path, cancellationToken);
        var file = await WriteRewriteFileAsync(path, "message-new", message, cancellationToken);
        await RequireAsync(path, ["commit", "-a", "--cleanup=whitespace", "-F", nativeFolder + "/" + file], L.T("git.failedCommitChanges"), cancellationToken, LongTimeout);
        return (await RequireAsync(path, ["rev-parse", "HEAD"], L.T("git.failedReadCommit"), cancellationToken)).StandardOutput.Trim();
    }

    /// <summary>
    /// Rewrites history from <paramref name="oldest"/> to HEAD using the ordered step list, oldest first.
    /// A conflict or Edit step leaves the rebase unfinished; the operation banner handles continuation.
    /// </summary>
    public async Task<OperationOutcome> RewriteHistoryAsync(string path, string oldest, IReadOnlyList<RewriteStep> steps, CancellationToken cancellationToken = default)
    {
        RequireHash(oldest);
        if (steps.Count == 0) throw new ArgumentException(L.T("git.noCommitsSelected"));
        foreach (var step in steps) RequireHash(step.Hash);
        if (steps.FirstOrDefault(s => s.Action != RewriteAction.Drop) is { Action: RewriteAction.Squash or RewriteAction.Fixup })
            throw new ArgumentException(L.T("git.firstCommitCannotBeSquashed"));

        var start = await IsRootAsync(path, oldest, cancellationToken) ? "--root" : oldest + "^";
        await VerifyRewritePlanAsync(path, oldest, start, steps, cancellationToken);
        var (_, nativeFolder) = await PrepareRewriteFolderAsync(path, cancellationToken);
        var todo = new StringBuilder();
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            todo.Append(step.Action switch
            {
                RewriteAction.Edit => "edit ",
                RewriteAction.Squash or RewriteAction.Fixup => "fixup ",
                RewriteAction.Drop => "drop ",
                _ => "pick "
            }).Append(step.Hash).Append('\n');

            // Set the new message once, after the last commit in the group (the retained commit and commits folded into it).
            if (step.Action == RewriteAction.Drop || JoinsPrevious(steps, i + 1)) continue;
            if (GroupMessage(steps, i) is { } message)
            {
                var file = await WriteRewriteFileAsync(path, $"message-{i}", message, cancellationToken);
                todo.Append("exec git commit --amend --only --allow-empty --cleanup=whitespace -F ").Append(ShellQuote(nativeFolder + "/" + file)).Append('\n');
            }
        }
        await WriteRewriteFileAsync(path, "todo", todo.ToString(), cancellationToken);

        var outcome = await RunOperationAsync(path,
            ["-c", "rebase.missingCommitsCheck=error", "-c", "sequence.editor=cp " + ShellQuote(nativeFolder + "/todo"),
                "rebase", "-i", "--autostash", "--no-autosquash", start],
            L.T("git.failedRebase"), cancellationToken);
        if (!outcome.HasConflicts && !await IsRebaseInProgressAsync(path, cancellationToken)) await CleanRewriteFolderAsync(path, cancellationToken);
        return outcome;
    }

    private async Task VerifyRewritePlanAsync(string path, string oldest, string start, IReadOnlyList<RewriteStep> steps, CancellationToken token)
    {
        var range = start == "--root" ? "HEAD" : start + "..HEAD";
        var history = await RequireAsync(path, ["rev-list", "--parents", range], L.T("git.failedReadListCommits"), token, LongTimeout);
        var commits = history.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(' ')).ToList();
        var error = L.T("git.rewritePlanChanged");
        if (commits.Count != steps.Count || commits.Any(parts => parts.Length > 2)) throw new InvalidOperationException(error);

        var expected = commits.Select(parts => parts[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!expected.Contains(await FullCommitIdAsync(oldest))) throw new InvalidOperationException(error);
        foreach (var step in steps)
            if (!expected.Remove(await FullCommitIdAsync(step.Hash))) throw new InvalidOperationException(error);

        async Task<string> FullCommitIdAsync(string hash) => hash.Length == commits[0][0].Length ? hash :
            (await RequireAsync(path, ["rev-parse", "--verify", hash + "^{commit}"], error, token)).StandardOutput.Trim();
    }

    /// <summary>
    /// The message to use when a group (the retained commit and commits folded into it) ends at step <paramref name="last"/>:
    /// the first commit's reword message or the final squash message. Null leaves the message unchanged.
    /// </summary>
    internal static string? GroupMessage(IReadOnlyList<RewriteStep> steps, int last)
    {
        // Skip squash, fixup, and drop steps: git folds changes into the last retained commit.
        var first = last;
        while (first > 0 && steps[first].Action is RewriteAction.Squash or RewriteAction.Fixup or RewriteAction.Drop) first--;
        var message = steps[first].Action == RewriteAction.Reword ? steps[first].Message : null;
        for (var i = first + 1; i <= last; i++)
            if (steps[i].Action == RewriteAction.Squash && steps[i].Message is not null) message = steps[i].Message;
        return message;
    }

    /// <summary>Whether step <paramref name="index"/>, or the next step after dropped commits, folds into the preceding commit.</summary>
    private static bool JoinsPrevious(IReadOnlyList<RewriteStep> steps, int index)
    {
        while (index < steps.Count && steps[index].Action == RewriteAction.Drop) index++;
        return index < steps.Count && steps[index].Action is RewriteAction.Squash or RewriteAction.Fixup;
    }

    private async Task<bool> IsRebaseInProgressAsync(string path, CancellationToken token)
    {
        var gitDir = await GitDirAsync(path, token);
        return Directory.Exists(Path.Combine(gitDir.Windows, "rebase-merge")) || Directory.Exists(Path.Combine(gitDir.Windows, "rebase-apply"));
    }

    /// <summary>Push All up to Here: pushes commits through the selected one to the current branch's upstream.</summary>
    public async Task PushUpToAsync(string path, string hash, CancellationToken cancellationToken = default)
    {
        RequireHash(hash);
        var upstream = await RequireAsync(path, ["rev-parse", "--symbolic-full-name", "@{upstream}"], L.T("git.noUpstreamForPush"), cancellationToken);
        var remotes = await GetRemotesAsync(path, cancellationToken);
        if (ReadRemoteUpstream(upstream) is not { } upstreamName || RemoteNames.Split(upstreamName, remotes) is not { } target)
            throw new InvalidOperationException(L.T("git.noUpstreamForPush"));
        await RequireAsync(path, ["push", target.Remote, $"{hash}:refs/heads/{target.Branch}"], L.T("git.failedPushChanges"), cancellationToken, LongTimeout);
    }

    /// <summary>The remote URL used for browser commit links: the current branch's upstream, otherwise origin, otherwise the first remote.</summary>
    public async Task<string?> GetBrowseRemoteUrlAsync(string path, CancellationToken cancellationToken = default)
    {
        var remotes = await GetRemotesAsync(path, cancellationToken);
        if (remotes.Count == 0) return null;
        var upstream = await RunAsync(path, ["rev-parse", "--symbolic-full-name", "@{upstream}"], _timeout, cancellationToken);
        var remote = (ReadRemoteUpstream(upstream) is { } upstreamName ? RemoteNames.Split(upstreamName, remotes)?.Remote : null)
                     ?? (remotes.Contains("origin") ? "origin" : remotes[0]);
        var url = await RunAsync(path, ["remote", "get-url", remote], _timeout, cancellationToken);
        return url.Success ? url.StandardOutput.Trim() : null;
    }

    private static string? ReadRemoteUpstream(GitResult result)
    {
        var reference = result.StandardOutput.TrimEnd('\r', '\n');
        return result.Success && reference.StartsWith("refs/remotes/", StringComparison.Ordinal) ? RefDisplayName(reference) : null;
    }

    private async Task<(string Windows, string Native)> GitDirAsync(string path, CancellationToken token)
    {
        var result = await RequireAsync(path, ["rev-parse", "--absolute-git-dir"], L.T("git.failedReadWorkingTree"), token);
        var native = GitRecords.RemoveFinalLineFeed(result.StandardOutput);
        return (ToWindowsPath(path, native), native);
    }

    /// <summary>The step-list and message directory; returns its Windows path and the path as seen by git.</summary>
    private async Task<(string Windows, string Native)> PrepareRewriteFolderAsync(string path, CancellationToken token)
    {
        var gitDir = await GitDirAsync(path, token);
        var folder = Path.Combine(gitDir.Windows, RewriteFolder);
        Directory.CreateDirectory(folder);
        _rewriteFolders[path] = folder;
        return (folder, gitDir.Native.TrimEnd('/', '\\') + "/" + RewriteFolder);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _rewriteFolders = new(PathUtil.Comparer);

    /// <summary>Writes a file in the rewrite directory (UTF-8 without BOM, LF line endings) and returns its filename.</summary>
    private async Task<string> WriteRewriteFileAsync(string path, string name, string content, CancellationToken token, bool keepNewlines = false)
    {
        if (!_rewriteFolders.TryGetValue(path, out var folder)) (folder, _) = await PrepareRewriteFolderAsync(path, token);
        // Messages and step lists use LF; patches remain byte-for-byte unchanged so CRLF hunks still apply.
        await File.WriteAllTextAsync(Path.Combine(folder, name), keepNewlines ? content : content.Replace("\r\n", "\n"), new UTF8Encoding(false), token);
        return name;
    }

    private async Task CleanRewriteFolderAsync(string path, CancellationToken token)
    {
        try
        {
            var gitDir = await GitDirAsync(path, token);
            var folder = Path.Combine(gitDir.Windows, RewriteFolder);
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>A single-quoted string for sh (git runs the editor and exec commands through a shell).</summary>
    private static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''") + "'";
}
