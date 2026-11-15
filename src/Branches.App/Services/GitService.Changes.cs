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

    /// <summary>
    /// Parses <c>status --porcelain=v2 -z</c>: "1 XY …" is a change; "2 XY … path\0oldpath" is a rename;
    /// "u XY …" is a conflict; "? path" is an untracked file. Ignored entries ("!") are hidden.
    /// </summary>
    public static IReadOnlyList<WorkingChange> ParseStatus(string output)
    {
        var changes = new List<WorkingChange>();
        var entries = output.Split('\0');
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (entry.Length < 2) continue;
            switch (entry[0])
            {
                case '1':
                {
                    var fields = entry.Split(' ', 9);
                    if (fields.Length == 9) changes.Add(new WorkingChange(fields[8], fields[1][0], fields[1][1]));
                    break;
                }
                case '2':
                {
                    var fields = entry.Split(' ', 10);
                    var old = i + 1 < entries.Length ? entries[++i] : null;
                    if (fields.Length == 10) changes.Add(new WorkingChange(fields[9], fields[1][0], fields[1][1], old));
                    break;
                }
                case 'u':
                {
                    var fields = entry.Split(' ', 11);
                    if (fields.Length == 11) changes.Add(new WorkingChange(fields[10], fields[1][0], fields[1][1]));
                    break;
                }
                case '?':
                    changes.Add(new WorkingChange(entry[2..], '?', '?'));
                    break;
            }
        }
        return changes.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The raw working-tree diff against HEAD, including staged changes, used to extract hunks for partial commits.</summary>
    public async Task<string> GetWorkingFileDiffAsync(string path, string file, CancellationToken cancellationToken = default)
    {
        var result = await RequireAsync(path, ["-c", "core.quotepath=false", "diff", "HEAD", "--no-color", "--no-ext-diff", "-U3", "--", file],
            L.T("git.failedGetFileChanges"), cancellationToken, outputLimit: MaxDiffCharacters);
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
    /// Commits the selection. Entire files are passed to <c>commit --include</c>; partially selected files have
    /// only their selected hunks staged. Previously staged but unselected files are unstaged so the commit contains
    /// exactly the selection. Git hooks (pre-commit and others) run as usual.
    /// </summary>
    public async Task CommitAsync(string path, CommitSelection selection, string message, bool amend, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(message)) throw new ArgumentException(L.T("history.emptyMessage"));
        var all = await GetWorkingChangesAsync(path, cancellationToken);
        var chosen = selection.WholeFiles.Select(f => f.Path).Concat(selection.PartialFiles.Select(p => p.File.Path)).ToHashSet(StringComparer.Ordinal);
        if (selection.IsEmpty && !amend) throw new ArgumentException(L.T("changes.nothingSelected"));

        // 1. Unstage unselected files while preserving their working-tree changes.
        var unstage = all.Where(c => c.IsStaged && !chosen.Contains(c.Path)).SelectMany(c => c.OldPath is { } old ? new[] { c.Path, old } : [c.Path]).ToList();
        if (unstage.Count > 0) await RestoreStagedAsync(path, unstage, cancellationToken);

        // 2. Partially selected files: reset the index version to HEAD, then apply only selected hunks.
        // A rebase may leave messages for later steps. A regular commit needs a separate temporary directory.
        var gitDir = await GitDirAsync(path, cancellationToken);
        var scratchName = "branches-commit-" + Guid.NewGuid().ToString("N");
        var folder = Path.Combine(gitDir.Windows, scratchName);
        var nativeFolder = gitDir.Native.TrimEnd('/', '\\') + "/" + scratchName;
        Directory.CreateDirectory(folder);
        try
        {
            for (var i = 0; i < selection.PartialFiles.Count; i++)
            {
                var (file, patch) = selection.PartialFiles[i];
                await RestoreStagedAsync(path, [file.Path], cancellationToken);
                var name = $"partial-{i}.patch";
                await File.WriteAllTextAsync(Path.Combine(folder, name), patch, new UTF8Encoding(false), cancellationToken);
                await RequireAsync(path, ["apply", "--cached", "--recount", "--whitespace=nowarn", nativeFolder + "/" + name],
                    L.T("git.failedStageChanges"), cancellationToken);
            }

            // 3. Fully selected new files must be known to git before commit --include will accept them.
            var untracked = selection.WholeFiles.Where(f => f.IsUntracked).Select(f => f.Path).ToList();
            if (untracked.Count > 0) await RequireAsync(path, ["add", "--", .. untracked], L.T("git.failedStageChanges"), cancellationToken);

            const string messageFile = "commit-message";
            await File.WriteAllTextAsync(Path.Combine(folder, messageFile), message.Replace("\r\n", "\n"), new UTF8Encoding(false), cancellationToken);
            var args = new List<string> { "commit", "--cleanup=whitespace", "-F", nativeFolder + "/" + messageFile };
            if (amend) args.Add("--amend");
            var whole = selection.WholeFiles.Where(f => !f.IsUntracked).SelectMany(f => f.OldPath is { } old ? new[] { f.Path, old } : [f.Path]).ToList();
            if (whole.Count > 0)
            {
                args.Add("--include");
                args.Add("--");
                args.AddRange(whole);
            }
            await RequireAsync(path, args, L.T("git.failedCommitChanges"), cancellationToken, LongTimeout);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private async Task RestoreStagedAsync(string path, IReadOnlyList<string> files, CancellationToken token)
    {
        // A repository without commits has no HEAD; simply remove files from the index.
        var hasHead = (await RunAsync(path, ["rev-parse", "--verify", "--quiet", "HEAD"], _timeout, token)).Success;
        if (hasHead) await RequireAsync(path, ["restore", "--staged", "--", .. files], L.T("git.failedStageChanges"), token);
        else await RequireAsync(path, ["rm", "--cached", "--quiet", "-r", "--", .. files], L.T("git.failedStageChanges"), token);
    }

    /// <summary>
    /// Rollback: restore tracked files to HEAD in both the index and working tree, and delete new files from disk.
    /// </summary>
    public async Task RollbackAsync(string path, IReadOnlyList<WorkingChange> changes, CancellationToken cancellationToken = default)
    {
        var tracked = changes.Where(c => !c.IsUntracked).SelectMany(c => c.OldPath is { } old ? new[] { c.Path, old } : [c.Path]).ToList();
        if (tracked.Count > 0)
        {
            // restore --source=HEAD does not handle newly staged files; unstage them separately.
            // "A" in either column means staged for addition or marked intent-to-add (git add -N).
            var added = changes.Where(c => c.Index == 'A' || c.WorkTree == 'A').Select(c => c.Path).ToList();
            if (added.Count > 0) await RequireAsync(path, ["rm", "--cached", "--quiet", "--force", "--", .. added], L.T("git.failedRollback"), cancellationToken);
            var rest = tracked.Except(added).ToList();
            if (rest.Count > 0) await RequireAsync(path, ["restore", "--source=HEAD", "--staged", "--worktree", "--", .. rest], L.T("git.failedRollback"), cancellationToken);
            foreach (var file in added) DeleteWorkingFile(path, file);
        }
        foreach (var change in changes.Where(c => c.IsUntracked)) DeleteWorkingFile(path, change.Path);
    }

    private static void DeleteWorkingFile(string repository, string relative)
    {
        var full = Path.Combine(repository, relative.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(full)) File.Delete(full);
    }

    /// <summary>Git removes only the selected paths that are still untracked; tracked and ignored files stay intact.</summary>
    public async Task DeleteUntrackedFilesAsync(string path, IReadOnlyList<string> files, CancellationToken cancellationToken = default)
    {
        if (files.Count == 0) return;
        await RequireAsync(path, ["--literal-pathspecs", "clean", "--force", "--", .. files.Distinct(StringComparer.Ordinal)],
            L.T("changes.failedDeleteUntracked"), cancellationToken);
    }

    public async Task AddToVcsAsync(string path, IReadOnlyList<string> files, CancellationToken cancellationToken = default) =>
        await RequireAsync(path, ["add", "--", .. files], L.T("git.failedStageChanges"), cancellationToken);

    /// <summary>Appends paths to .gitignore at the repository root, like Add to .gitignore in IDEA.</summary>
    public async Task IgnoreAsync(string path, IReadOnlyList<string> files, CancellationToken cancellationToken = default)
    {
        var gitignore = Path.Combine(path, ".gitignore");
        var existing = File.Exists(gitignore) ? await File.ReadAllTextAsync(gitignore, cancellationToken) : "";
        var lines = existing.Split('\n').Select(l => l.TrimEnd('\r')).ToHashSet(StringComparer.Ordinal);
        var builder = new StringBuilder();
        if (existing.Length > 0 && !existing.EndsWith('\n')) builder.Append(existing.Contains("\r\n") ? "\r\n" : "\n");
        var newline = existing.Contains("\r\n") ? "\r\n" : "\n";
        foreach (var file in files.Select(f => "/" + f.TrimStart('/')).Where(f => !lines.Contains(f)))
            builder.Append(file).Append(newline);
        if (builder.Length > 0) await File.AppendAllTextAsync(gitignore, builder.ToString(), new UTF8Encoding(false), cancellationToken);
    }

    /// <summary>The latest commit message for Amend, or null if no commits exist.</summary>
    public async Task<string?> GetHeadMessageAsync(string path, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(path, ["log", "-1", "--format=%B"], _timeout, cancellationToken);
        return result.Success ? result.StandardOutput.TrimEnd() : null;
    }
}
