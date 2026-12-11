using Avalonia.Interactivity;
using Avalonia.Threading;
using Branches.App.Localization;
using Branches.App.ViewModels;

namespace Branches.App.Views;

/// <summary>Commit window in the left panel and switching tool windows from the left bar.</summary>
public partial class MainWindow : ICommitPanelHost
{
    private DispatcherTimer? _changesTimer;
    private bool _changesRefreshing;

    /// <summary>
    /// While a local-state panel is open and the application is active, reread changes every few seconds:
    /// the .git watcher does not see file edits in an editor.
    /// </summary>
    private void StartChangesTimer()
    {
        _changesTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _changesTimer.Tick += async (_, _) =>
        {
            // The previous check is still running (large repository or WSL); do not start another git status on top of it.
            if (_changesRefreshing || !IsActive || _viewModel.IsBusy || !_viewModel.BranchesPanelVisible
                || !(_viewModel.IsCommitMode || _viewModel.IsStashMode || _viewModel.IsFilesMode)) return;
            _changesRefreshing = true;
            try
            {
                await GuardAsync(_viewModel.IsFilesMode
                    ? _viewModel.ProjectFiles.RefreshGitStatusAsync
                    : _viewModel.RefreshLeftPanelAsync);
            }
            finally { _changesRefreshing = false; }
        };
        _changesTimer.Start();
    }

    private void BranchesTool_Click(object? sender, RoutedEventArgs e) => _viewModel.ToggleLeftPanel(LeftPanelMode.Branches);

    private void CommitTool_Click(object? sender, RoutedEventArgs e) => _viewModel.ToggleLeftPanel(LeftPanelMode.Commit);

    private void StashTool_Click(object? sender, RoutedEventArgs e) => _viewModel.ToggleLeftPanel(LeftPanelMode.Stash);

    public void OpenWorkingDiff(ChangeNodeViewModel file) => Guard(() =>
    {
        if (_viewModel.CreateWorkingDiff(file, GoToProjectFileAsync) is { } diff) _filePreviews.OpenDiff(diff);
    });

    public void OpenInIde(ChangeNodeViewModel file) => Guard(() =>
    {
        if (file.Change is { } change) _viewModel.OpenFileInIde(file.RepositoryPath, change.Path);
    });

    public async Task CommitAsync(bool push) => await GuardAsync(async () =>
    {
        var selected = _viewModel.CommitPanel.AllFiles.Where(file => file.IsChecked != false && file.Change is not null)
            .Select(file => (file.RepositoryPath, file.Change!.Path, file.Change.IsUntracked)).ToHashSet();
        bool WasSelected(ChangeNodeViewModel file) => file.Change is { } change &&
            selected.Contains((file.RepositoryPath, change.Path, change.IsUntracked));
        bool Includes(string repository, string path) =>
            selected.Contains((repository, path, false)) || selected.Contains((repository, path, true));
        bool IncludesPreview(FileViewViewModel? file) => file?.BlameSource is { } source && Includes(source.RepositoryPath, source.Path);

        var inline = _viewModel.WorkingFile;
        var includeInline = (inline is { HasUnsavedEdits: true } or { IsSaving: true }) && IncludesPreview(inline);
        var windows = OwnedWorkingEditors(this).Where(HasPendingWorkingEdit).Where(window => window.DataContext switch
        {
            DiffViewModel diff => Includes(diff.RepositoryPath, diff.Request.File.Path),
            FileViewViewModel preview => IncludesPreview(preview),
            _ => false
        }).ToArray();
        if (includeInline || windows.Length != 0)
        {
            if (!await TryFinishWorkingEditorsAsync(includeInline, windows)) return;
            await _viewModel.CommitPanel.RefreshAsync();
            if (_viewModel.CommitPanel.HasError) return;
        }
        if (await _viewModel.CommitChangesAsync(WasSelected) && push) await PushBranchesAsync(_viewModel.CurrentBranches());
    });

    public void ExcludeFromCommit(IReadOnlyList<ChangeNodeViewModel> files) => Guard(() =>
    {
        var paths = files.Select(file => file.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var file in _viewModel.CommitPanel.AllFiles.Where(file => paths.Contains(file.Key)))
            file.IsChecked = false;
        foreach (var window in WorkingDiffsFor(files))
        {
            if (window.DataContext is DiffViewModel diff) diff.Selection?.ExcludeAll();
        }
    });

    private IEnumerable<DiffWindow> WorkingDiffsFor(IReadOnlyList<ChangeNodeViewModel> files) =>
        OwnedWindows.OfType<DiffWindow>().Where(window => window.DataContext is DiffViewModel diff &&
            (diff.Request.WorkingTree || diff.Request.Untracked) &&
            files.Any(file => file.RepositoryPath == diff.RepositoryPath && file.Change?.Path == diff.Request.File.Path));

    /// <summary>Confirmed rollback: a file list, with new files that will be deleted from disk listed separately.</summary>
    public async Task RollbackAsync(IReadOnlyList<ChangeNodeViewModel> files) => await GuardAsync(async () =>
    {
        var list = string.Join("\n", files.Take(20).Select(f => "  " + f.Change!.Path)) +
                   (files.Count > 20 ? "\n  " + L.T("common.andMoreItems", files.Count - 20) : "");
        var created = files.Count(f => f.IsUntracked || f.Change is { Index: 'A' });
        var text = L.T("changes.rollbackConfirm", list) + (created > 0 ? "\n\n" + L.T("changes.rollbackDeletesNew", created) : "");
        if (!await new ConfirmDialog(L.T("changes.rollbackTitle"), text, L.T("changes.rollback"), danger: true).ShowDialog<bool>(this)) return;
        await _viewModel.RollbackChangesAsync(files);
        if (_viewModel.CommitPanel.HasError) return;
        var remaining = _viewModel.CommitPanel.AllFiles.Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var window in WorkingDiffsFor(files.Where(f => !remaining.Contains(f.Key)).ToList()).ToList())
            window.Close();
    });

    public async Task DeleteUntrackedAsync(IReadOnlyList<ChangeNodeViewModel> files) => await GuardAsync(async () =>
    {
        var untracked = files.Where(f => f.IsUntracked).Distinct().ToList();
        if (untracked.Count == 0) return;
        var list = string.Join("\n", untracked.Take(20).Select(f => "  " +
            (_viewModel.IsMultiRepository ? _viewModel.MemberOf(f.RepositoryPath)?.Name + "/" : "") + f.Change!.Path));
        if (untracked.Count > 20) list += "\n  " + L.T("common.andMoreItems", untracked.Count - 20);
        if (!await new ConfirmDialog(L.T("changes.deleteUntrackedTitle"), L.T("changes.deleteUntrackedConfirm", list),
                L.T("common.deleteButton"), danger: true).ShowDialog<bool>(this)) return;
        await _viewModel.DeleteUntrackedFilesAsync(untracked);
    });

    public Task PushAsync() => GuardAsync(async () =>
    {
        if (_viewModel.CanPushFromCommit) await PushBranchesAsync(_viewModel.CurrentBranches());
    });

    public async Task AddToVcsAsync(IReadOnlyList<ChangeNodeViewModel> files) => await GuardAsync(() => _viewModel.AddToVcsAsync(files));

    public async Task IgnoreAsync(IReadOnlyList<ChangeNodeViewModel> files) => await GuardAsync(() => _viewModel.IgnoreFilesAsync(files));

    public async Task RefreshChangesAsync() => await GuardAsync(() => _viewModel.CommitPanel.RefreshAsync());
}
