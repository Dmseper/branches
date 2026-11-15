using Branches.App.Models;
using Branches.App.Localization;

namespace Branches.App.Services;

public readonly record struct ErrorDescription(string Title, string Details);

/// <summary>Turns common Git failures into clear explanations with the cause and affected files.</summary>
public static class GitErrorFormatter
{
    private static readonly string[] AuthMarkers =
    [
        "Authentication failed", "could not read Username", "could not read Password",
        "Permission denied (publickey", "terminal prompts disabled", "Host key verification failed"
    ];

    private static readonly string[] LocalChangesMarkers =
    [
        "would be overwritten", "You have unstaged changes", "Please commit or stash them", "cannot pull with rebase"
    ];

    /// <summary>Local changes blocked the operation; they can be stashed (Smart Checkout) or discarded.</summary>
    public static bool IsLocalChangesBlock(GitOperationException ex) => !ex.Result.TimedOut && LocalChangesMarkers.Any(m => Has(ex.Result.StandardError, m));

    /// <summary>Git refused to delete a branch containing commits absent from other branches.</summary>
    public static bool IsNotFullyMerged(GitOperationException ex) => !ex.Result.TimedOut && Has(ex.Result.StandardError, "not fully merged");

    /// <summary>Files listed in git's refusal message (tab-indented lines).</summary>
    public static IReadOnlyList<string> LocalChangeFiles(GitOperationException ex) => TabbedLines(ex.Result.StandardError);

    public static ErrorDescription Describe(GitOperationException ex)
    {
        var raw = ex.Result.StandardError.Trim();

        if (ex.Result.TimedOut)
            return new(L.T("gitError.gitDidNotRespond"),
                L.T("gitError.operationTimedOutIf") +
                WithRaw(raw));

        if (IsLocalChangesBlock(ex))
        {
            var files = TabbedLines(raw);
            var list = files.Count > 0 ? L.T("gitError.affectedFiles") + string.Join("\n", files.Select(f => "  • " + f)) + "\n\n" : "";
            return new(L.T("gitError.localChangesBlockOperation"),
                list + L.T("gitError.commitDiscardChangesTry") + WithRaw(raw));
        }

        if (AuthMarkers.Any(m => Has(raw, m)))
            return new(L.T("gitError.failedAuthenticateRemoteRepository"),
                L.T("gitError.checkGitCredentialManager") + WithRaw(raw));

        if (IsNotFullyMerged(ex))
            return new(L.T("common.branchNotMerged"),
                L.T("gitError.branchCommitsNotOther") + WithRaw(raw));

        if (Has(raw, "checked out at") || Has(raw, "used by worktree"))
            return new(L.T("common.branchCheckedOutAnother"), raw);

        if (Has(raw, "no tracking information") || Has(raw, "no upstream"))
            return new(L.T("gitError.branchNoUpstream"),
                L.T("gitError.branchNotLinkedRemote") + WithRaw(raw));

        if (Has(raw, "non-fast-forward") || Has(raw, "fetch first") || Has(raw, "stale info") || Has(raw, "[rejected]"))
            return new(L.T("gitError.pushRejected"),
                L.T("gitError.remoteRepositoryCommitsDo") + WithRaw(raw));

        if (Has(raw, "refusing to merge unrelated histories"))
            return new(L.T("gitError.unrelatedHistories"), L.T("gitError.branchesNoCommonAncestor") + WithRaw(raw));

        return new(ex.Message, string.IsNullOrWhiteSpace(raw) ? L.T("common.noDetailsAvailable") : raw);
    }

    private static bool Has(string text, string marker) => text.Contains(marker, StringComparison.OrdinalIgnoreCase);

    private static string WithRaw(string raw) => raw.Length == 0 ? "" : L.T("common.gitOutputHeader") + raw;

    private static List<string> TabbedLines(string text) =>
        text.Split('\n')
            .Where(l => l.StartsWith('\t'))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();
}
