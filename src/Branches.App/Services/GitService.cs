using System.Text;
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
        var top = GitRecords.RemoveFinalLineFeed(result.StandardOutput);
        return result.Success && top.Length > 0 ? ToWindowsPath(path, top) : null;
    }

    public async Task<RepositoryState> GetStateAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(path))
            throw new RepositoryUnavailableException(L.T("common.repositoryFolderNotAccessible", path));

        // The revision separator makes an unborn HEAD fail without printing it as a filename.
        var probe = await RunAsync(path, ["rev-parse", "--is-inside-work-tree", "--absolute-git-dir", "--revs-only",
            "HEAD", "--symbolic-full-name", "HEAD", "--"], _timeout, cancellationToken);
        const string worktree = "true\n";
        var output = probe.StandardOutput;
        if ((!probe.Success && probe.ExitCode != 128) || !output.StartsWith(worktree, StringComparison.Ordinal))
            throw new RepositoryUnavailableException(L.T("git.folderNoLongerGit", path));

        var nativeGitDir = GitRecords.RemoveFinalLineFeed(output[worktree.Length..]);
        string? headCommit = null;
        string? head = null;
        if (probe.Success)
        {
            // File paths can contain LF. Read the two revision fields from the end, where neither can contain LF.
            var referenceStart = nativeGitDir.LastIndexOf('\n');
            if (referenceStart < 1) throw new RepositoryUnavailableException(L.T("git.folderNoLongerGit", path));
            var lastField = nativeGitDir[(referenceStart + 1)..];
            if (lastField.Length is 40 or 64 && HashPattern.IsMatch(lastField))
            {
                // A ref named HEAD can make --symbolic-full-name omit its field. Read the pseudoref directly.
                headCommit = lastField;
                nativeGitDir = nativeGitDir[..referenceStart];
                var reference = await RunAsync(path, ["symbolic-ref", "--quiet", "HEAD"], _timeout, cancellationToken);
                head = reference.Success ? GitRecords.RemoveFinalLineFeed(reference.StandardOutput) : "HEAD";
            }
            else
            {
                var revisionStart = nativeGitDir.LastIndexOf('\n', referenceStart - 1);
                if (revisionStart < 0) throw new RepositoryUnavailableException(L.T("git.folderNoLongerGit", path));
                headCommit = nativeGitDir[(revisionStart + 1)..referenceStart];
                head = lastField;
                nativeGitDir = nativeGitDir[..revisionStart];
            }
        }
        if (nativeGitDir.Length == 0) throw new RepositoryUnavailableException(L.T("git.folderNoLongerGit", path));
        var gitDir = ToWindowsPath(path, nativeGitDir);
        await RecoverTrackingCheckoutAsync(path, gitDir, cancellationToken);
        if (await RecoverInterruptedRecursiveCheckoutAsync(path, gitDir, cancellationToken))
            (headCommit, head) = await ReadCommitTargetAsync(path, cancellationToken);
        ReportInterruptedWorktreePublication(path, gitDir);

        var hasCommits = headCommit is not null;
        var isDetached = head == "HEAD";
        var current = head is not null && head.StartsWith("refs/heads/", StringComparison.Ordinal) ? head["refs/heads/".Length..] : null;

        const string format = "%(refname)%00%(symref)%00%(upstream)%00%(worktreepath)%00%(upstream:track)%00%(objectname)%00";
        var refs = await RequireAsync(path,
            ["for-each-ref", $"--format={format}", "refs/heads", "refs/remotes", "refs/tags"],
            L.T("git.failedReadListBranches"), cancellationToken);

        var branches = new List<BranchInfo>();
        foreach (var fields in GitRecords.Read(refs.StandardOutput, 6))
        {
            // for-each-ref appends a newline after each formatted record, inside the next field after the NUL.
            var reference = fields[0].TrimStart('\r', '\n');
            if (IsRemoteHeadAlias(reference, fields[1])) continue;
            var kind = reference.StartsWith("refs/remotes/", StringComparison.Ordinal) ? BranchKind.Remote
                : reference.StartsWith("refs/tags/", StringComparison.Ordinal) ? BranchKind.Tag
                : BranchKind.Local;
            var (ahead, behind, gone) = ParseTrack(fields[4]);
            branches.Add(new BranchInfo(RefDisplayName(reference), kind, reference == head,
                fields[2].Length > 0 ? RefDisplayName(fields[2]) : null,
                fields[3].Length > 0 ? fields[3] : null,
                ahead, behind, gone, fields[5].Length > 0 ? fields[5] : null)
            {
                UpstreamReference = fields[2].Length > 0 ? fields[2] : null
            });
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
            "log", "-z", "--date-order", "--decorate=full", $"--format={LogParser.Format}", $"--skip={skip}", $"--max-count={take + 1}"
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
        var meta = await RequireAsync(path, ["show", "-s", "-z", $"--format={CommitDetailsParser.Format}", hash, "--"],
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
        var result = await RequireAsync(path, ["for-each-ref", "--contains", hash, RefAndTargetFormat, "refs/heads", "refs/remotes"],
            L.T("git.failedDetermineWhichBranches"), cancellationToken);

        return ReadReferences(result.StandardOutput)
            .Where(reference => !IsRemoteHeadAlias(reference.Name, reference.Target))
            .Select(reference => RefDisplayName(reference.Name))
            .ToList();
    }

    private const string RefAndTargetFormat = "--format=%(refname)%00%(symref)%00";

    private static IEnumerable<(string Name, string Target)> ReadReferences(string output) =>
        GitRecords.Read(output, 2).Select(fields => (fields[0].TrimStart('\r', '\n'), fields[1]));

    private static bool IsRemoteHeadAlias(string reference, string target) => target.Length != 0 &&
        reference.StartsWith("refs/remotes/", StringComparison.Ordinal) && reference.EndsWith("/HEAD", StringComparison.Ordinal);

    private static string RefDisplayName(string reference)
    {
        // Git adds namespace prefixes to its abbreviated names when they are ambiguous. Strip the known namespace exactly.
        if (reference.StartsWith("refs/heads/", StringComparison.Ordinal)) return reference["refs/heads/".Length..];
        if (reference.StartsWith("refs/remotes/", StringComparison.Ordinal)) return reference["refs/remotes/".Length..];
        if (reference.StartsWith("refs/tags/", StringComparison.Ordinal)) return reference["refs/tags/".Length..];
        return reference;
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
        var partialCommitDiff = request.WorkingTree && !request.FullFile && !request.IgnoreWhitespace;
        if (partialCommitDiff) args.Add("--no-textconv");
        if (request.IgnoreWhitespace) args.AddRange(["--ignore-all-space", "--full-index"]);
        args.Add("--");
        args.Add(request.File.Path);
        if (request.File.OldPath is { } oldPath && oldPath != request.File.Path) args.Add(oldPath);

        if (partialCommitDiff)
        {
            var raw = await ReadPatchAsync(path, args, cancellationToken);
            return raw.OutputTruncated ? new DiffDocument(false, [], IsTooLarge: true)
                : UnifiedDiffParser.Parse(Encoding.UTF8.GetString(raw.StandardOutput)) with { PatchFingerprint = PatchBuilder.Fingerprint(raw.StandardOutput) };
        }

        var result = await RequireLimitedAsync(path, args, MaxDiffCharacters, L.T("git.failedGetFileChanges"), cancellationToken);
        if (result.OutputTruncated) return new DiffDocument(false, [], IsTooLarge: true);
        var document = UnifiedDiffParser.Parse(result.StandardOutput, out var oldBlob);
        return request.IgnoreWhitespace
            ? await RestoreOldContextAsync(path, request, document, oldBlob, cancellationToken)
            : document;
    }

    private async Task<DiffDocument> RestoreOldContextAsync(string path, DiffRequest request, DiffDocument document, string? oldBlob,
        CancellationToken token)
    {
        var numbers = document.Hunks.SelectMany(hunk => hunk.Lines)
            .Where(line => line.Kind == DiffLineKind.Context).Select(line => line.OldNumber).OfType<int>().ToHashSet();
        if (numbers.Count == 0) return document;
        if (oldBlob is null) throw new InvalidOperationException(L.T("git.failedReadFileRevision"));

        // Git prints the new text for context after ignoring whitespace. Read only the displayed lines from the exact old blob.
        // Porcelain diff uses text conversion by default, while diff-tree does not.
        var useTextConversion = request.WorkingTree || request.BaseRevision is not null || request.ParentIndex > 0;
        var oldPath = request.File.OldPath ?? request.File.Path;
        string[] args = useTextConversion ? ["cat-file", "--textconv", "--path=" + oldPath, oldBlob] : ["cat-file", "blob", oldBlob];
        var result = await _runnerFor(path).RunAsync(path, args, _timeout, token, MaxDiffCharacters, outputLines: numbers);
        if (result.OutputTruncated) return new DiffDocument(false, [], IsTooLarge: true);
        if (!result.Success) throw new GitOperationException(L.T("git.failedReadFileRevision"), result);

        var lines = result.StandardOutput.Split('\n');
        var hasLastNewline = result.StandardOutput.EndsWith('\n');
        if (lines.Length - (hasLastNewline ? 1 : 0) != numbers.Count)
            throw new InvalidOperationException(L.T("git.failedReadFileRevision"));
        var oldLines = numbers.Order().Zip(lines, (number, text) => (number, text))
            .ToDictionary(entry => entry.number, entry => entry.text.EndsWith('\r') ? entry.text[..^1] : entry.text);
        var oldLastLineWithoutNewline = hasLastNewline ? (int?)null : numbers.Max();
        return document with
        {
            Hunks = document.Hunks.Select(hunk => hunk with { Lines = hunk.Lines.Select(WithOldContext).ToArray() }).ToArray()
        };

        DiffLine WithOldContext(DiffLine line)
        {
            if (line.Kind != DiffLineKind.Context || line.OldNumber is not { } number) return line;
            var text = oldLines[number];
            var noNewline = number == oldLastLineWithoutNewline;
            return line with
            {
                OldContextText = text != line.Text ? text : null,
                OldContextNoNewlineAtEnd = noNewline != line.NoNewlineAtEnd ? noNewline : null
            };
        }
    }

    private async Task<BinaryGitResult> ReadPatchAsync(string path, IReadOnlyList<string> arguments, CancellationToken token)
    {
        var result = await _runnerFor(path).RunBinaryAsync(path, arguments, _timeout, token, MaxDiffCharacters * 4);
        if (result.OutputTruncated) return result;
        if (!result.Success) throw new GitOperationException(L.T("git.failedGetFileChanges"), result.AsTextResult());
        return Encoding.UTF8.GetCharCount(result.StandardOutput) > MaxDiffCharacters ? result with { OutputTruncated = true } : result;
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
        var failure = L.T("git.failedCreateBranch");
        if (checkout && await TrySwitchAsync(path, name, "refs/heads/" + name, force: false, failure, cancellationToken,
            new SwitchBranchCreation(startPoint))) return;
        var args = checkout
            ? new[] { "switch", "--no-overwrite-ignore", "-c", name, startPoint }
            : new[] { "branch", name, startPoint };
        await RequireAsync(path, args, failure, cancellationToken);
    }

    public Task CheckoutAsync(string path, BranchInfo branch, string? localName = null, CancellationToken cancellationToken = default) =>
        CheckoutCoreAsync(path, branch, localName, force: false, cancellationToken);

    public Task ForceCheckoutAsync(string path, BranchInfo branch, string? localName = null, CancellationToken cancellationToken = default) =>
        CheckoutCoreAsync(path, branch, localName, force: true, cancellationToken);

    private async Task CheckoutCoreAsync(string path, BranchInfo branch, string? localName, bool force, CancellationToken cancellationToken)
    {
        // Git overwrites ignored files by default, so protect them on ordinary checkout.
        var policy = force ? "--discard-changes" : "--no-overwrite-ignore";
        if (branch.Kind == BranchKind.Local)
        {
            var failure = L.T("git.failedCheckOutBranch");
            if (await TrySwitchAsync(path, branch.Name, branch.FullRef, force, failure, cancellationToken)) return;
            await RequireAsync(path, ["switch", policy, branch.Name], failure, cancellationToken);
            return;
        }

        var targetName = TrackingCheckoutName(branch.Name, localName);
        await RequireValidNameAsync(path, targetName, cancellationToken);
        var trackingFailure = L.T("git.failedCreateLocalTracking");
        if (await TrySwitchAsync(path, targetName, "refs/heads/" + targetName, force, trackingFailure, cancellationToken,
            new SwitchBranchCreation(branch.FullRef, Track: true))) return;
        await RequireAsync(path, ["switch", policy, "--track", "-c", targetName, branch.FullRef],
            trackingFailure, cancellationToken);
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

    internal static string TrackingCheckoutName(string remoteName, string? localName)
    {
        if (!string.IsNullOrWhiteSpace(localName)) return localName.Trim();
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
