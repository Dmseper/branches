using Branches.App.Models;

namespace Branches.App.Services;

public sealed partial class GitService
{
    private async Task<IReadOnlyList<CommitInfo>> MarkLogPublicationAsync(
        string path, IReadOnlyList<CommitInfo> commits, CancellationToken token)
    {
        if (commits.Count == 0) return commits;
        var hashes = commits.Select(commit => commit.Hash)
            .Where(hash => hash.Length is 40 or 64 && hash.All(char.IsAsciiHexDigit)).ToHashSet(StringComparer.Ordinal);
        if (hashes.Count == 0) return commits;

        try
        {
            var remotes = await RunAsync(path, ["for-each-ref", "--count=1", "--format=%(objectname)", "refs/remotes"],
                _timeout, token);
            if (!remotes.Success) return commits;
            // A repository without remote-tracking refs cannot have any verified published commits.
            if (string.IsNullOrWhiteSpace(remotes.StandardOutput))
                return Mark(hashes);

            // Compare the whole page in one Git walk. Use stdin to stay below Windows command-line limits.
            var local = await _runnerFor(path).RunWithInputAsync(path, ["rev-list", "--stdin", "--not", "--remotes"],
                string.Join('\n', hashes) + "\n", _timeout, token, outputLimit: 8 * 1024 * 1024);
            if (!local.Success || local.OutputTruncated) return commits;

            var localHashes = local.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(hashes.Contains).ToHashSet(StringComparer.Ordinal);
            return Mark(localHashes);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            // A failed decoration should not hide the history itself.
            return commits;
        }

        IReadOnlyList<CommitInfo> Mark(HashSet<string> localHashes) => commits.Select(commit =>
            hashes.Contains(commit.Hash)
                ? commit with { Publication = localHashes.Contains(commit.Hash) ? CommitPublication.LocalOnly : CommitPublication.Published }
                : commit).ToList();
    }
}
