using System.Text;
using System.Text.Json;
using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

/// <summary>
/// Stash (git stash) and Shelf, as in IDEA. Git stores stashes; the application stores shelf patches in <c>.git/branches-shelf</c>:
/// they can be restored to any branch at any time (<c>git apply --3way</c>) without interfering with stashes.
/// </summary>
public sealed partial class GitService
{
    private const string ShelfFolder = "branches-shelf";
    internal const int MaxShelfPatchCharacters = 16 * 1024 * 1024;

    public async Task<IReadOnlyList<StashEntry>> GetStashesAsync(string path, CancellationToken cancellationToken = default)
    {
        var result = await RequireAsync(path, ["stash", "list", "--format=%H%x1f%gd%x1f%gs%x1f%ct"], L.T("git.failedReadStashes"), cancellationToken);
        var entries = new List<StashEntry>();
        foreach (var line in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.TrimEnd('\r').Split('\x1f');
            if (fields.Length < 4) continue;
            var reference = fields[1];
            var open = reference.IndexOf('{');
            if (open < 0 || !int.TryParse(reference[(open + 1)..^1], out var index)) continue;
            entries.Add(new StashEntry(index, fields[0], fields[2], DateTimeOffset.FromUnixTimeSeconds(long.Parse(fields[3]))));
        }
        return entries;
    }

    /// <summary>Creates a stash with a message and options; false if there was nothing to stash.</summary>
    public async Task<bool> StashAsync(string path, StashRequest request, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "stash", "push" };
        if (request.IncludeUntracked) args.Add("--include-untracked");
        if (request.KeepIndex) args.Add("--keep-index");
        if (!string.IsNullOrWhiteSpace(request.Message))
        {
            args.Add("-m");
            args.Add(request.Message.Trim());
        }
        if (request.Paths is { Count: > 0 } paths)
        {
            args.Add("--");
            args.AddRange(paths);
        }
        var result = await RequireAsync(path, args, L.T("git.failedStashLocalChanges"), cancellationToken, LongTimeout);
        return !result.StandardOutput.Contains("No local changes to save", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Apply or Pop; <paramref name="restoreIndex"/> also restores staged changes (<c>--index</c>). Conflicts are not errors.</summary>
    public Task<OperationOutcome> ApplyStashAsync(string path, int index, bool pop, bool restoreIndex, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        var args = new List<string> { "stash", pop ? "pop" : "apply" };
        if (restoreIndex) args.Add("--index");
        args.Add($"stash@{{{index}}}");
        return RunOperationAsync(path, args, L.T("git.failedRestoreStashedChanges"), cancellationToken);
    }

    public async Task DropStashAsync(string path, int index, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        await RequireAsync(path, ["stash", "drop", $"stash@{{{index}}}"], L.T("git.failedDropStash"), cancellationToken);
    }

    public async Task ClearStashesAsync(string path, CancellationToken cancellationToken = default) =>
        await RequireAsync(path, ["stash", "clear"], L.T("git.failedDropStash"), cancellationToken);

    /// <summary>Unstash as branch: creates a branch from the stash's original commit and applies its changes.</summary>
    public async Task StashToBranchAsync(string path, int index, string branch, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        await RequireValidNameAsync(path, branch, cancellationToken);
        await RequireAsync(path, ["stash", "branch", branch, $"stash@{{{index}}}"], L.T("git.failedCreateBranch"), cancellationToken, LongTimeout);
    }

    // ---- Shelf ----

    public async Task<IReadOnlyList<ShelfEntry>> GetShelvesAsync(string path, CancellationToken cancellationToken = default)
    {
        var folder = Path.Combine((await GitDirAsync(path, cancellationToken)).Windows, ShelfFolder);
        if (!Directory.Exists(folder)) return [];
        var entries = new List<ShelfEntry>();
        foreach (var directory in Directory.GetDirectories(folder))
        {
            var meta = Path.Combine(directory, "meta.json");
            if (!File.Exists(meta) || !File.Exists(Path.Combine(directory, "changes.patch"))) continue;
            try
            {
                var info = JsonSerializer.Deserialize<ShelfMeta>(await File.ReadAllTextAsync(meta, cancellationToken));
                if (info is not null) entries.Add(new ShelfEntry(Path.GetFileName(directory), info.Name, info.Date, info.Files ?? [], info.BaseCommit));
            }
            catch (JsonException) { }
        }
        return entries.OrderByDescending(e => e.Date).ToList();
    }

    private sealed record ShelfMeta(string Name, DateTimeOffset Date, List<string>? Files, string? BaseCommit);

    /// <summary>
    /// Shelve: saves changes to selected files, including new files, as a shelf patch and rolls them back in the working tree.
    /// </summary>
    public async Task<ShelfEntry> ShelveAsync(string path, string name, IReadOnlyList<WorkingChange> changes, CancellationToken cancellationToken = default)
    {
        if (changes.Count == 0) throw new ArgumentException(L.T("changes.nothingSelected"));
        var files = changes.SelectMany(c => c.OldPath is { } old ? new[] { c.Path, old } : [c.Path]).Distinct().ToList();
        // New files appear in diffs only if git knows about them; intent-to-add registers them without staging their content.
        var untracked = changes.Where(c => c.IsUntracked).Select(c => c.Path).ToList();
        if (untracked.Count > 0) await RequireAsync(path, ["add", "--intent-to-add", "--", .. untracked], L.T("git.failedStageChanges"), cancellationToken);
        try
        {
            var hasHead = (await RunAsync(path, ["rev-parse", "--verify", "--quiet", "HEAD"], _timeout, cancellationToken)).Success;
            var baseCommit = hasHead ? (await RunAsync(path, ["rev-parse", "HEAD"], _timeout, cancellationToken)).StandardOutput.Trim() : null;
            var diff = await RequireAsync(path, ["-c", "core.quotepath=false", "diff", "--binary", "--no-color", "--no-ext-diff", hasHead ? "HEAD" : DiffRequest.EmptyTree, "--", .. files],
                L.T("git.failedGetFileChanges"), cancellationToken, LongTimeout, outputLimit: MaxShelfPatchCharacters);

            var id = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
            var folder = Path.Combine((await GitDirAsync(path, cancellationToken)).Windows, ShelfFolder, id);
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "changes.patch"), diff.StandardOutput, new UTF8Encoding(false), cancellationToken);
            var entry = new ShelfEntry(id, string.IsNullOrWhiteSpace(name) ? L.T("stash.defaultShelfName") : name.Trim(), DateTimeOffset.Now, changes.Select(c => c.Path).ToList(), baseCommit);
            await File.WriteAllTextAsync(Path.Combine(folder, "meta.json"),
                JsonSerializer.Serialize(new ShelfMeta(entry.Name, entry.Date, entry.Files.ToList(), baseCommit)), new UTF8Encoding(false), cancellationToken);

            // Changes are saved; they can now be removed from the working tree.
            var current = (await GetWorkingChangesAsync(path, cancellationToken)).Where(c => files.Contains(c.Path)).ToList();
            await RollbackAsync(path, current, cancellationToken);
            return entry;
        }
        finally
        {
            // A patch read/write failure must not leave originally untracked files staged.
            if (untracked.Count > 0)
                await RunAsync(path, ["rm", "--cached", "--quiet", "--force", "--ignore-unmatch", "--", .. untracked], _timeout, CancellationToken.None);
        }
    }

    /// <summary>
    /// Unshelve: applies the patch through a three-way merge (<c>apply --3way</c>) so it can survive a branch change;
    /// changes remain unstaged as before. Conflicts are not errors: files retain conflict markers.
    /// </summary>
    public async Task<OperationOutcome> UnshelveAsync(string path, string id, bool remove, CancellationToken cancellationToken = default)
    {
        var gitDir = await GitDirAsync(path, cancellationToken);
        var folder = ShelfPath(gitDir.Windows, id);
        var patch = Path.Combine(folder, "changes.patch");
        if (!File.Exists(patch)) throw new InvalidOperationException(L.T("stash.shelfNotFound", id));
        // Check the size before applying: rejection must not leave a partially restored shelf entry.
        var patchText = await ReadShelfPatchAsync(patch, cancellationToken);
        var nativePatch = gitDir.Native.TrimEnd('/', '\\') + "/" + ShelfFolder + "/" + id + "/changes.patch";

        var result = await RunAsync(path, ["apply", "--3way", "--whitespace=nowarn", nativePatch], LongTimeout, cancellationToken);
        var conflicts = await GetConflictedFilesAsync(path, cancellationToken);
        if (!result.Success && conflicts.Count == 0) throw new GitOperationException(L.T("stash.failedUnshelve"), result);

        // --3way stages changes; IDEA restores them unstaged, so unstage everything except conflicts.
        var files = PatchFiles(patchText).Except(conflicts).ToList();
        if (files.Count > 0)
        {
            var hasHead = (await RunAsync(path, ["rev-parse", "--verify", "--quiet", "HEAD"], _timeout, cancellationToken)).Success;
            if (hasHead) await RunAsync(path, ["reset", "--quiet", "--", .. files], _timeout, cancellationToken);
        }
        if (remove && conflicts.Count == 0) Directory.Delete(folder, recursive: true);
        return new OperationOutcome(conflicts.Count > 0, (result.StandardOutput + "\n" + result.StandardError).Trim());
    }

    public async Task DeleteShelfAsync(string path, string id, CancellationToken cancellationToken = default)
    {
        var folder = ShelfPath((await GitDirAsync(path, cancellationToken)).Windows, id);
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    /// <summary>Per-file changes in a shelf entry for preview.</summary>
    public async Task<IReadOnlyList<(ChangedFile File, DiffDocument Diff)>> GetShelfChangesAsync(string path, string id, CancellationToken cancellationToken = default)
    {
        var patch = Path.Combine(ShelfPath((await GitDirAsync(path, cancellationToken)).Windows, id), "changes.patch");
        if (!File.Exists(patch)) throw new InvalidOperationException(L.T("stash.shelfNotFound", id));
        var text = await ReadShelfPatchAsync(patch, cancellationToken, MaxDiffCharacters);
        var result = new List<(ChangedFile, DiffDocument)>();
        foreach (var block in SplitPatch(text))
        {
            var header = block.Split('\n', 2)[0];
            var file = PatchFiles(header).FirstOrDefault();
            if (file is null) continue;
            var kind = block.Contains("\nnew file mode", StringComparison.Ordinal) ? ChangeKind.Added
                : block.Contains("\ndeleted file mode", StringComparison.Ordinal) ? ChangeKind.Deleted
                : ChangeKind.Modified;
            result.Add((new ChangedFile(kind, file), UnifiedDiffParser.Parse(block)));
        }
        return result;
    }

    private static async Task<string> ReadShelfPatchAsync(string path, CancellationToken token, int maxCharacters = MaxShelfPatchCharacters)
    {
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = new StringBuilder();
        var buffer = new char[8192];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token)) > 0)
        {
            if (count > maxCharacters - text.Length)
                throw new InvalidOperationException(L.T("git.patchTooLarge"));
            text.Append(buffer, 0, count);
        }
        return text.ToString();
    }

    /// <summary>A shelf identifier must be a directory name without path components to prevent escaping .git.</summary>
    private static string ShelfPath(string gitDir, string id)
    {
        if (id.Length == 0 || id.IndexOfAny(['/', '\\', ':']) >= 0 || id.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException(L.T("stash.shelfNotFound", id));
        return Path.Combine(gitDir, ShelfFolder, id);
    }

    private static IEnumerable<string> SplitPatch(string text)
    {
        var start = text.IndexOf("diff --git ", StringComparison.Ordinal);
        while (start >= 0)
        {
            var next = text.IndexOf("\ndiff --git ", start + 1, StringComparison.Ordinal);
            yield return next < 0 ? text[start..] : text[start..(next + 1)];
            start = next < 0 ? -1 : next + 1;
        }
    }

    /// <summary>File paths from "diff --git a/x b/x" lines.</summary>
    private static IEnumerable<string> PatchFiles(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            if (!line.StartsWith("diff --git a/", StringComparison.Ordinal)) continue;
            var body = line.TrimEnd('\r')["diff --git a/".Length..];
            var split = body.IndexOf(" b/", StringComparison.Ordinal);
            if (split > 0) yield return body[(split + 3)..];
        }
    }
}
