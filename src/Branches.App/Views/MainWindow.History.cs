using Avalonia.Interactivity;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.App.Views;

/// <summary>Log actions that rewrite the current branch's history (as in IDEA), plus View in Browser.</summary>
public partial class MainWindow
{
    private int _historyMenuVersion;

    /// <summary>
    /// Rewrite actions depend on whether the commit is on the current branch, has later merges, or has been pushed.
    /// Git supplies this information, so actions start disabled and become enabled when the response arrives (with the menu already open).
    /// </summary>
    private async void UpdateHistoryItems(IReadOnlyList<CommitInfo> commits, bool ready)
    {
        var items = new[] { LogUndoItem, LogEditMessageItem, LogFixupItem, LogSquashIntoItem, LogDropItem, LogSquashItem, LogInteractiveRebaseItem, LogPushUpToItem, LogBrowseItem };
        foreach (var item in items) item.IsEnabled = false;
        LogDropItem.Header = L.T("history.dropCommits") + (commits.Count > 1 ? $" ({commits.Count})" : "");
        LogSquashItem.Header = L.T("history.squashCommits") + (commits.Count > 1 ? $" ({commits.Count})" : "");
        if (commits.Count == 0 || CommitsRepository is not { } repository) return;

        var version = ++_historyMenuVersion;
        var single = commits.Count == 1;
        var oldest = commits[^1];
        var context = await _viewModel.LoadHistoryContextAsync(oldest.Hash, repository);
        var url = single ? await _viewModel.GetCommitWebUrlAsync(commits[0].Hash, repository) : null;
        if (version != _historyMenuVersion) return;

        LogBrowseItem.IsEnabled = url is not null;
        if (context is null) return;
        var rewrite = ready && context.CanRewrite && commits.All(c => c.Parents.Count <= 1);
        LogUndoItem.IsEnabled = single && ready && context.OnBranch && context.IsHead && !context.IsPushed && oldest.Parents.Count <= 1;
        LogEditMessageItem.IsEnabled = single && rewrite;
        LogFixupItem.IsEnabled = single && rewrite;
        LogSquashIntoItem.IsEnabled = single && rewrite;
        LogDropItem.IsEnabled = rewrite;
        LogSquashItem.IsEnabled = commits.Count > 1 && rewrite;
        LogInteractiveRebaseItem.IsEnabled = single && rewrite;
        LogPushUpToItem.IsEnabled = single && !_viewModel.IsBusy && context.InCurrentBranch && context.Upstream is not null && !context.IsInUpstream;
    }

    /// <summary>Warning when commits being rewritten are already on the server.</summary>
    private static string PushedWarning(HistoryContext context) => context.IsPushed ? L.T("history.alreadyPushedWarning") : "";

    /// <summary>Context for an action invoked outside the menu (F2): checks that history can be rewritten.</summary>
    private async Task<HistoryContext?> RequireRewritableAsync(CommitInfo commit, string repository)
    {
        var context = await _viewModel.LoadHistoryContextAsync(commit.Hash, repository);
        if (context is { CanRewrite: true } && commit.Parents.Count <= 1) return context;
        _viewModel.ShowError(L.T("history.cannotRewriteTitle"), L.T("history.cannotRewrite"));
        return null;
    }

    private async void LogUndo_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        if (_viewModel.SelectedCommits is [var commit] && CommitsRepository is { } repository)
            await _viewModel.UndoCommitAsync(commit.Hash, repository);
    });

    private async void LogEditMessage_Click(object? sender, RoutedEventArgs e) => await GuardAsync(EditCommitMessageAsync);

    private async Task EditCommitMessageAsync()
    {
        if (_viewModel.SelectedCommits is not [var commit] || CommitsRepository is not { } repository) return;
        if (await RequireRewritableAsync(commit, repository) is not { } context) return;
        if (await _viewModel.LoadHistorySinceAsync(commit.Hash, repository) is not [var target, ..]) return;
        var message = await new CommitMessageDialog(L.T("history.editMessageTitle"), L.T("history.editMessagePrompt", target.ShortHash, KeyBindingMap.Pretty(KeyCommand.Primary("Ctrl+Enter"))), target.Message,
            PushedWarning(context)).ShowDialog<string?>(this);
        if (message is null || message == target.Message.Trim()) return;
        await _viewModel.EditCommitMessageAsync(commit.Hash, context.IsHead, message, repository);
    }

    private async void LogFixup_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => FixupAsync(squash: false));

    private async void LogSquashInto_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => FixupAsync(squash: true));

    /// <summary>Fixup and Squash Into: fold tracked file changes into the selected commit.</summary>
    private async Task FixupAsync(bool squash)
    {
        if (_viewModel.SelectedCommits is not [var commit] || CommitsRepository is not { } repository) return;
        if (await RequireRewritableAsync(commit, repository) is not { } context) return;
        if (await _viewModel.LoadTrackedChangesAsync(repository) is not { } files) return;
        if (files.Count == 0)
        {
            _viewModel.ShowError(squash ? L.T("history.squashInto") : L.T("history.fixup"), L.T("history.noLocalChanges"));
            return;
        }
        var list = string.Join("\n", files.Take(20).Select(f => "  " + f)) + (files.Count > 20 ? "\n  " + L.T("common.andMoreItems", files.Count - 20) : "");
        string? message = null;
        if (squash)
        {
            if (await _viewModel.LoadHistorySinceAsync(commit.Hash, repository) is not [var target, ..]) return;
            message = await new CommitMessageDialog(L.T("history.squashIntoTitle"), L.T("history.squashIntoPrompt", target.ShortHash, list), target.Message,
                PushedWarning(context)).ShowDialog<string?>(this);
            if (message is null) return;
        }
        else
        {
            var text = L.T("history.fixupConfirm", commit.ShortHash, list) + (context.IsPushed ? "\n\n" + PushedWarning(context) : "");
            if (!await new ConfirmDialog(L.T("history.fixupTitle"), text, L.T("history.fixupButton")).ShowDialog<bool>(this)) return;
        }
        await _viewModel.FixupAsync(commit.Hash, commit.Subject, message, repository);
    }

    private async void LogDrop_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        var commits = _viewModel.SelectedCommits;
        if (commits.Count == 0 || CommitsRepository is not { } repository) return;
        if (await RequireRewritableAsync(commits[^1], repository) is not { } context) return;
        var list = string.Join("\n", commits.Take(15).Select(c => $"  {c.ShortHash}  {c.Subject}")) +
                   (commits.Count > 15 ? "\n  " + L.T("common.andMoreItems", commits.Count - 15) : "");
        var text = L.T("history.dropConfirm", list) + (context.IsPushed ? "\n\n" + PushedWarning(context) : "");
        if (!await new ConfirmDialog(L.T("history.dropTitle"), text, L.T("history.dropButton"), danger: true).ShowDialog<bool>(this)) return;
        await _viewModel.DropCommitsAsync(commits.Select(c => c.Hash).ToList(), commits[^1].Hash, repository);
    });

    private async void LogSquash_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        var commits = _viewModel.SelectedCommits;
        if (commits.Count < 2 || CommitsRepository is not { } repository) return;
        if (await RequireRewritableAsync(commits[^1], repository) is not { } context) return;
        if (await _viewModel.LoadHistorySinceAsync(commits[^1].Hash, repository) is not { } history) return;
        var hashes = commits.Select(c => c.Hash).ToList();
        var message = await new CommitMessageDialog(L.T("history.squashTitle"), L.T("history.squashPrompt", commits.Count),
            HistoryPlans.CombinedMessage(history, hashes), PushedWarning(context)).ShowDialog<string?>(this);
        if (message is null) return;
        await _viewModel.SquashCommitsAsync(hashes, commits[^1].Hash, message, repository);
    });

    private async void LogInteractiveRebase_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        if (_viewModel.SelectedCommits is not [var commit] || CommitsRepository is not { } repository) return;
        if (await RequireRewritableAsync(commit, repository) is not { } context) return;
        if (await _viewModel.LoadHistorySinceAsync(commit.Hash, repository) is not { Count: > 0 } history) return;
        var viewModel = new InteractiveRebaseViewModel(history);
        var steps = await new InteractiveRebaseDialog(viewModel, L.T("history.interactiveRebasePrompt", history.Count, commit.ShortHash), PushedWarning(context))
            .ShowDialog<IReadOnlyList<RewriteStep>?>(this);
        if (steps is null) return;
        await _viewModel.InteractiveRebaseAsync(viewModel.OldestHash, steps, repository);
    });

    private async void LogPushUpTo_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        if (_viewModel.SelectedCommits is not [var commit] || CommitsRepository is not { } repository) return;
        var context = await _viewModel.LoadHistoryContextAsync(commit.Hash, repository);
        if (context?.Upstream is not { } upstream) return;
        if (!await new ConfirmDialog(L.T("history.pushUpToTitle"), L.T("history.pushUpToConfirm", upstream, commit.ShortHash, commit.Subject), "Push")
                .ShowDialog<bool>(this)) return;
        await _viewModel.PushUpToAsync(commit.Hash, repository);
    });

    private async void LogBrowse_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        if (_viewModel.SelectedCommits is not [var commit] || CommitsRepository is not { } repository) return;
        if (await _viewModel.GetCommitWebUrlAsync(commit.Hash, repository) is { } url) ShellLauncher.OpenUrl(url);
    });
}
