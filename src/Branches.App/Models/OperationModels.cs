namespace Branches.App.Models;

/// <summary>How to merge a branch: normally, always with a merge commit (<c>--no-ff</c>), or as a single commit without a merge (<c>--squash</c>).</summary>
public enum MergeMode { Default, NoFastForward, Squash }

/// <summary>How to pull changes: merge or rebase.</summary>
public enum PullMode { Merge, Rebase }

/// <summary>
/// Result of merge, rebase, pull, or continuing an operation. Conflicts are an expected outcome that leaves the repository
/// in an unfinished operation state for the user to resolve manually, so they are not exceptions.
/// </summary>
public sealed record OperationOutcome(bool HasConflicts, string Output)
{
    public static OperationOutcome Done(string output = "") => new(false, output);
}

public sealed record CommitSummary(string Hash, string Subject, string Author, DateTimeOffset Date)
{
    public string ShortHash => Hash.Length > 8 ? Hash[..8] : Hash;
}

/// <summary>What push sends and where. Branch references use short names without <c>refs/heads/</c>.</summary>
public sealed record PushRequest(string Remote, string LocalBranch, string RemoteBranch, bool SetUpstream, bool ForceWithLease, string? Repository = null);

/// <summary>Push dialog data: available remotes, the branch's current upstream, and the commits to send.</summary>
public sealed record PushPreview(
    IReadOnlyList<string> Remotes,
    string? UpstreamRemote,
    string? UpstreamBranch,
    IReadOnlyList<CommitSummary> Commits,
    bool IsTruncated);

/// <summary>Comparison of two references: commits unique to either side and files changed by the second reference since the common ancestor.</summary>
public sealed record CompareResult(
    string LeftName,
    string RightName,
    string LeftHash,
    string RightHash,
    string BaseHash,
    IReadOnlyList<CommitSummary> OnlyLeft,
    IReadOnlyList<CommitSummary> OnlyRight,
    IReadOnlyList<ChangedFile> Files,
    bool IsTruncated);

/// <summary>How <c>git reset</c> affects the index and working tree.</summary>
public enum ResetMode { Soft, Mixed, Hard, Keep }

/// <summary>What Reset will discard: commits that will leave the branch and files with uncommitted changes.</summary>
public sealed record ResetPreview(IReadOnlyList<CommitSummary> Dropped, IReadOnlyList<string> UncommittedFiles, bool IsTruncated)
{
    internal ResetPreviewState? State { get; init; }
}

internal sealed record ResetPreviewState(string Target, string Head, string HeadReference, string Changes);
