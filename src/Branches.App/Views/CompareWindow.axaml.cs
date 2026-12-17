using Avalonia.Controls;
using Avalonia.Input;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Localization;

namespace Branches.App.Views;

public partial class CompareWindow : Window
{
    private readonly CompareViewModel? _viewModel;
    private readonly FilePreviewWindows _filePreviews;

    public CompareWindow() : this(null) { }

    public CompareWindow(CompareViewModel? viewModel, FilePreviewWindows? filePreviews = null)
    {
        InitializeComponent();
        MultiSelection.Attach(FilesTree, () => MultiSelection.Paths(FilesTree));
        _filePreviews = filePreviews ?? new FilePreviewWindows(this, new Branches.App.Models.FileViewingSettings());
        WindowSelector.DataContext = _filePreviews.Preferences;
        if (viewModel is null) return;

        _viewModel = viewModel;
        DataContext = viewModel;
        Title = L.T("compare.titleFor", viewModel.Title);
        if (!viewModel.ShowCommits)
        {
            // Without commits, files occupy the entire window.
            var grid = (Grid)FilesColumn.Parent!;
            grid.ColumnDefinitions.Clear();
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            Grid.SetColumn(FilesColumn, 0);
        }

        AddHandler(KeyDownEvent, OnKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !(FilesTree.IsKeyboardFocusWithin && FilesTree.Selection.Count > 0))
        {
            Close();
            e.Handled = true;
        }
        else if ((e.Key == Key.F4 || e.Key == Key.Enter) && FilesTree.IsKeyboardFocusWithin && FilesTree.Selection.Count == 1)
        {
            OpenDiff(_viewModel?.SelectedFile);
            e.Handled = true;
        }
    }

    private void FilesTree_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.None) OpenDiff(_viewModel?.SelectedFile);
    }

    private void OpenDiff(FileNodeViewModel? node)
    {
        if (node is null) return;
        if (node.IsDirectory)
        {
            node.IsExpanded = !node.IsExpanded;
            return;
        }

        try
        {
            if (_viewModel?.CreateDiff(node) is { } diff) _filePreviews.OpenDiff(diff);
        }
        catch (Exception ex)
        {
            AppLog.Write(ex);
        }
    }
}
