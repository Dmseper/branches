using Branches.App.Services;
using Avalonia.Interactivity;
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
        if (!_viewModel.IsFilesShown) _viewModel.ToggleLeftPanel(LeftPanelMode.Files);
        await _viewModel.OpenProjectFileAsync(new(entry));
    }

    private void WireProjectFiles()
    {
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
        Closed += (_, _) => _viewModel.CloseProjectFiles();
    }
}
