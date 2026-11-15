using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

/// <summary>
/// History rewrite step lists for log actions. History spans the oldest affected commit through HEAD,
/// oldest first; unaffected commits retain pick and their original order.
/// </summary>
public static class HistoryPlans
{
    /// <summary>Edit Commit Message for a commit below the branch tip.</summary>
    public static IReadOnlyList<RewriteStep> Reword(IReadOnlyList<HistoryCommit> history, string hash, string message) =>
        history.Select(c => Same(c.Hash, hash) ? new RewriteStep(c.Hash, RewriteAction.Reword, message) : Pick(c)).ToList();

    /// <summary>Drop Commits: removes the selected commits.</summary>
    public static IReadOnlyList<RewriteStep> Drop(IReadOnlyList<HistoryCommit> history, IReadOnlyCollection<string> hashes)
    {
        RequireAll(history, hashes);
        if (history.All(c => Contains(hashes, c.Hash))) throw new ArgumentException(L.T("history.cannotDropEverything"));
        return history.Select(c => Contains(hashes, c.Hash) ? new RewriteStep(c.Hash, RewriteAction.Drop) : Pick(c)).ToList();
    }

    /// <summary>
    /// Squash Commits: combines selected commits at the position of the oldest one, using <paramref name="message"/>.
    /// Other commits follow in their original order.
    /// </summary>
    public static IReadOnlyList<RewriteStep> Squash(IReadOnlyList<HistoryCommit> history, IReadOnlyCollection<string> hashes, string message)
    {
        RequireAll(history, hashes);
        if (hashes.Count < 2) throw new ArgumentException(L.T("history.selectTwoCommits"));
        var selected = history.Where(c => Contains(hashes, c.Hash)).ToList();
        var steps = new List<RewriteStep>();
        foreach (var commit in history)
        {
            if (!Contains(hashes, commit.Hash)) steps.Add(Pick(commit));
            else if (commit == selected[0])
            {
                steps.Add(Pick(commit));
                for (var i = 1; i < selected.Count; i++)
                    steps.Add(new RewriteStep(selected[i].Hash, RewriteAction.Squash, i == selected.Count - 1 ? message : null));
            }
        }
        return steps;
    }

    /// <summary>
    /// Fixup and Squash Into: folds the new commit <paramref name="newHash"/> containing local changes into <paramref name="target"/>.
    /// Squash Into supplies a new combined message; Fixup preserves the original message.
    /// </summary>
    public static IReadOnlyList<RewriteStep> Fixup(IReadOnlyList<HistoryCommit> history, string target, string newHash, string? message)
    {
        RequireAll(history, [target, newHash]);
        var steps = new List<RewriteStep>();
        foreach (var commit in history)
        {
            if (Same(commit.Hash, newHash)) continue;
            steps.Add(Pick(commit));
            if (Same(commit.Hash, target))
                steps.Add(new RewriteStep(newHash, message is null ? RewriteAction.Fixup : RewriteAction.Squash, message));
        }
        return steps;
    }

    /// <summary>The default Squash Commits message: selected commit messages, oldest first, separated by blank lines.</summary>
    public static string CombinedMessage(IReadOnlyList<HistoryCommit> history, IReadOnlyCollection<string> hashes) =>
        string.Join("\n\n", history.Where(c => Contains(hashes, c.Hash)).Select(c => c.Message.Trim()));

    private static RewriteStep Pick(HistoryCommit commit) => new(commit.Hash, RewriteAction.Pick);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool Contains(IReadOnlyCollection<string> hashes, string hash) => hashes.Any(h => Same(h, hash));

    /// <summary>All selected commits must belong to the current branch's history.</summary>
    private static void RequireAll(IReadOnlyList<HistoryCommit> history, IReadOnlyCollection<string> hashes)
    {
        if (hashes.Any(h => !history.Any(c => Same(c.Hash, h)))) throw new ArgumentException(L.T("history.notInCurrentBranch"));
    }
}
