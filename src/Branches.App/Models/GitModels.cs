namespace Branches.App.Models;

public enum BranchKind { Local, Remote, Tag }

public sealed record BranchInfo(
    string Name,
    BranchKind Kind,
    bool IsCurrent = false,
    string? Upstream = null,
    string? WorktreePath = null,
    int Ahead = 0,
    int Behind = 0,
    bool IsGone = false,
    string? Tip = null,
    string? Repository = null)
{
    /// <summary>Path of the repository the branch was read from (distinguishes same-named branches in a project with multiple repositories).</summary>
    public string? RepositoryPath => Repository;

    internal string? UpstreamReference { get; init; }
    internal bool HasRemoteUpstream => Upstream is not null &&
        (UpstreamReference is null || UpstreamReference.StartsWith("refs/remotes/", StringComparison.Ordinal));

    /// <summary>Full reference name (<c>refs/heads/x</c>, <c>refs/remotes/origin/x</c>, <c>refs/tags/x</c>) for git log queries.</summary>
    public string FullRef => Kind switch
    {
        BranchKind.Local => "refs/heads/" + Name,
        BranchKind.Remote => "refs/remotes/" + Name,
        _ => "refs/tags/" + Name
    };
}

/// <summary>An unfinished operation that Git left in the repository directory.</summary>
public enum RepositoryOperation { None, Merge, Rebase, CherryPick, Revert }

public sealed record RepositoryState(
    string Path,
    string DisplayName,
    string? CurrentBranch,
    bool IsDetached,
    bool HasCommits,
    IReadOnlyList<BranchInfo> Branches,
    string? GitDir = null,
    RepositoryOperation Operation = RepositoryOperation.None,
    string? HeadCommit = null);

/// <summary>Local branch and repository settings observed before or after a tracking checkout.</summary>
public sealed record TrackingCheckoutState(RepositoryState Repository, IReadOnlyList<KeyValuePair<string, string?>> Configuration,
    string? LocalReflog = null)
{
    public BranchInfo? LocalBranch(string name) => Repository.Branches.FirstOrDefault(branch =>
        branch.Kind == BranchKind.Local && branch.Name == name);
}

/// <param name="OutputTruncated">Output exceeded the limit and was truncated, and the process was stopped; <see cref="Success"/> is false in this case.</param>
public sealed record GitResult(bool Success, string StandardOutput, string StandardError, int ExitCode, bool TimedOut = false, bool OutputTruncated = false)
{
    public static GitResult Ok(string output = "") => new(true, output, "", 0);
}

public sealed class GitOperationException : Exception
{
    public GitOperationException(string friendlyMessage, GitResult result)
        : base(friendlyMessage)
    {
        Result = result;
    }

    public GitResult Result { get; }
}

/// <summary>The repository directory is missing or is no longer a Git repository.</summary>
public sealed class RepositoryUnavailableException(string message) : Exception(message);
