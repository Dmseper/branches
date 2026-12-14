using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Branches.App.Localization;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.App.Views;

public partial class MainWindow
{
    private void FilesTool_Click(object? sender, RoutedEventArgs e) => _viewModel.ToggleLeftPanel(LeftPanelMode.Files);

    private async Task<bool> GoToProjectFileAsync(string repository, string path, int line)
    {
        if (!await _viewModel.GoToProjectFileAsync(repository, path, line)) return false;
        ProjectFilesView.ScrollToSelectedFile();
        InlineFilePreview.ScrollToSelectedLine();
        return true;
    }

    private async Task OpenProjectSearchAsync()
    {
        var root = _viewModel.SelectedRepository?.Path;
        if (root is null) return;
        var dialog = new ProjectSearchDialog(root, _viewModel.ProjectFiles.ShowIgnored);
        var entry = await dialog.ShowDialog<ProjectFileEntry?>(this);
        if (entry is null || _viewModel.SelectedRepository?.Path != root) return;
        if (entry.IsDirectory)
        {
            ShellLauncher.OpenFolder(ProjectFilesService.FullPath(root, entry.RelativePath));
            return;
        }
        if (await _viewModel.OpenProjectFileAsync(new(entry)) && !_viewModel.IsFilesShown)
            _viewModel.ToggleLeftPanel(LeftPanelMode.Files);
    }

    private async Task<bool> ConfirmWorkingFileNavigationAsync(FileViewViewModel file)
    {
        var owner = OwnedWindows.FirstOrDefault(window => window is SettingsWindow && window.IsVisible) ?? this;
        var message = L.T("fileView.unsavedEditsMessage");
        if (file.ActionError is { } saveError) message = $"{saveError}\n\n{message}";
        var choice = await new ChoiceDialog(L.T("fileView.unsavedEditsTitle"), message,
            [L.T("diff.saveWorkingFile"), L.T("diff.discardWorkingEditsButton")], details: file.Title, wrapDetails: true).ChooseAsync(owner);
        if (choice == 0)
        {
            if (await file.SaveWorkingEditAsync()) return true;
            if (!_viewModel.IsFilesShown) _viewModel.ToggleLeftPanel(LeftPanelMode.Files);
            if (!ReferenceEquals(owner, this) && file.ActionError is { } error)
                await new ChoiceDialog(L.T("fileView.unsavedEditsTitle"), error, [], cancelText: L.T("common.close")).ChooseAsync(owner);
            return false;
        }
        if (choice != 1) return false;
        file.EndWorkingEdit();
        return true;
    }

    internal Task<bool> TryLeaveWorkingFileAsync() =>
        TryFinishWorkingEditorsAsync(includeInline: true, OwnedWorkingEditors(this).Where(HasPendingWorkingEdit).ToArray());

    private async Task<bool> TryFinishWorkingEditorsAsync(bool includeInline, IReadOnlyList<Window> windows)
    {
        if (!IsVisible && ((includeInline && _viewModel.WorkingFile is { HasUnsavedEdits: true }) || windows.Count != 0)) ShowFromTray();
        if (includeInline && !await _viewModel.TryLeaveWorkingFileAsync()) return false;
        foreach (var window in windows)
        {
            var finished = window switch
            {
                FileViewWindow file => await file.TryFinishWorkingEditAsync(),
                DiffWindow diff => await diff.TryFinishWorkingEditAsync(),
                _ => true
            };
            if (!finished) return false;
        }
        return true;
    }

    private static IEnumerable<Window> OwnedWorkingEditors(Window owner)
    {
        foreach (var window in owner.OwnedWindows)
        {
            if (window is FileViewWindow or DiffWindow) yield return window;
            foreach (var child in OwnedWorkingEditors(window)) yield return child;
        }
    }

    private static bool HasPendingWorkingEdit(Window window) => window switch
    {
        FileViewWindow file => file.HasPendingWorkingEdit,
        DiffWindow diff => diff.HasPendingWorkingEdit,
        _ => false
    };

    private bool _questionExitPending;
    private bool _discardQuestionsOnClose;

    internal Task<bool> ConfirmQuestionExitAsync(Window owner) =>
        _filePreviews.Questions.Flush() is { } failed ? ConfirmDiscardAsync(owner, failed) : Task.FromResult(true);

    private Task<bool> ConfirmDiscardAsync(Window owner, QuestionListViewModel failed)
    {
        if (!IsVisible) ShowFromTray();
        _filePreviews.Questions.Current = failed;
        if (!MainQuestions.IsVisible) MainQuestions.Toggle();
        return new ConfirmDialog(L.T("fileView.unsavedEditsTitle"), L.T("questions.exitFailed", failed.Name),
            L.T("diff.discardWorkingEditsButton"), danger: true).ShowDialog<bool>(owner);
    }

    private void OnClosingWithQuestions(object? sender, WindowClosingEventArgs e)
    {
        if (e.Cancel || _discardQuestionsOnClose) return;
        if (_questionExitPending)
        {
            e.Cancel = true;
            return;
        }
        if (_filePreviews.Questions.Flush() is not { } failed) return;
        e.Cancel = true;
        _questionExitPending = true;
        Dispatcher.UIThread.Post(async () => await GuardAsync(async () =>
        {
            try
            {
                if (!await ConfirmDiscardAsync(this, failed)) return;
                _discardQuestionsOnClose = true;
                ResumeClose(e.CloseReason);
            }
            finally
            {
                _discardQuestionsOnClose = false;
                _questionExitPending = false;
            }
        }));
    }

    private void OnClosingWithWorkingFile(object? sender, WindowClosingEventArgs e)
    {
        if (e.Cancel || (_viewModel.WorkingFile is not ({ HasUnsavedEdits: true } or { IsSaving: true })
            && !OwnedWorkingEditors(this).Any(HasPendingWorkingEdit))) return;
        e.Cancel = true;
        Dispatcher.UIThread.Post(async () => await GuardAsync(async () =>
        {
            if (!await TryLeaveWorkingFileAsync()) return;
            ResumeClose(e.CloseReason);
        }));
    }

    private void ResumeClose(WindowCloseReason reason)
    {
        if (reason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown
            && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.TryShutdown();
        else
            Close();
    }

    private async Task<bool> ApplyFileOperationAsync(ProjectFileOperation operation)
    {
        bool Affected(object? model) => model switch
        {
            FileViewViewModel { WorkingPath: { } path } file => operation.RelativeToSource(file.RepositoryPath, path) is not null,
            DiffViewModel diff when diff.Request.WorkingTree || diff.Request.Untracked =>
                operation.RelativeToSource(diff.RepositoryPath, diff.Request.File.Path) is not null,
            _ => false
        };

        var inline = Affected(_viewModel.WorkingFile);
        var windows = OwnedWorkingEditors(this).Where(w => Affected(w.DataContext)).ToArray();
        if (!await TryFinishWorkingEditorsAsync(inline, windows.Where(HasPendingWorkingEdit).ToArray()) ||
            _viewModel.SelectedRepository?.Path != operation.Root) return false;
        // Keep edits made during a slow folder operation from being saved to a stale path.
        if (inline) InlineFilePreview.IsEnabled = false;
        foreach (var window in windows) window.IsEnabled = false;
        try
        {
            await operation.ExecuteAsync();
            if (operation.Action is ProjectFileAction.Move or ProjectFileAction.Trash)
                foreach (var window in windows.Where(w => w.IsVisible && Affected(w.DataContext))) window.Close();
            await _viewModel.RefreshAfterFileOperationAsync(operation);
            return true;
        }
        finally
        {
            if (inline) InlineFilePreview.IsEnabled = true;
            foreach (var window in windows) window.IsEnabled = true;
        }
    }

    private void WireProjectFiles()
    {
        InlineFilePreview.UseQuestionPanel(MainQuestions);
        ProjectFilesView.ApplyOperationAsync = ApplyFileOperationAsync;
        _viewModel.ConfirmWorkingFileNavigationAsync = ConfirmWorkingFileNavigationAsync;
        _viewModel.FinishDetachedWorkingEditsAsync = () =>
            TryFinishWorkingEditorsAsync(includeInline: false, OwnedWorkingEditors(this).Where(HasPendingWorkingEdit).ToArray());
        ProjectFilesView.OpenRequested += async node => await GuardAsync(() => _viewModel.OpenProjectFileAsync(node));
        ProjectFilesView.AnnotateRequested += async node => await GuardAsync(() => _viewModel.AnnotateProjectFileAsync(node));
        ProjectFilesView.OpenInNewWindowRequested += node => Guard(() =>
        {
            if (_viewModel.CreateProjectFilePreview(node) is { } file) _filePreviews.OpenFile(file, forceNewWindow: true);
        });
        InlineFilePreview.OpenInNewWindowRequested += () => Guard(() =>
        {
            if (_viewModel.CreateDetachedWorkingFile() is { } file) _filePreviews.OpenFile(file, forceNewWindow: true);
        });
        Closing += OnClosingWithWorkingFile;
        Closed += (_, _) =>
        {
            _viewModel.ConfirmWorkingFileNavigationAsync = null;
            _viewModel.FinishDetachedWorkingEditsAsync = null;
            _viewModel.CloseProjectFiles();
        };
    }
}
