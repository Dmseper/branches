using System.Security.Cryptography;
using System.Text;
using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

public sealed partial class GitService
{
    private async Task<OperationOutcome> ApplyLegacyShelfAsync(string path, (string Windows, string Native) gitDir,
        string patch, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var runner = _runnerFor(path);
        var failure = L.T("stash.failedUnshelve");
        var index = Path.Combine(gitDir.Windows, "index");
        var name = "branches-unshelve-" + Guid.NewGuid().ToString("N");
        var folder = Path.Combine(gitDir.Windows, name);
        var nativeFolder = gitDir.Native.TrimEnd('/', '\\') + "/" + name;
        var appliedIndex = Path.Combine(folder, "applied-index");
        var nativeApplied = nativeFolder + "/applied-index";
        var indexLock = new FileStream(index + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var published = false;
        string? recoveryIndex = null;

        try
        {
            Directory.CreateDirectory(folder);
            if (File.Exists(index)) File.Copy(index, appliedIndex);
            var head = await ReadCommitTargetAsync(path, token);
            var shadow = Path.Combine(folder, "worktree");
            var worktree = "--work-tree=" + nativeFolder + "/worktree";
            File.Copy(ToWindowsPath(path, patch), Path.Combine(folder, "changes.patch"));
            patch = nativeFolder + "/changes.patch";
            var numstat = await ReadShelfPathOutputAsync(path, ["apply", "--numstat", "-z", "--", patch], failure, token);
            var listed = numstat.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Select(record => record[(record.IndexOf('\t', record.IndexOf('\t') + 1) + 1)..]);
            // A traditional patch can name a rename destination alone in numstat. Keep its indexed source available to Git.
            var tracked = await ReadPublicationIndexPathsAsync(path, nativeApplied, failure, token);
            var captured = await CapturePublicationPathsAsync(path, shadow, listed.Concat(tracked), token);
            var filters = await CheckoutFilterCommandsAsync(path, failure, token);
            // Git apply uses the current directory. Refresh the copied index against the files in that directory.
            string[] scratchWorktree = ["-C", nativeFolder + "/worktree", "--git-dir=" + gitDir.Native, worktree, .. filters];
            var refreshed = await runner.RunAsync(path,
                [.. scratchWorktree, "update-index", "-q", "--refresh", "--unmerged", "--ignore-missing", "--ignore-submodules"],
                LongTimeout, token, indexFile: nativeApplied);
            // Exit 1 reports unstaged changes. Apply will check the paths touched by the patch.
            if (refreshed.ExitCode != 1 || refreshed.TimedOut || refreshed.OutputTruncated) Check(refreshed, failure);

            // Once apply starts, finish classifying its result and publishing any conflict stages.
            token.ThrowIfCancellationRequested();
            // A remembered resolution may update the working file. Git must leave the conflict stages for us to publish.
            var result = await runner.RunAsync(path,
                [.. scratchWorktree, "-c", "rerere.autoupdate=false", "apply", "--3way", "--whitespace=nowarn", "--", patch],
                LongTimeout, CancellationToken.None, indexFile: nativeApplied);
            var output = (result.StandardOutput + "\n" + result.StandardError).Trim();
            if (result.Success)
            {
                await PublishOperationWorktreeAsync(path, shadow, head, captured, () => Task.CompletedTask);
                return OperationOutcome.Done(output);
            }

            if (File.Exists(appliedIndex)) recoveryIndex = appliedIndex;
            if (result.TimedOut || result.OutputTruncated || result.ExitCode != 1)
            {
                if (recoveryIndex is not null && !await IndexChangedAsync(index, appliedIndex)) recoveryIndex = null;
                throw new GitOperationException(failure, result);
            }

            var originalConflicts = await ReadQuotedIndexRecordsAsync(runner, path, "--unmerged", null, CancellationToken.None);
            var appliedConflicts = await ReadQuotedIndexRecordsAsync(runner, path, "--unmerged", nativeApplied, CancellationToken.None);
            var conflictPaths = appliedConflicts.Except(originalConflicts, StringComparer.Ordinal)
                .Select(IndexRecordPath).ToHashSet(StringComparer.Ordinal);
            if (conflictPaths.Count == 0)
            {
                recoveryIndex = null;
                throw new GitOperationException(failure, result);
            }

            // Start with the original index, so cleanly applied paths keep their previous stage-0 entries.
            var conflictIndex = Path.Combine(folder, "conflict-index");
            var nativeConflictIndex = nativeFolder + "/conflict-index";
            if (File.Exists(index)) File.Copy(index, conflictIndex);
            var publishedConflicts = appliedConflicts.Where(IsNewConflict).ToArray();
            var updates = new StringBuilder();
            var hashWidth = publishedConflicts[0].Split(' ', 3)[1].Length;
            foreach (var conflictPath in conflictPaths)
                updates.Append("0 ").Append('0', hashWidth).Append('\t').Append(conflictPath).Append('\n');
            foreach (var record in publishedConflicts) updates.Append(record).Append('\n');
            await RunCommitIndexInputAsync(runner, path, nativeConflictIndex, ["update-index", "--index-info"],
                updates.ToString(), CancellationToken.None);

            var originalEntries = await ReadQuotedIndexRecordsAsync(runner, path, "--stage", null, CancellationToken.None);
            var mergedEntries = await ReadQuotedIndexRecordsAsync(runner, path, "--stage", nativeConflictIndex, CancellationToken.None);
            if (!originalEntries.Where(record => !IsNewConflict(record)).SequenceEqual(mergedEntries.Where(record => !IsNewConflict(record)))
                || !publishedConflicts.SequenceEqual(mergedEntries.Where(IsNewConflict)))
                throw new IOException(failure);

            recoveryIndex = conflictIndex;
            var shared = await RequireAsync(path, ["rev-parse", "--shared-index-path"], failure, CancellationToken.None);
            if (GitRecords.RemoveFinalLineFeed(shared.StandardOutput).Length > 0)
                await RestoreSplitIndexAsync(runner, path, nativeConflictIndex);
            recoveryIndex = null;
            await PublishOperationWorktreeAsync(path, shadow, head, captured, async () =>
            {
                recoveryIndex = conflictIndex;
                await PublishIndexAsync(conflictIndex, index, indexLock);
                published = true;
                recoveryIndex = null;
            });
            return new OperationOutcome(true, output);

            bool IsNewConflict(string record) => conflictPaths.Contains(IndexRecordPath(record));
        }
        catch (Exception ex) when (recoveryIndex is not null && ex is IOException or UnauthorizedAccessException or GitOperationException)
        {
            var detail = ex is GitOperationException git ? GitErrorFormatter.Describe(git).Details : ex.Message;
            throw new IOException(L.T("stash.shelfIndexRecovery", recoveryIndex) + "\n\n" + detail, ex);
        }
        finally
        {
            indexLock.Dispose();
            if (!published) File.Delete(indexLock.Name);
            if (recoveryIndex is null)
            {
                try { Directory.Delete(folder, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static string IndexRecordPath(string record) => record[(record.IndexOf('\t') + 1)..];

    private static async Task<bool> IndexChangedAsync(string original, string applied)
    {
        if (!File.Exists(original)) return true;
        await using var before = File.OpenRead(original);
        await using var after = File.OpenRead(applied);
        if (before.Length != after.Length) return true;
        var originalHash = await SHA256.HashDataAsync(before);
        var appliedHash = await SHA256.HashDataAsync(after);
        return !originalHash.AsSpan().SequenceEqual(appliedHash);
    }
}
