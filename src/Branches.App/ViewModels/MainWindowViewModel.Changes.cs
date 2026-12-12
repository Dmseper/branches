using Branches.App.Localization;
using Branches.App.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Branches.App.ViewModels;

/// <summary>What the left panel displays, like IDEA tool windows on the left bar.</summary>
public enum LeftPanelMode
{
    Branches,
    Commit,
    Stash,
    Files,
    Questions
}

/// <summary>
/// Commit window: local changes, committing selected files and blocks, rollback, adding to git and .gitignore.
/// In projects with multiple repositories, commit in each repository with a selection, using one shared message.
/// </summary>
public partial class MainWindowViewModel
{
    private CommitPanelViewModel? _commitPanel;

    public CommitPanelViewModel CommitPanel => _commitPanel ??= new CommitPanelViewModel(_git, () => _members);

    private StashPanelViewModel? _stashPanel;

    public StashPanelViewModel StashPanel => _stashPanel ??= new StashPanelViewModel(_git, () => _members);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBranchesMode), nameof(IsCommitMode), nameof(IsStashMode), nameof(IsBranchesShown), nameof(IsCommitShown), nameof(IsStashShown), nameof(IsFilesMode), nameof(IsFilesShown))]
    [NotifyPropertyChangedFor(nameof(IsQuestionsMode), nameof(IsQuestionsShown), nameof(ShowCommitLog), nameof(ShowWelcome))]
    private LeftPanelMode leftPanel = LeftPanelMode.Branches;

    public bool IsBranchesMode => LeftPanel == LeftPanelMode.Branches;
    public bool IsCommitMode => LeftPanel == LeftPanelMode.Commit;
    public bool IsStashMode => LeftPanel == LeftPanelMode.Stash;
    public bool IsQuestionsMode => LeftPanel == LeftPanelMode.Questions;
    public bool ShowCommitLog => !IsFilesMode && !IsQuestionsMode;

    /// <summary>Left bar button highlight: the panel is open and displaying this mode.</summary>
    public bool IsBranchesShown => BranchesPanelVisible && IsBranchesMode;
    public bool IsCommitShown => BranchesPanelVisible && IsCommitMode;
    public bool IsStashShown => BranchesPanelVisible && IsStashMode;
    public bool IsQuestionsShown => BranchesPanelVisible && IsQuestionsMode;

    /// <summary>
    /// Left bar button: opens the panel in the requested mode; clicking the already open mode hides it (as in IDEA).
    /// </summary>
    public void ToggleLeftPanel(LeftPanelMode mode)
    {
        if (BranchesPanelVisible && LeftPanel == mode)
        {
            BranchesPanelVisible = false;
        }
        else
        {
            LeftPanel = mode;
            BranchesPanelVisible = true;
        }
        NotifyLeftPanelButtons();
        if (BranchesPanelVisible) _ = RefreshLeftPanelAsync();
    }

    /// <summary>Ctrl/⌘+K: open the Commit window (keep it visible if already open).</summary>
    public void ShowCommitPanel()
    {
        LeftPanel = LeftPanelMode.Commit;
        BranchesPanelVisible = true;
        NotifyLeftPanelButtons();
        _ = RefreshLeftPanelAsync();
    }

    private void NotifyLeftPanelButtons()
    {
        OnPropertyChanged(nameof(IsBranchesShown));
        OnPropertyChanged(nameof(IsCommitShown));
        OnPropertyChanged(nameof(IsStashShown));
        OnPropertyChanged(nameof(IsFilesShown));
        OnPropertyChanged(nameof(IsQuestionsShown));
    }

    /// <summary>Refreshes the open Commit or Stash panel (after operations, on a timer, or on opening).</summary>
    public Task RefreshLeftPanelAsync()
    {
        if (!BranchesPanelVisible) return Task.CompletedTask;
        return LeftPanel switch
        {
            LeftPanelMode.Commit => CommitPanel.RefreshAsync(),
            LeftPanelMode.Stash => StashPanel.RefreshAsync(),
            LeftPanelMode.Files => ProjectFiles.RefreshAsync(),
            _ => Task.CompletedTask
        };
    }

    /// <summary>Commits the selection; returns true if every repository committed successfully (for Commit and Push).</summary>
    public async Task<bool> CommitChangesAsync(Func<ChangeNodeViewModel, bool>? include = null)
    {
        var panel = CommitPanel;
        var message = panel.Message.Trim();
        if (message.Length == 0) return false;
        IReadOnlyList<(string RepositoryPath, CommitSelection Selection)> selections;
        try { selections = await panel.BuildSelectionAsync(include: include); }
        catch (Exception ex)
        {
            HandleException(ex);
            return false;
        }

        // Amend with no selected files changes only the message, in the primary repository.
        if (selections.Count == 0 && panel.Amend && PrimaryPath is { } primary) selections = [(primary, new CommitSelection([], []))];
        var targets = selections.Select(s => (Member: MemberOf(s.RepositoryPath), s.Selection)).Where(t => t.Member is not null)
            .Select(t => (t.Member!, t.Selection)).ToList();
        if (targets.Count == 0) return false;

        var amend = panel.Amend;
        var success = false;
        await RunOnMembersAsync(L.T("changes.committing"), targets, async (member, selection, ct) =>
        {
            await _git.CommitAsync(member.Path, selection, message, amend, ct);
            return null;
        }, results =>
        {
            success = results.All(r => r.Success);
            if (success) panel.Committed();
            return L.T("changes.committed", message.Split('\n')[0]);
        });
        await panel.RefreshAsync();
        return success;
    }

    /// <summary>Reverts selected files: restore tracked files to HEAD and delete new files.</summary>
    public Task RollbackChangesAsync(IReadOnlyList<ChangeNodeViewModel> files) =>
        RunOnFilesAsync(files, L.T("changes.rollingBack"), (member, changes, ct) => _git.RollbackAsync(member.Path, changes, ct), L.T("changes.rolledBack", files.Count));

    public Task DeleteUntrackedFilesAsync(IReadOnlyList<ChangeNodeViewModel> files)
    {
        var untracked = files.Where(f => f.IsUntracked).Distinct().ToList();
        return RunOnFilesAsync(untracked, L.T("changes.deletingUntracked"),
            (member, changes, ct) => _git.DeleteUntrackedFilesAsync(member.Path, changes.Select(c => c.Path).ToList(), ct),
            L.T("changes.deletedUntracked", untracked.Count));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPushFromCommit))]
    private bool hasUnpushedCommits;

    public bool CanPushFromCommit => !IsBusy && !HasOperation && HasUnpushedCommits;

    private int _pushAvailabilityGeneration;

    private async Task RefreshCommitPushAvailabilityAsync()
    {
        var generation = ++_pushAvailabilityGeneration;
        var branches = HasCommits ? CurrentBranches() : [];
        var pending = branches.Any(b => b.Upstream is not null && !b.IsGone && b.Ahead > 0);
        if (!pending)
        {
            foreach (var branch in branches.Where(b => b.Upstream is null || b.IsGone))
            {
                if (generation != _pushAvailabilityGeneration) return;
                if (MemberOf(branch.Repository) is not { } member) continue;
                try
                {
                    // Without tracking, only commits absent from all remote refs need publishing.
                    var preview = await _git.GetPushPreviewAsync(member.Path, branch with { Upstream = null });
                    if (preview.Commits.Count == 0) continue;
                    pending = true;
                    break;
                }
                catch (Exception ex) when (ex is GitOperationException or IOException or InvalidOperationException)
                {
                    _logger?.Invoke(ex);
                }
            }
        }
        if (generation == _pushAvailabilityGeneration) HasUnpushedCommits = pending;
    }

    public Task AddToVcsAsync(IReadOnlyList<ChangeNodeViewModel> files) =>
        RunOnFilesAsync(files, L.T("changes.adding"), (member, changes, ct) => _git.AddToVcsAsync(member.Path, changes.Select(c => c.Path).ToList(), ct),
            L.T("changes.added", files.Count));

    public Task IgnoreFilesAsync(IReadOnlyList<ChangeNodeViewModel> files) =>
        RunOnFilesAsync(files, L.T("changes.ignoring"), (member, changes, ct) => _git.IgnoreAsync(member.Path, changes.Select(c => c.Path).ToList(), ct),
            L.T("changes.ignored", files.Count));

    private List<(ProjectMember Member, IReadOnlyList<WorkingChange> Changes)> GroupFileChanges(
        IReadOnlyList<ChangeNodeViewModel> files) =>
        files.Where(f => f.Change is not null).GroupBy(f => f.RepositoryPath)
            .Select(g => (Member: MemberOf(g.Key), Changes: (IReadOnlyList<WorkingChange>)g.Select(f => f.Change!).ToList()))
            .Where(t => t.Member is not null).Select(t => (t.Member!, t.Changes)).ToList();

    private async Task RunOnFilesAsync(IReadOnlyList<ChangeNodeViewModel> files, string status,
        Func<ProjectMember, IReadOnlyList<WorkingChange>, CancellationToken, Task> action, string done)
    {
        var targets = GroupFileChanges(files);
        await RunOnMembersAsync(status, targets, async (member, changes, ct) =>
        {
            await action(member, changes, ct);
            return null;
        }, _ => done);
        await CommitPanel.RefreshAsync();
    }

    /// <summary>
    /// Diff of a working-copy file against HEAD. Tracked files have block checkboxes for partial commits:
    /// the selection is reflected immediately in the Commit window.
    /// </summary>
    public DiffViewModel? CreateWorkingDiff(ChangeNodeViewModel file, Func<string, string, int, Task<bool>>? goToProjectFile = null)
    {
        if (file.Change is not { } change || MemberOf(file.RepositoryPath) is not { } member) return null;
        var head = member.State?.HeadCommit ?? DiffRequest.EmptyTree;
        var request = change.IsUntracked
            ? new DiffRequest(head, change.AsChangedFile(), Untracked: true)
            : new DiffRequest(head, change.AsChangedFile(), WorkingTree: true);
        var selectable = !change.IsUntracked && !change.IsConflicted && change.Kind is ChangeKind.Modified;
        return new DiffViewModel(_git, member.Path, request, L.T("changes.workingCopy", member.Name), (f, line) => OpenFileInIde(member.Path, f.Path, line))
        {
            AllowWorkingFileEdit = true,
            WorkingFileSaved = () => RefreshAfterWorkingFileSaveAsync(change.Path),
            GoToProjectFile = goToProjectFile is null ? null : line => goToProjectFile(member.Path, change.Path, line),
            Selection = selectable
                ? new HunkSelection(CommitPanel.PartialOf(file) ?? (file.IsChecked == false ? [] : null),
                    s => CommitPanel.SetPartial(file, s.Selected, s.Count, s.Fingerprint), CommitPanel.PartialFingerprintOf(file))
                : null
        };
    }
}
