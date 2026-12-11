using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.App.ViewModels;

/// <summary>
/// IDEA-style history rewriting from the log: Undo Commit, Edit Commit Message, Fixup, Squash Into, Drop Commits,
/// Squash Commits, interactive rebase, Push All up to Here, and View in Browser. Actions run in the commit's repository.
/// Stops at conflicts or Edit steps are handled in the operation banner.
/// </summary>
public partial class MainWindowViewModel
{
    private string? PathFor(string? repositoryPath) => MemberOf(repositoryPath)?.Path ?? PrimaryPath;

    /// <summary>Commit state for menu items; null means it could not be determined (rewrite items remain unavailable).</summary>
    public async Task<HistoryContext?> LoadHistoryContextAsync(string hash, string? repositoryPath = null)
    {
        if (PathFor(repositoryPath) is not { } path) return null;
        try { return await _git.GetHistoryContextAsync(path, hash); }
        catch (Exception ex) when (ex is GitOperationException or InvalidOperationException or ArgumentException or IOException)
        {
            return null;
        }
    }

    /// <summary>Commits from the selected commit to HEAD (oldest to newest); shows an error and returns null on failure.</summary>
    public async Task<IReadOnlyList<HistoryCommit>?> LoadHistorySinceAsync(string hash, string? repositoryPath = null)
    {
        if (PathFor(repositoryPath) is not { } path) return null;
        try { return await _git.GetHistorySinceAsync(path, hash); }
        catch (Exception ex)
        {
            HandleException(ex);
            return null;
        }
    }

    /// <summary>Tracked file changes, used by Fixup and Squash Into.</summary>
    public async Task<IReadOnlyList<string>?> LoadTrackedChangesAsync(string? repositoryPath = null)
    {
        if (PathFor(repositoryPath) is not { } path) return null;
        try { return await _git.GetTrackedChangesAsync(path); }
        catch (Exception ex)
        {
            HandleException(ex);
            return null;
        }
    }

    /// <summary>Undo Commit: removes the selected commit if it is still at HEAD and keeps its changes staged.</summary>
    public Task UndoCommitAsync(string hash, string? repositoryPath = null) =>
        RunOnMembersAsync(L.T("history.undoing", Short(hash)), InRepository(repositoryPath, hash), async (member, selected, ct) =>
        {
            await _git.UndoLastCommitAsync(member.Path, selected, ct);
            return null;
        }, _ => L.T("history.commitUndone", Short(hash)));

    /// <summary>Edit Commit Message: amend for the latest commit, or rebase with a replacement message for older commits.</summary>
    public Task EditCommitMessageAsync(string hash, bool isHead, string message, string? repositoryPath = null, string? expectedReference = null)
    {
        if (isHead)
        {
            return RunOnMembersAsync(L.T("history.rewording", Short(hash)), InRepository(repositoryPath, hash), async (member, selected, ct) =>
            {
                await _git.RewordHeadAsync(member.Path, selected, message, ct, expectedReference);
                return null;
            }, _ => L.T("history.messageChanged", Short(hash)));
        }
        return RewriteAsync(hash, history => HistoryPlans.Reword(history, hash, message),
            L.T("history.rewording", Short(hash)), L.T("history.messageChanged", Short(hash)), repositoryPath);
    }

    public Task DropCommitsAsync(IReadOnlyList<string> hashes, string oldest, string? repositoryPath = null) =>
        RewriteAsync(oldest, history => HistoryPlans.Drop(history, hashes),
            L.T("history.dropping", hashes.Count), L.T("history.dropped", hashes.Count), repositoryPath);

    public Task SquashCommitsAsync(IReadOnlyList<string> hashes, string oldest, string message, string? repositoryPath = null) =>
        RewriteAsync(oldest, history => HistoryPlans.Squash(history, hashes, message),
            L.T("history.squashing", hashes.Count), L.T("history.squashed", hashes.Count), repositoryPath);

    /// <summary>Interactive rebase using steps from the dialog (step order is the new commit order).</summary>
    public Task InteractiveRebaseAsync(string oldest, IReadOnlyList<RewriteStep> steps, string? repositoryPath = null) =>
        RewriteAsync(oldest, _ => steps, L.T("history.rebasing", Short(oldest)), L.T("history.rebased"), repositoryPath);

    /// <summary>
    /// Fixup (<paramref name="message"/> = null) and Squash Into: commit tracked file changes and immediately squash them into
    /// <paramref name="target"/>; Squash Into assigns a new message to the combined commit.
    /// </summary>
    public Task FixupAsync(string target, string subject, string? message, string? repositoryPath = null) =>
        RunOnMembersAsync(L.T("history.fixingUp", Short(target)), InRepository(repositoryPath, target), async (member, hash, ct) =>
        {
            var created = await _git.CommitTrackedChangesAsync(member.Path, (message is null ? "fixup! " : "squash! ") + subject, ct);
            var history = await _git.GetHistorySinceAsync(member.Path, hash, ct);
            return (OperationOutcome?)await _git.RewriteHistoryAsync(member.Path, hash, HistoryPlans.Fixup(history, hash, created, message), ct);
        }, _ => L.T("history.fixedUp", Short(target)));

    /// <summary>Push All up to Here: push commits through the selected commit to the current branch's upstream.</summary>
    public Task PushUpToAsync(string hash, string? repositoryPath = null) =>
        RunOnMembersAsync(L.T("history.pushingUpTo", Short(hash)), InRepository(repositoryPath, hash), async (member, revision, ct) =>
        {
            await _git.PushUpToAsync(member.Path, revision, ct);
            return null;
        }, _ => L.T("history.pushedUpTo", Short(hash)));

    /// <summary>Commit URL in the hosting provider's web interface; null if there is no remote or its URL is unrecognized.</summary>
    public async Task<string?> GetCommitWebUrlAsync(string hash, string? repositoryPath = null)
    {
        if (PathFor(repositoryPath) is not { } path) return null;
        try { return CommitWebUrl.Build(await _git.GetBrowseRemoteUrlAsync(path), hash); }
        catch (Exception ex) when (ex is GitOperationException or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    private Task RewriteAsync(string oldest, Func<IReadOnlyList<HistoryCommit>, IReadOnlyList<RewriteStep>> plan, string title, string done, string? repositoryPath) =>
        RunOnMembersAsync(title, InRepository(repositoryPath, oldest), async (member, hash, ct) =>
        {
            var history = await _git.GetHistorySinceAsync(member.Path, hash, ct);
            return (OperationOutcome?)await _git.RewriteHistoryAsync(member.Path, hash, plan(history), ct);
        }, _ => done);
}
