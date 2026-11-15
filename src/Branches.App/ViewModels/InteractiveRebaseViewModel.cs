using System.Collections.ObjectModel;
using Branches.App.Localization;
using Branches.App.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Branches.App.ViewModels;

/// <summary>An interactive rebase action with a dropdown label.</summary>
public sealed record RebaseActionChoice(RewriteAction Action, string Title)
{
    public override string ToString() => Title;
}

/// <summary>An interactive rebase row: commit, action, and (for reword and squash) a new message.</summary>
public sealed partial class RebaseRowViewModel(HistoryCommit commit, IReadOnlyList<RebaseActionChoice> choices) : ObservableObject
{
    public HistoryCommit Commit { get; } = commit;
    public IReadOnlyList<RebaseActionChoice> Choices { get; } = choices;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Action), nameof(IsMessageEditable), nameof(IsDropped))]
    private RebaseActionChoice selectedChoice = choices[0];

    [ObservableProperty]
    private string message = commit.Message;

    public RewriteAction Action => SelectedChoice.Action;
    public bool IsMessageEditable => Action is RewriteAction.Reword or RewriteAction.Squash;
    public bool IsDropped => Action == RewriteAction.Drop;

    public void SetAction(RewriteAction action) => SelectedChoice = Choices.First(c => c.Action == action);
}

/// <summary>
/// Interactively Rebase from Here window: commits from the selected one to HEAD (oldest first, as in git rebase -i),
/// each with an action, reordered using buttons. Returns steps for <see cref="Services.GitService.RewriteHistoryAsync"/>.
/// </summary>
public sealed partial class InteractiveRebaseViewModel : ObservableObject
{
    public static IReadOnlyList<RebaseActionChoice> ActionChoices { get; } =
    [
        new(RewriteAction.Pick, "pick"),
        new(RewriteAction.Reword, "reword"),
        new(RewriteAction.Edit, "edit"),
        new(RewriteAction.Squash, "squash"),
        new(RewriteAction.Fixup, "fixup"),
        new(RewriteAction.Drop, "drop")
    ];

    public InteractiveRebaseViewModel(IReadOnlyList<HistoryCommit> history)
    {
        _original = history;
        foreach (var commit in history)
        {
            var row = new RebaseRowViewModel(commit, ActionChoices);
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(RebaseRowViewModel.SelectedChoice))
                {
                    if (row.Action == RewriteAction.Squash && row.Message == row.Commit.Message) row.Message = SquashedMessage(row);
                    OnPropertyChanged(nameof(Error));
                }
            };
            Rows.Add(row);
        }
        SelectedRow = Rows.FirstOrDefault();
    }

    public ObservableCollection<RebaseRowViewModel> Rows { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MoveUpCommand), nameof(MoveDownCommand))]
    private RebaseRowViewModel? selectedRow;

    /// <summary>The oldest commit in the history (where rebase starts), even if it was moved down the list.</summary>
    public string OldestHash => _original.Count > 0 ? _original[0].Hash : "";

    /// <summary>Why execution is unavailable; null means everything is valid.</summary>
    public string? Error
    {
        get
        {
            var kept = Rows.Where(r => !r.IsDropped).ToList();
            if (kept.Count == 0) return L.T("history.cannotDropEverything");
            if (kept[0].Action is RewriteAction.Squash or RewriteAction.Fixup) return L.T("git.firstCommitCannotBeSquashed");
            if (Rows.Any(r => r.IsMessageEditable && string.IsNullOrWhiteSpace(r.Message))) return L.T("history.emptyMessage");
            return null;
        }
    }

    /// <summary>Whether any commit action or the commit order has changed. No rebase is needed without changes.</summary>
    public bool HasChanges =>
        Rows.Select((r, i) => r.Action != RewriteAction.Pick || !ReferenceEquals(r.Commit, _original[i]) || (r.IsMessageEditable && r.Message != r.Commit.Message))
            .Any(changed => changed);

    private readonly IReadOnlyList<HistoryCommit> _original;

    public IReadOnlyList<RewriteStep> Steps() =>
        Rows.Select(r => new RewriteStep(r.Commit.Hash, r.Action, r.IsMessageEditable ? r.Message : null)).ToList();

    private bool CanMoveUp() => SelectedRow is { } row && Rows.IndexOf(row) > 0;
    private bool CanMoveDown() => SelectedRow is { } row && Rows.IndexOf(row) < Rows.Count - 1;

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => Move(-1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => Move(1);

    private void Move(int delta)
    {
        if (SelectedRow is not { } row) return;
        var index = Rows.IndexOf(row);
        var target = index + delta;
        if (target < 0 || target >= Rows.Count) return;
        Rows.Move(index, target);
        SelectedRow = row;
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(Error));
    }

    /// <summary>Default squash message: messages from the group (the retained commit and those already squashed into it) plus this commit.</summary>
    private string SquashedMessage(RebaseRowViewModel row)
    {
        var index = Rows.IndexOf(row);
        var parts = new List<string> { row.Commit.Message.Trim() };
        for (var i = index - 1; i >= 0; i--)
        {
            var previous = Rows[i];
            if (previous.IsDropped) continue;
            parts.Insert(0, (previous.IsMessageEditable ? previous.Message : previous.Commit.Message).Trim());
            if (previous.Action is not (RewriteAction.Squash or RewriteAction.Fixup)) break;
        }
        return string.Join("\n\n", parts);
    }
}
