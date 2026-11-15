using Branches.App.Models;

namespace Branches.App.Git;

/// <summary>Parses <c>git log --decorate=full</c> output in the <see cref="Format"/> format.</summary>
public static class LogParser
{
    private const char RecordSeparator = '\u001e';
    private const char FieldSeparator = '\u001f';

    /// <summary>Hash, parents, author, email, author time (Unix), decorations, subject. The separators cannot occur in these fields.</summary>
    public const string Format = "%x1e%H%x1f%P%x1f%an%x1f%ae%x1f%at%x1f%D%x1f%s";

    public static IReadOnlyList<CommitInfo> Parse(string output)
    {
        var commits = new List<CommitInfo>();
        foreach (var record in output.Split(RecordSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = record.TrimEnd('\r', '\n').Split(FieldSeparator, 7);
            if (fields.Length < 7 || fields[0].Trim().Length == 0) continue;

            var parents = fields[1].Length == 0
                ? (IReadOnlyList<string>)[]
                : fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            long.TryParse(fields[4], out var seconds);
            commits.Add(new CommitInfo(fields[0].Trim(), parents, fields[2], fields[3],
                DateTimeOffset.FromUnixTimeSeconds(seconds), ParseRefs(fields[5]), fields[6].Trim()));
        }
        return commits;
    }

    /// <summary>
    /// "HEAD -> refs/heads/main, tag: refs/tags/v1, refs/remotes/origin/main" → HEAD, current branch, tag, remote branch.
    /// Internal references (origin/HEAD, stash, and others) are skipped.
    /// </summary>
    public static IReadOnlyList<CommitRef> ParseRefs(string decoration)
    {
        var refs = new List<CommitRef>();
        foreach (var token in decoration.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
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
            var name = fullName["refs/remotes/".Length..];
            // origin/HEAD is an internal reference to the default branch and only clutters the log.
            if (!name.EndsWith("/HEAD", StringComparison.Ordinal)) result = new CommitRef(RefKind.RemoteBranch, name);
        }
        return result is not null;
    }
}
