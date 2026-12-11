using Branches.App.Models;

namespace Branches.App.Git;

/// <summary>Parses <c>git log --decorate=full</c> output in the <see cref="Format"/> format.</summary>
public static class LogParser
{
    /// <summary>Hash, parents, author, email, author time (Unix), decorations, subject. Git's <c>-z</c> terminates each record.</summary>
    public const string Format = "%H%x00%P%x00%an%x00%ae%x00%at%x00%D%x00%s";

    public static IReadOnlyList<CommitInfo> Parse(string output)
    {
        var commits = new List<CommitInfo>();
        foreach (var fields in GitRecords.Read(output, 7))
        {
            if (fields[0].Length == 0 || !long.TryParse(fields[4], out var seconds)) continue;

            var parents = fields[1].Length == 0
                ? (IReadOnlyList<string>)[]
                : fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            commits.Add(new CommitInfo(fields[0], parents, fields[2], fields[3],
                DateTimeOffset.FromUnixTimeSeconds(seconds), ParseRefs(fields[5]), fields[6].Trim()));
        }
        return commits;
    }

    /// <summary>
    /// "HEAD -> refs/heads/main, tag: refs/tags/v1, refs/remotes/origin/main" → HEAD, current branch, tag, remote branch.
    /// Only HEAD, branches, and tags produce labels. The service filters symbolic remote HEAD aliases.
    /// </summary>
    public static IReadOnlyList<CommitRef> ParseRefs(string decoration)
    {
        var refs = new List<CommitRef>();
        // Ref names may contain commas, but spaces are forbidden by Git.
        foreach (var token in decoration.Split(", ", StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.StartsWith("HEAD -> ", StringComparison.Ordinal))
            {
                refs.Add(new CommitRef(RefKind.Head, "HEAD"));
                if (TryBranch(token["HEAD -> ".Length..], out var current)) refs.Add(current! with { IsCurrent = true });
            }
            else if (token == "HEAD")
            {
                refs.Add(new CommitRef(RefKind.Head, "HEAD"));
            }
            else if (token.StartsWith("tag: refs/tags/", StringComparison.Ordinal))
            {
                refs.Add(new CommitRef(RefKind.Tag, token["tag: refs/tags/".Length..]));
            }
            else if (TryBranch(token, out var branch))
            {
                refs.Add(branch!);
            }
        }
        return refs;
    }

    private static bool TryBranch(string fullName, out CommitRef? result)
    {
        result = null;
        if (fullName.StartsWith("refs/heads/", StringComparison.Ordinal))
        {
            result = new CommitRef(RefKind.LocalBranch, fullName["refs/heads/".Length..]);
        }
        else if (fullName.StartsWith("refs/remotes/", StringComparison.Ordinal))
        {
            result = new CommitRef(RefKind.RemoteBranch, fullName["refs/remotes/".Length..]);
        }
        return result is not null;
    }
}
