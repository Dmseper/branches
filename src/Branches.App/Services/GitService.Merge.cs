using System.Text;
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
    private const string MergeFolder = "branches-merge";

    public async Task<MergeConflictData> GetMergeConflictAsync(string path, string file, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(file)) throw new ArgumentException(L.T("git.noFilePathSpecified"));
        var (baseText, baseTooLarge) = await StageAsync(path, 1, file, cancellationToken);
        var (ours, oursTooLarge) = await StageAsync(path, 2, file, cancellationToken);
        var (theirs, theirsTooLarge) = await StageAsync(path, 3, file, cancellationToken);
        // A truncated version is not a missing version: it cannot be merged, so select one entire side instead (git checkout --ours/--theirs).
        if (baseTooLarge || oursTooLarge || theirsTooLarge)
            return new MergeConflictData(file, null, null, null, "", false, "\n", false, IsTooLarge: true);

        var working = Path.Combine(path, file.Replace('/', Path.DirectorySeparatorChar));
        var (hasBom, workingLineEnding) = await ReadWorkingFormatAsync(working, cancellationToken);
        // A null byte indicates binary content; a replacement character indicates non-UTF-8 text that line-by-line merging would corrupt.
        var isBinary = new[] { baseText, ours, theirs }.Any(t => t is not null && (t.Contains('\0') || t.Contains('�')));
        var lineEnding = workingLineEnding ?? ((ours ?? theirs ?? "").Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n");

        var merged = "";
        if (!isBinary && ours is not null && theirs is not null)
        {
            var gitDir = await GitDirAsync(path, cancellationToken);
            var folder = Path.Combine(gitDir.Windows, MergeFolder);
            Directory.CreateDirectory(folder);
            var encoding = new UTF8Encoding(false);
            await File.WriteAllTextAsync(Path.Combine(folder, "ours"), ours, encoding, cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(folder, "base"), baseText ?? "", encoding, cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(folder, "theirs"), theirs, encoding, cancellationToken);
            var native = gitDir.Native.TrimEnd('/', '\\') + "/" + MergeFolder + "/";
            // merge-file returns the conflict count; a negative value (255 on Unix) indicates an error.
            var result = await RunAsync(path, ["merge-file", "-p", "--diff3", "-L", "ours", "-L", "base", "-L", "theirs",
                native + "ours", native + "base", native + "theirs"], _timeout, cancellationToken);
            if (result.ExitCode is < 0 or >= 127) throw new GitOperationException(L.T("merge.failedMerge"), result);
            merged = result.StandardOutput;
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
        }
        return new MergeConflictData(file, StripBom(baseText), StripBom(ours), StripBom(theirs), StripBom(merged) ?? "", isBinary, lineEnding, hasBom);
    }

    /// <summary>The working tree may use CRLF even when git stores LF. Reads to the first newline with a fixed-size buffer.</summary>
    internal static async Task<(bool HasBom, string? LineEnding)> ReadWorkingFormatAsync(string file, CancellationToken token)
    {
        if (!File.Exists(file)) return (false, null);
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 8192, useAsync: true);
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
    private async Task<(string? Text, bool TooLarge)> StageAsync(string path, int stage, string file, CancellationToken token)
    {
        var result = await RunAsync(path, ["show", $":{stage}:{file}"], _timeout, token, MaxDiffCharacters);
        if (result.OutputTruncated) return (null, true);
        return (result.Success ? result.StandardOutput : null, false);
    }

    private static string? StripBom(string? text) => text is not null && text.StartsWith('﻿') ? text[1..] : text;

    /// <summary>Saves the merge result, preserving an existing BOM, and marks the file resolved.</summary>
    public async Task SaveMergeResultAsync(string path, string file, string text, bool withBom, CancellationToken cancellationToken = default)
    {
        var working = Path.Combine(path, file.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(working)!);
        await File.WriteAllTextAsync(working, text, new UTF8Encoding(withBom), cancellationToken);
        await StageFileAsync(path, file, cancellationToken);
    }

    /// <summary>
    /// Resolves the entire file in favor of one side, for binary files and deletion conflicts: use that side's version
    /// or delete the file if it is absent on that side.
    /// </summary>
    public async Task ResolveWithSideAsync(string path, string file, bool ours, CancellationToken cancellationToken = default)
    {
        // Check whether a version exists without reading its content: a large file must not be mistaken for a missing file and passed to git rm.
        var exists = (await RunAsync(path, ["cat-file", "-e", $":{(ours ? 2 : 3)}:{file}"], _timeout, cancellationToken)).Success;
        if (exists)
        {
            await RequireAsync(path, ["checkout", ours ? "--ours" : "--theirs", "--", file], L.T("merge.failedMerge"), cancellationToken);
            await StageFileAsync(path, file, cancellationToken);
        }
        else
        {
            await RequireAsync(path, ["rm", "--quiet", "--", file], L.T("merge.failedMerge"), cancellationToken);
        }
    }
}
