using System.Security.Cryptography;
using System.Text;
using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

/// <summary>
/// Provides three-way merge data for a conflicted file and saves the result.
/// Git performs the merge (<c>merge-file --diff3</c>): nonconflicting changes from both sides are already applied,
/// leaving only conflicting hunks for the user.
/// </summary>
public sealed partial class GitService
{
    private sealed record MergeStage(string Mode, string ObjectId)
    {
        public bool IsRegular => Mode is "100644" or "100755";
        public bool IsGitLink => Mode == "160000";
    }

    public async Task<MergeConflictData> GetMergeConflictAsync(string path, string file, CancellationToken cancellationToken = default)
    {
        var stages = await ReadMergeStagesAsync(path, file, cancellationToken);
        var working = ProjectFilesService.FullPath(path, file);
        var (version, hasBom, workingLineEnding) = await ReadMergeWorkingVersionAsync(path, working, readFormat: true, cancellationToken);
        var snapshot = new MergeConflictSnapshot(path, MergeIndexVersion(stages), version);
        if (stages.Values.Any(stage => !stage.IsRegular) || version.SpecialPath is not null)
            return new MergeConflictData(file, null, null, null, "", false, "\n", false, IsSpecialFile: true) { Snapshot = snapshot };

        var (baseText, baseTooLarge) = await ReadStageTextAsync(path, stages.GetValueOrDefault(1), cancellationToken);
        var (ours, oursTooLarge) = await ReadStageTextAsync(path, stages.GetValueOrDefault(2), cancellationToken);
        var (theirs, theirsTooLarge) = await ReadStageTextAsync(path, stages.GetValueOrDefault(3), cancellationToken);
        // A truncated version is not a missing version: it cannot be merged, so select one entire side instead (git checkout --ours/--theirs).
        if (baseTooLarge || oursTooLarge || theirsTooLarge)
            return new MergeConflictData(file, null, null, null, "", false, "\n", false, IsTooLarge: true) { Snapshot = snapshot };

        // A null byte indicates binary content; a replacement character indicates non-UTF-8 text that line-by-line merging would corrupt.
        var isBinary = new[] { baseText, ours, theirs }.Any(t => t is not null && (t.Contains('\0') || t.Contains('�')));
        var lineEnding = workingLineEnding ?? ((ours ?? theirs ?? "").Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n");

        var merged = "";
        if (!isBinary && ours is not null && theirs is not null)
        {
            var gitDir = await GitDirAsync(path, cancellationToken);
            var directoryName = MergeFolder + "-" + Guid.NewGuid().ToString("N");
            var folder = Path.Combine(gitDir.Windows, directoryName);
            Directory.CreateDirectory(folder);
            try
            {
                var encoding = new UTF8Encoding(false);
                await File.WriteAllTextAsync(Path.Combine(folder, "ours"), ours, encoding, cancellationToken);
                await File.WriteAllTextAsync(Path.Combine(folder, "base"), baseText ?? "", encoding, cancellationToken);
                await File.WriteAllTextAsync(Path.Combine(folder, "theirs"), theirs, encoding, cancellationToken);
                var native = gitDir.Native.TrimEnd('/', '\\') + "/" + directoryName + "/";
                // merge-file returns the conflict count; a negative value (255 on Unix) indicates an error.
                var result = await RunAsync(path, ["merge-file", "-p", "--diff3", "-L", "ours", "-L", "base", "-L", "theirs",
                    native + "ours", native + "base", native + "theirs"], _timeout, cancellationToken);
                if (result.TimedOut || result.OutputTruncated || result.ExitCode is < 0 or >= 127)
                    throw new GitOperationException(L.T("merge.failedMerge"), result);
                merged = result.StandardOutput;
            }
            finally
            {
                try { Directory.Delete(folder, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return new MergeConflictData(file, StripBom(baseText), StripBom(ours), StripBom(theirs), StripBom(merged) ?? "", isBinary, lineEnding, hasBom)
        { Snapshot = snapshot };
    }

    /// <summary>The working tree may use CRLF even when git stores LF. Reads to the first newline with a fixed-size buffer.</summary>
    internal static async Task<(bool HasBom, string? LineEnding)> ReadWorkingFormatAsync(string file, CancellationToken token)
    {
        if (!File.Exists(file)) return (false, null);
        token.ThrowIfCancellationRequested();
        await using var stream = WorkingTreeFile.OpenRead(file, followLinks: false);
        return await ReadWorkingFormatAsync(stream, token);
    }

    private static async Task<(bool HasBom, string? LineEnding)> ReadWorkingFormatAsync(FileStream stream, CancellationToken token)
    {
        var prefix = new byte[3];
        var prefixCount = await stream.ReadAtLeastAsync(prefix, prefix.Length, throwOnEndOfStream: false, cancellationToken: token);
        var bom = prefixCount == 3 && prefix[0] == 0xEF && prefix[1] == 0xBB && prefix[2] == 0xBF;
        var previous = -1;
        for (var i = 0; i < prefixCount; i++)
        {
            if (prefix[i] == '\n') return (bom, previous == '\r' ? "\r\n" : "\n");
            previous = prefix[i];
        }
        var buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer, token)) > 0)
        {
            for (var i = 0; i < count; i++)
            {
                if (buffer[i] == '\n') return (bom, previous == '\r' ? "\r\n" : "\n");
                previous = buffer[i];
            }
        }
        return (bom, null);
    }

    /// <summary>A file version from the index; Text = null if absent (the file was deleted or added on one side).</summary>
    private async Task<(string? Text, bool TooLarge)> ReadStageTextAsync(string path, MergeStage? stage, CancellationToken token)
    {
        if (stage is null) return (null, false);
        var result = await RequireLimitedAsync(path, ["cat-file", "blob", stage.ObjectId], MaxDiffCharacters, L.T("merge.failedMerge"), token);
        if (result.OutputTruncated) return (null, true);
        return (result.StandardOutput, false);
    }

    private async Task<Dictionary<int, MergeStage>> ReadMergeStagesAsync(string path, string file, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(file)) throw new ArgumentException(L.T("git.noFilePathSpecified"));
        var result = await RequireAsync(path, ["--literal-pathspecs", "ls-files", "--unmerged", "-z", "--", file], L.T("merge.failedMerge"), token);
        var stages = new Dictionary<int, MergeStage>();
        foreach (var entry in result.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = entry.IndexOf('\t');
            if (tab < 0 || entry[(tab + 1)..] != file) continue;
            var fields = entry[..tab].Split(' ');
            if (fields.Length == 3 && int.TryParse(fields[2], out var stage))
            {
                RequireHash(fields[1]);
                stages.Add(stage, new(fields[0], fields[1]));
            }
        }
        if (stages.Count == 0) throw new InvalidOperationException(L.T("merge.notConflicted"));
        return stages;
    }

    private static (string Path, FileAttributes Attributes)? FindSpecialMergePath(string root, string file)
    {
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var components = new Stack<string>();
        for (var current = file; !PathUtil.Comparer.Equals(current, folder); current = Path.GetDirectoryName(current)!)
            components.Push(current);
        foreach (var current in components)
        {
            try
            {
                var attributes = File.GetAttributes(current);
                if (attributes.HasFlag(FileAttributes.ReparsePoint) || (current == file
                        ? !WorkingTreeFile.IsRegular(current)
                        : !attributes.HasFlag(FileAttributes.Directory))) return (current, attributes);
            }
            catch (FileNotFoundException) { break; }
            catch (DirectoryNotFoundException) { break; }
        }
        return null;
    }

    private static async Task<(MergeWorkingVersion Version, bool HasBom, string? LineEnding)> ReadMergeWorkingVersionAsync(
        string root, string file, bool readFormat, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (FindSpecialMergePath(root, file) is { } special)
            return (DescribeMergeWorkingPath(special.Path, special.Attributes), false, null);

        FileStream stream;
        try { stream = WorkingTreeFile.OpenRead(file, followLinks: false); }
        catch (FileNotFoundException) { return default; }
        catch (DirectoryNotFoundException) { return default; }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        { return (DescribeMergeWorkingPath(file, File.GetAttributes(file)), false, null); }
        await using (stream)
        {
            var identity = WorkingTreeFile.CaptureIdentity(stream);
            var format = readFormat ? await ReadWorkingFormatAsync(stream, token) : default;
            stream.Position = 0;
            var hash = await MergeWorkingHashAsync(stream, token);
            WorkingTreeFile.VerifyUnchanged(file, stream, identity);
            return (new MergeWorkingVersion(hash), format.HasBom, format.LineEnding);
        }
    }

    private static MergeWorkingVersion DescribeMergeWorkingPath(string file, FileAttributes attributes)
    {
        var info = new FileInfo(file);
        return new MergeWorkingVersion(null, file, attributes, info.LinkTarget, info.LastWriteTimeUtc,
            WorkingTreeFile.CapturePathIdentity(file)?.ToString());
    }

    private static async Task<string> MergeWorkingHashAsync(FileStream stream, CancellationToken token) =>
        Convert.ToHexString(await SHA256.HashDataAsync(stream, token));

    private static string MergeIndexVersion(Dictionary<int, MergeStage> stages) =>
        string.Join('|', stages.OrderBy(stage => stage.Key).Select(stage => $"{stage.Key}:{stage.Value.Mode}:{stage.Value.ObjectId}"));

    private static void CheckMergeIndexVersion(string path, string file, Dictionary<int, MergeStage> stages, MergeConflictData? expected)
    {
        if (expected?.Snapshot is { } snapshot && (expected.File != file || !PathUtil.Same(path, snapshot.Repository) ||
                snapshot.IndexVersion != MergeIndexVersion(stages)))
            throw new InvalidOperationException(L.T("merge.conflictChanged"));
    }

    private static void CheckMergeWorkingVersion(MergeWorkingVersion actual, MergeConflictData? expected)
    {
        if (expected?.Snapshot is { } snapshot && snapshot.WorkingVersion != actual)
            throw new InvalidOperationException(L.T("merge.conflictChanged"));
    }

    private static string? StripBom(string? text) => text is not null && text.StartsWith('﻿') ? text[1..] : text;

    /// <summary>Saves the merge result, preserving an existing BOM, and marks the file resolved.</summary>
    public async Task SaveMergeResultAsync(string path, string file, string text, bool withBom, CancellationToken cancellationToken = default,
        MergeConflictData? expected = null)
    {
        var working = ProjectFilesService.FullPath(path, file);
        await ResolveMergeFileAsync(path, file, expected, stages =>
        {
            if (!stages.TryGetValue(2, out var ours) || !stages.TryGetValue(3, out var theirs) ||
                !ours.IsRegular || !theirs.IsRegular || FindSpecialMergePath(path, working) is not null)
                throw new InvalidOperationException(L.T("merge.specialFile"));
            return new(true, SaveAsync);
        }, cancellationToken);

        async Task SaveAsync(string shadow, string[] worktree, string index)
        {
            var result = ProjectFilesService.FullPath(shadow, file);
            Directory.CreateDirectory(Path.GetDirectoryName(result)!);
            await using (var stream = WorkingTreeFile.OpenOrCreateForEdit(result))
            {
                stream.SetLength(0);
                await using var writer = new StreamWriter(stream, new UTF8Encoding(withBom));
                await writer.WriteAsync(text.AsMemory(), cancellationToken);
            }
            await RunMergeResolutionCommandAsync(path, worktree, ["--literal-pathspecs", "add", "--", file], index,
                L.T("git.failedMarkFileResolved"), cancellationToken);
        }
    }

    /// <summary>
    /// Resolves the entire file in favor of one side, for binary files and deletion conflicts: use that side's version
    /// or delete the file if it is absent on that side.
    /// </summary>
    public async Task ResolveWithSideAsync(string path, string file, bool ours, CancellationToken cancellationToken = default,
        MergeConflictData? expected = null)
    {
        var working = ProjectFilesService.FullPath(path, file);
        var failure = L.T("merge.failedMerge");
        await ResolveMergeFileAsync(path, file, expected, stages =>
        {
            var chosen = stages.GetValueOrDefault(ours ? 2 : 3);
            if (chosen is { IsGitLink: true })
            {
                // git add would stage the submodule's current HEAD, which can differ from the selected stage.
                return new(false, (_, options, index) => RunMergeResolutionCommandAsync(path, options,
                    ["update-index", "--add", "--cacheinfo", chosen.Mode, chosen.ObjectId, file], index, failure, cancellationToken));
            }

            CheckMergeObstruction(path, working);
            return new(true, async (_, worktree, index) =>
            {
                if (chosen is not null)
                {
                    await RunMergeResolutionCommandAsync(path, worktree,
                        ["--literal-pathspecs", "checkout", ours ? "--ours" : "--theirs", "--", file], index, failure, cancellationToken);
                    await RunMergeResolutionCommandAsync(path, worktree, ["--literal-pathspecs", "add", "--", file], index,
                        L.T("git.failedMarkFileResolved"), cancellationToken);
                }
                else
                {
                    await RunMergeResolutionCommandAsync(path, worktree, ["--literal-pathspecs", "rm", "--quiet", "--", file], index,
                        failure, cancellationToken);
                }
            });
        }, cancellationToken);
    }

    private sealed record MergeResolutionPlan(bool ChangesWorktree, Func<string, string[], string, Task> Apply);

    private async Task ResolveMergeFileAsync(string path, string file, MergeConflictData? expected,
        Func<Dictionary<int, MergeStage>, MergeResolutionPlan> resolve, CancellationToken token)
    {
        var failure = L.T("merge.failedMerge");
        var git = await GitDirAsync(path, token);
        var name = MergeFolder + "-resolve-" + Guid.NewGuid().ToString("N");
        var scratch = Path.Combine(git.Windows, name);
        var native = git.Native.TrimEnd('/', '\\') + "/" + name;
        var index = Path.Combine(git.Windows, "index");
        var indexLock = File.Open(index + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var published = false;
        try
        {
            var head = await ReadCommitTargetAsync(path, token);
            var stages = await ReadMergeStagesAsync(path, file, token);
            CheckMergeIndexVersion(path, file, stages, expected);
            var plan = resolve(stages);
            Directory.CreateDirectory(scratch);
            var privateIndex = Path.Combine(scratch, "index");
            var nativeIndex = native + "/index";
            File.Copy(index, privateIndex);
            var shadow = Path.Combine(scratch, "worktree");
            List<CheckoutWorktreePath> captured = plan.ChangesWorktree
                ? await CapturePublicationPathsAsync(path, shadow, [file], token) : [];
            if (expected?.Snapshot is not null)
            {
                var working = ProjectFilesService.FullPath(path, file);
                var actual = await ReadMergeWorkingVersionAsync(path, working, readFormat: false, token);
                CheckMergeWorkingVersion(actual.Version, expected);
            }

            string[] options = plan.ChangesWorktree
                ? ["--work-tree=" + native + "/worktree", .. await CheckoutFilterCommandsAsync(path, failure, token)] : [];
            await plan.Apply(shadow, options, nativeIndex);
            var shared = await RequireAsync(path, ["rev-parse", "--shared-index-path"], failure, token);
            if (GitRecords.RemoveFinalLineFeed(shared.StandardOutput).Length > 0)
                await RestoreSplitIndexAsync(_runnerFor(path), path, nativeIndex);
            token.ThrowIfCancellationRequested();
            await PublishCheckoutWorktreeAsync(path, shadow, head, captured, async () =>
            {
                await PublishIndexAsync(privateIndex, index, indexLock);
                published = true;
            });
        }
        finally
        {
            indexLock.Dispose();
            if (!published) File.Delete(indexLock.Name);
            DeleteOperationScratch(scratch);
        }
    }

    private async Task RunMergeResolutionCommandAsync(string path, string[] worktree, string[] args, string index, string failure,
        CancellationToken token) => Check(await _runnerFor(path).RunAsync(path, [.. worktree, .. args], LongTimeout, token, indexFile: index), failure);

    private static void CheckMergeObstruction(string root, string working)
    {
        if (FindSpecialMergePath(root, working) is not { } obstruction) return;
        var obstructedParent = !PathUtil.Comparer.Equals(obstruction.Path, working);
        var realDirectory = (obstruction.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;
        if (obstructedParent || realDirectory && Directory.EnumerateFileSystemEntries(obstruction.Path).Any())
            throw new IOException(L.T("merge.pathObstructed", Path.GetRelativePath(root, obstruction.Path)));
    }
}
