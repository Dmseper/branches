using System.Text.RegularExpressions;
using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Localization;

namespace Branches.App.Services;

public sealed partial class GitService : IGitService
{
    private readonly TimeSpan _timeout;
    private readonly TimeSpan _fetchTimeout;
    private readonly TimeSpan _logTimeout = TimeSpan.FromSeconds(90);
    private readonly Func<string, IGitRunner> _runnerFor;

    public GitService(TimeSpan? timeout = null, TimeSpan? fetchTimeout = null, Func<string, IGitRunner>? runnerFor = null)
    {
        _timeout = timeout ?? TimeSpan.FromSeconds(30);
        _fetchTimeout = fetchTimeout ?? TimeSpan.FromMinutes(3);
        var native = new NativeGitRunner();
        var wsl = new WslGitRunner();
        _runnerFor = runnerFor ?? (path => RepositoryLocation.Parse(path).IsWsl ? wsl : native);
    }

    public async Task<bool> IsGitAvailableAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await new NativeGitRunner().RunAsync(null, ["--version"], _timeout, cancellationToken);
            return result.Success && !NativeGitRunner.IsXcodeStub(result);
        }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    public async Task<bool> IsRepositoryAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(path)) return false;
        var result = await RunAsync(path, ["rev-parse", "--is-inside-work-tree"], _timeout, cancellationToken);
        return result.Success && result.StandardOutput.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<string?> GetRepositoryRootAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(path)) return null;
        var result = await RunAsync(path, ["rev-parse", "--show-toplevel"], _timeout, cancellationToken);
        var top = result.StandardOutput.Trim();
        return result.Success && top.Length > 0 ? ToWindowsPath(path, top) : null;
    }

    public async Task<RepositoryState> GetStateAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(path))
            throw new RepositoryUnavailableException(L.T("common.repositoryFolderNotAccessible", path));

        // Use one command instead of three to validate the repository, find .git, and resolve HEAD.
        // In an empty repository, git exits with code 128 but still prints the first two lines; inspect the output.
        // The first HEAD prints the commit hash to detect stale logs; the second, after --symbolic-full-name, prints the branch name.
        var probe = await RunAsync(path, ["rev-parse", "--is-inside-work-tree", "--absolute-git-dir", "HEAD", "--symbolic-full-name", "HEAD"], _timeout, cancellationToken);
        var lines = probe.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 2 || !lines[0].Equals("true", StringComparison.OrdinalIgnoreCase))
            throw new RepositoryUnavailableException(L.T("git.folderNoLongerGit", path));

        var gitDir = ToWindowsPath(path, lines[1]);
        // In an empty repository, git fails at the first HEAD with code 128 after printing only the first two lines;
        // with detached HEAD, the exit code is zero and the last line is literally "HEAD".
        var headCommit = probe.Success && lines.Length > 3 ? lines[2] : null;
        var head = probe.Success && lines.Length > 3 ? lines[3] : null;
        var hasCommits = head is not null;
        var isDetached = head == "HEAD";
        var current = head is not null && head.StartsWith("refs/heads/", StringComparison.Ordinal) ? head["refs/heads/".Length..] : null;

        const string format = "%(refname)%00%(refname:short)%00%(upstream:short)%00%(worktreepath)%00%(upstream:track)%00%(objectname)";
        var refs = await RequireAsync(path,
            ["for-each-ref", $"--format={format}", "refs/heads", "refs/remotes", "refs/tags"],
            L.T("git.failedReadListBranches"), cancellationToken);

        var branches = new List<BranchInfo>();
        foreach (var line in refs.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('\0');
            if (parts.Length < 2 || parts[0].EndsWith("/HEAD", StringComparison.Ordinal)) continue;
            var kind = parts[0].StartsWith("refs/remotes/", StringComparison.Ordinal) ? BranchKind.Remote
                : parts[0].StartsWith("refs/tags/", StringComparison.Ordinal) ? BranchKind.Tag
                : BranchKind.Local;
            var (ahead, behind, gone) = ParseTrack(parts.Length > 4 ? parts[4] : "");
            branches.Add(new BranchInfo(parts[1], kind, kind == BranchKind.Local && parts[1] == current,
                parts.Length > 2 && parts[2].Length > 0 ? parts[2] : null,
                parts.Length > 3 && parts[3].Length > 0 ? parts[3] : null,
                ahead, behind, gone, parts.Length > 5 && parts[5].Length > 0 ? parts[5] : null));
        }

        return new RepositoryState(path, new DirectoryInfo(path).Name, current, isDetached, hasCommits, branches,
            gitDir, DetectOperation(gitDir), headCommit);
    }

    public async Task<LogPage> GetLogAsync(string path, LogQuery query, int skip, int take, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfLessThan(take, 1);

        // Request one extra commit to detect additional pages without reading the entire log.
        var args = new List<string>
        {
            "log", "--date-order", "--decorate=full", $"--format={LogParser.Format}", $"--skip={skip}", $"--max-count={take + 1}"
        };
        var author = query.Author?.Trim();
        var text = query.Text?.Trim();
        // Filters are case-insensitive plain text, without regular expressions.
        if (!string.IsNullOrEmpty(author) || !string.IsNullOrEmpty(text)) args.AddRange(["--fixed-strings", "--regexp-ignore-case"]);
        if (!string.IsNullOrEmpty(author)) args.Add($"--author={author}");
        if (!string.IsNullOrEmpty(text)) args.Add($"--grep={text}");
        if (query.Since is { } since) args.Add($"--since={since:yyyy-MM-ddTHH:mm:ss}");
        if (query.Until is { } until) args.Add($"--until={until:yyyy-MM-ddTHH:mm:ss}");
        var paths = query.Paths?.Where(p => !string.IsNullOrWhiteSpace(p)).ToList() ?? [];
        // Without parent rewriting, a graph filtered by path would connect to commits absent from the selection.
        if (paths.Count > 0) args.Add("--parents");

        if (query.Refs.Count == 0)
        {
            args.AddRange(["--branches", "--remotes", "--tags", "HEAD"]);
        }
        else
        {
            foreach (var reference in query.Refs)
            {
                if (reference != "HEAD" && !reference.StartsWith("refs/", StringComparison.Ordinal))
                    throw new ArgumentException(L.T("git.invalidReferenceLog", reference));
                args.Add(reference);
            }
        }

        args.Add("--");
        args.AddRange(paths);

        var result = await RequireAsync(path, args, L.T("git.failedReadCommitLog"), cancellationToken, _logTimeout);
        var commits = LogParser.Parse(result.StandardOutput);
        var hasMore = commits.Count > take;
        var page = hasMore ? commits.Take(take).ToList() : commits;
        return new LogPage(await MarkLogPublicationAsync(path, page, cancellationToken), hasMore);
    }

    public async Task<CommitDetails> GetCommitDetailsAsync(string path, string hash, int parentIndex = 0, CancellationToken cancellationToken = default)
    {
        RequireHash(hash);
        var meta = await RequireAsync(path, ["show", "-s", $"--format={CommitDetailsParser.Format}", hash, "--"],
            L.T("git.failedReadCommit"), cancellationToken);
        var header = CommitDetailsParser.Parse(meta.StandardOutput, [], 0)
            ?? throw new GitOperationException(L.T("git.failedParseCommit"), meta);

        var index = header.Parents.Count == 0 ? 0 : Math.Clamp(parentIndex, 0, header.Parents.Count - 1);
        // -z returns paths without escaping, including spaces and non-ASCII characters.
        var args = new List<string> { "diff-tree", "-r", "-M", "--name-status", "-z", "--no-commit-id" };
        if (header.Parents.Count == 0) args.AddRange(["--root", hash]);
        else args.AddRange([header.Parents[index], hash]);

        var changes = await RequireAsync(path, args, L.T("git.failedGetChangedFiles"), cancellationToken);
        return header with { Files = NameStatusParser.Parse(changes.StandardOutput), ParentIndex = index };
    }

    public async Task<(IReadOnlyList<ChangedFile> Files, string BaseRevision)> GetRangeChangesAsync(
        string path, string oldestHash, bool oldestIsRoot, string newestHash, CancellationToken cancellationToken = default)
    {
        RequireHash(oldestHash);
        RequireHash(newestHash);

        string baseRevision;
        if (oldestIsRoot)
        {
            // The empty tree depends on the repository's hash algorithm; ask git for its hash instead of hardcoding it.
            var empty = await RequireAsync(path, ["hash-object", "-t", "tree", "--stdin"], L.T("git.failedDetermineEmptyTree"), cancellationToken);
            baseRevision = empty.StandardOutput.Trim();
            RequireHash(baseRevision);
        }
        else
        {
            baseRevision = oldestHash + "^";
        }

        var changes = await RequireAsync(path, ["diff-tree", "-r", "-M", "--name-status", "-z", "--no-commit-id", baseRevision, newestHash],
            L.T("git.failedGetCombinedChanges"), cancellationToken);
        return (NameStatusParser.Parse(changes.StandardOutput), baseRevision);
    }

    public async Task<IReadOnlyList<string>> GetContainingRefsAsync(string path, string hash, CancellationToken cancellationToken = default)
    {
        RequireHash(hash);
        var result = await RequireAsync(path, ["branch", "--all", "--contains", hash, "--format=%(refname)"],
            L.T("git.failedDetermineWhichBranches"), cancellationToken);

        return result.StandardOutput
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(name => name.StartsWith("refs/heads/", StringComparison.Ordinal) ? name["refs/heads/".Length..]
                : name.StartsWith("refs/remotes/", StringComparison.Ordinal) ? name["refs/remotes/".Length..]
                : null)
            .Where(name => name is not null && !name.EndsWith("/HEAD", StringComparison.Ordinal))
            .Select(name => name!)
            .ToList();
    }

    /// <summary>Do not display git output above this size: it would freeze the UI, and such a diff is impractical to read.</summary>
    private const int MaxDiffCharacters = 3_000_000;

    public async Task<DiffDocument> GetDiffAsync(string path, DiffRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Untracked) return await GetUntrackedFileDiffAsync(path, request.File.Path, cancellationToken);
        RequireHash(request.CommitHash);
        var args = new List<string> { "--literal-pathspecs", "-c", "core.quotepath=false" };
        if (request.WorkingTree)
        {
            // Compare the working tree, including the index, against a revision to compare a file with a selected branch.
            args.AddRange(["diff", request.CommitHash]);
        }
        else if (request.BaseRevision is { } baseRevision)
        {
            if (!BaseRevisionPattern.IsMatch(baseRevision)) throw new ArgumentException(L.T("git.invalidBaseRevision", baseRevision));
            args.AddRange(["diff", baseRevision, request.CommitHash]);
        }
        else if (request.ParentIndex > 0)
        {
            args.AddRange(["diff", $"{request.CommitHash}^{request.ParentIndex + 1}", request.CommitHash]);
        }
        else
        {
            // diff-tree supports both root commits (--root) and merges against the first parent (-m --first-parent).
            args.AddRange(["diff-tree", "-p", "-r", "--root", "-m", "--first-parent", request.CommitHash]);
        }
        args.AddRange(["--no-color", "--no-ext-diff", "-M", request.FullFile ? "-U1000000" : "-U3"]);
        if (request.IgnoreWhitespace) args.Add("--ignore-all-space");
        args.Add("--");
        args.Add(request.File.Path);
        if (request.File.OldPath is { } oldPath && oldPath != request.File.Path) args.Add(oldPath);

        var result = await RequireLimitedAsync(path, args, MaxDiffCharacters, L.T("git.failedGetFileChanges"), cancellationToken);
        return result.OutputTruncated ? new DiffDocument(false, [], IsTooLarge: true)
            : UnifiedDiffParser.Parse(result.StandardOutput) with { PatchFingerprint = PatchBuilder.Fingerprint(result.StandardOutput) };
    }

    public async Task<FileContent> GetFileContentAsync(string path, string hash, string filePath, bool fromParent = false, int parentIndex = 0, CancellationToken cancellationToken = default)
    {
        RequireHash(hash);
        if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException(L.T("git.noFilePathSpecified"));
        ArgumentOutOfRangeException.ThrowIfNegative(parentIndex);

        // "hash^N:path" selects a file in the Nth parent; the reference starts with a hash, so the path cannot become a git option.
        var revision = fromParent ? $"{hash}^{parentIndex + 1}:{filePath}" : $"{hash}:{filePath}";
        var result = await RequireLimitedAsync(path, ["show", revision], MaxDiffCharacters, L.T("git.failedReadFileRevision"), cancellationToken);

        // Binary content can be detected even from a truncated file prefix.
        var text = result.StandardOutput;
        if (text.Contains('\0')) return new FileContent(true, false, []);
        if (result.OutputTruncated) return new FileContent(false, true, []);

        var lines = text.Split('\n').Select(l => l.EndsWith('\r') ? l[..^1] : l).ToList();
        // A final newline does not create an extra empty line.
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return new FileContent(false, false, lines);
    }

    private static readonly System.Text.RegularExpressions.Regex HashPattern = new("^[0-9a-fA-F]{4,64}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex BaseRevisionPattern = new("^[0-9a-fA-F]{4,64}\\^?$", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static void RequireHash(string hash)
    {
        if (!HashPattern.IsMatch(hash)) throw new ArgumentException(L.T("git.invalidCommitHash", hash));
    }

    public async Task<string?> ValidateBranchNameAsync(string path, string name, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return L.T("git.branchNameCannotEmpty");
        if (name.StartsWith('-')) return L.T("git.branchNameMustNot");
        if (name.Any(char.IsWhiteSpace)) return L.T("git.branchNameMustNotContain");

        // --branch expands @{-1} and similar expressions, so the result must match the original name.
        var result = await RunAsync(path, ["check-ref-format", "--branch", name], _timeout, cancellationToken);
        return result.Success && result.StandardOutput.Trim() == name ? null : L.T("git.notValidGitBranch", name);
    }

    public async Task CreateBranchAsync(string path, string name, string startPoint, bool checkout, CancellationToken cancellationToken = default)
    {
        await RequireValidNameAsync(path, name, cancellationToken);
        var args = checkout
            ? new[] { "switch", "-c", name, startPoint }
            : new[] { "branch", name, startPoint };
        await RequireAsync(path, args, L.T("git.failedCreateBranch"), cancellationToken);
    }

    public Task CheckoutAsync(string path, BranchInfo branch, string? localName = null, CancellationToken cancellationToken = default) =>
        CheckoutCoreAsync(path, branch, localName, force: false, cancellationToken);

    public Task ForceCheckoutAsync(string path, BranchInfo branch, string? localName = null, CancellationToken cancellationToken = default) =>
        CheckoutCoreAsync(path, branch, localName, force: true, cancellationToken);

    private async Task CheckoutCoreAsync(string path, BranchInfo branch, string? localName, bool force, CancellationToken cancellationToken)
    {
        // --discard-changes intentionally discards local changes; callers must ask the user first.
        var discard = force ? new[] { "--discard-changes" } : [];
        if (branch.Kind == BranchKind.Local)
        {
            await RequireAsync(path, ["switch", .. discard, branch.Name], L.T("git.failedCheckOutBranch"), cancellationToken);
            return;
        }

        var targetName = string.IsNullOrWhiteSpace(localName) ? SuggestedLocalName(branch.Name) : localName.Trim();
        await RequireValidNameAsync(path, targetName, cancellationToken);
        await RequireAsync(path, ["switch", .. discard, "--track", "-c", targetName, branch.Name],
            L.T("git.failedCreateLocalTracking"), cancellationToken);
    }

    public async Task RenameBranchAsync(string path, string oldName, string newName, CancellationToken cancellationToken = default)
    {
        await RequireValidNameAsync(path, newName, cancellationToken);
        await RequireAsync(path, ["branch", "-m", oldName, newName], L.T("git.failedRenameBranch"), cancellationToken);
    }

    public async Task DeleteBranchAsync(string path, string name, CancellationToken cancellationToken = default) =>
        await RequireAsync(path, ["branch", "--delete", "--", name], L.T("git.failedDeleteBranch"), cancellationToken);

    public async Task FetchAsync(string path, CancellationToken cancellationToken = default) =>
        await RequireAsync(path, ["fetch", "--all", "--prune"], L.T("git.failedFetchChangesRemote"), cancellationToken, _fetchTimeout);

    /// <summary>Converts a path from git output into a Windows-compatible form; WSL uses a network path in the same distribution.</summary>
    private static string ToWindowsPath(string repositoryPath, string gitPath)
    {
        var location = RepositoryLocation.Parse(repositoryPath);
        return location.IsWsl ? location.FromLinuxPath(gitPath) : PathUtil.Normalize(gitPath);
    }

    private static RepositoryOperation DetectOperation(string gitDir)
    {
        try
        {
            // Order matters: CHERRY_PICK_HEAD and other markers may coexist during a rebase.
            if (Directory.Exists(Path.Combine(gitDir, "rebase-merge")) || Directory.Exists(Path.Combine(gitDir, "rebase-apply")))
                return RepositoryOperation.Rebase;
            if (File.Exists(Path.Combine(gitDir, "MERGE_HEAD"))) return RepositoryOperation.Merge;
            if (File.Exists(Path.Combine(gitDir, "CHERRY_PICK_HEAD"))) return RepositoryOperation.CherryPick;
            if (File.Exists(Path.Combine(gitDir, "REVERT_HEAD"))) return RepositoryOperation.Revert;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return RepositoryOperation.None;
    }

    private static string SuggestedLocalName(string remoteName)
    {
        var slash = remoteName.IndexOf('/');
        return slash >= 0 ? remoteName[(slash + 1)..] : remoteName;
    }

    private async Task RequireValidNameAsync(string path, string name, CancellationToken token)
    {
        var error = await ValidateBranchNameAsync(path, name, token);
        if (error is not null) throw new ArgumentException(error);
    }

    private static (int Ahead, int Behind, bool Gone) ParseTrack(string track)
    {
        if (track.Length == 0) return (0, 0, false);
        if (track.Contains("gone", StringComparison.Ordinal)) return (0, 0, true);
        var ahead = AheadRegex().Match(track);
        var behind = BehindRegex().Match(track);
        return (ahead.Success ? int.Parse(ahead.Groups[1].Value) : 0, behind.Success ? int.Parse(behind.Groups[1].Value) : 0, false);
    }

    [GeneratedRegex(@"ahead (\d+)")]
    private static partial Regex AheadRegex();

    [GeneratedRegex(@"behind (\d+)")]
    private static partial Regex BehindRegex();

    private Task<GitResult> RunAsync(string path, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken token, int? outputLimit = null) =>
        _runnerFor(path).RunAsync(path, args, timeout, token, outputLimit);

    /// <summary>
    /// Like <see cref="RequireAsync"/>, but limits output to <paramref name="outputLimit"/> and does not treat truncation as an error:
    /// the caller decides what to display (see <see cref="GitResult.OutputTruncated"/>).
    /// </summary>
    private async Task<GitResult> RequireLimitedAsync(string path, IReadOnlyList<string> args, int outputLimit, string message,
        CancellationToken token)
    {
        var result = await RunAsync(path, args, _timeout, token, outputLimit);
        if (!result.Success && !result.OutputTruncated) throw new GitOperationException(message, result);
        return result;
    }

    private async Task<GitResult> RequireAsync(string path, IReadOnlyList<string> args, string message,
        CancellationToken token, TimeSpan? timeout = null, int? outputLimit = null)
    {
        var result = await RunAsync(path, args, timeout ?? _timeout, token, outputLimit);
        if (result.OutputTruncated) throw new InvalidOperationException(L.T("git.patchTooLarge"));
        if (!result.Success) throw new GitOperationException(message, result);
        return result;
    }
}
