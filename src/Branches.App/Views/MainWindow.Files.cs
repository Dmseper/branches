using Avalonia.Interactivity;
using Branches.App.ViewModels;

namespace Branches.App.Views;

public partial class MainWindow
{
    private void FilesTool_Click(object? sender, RoutedEventArgs e) => _viewModel.ToggleLeftPanel(LeftPanelMode.Files);

    private void WireProjectFiles()
    {
        ProjectFilesView.OpenRequested += async node => await GuardAsync(() => _viewModel.OpenProjectFileAsync(node));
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
