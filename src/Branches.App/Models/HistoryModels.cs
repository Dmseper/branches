namespace Branches.App.Models;

/// <summary>What to do with a commit when rewriting history (a row in the interactive rebase list).</summary>
public enum RewriteAction
{
    Pick,
    /// <summary>Keep the commit, replacing its message with <see cref="RewriteStep.Message"/>.</summary>
    Reword,
    /// <summary>Stop after the commit to edit it manually (continue from the operation banner).</summary>
    Edit,
    /// <summary>Squash into the previous retained commit; use <see cref="RewriteStep.Message"/> for the combined message if provided.</summary>
    Squash,
    /// <summary>Squash into the previous retained commit, keeping its message.</summary>
    Fixup,
    Drop
}

public sealed record RewriteStep(string Hash, RewriteAction Action, string? Message = null);

/// <summary>A commit in the current branch's history: a row in the interactive rebase window.</summary>
public sealed record HistoryCommit(string Hash, string Subject, string Message, string Author, DateTimeOffset Date, int ParentCount)
{
    public string ShortHash => Hash[..Math.Min(8, Hash.Length)];
}

/// <summary>
/// Whether history can be rewritten starting at a commit: it must be on the current branch with no later merges (rebase would lose them),
/// and whether it has already been pushed to the server (requiring a force push).
/// </summary>
public sealed record HistoryContext(
    bool OnBranch,
    bool InCurrentBranch,
    bool IsHead,
    bool HasMerges,
    bool IsPushed,
    string? Upstream,
    bool IsInUpstream)
{
    public bool CanRewrite => OnBranch && InCurrentBranch && !HasMerges;

    internal string? HeadReference { get; init; }
}
