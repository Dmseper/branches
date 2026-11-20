namespace Branches.App.Models;

public enum RefKind { Head, LocalBranch, RemoteBranch, Tag }

public enum CommitPublication { Unknown, Published, LocalOnly }

/// <summary>A reference pointing to a commit (a graph label): HEAD, a branch, a remote branch, or a tag.</summary>
public sealed record CommitRef(RefKind Kind, string Name, bool IsCurrent = false);

public sealed record CommitInfo(
    string Hash,
    IReadOnlyList<string> Parents,
    string Author,
    string Email,
    DateTimeOffset AuthorDate,
    IReadOnlyList<CommitRef> Refs,
    string Subject)
{
    public string ShortHash => Hash.Length > 8 ? Hash[..8] : Hash;
    public CommitPublication Publication { get; init; }
}

/// <summary>
/// Log query filters. An empty <see cref="Refs"/> list means all branches, remote branches, tags, and HEAD.
/// Refs are full names (<c>refs/heads/x</c>, <c>refs/remotes/origin/x</c>, <c>refs/tags/x</c>) or <c>HEAD</c>.
/// </summary>
public sealed record LogQuery(
    IReadOnlyList<string> Refs,
    string? Text = null,
    string? Author = null,
    DateTime? Since = null,
    DateTime? Until = null,
    IReadOnlyList<string>? Paths = null)
{
    public static LogQuery All { get; } = new([]);

    public bool IsFiltered =>
        Refs.Count > 0 || !string.IsNullOrWhiteSpace(Text) || !string.IsNullOrWhiteSpace(Author) ||
        Since is not null || Until is not null || Paths is { Count: > 0 };
}

public sealed record LogPage(IReadOnlyList<CommitInfo> Commits, bool HasMore);
