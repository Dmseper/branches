using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Branches.App.Localization;
using Branches.App.ViewModels;

namespace Branches.App.Views;

public partial class CommitDetailsView : UserControl
{
    private MainWindowViewModel _viewModel = null!;
    private FilePreviewWindows _filePreviews = null!;
    private Action<Action> _guard = null!;
    private Func<Func<Task>, Task> _guardAsync = null!;

    public CommitDetailsView()
    {
        InitializeComponent();
        MultiSelection.Attach(FilesTree, () => MultiSelection.Paths(FilesTree), menu: false);
    }

    internal void Attach(MainWindowViewModel viewModel, FilePreviewWindows filePreviews,
        Action<Action> guard, Func<Func<Task>, Task> guardAsync)
    {
        _viewModel = viewModel;
        _filePreviews = filePreviews;
        _guard = guard;
        _guardAsync = guardAsync;
    }

    internal void UpdateMetadataHeight(double height)
    {
        var maximum = Math.Max(0, height * 0.45);
        CommitMetadataScroll.MaxHeight = Math.Min(280, maximum);
        RangeMetadataScroll.MaxHeight = Math.Min(220, maximum);
    }

    internal bool HandleKey(KeyEventArgs e)
    {
        if (e.Key is not (Key.F4 or Key.Enter) || !FilesTree.IsKeyboardFocusWithin || FilesTree.Selection.Count != 1 ||
            _viewModel.Details.SelectedFile is not { } file) return false;
        // TreeView handles Enter on its own, so the window routes the tunneling event here.
        OpenDiff(file);
        return true;
    }

    private void HideDetails_Click(object? sender, RoutedEventArgs e) => _viewModel.DetailsPanelVisible = false;

    private void FilesTree_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.None) OpenDiff(_viewModel.Details.SelectedFile);
    }

    private void ShowDiff_Click(object? sender, RoutedEventArgs e) => OpenDiff(_viewModel.Details.SelectedFile);

    private void OpenInIde_Click(object? sender, RoutedEventArgs e) => _viewModel.OpenSelectedFileInIde(_viewModel.Details.SelectedFile);

    private void OpenRevision_Click(object? sender, RoutedEventArgs e) =>
        _guard(() =>
        {
            if (_viewModel.CreateFileView(_viewModel.Details.SelectedFile) is { } view) _filePreviews.OpenFile(view);
        });

    private void FileHistory_Click(object? sender, RoutedEventArgs e) => _viewModel.ShowFileHistory(_viewModel.Details.SelectedFile);

    private async void CopyPath_Click(object? sender, RoutedEventArgs e)
    {
        var paths = MultiSelection.Paths(FilesTree);
        if (paths.Length == 0 || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await _guardAsync(() => clipboard.SetTextAsync(paths));
    }

    /// <summary>File menu items are enabled only when a file is selected, rather than a directory.</summary>
    private void FilesMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var multiple = FilesTree.Selection.Count > 1;
        var isFile = !multiple && _viewModel.Details.SelectedFile?.IsFile == true;
        if (!multiple && !isFile) e.Cancel = true;
        ShowDiffItem.IsEnabled = isFile;
        FileHistoryItem.IsEnabled = isFile;
        OpenInIdeItem.IsEnabled = isFile && _viewModel.CanOpenFileInIde(_viewModel.Details.SelectedFile);
        OpenInIdeItem.Header = _viewModel.SelectedRepository is { } repo ? L.T("main.openIn", _viewModel.Editor.DescribeEditor(repo.Path)) : L.T("common.openIde");
        OpenRevisionItem.IsEnabled = isFile && _viewModel.Details.CreateFileViewRequest(_viewModel.Details.SelectedFile) is not null;
        CopyPathItem.IsEnabled = multiple || isFile;
    }

    /// <summary>Opens a file diff in a separate window; expands or collapses a directory.</summary>
    private void OpenDiff(FileNodeViewModel? node)
    {
        if (node is null) return;
        if (node.IsDirectory)
        {
            node.IsExpanded = !node.IsExpanded;
            return;
        }
        _guard(() =>
        {
            if (_viewModel.CreateDiff(node) is { } diff) _filePreviews.OpenDiff(diff);
        });
    }
}
