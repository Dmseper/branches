using Avalonia;
using Avalonia.Data.Converters;
using Branches.App.Styles;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Branches.App.ViewModels;

namespace Branches.App.Views;

public partial class ProjectFilesView : UserControl
{
    public static IValueConverter IndentConverter { get; } = new FuncValueConverter<int, Thickness>(
        depth => new Thickness(depth * DesignResources.Get<double>("TreeIndent"), 0, 0, 0));
    public event Action<ProjectFileNodeViewModel>? OpenRequested;
    public event Action<ProjectFileNodeViewModel>? OpenInNewWindowRequested;
    public event Action<ProjectFileNodeViewModel>? AnnotateRequested;
    private ProjectFilesViewModel? Model => DataContext as ProjectFilesViewModel;
    private ProjectFilesViewModel? _viewportSource;
    private ItemsViewport? _viewportBeforeRefresh;
    private HashSet<ProjectFileNodeViewModel>? _selectionBeforeRefresh;

    public ProjectFilesView()
    {
        InitializeComponent();
        WireFileActions();
        DataContextChanged += (_, _) => TrackViewportSource();
        TrackViewportSource();
        AddHandler(KeyDownEvent, Panel_KeyDown, RoutingStrategies.Tunnel);
        ProjectFilesList.AddHandler(KeyDownEvent, Files_KeyDown, RoutingStrategies.Tunnel);
    }

    private void TrackViewportSource()
    {
        if (ReferenceEquals(_viewportSource, Model)) return;
        if (_viewportSource is { } previous)
        {
            previous.RowsChanging -= SaveViewport;
            previous.RowsChanged -= RestoreViewport;
        }
        _viewportSource = Model;
        if (_viewportSource is { } current)
        {
            current.RowsChanging += SaveViewport;
            current.RowsChanged += RestoreViewport;
        }
    }

    private void SaveViewport(object? sender, EventArgs e)
    {
        _selectionBeforeRefresh = ProjectFilesList.Selection.Count > 1 && Model?.IsApplying != true
            ? ProjectFilesList.SelectedItems!.OfType<ProjectFileNodeViewModel>().ToHashSet() : null;
        _viewportBeforeRefresh = ItemsViewport.Capture(ProjectFilesList, ProjectFilesList.GetVisualDescendants().OfType<ListBoxItem>(),
            item => (item.DataContext as ProjectFileNodeViewModel)?.Entry.RelativePath);
    }

    private void RestoreViewport(object? sender, EventArgs e)
    {
        var viewport = _viewportBeforeRefresh;
        _viewportBeforeRefresh = null;
        if (_selectionBeforeRefresh is { } selected && Model is { } model)
        {
            _selectionBeforeRefresh = null;
            ProjectFilesList.UnselectAll();
            foreach (var row in model.Rows.Where(selected.Contains)) ProjectFilesList.SelectedItems!.Add(row);
        }
        if (_transfer is { } transfer) SetTransfer(transfer.Root == Model?.RootPath ? transfer : null);
        viewport?.Restore(ProjectFilesList, FindAnchor);
    }

    private Control? FindAnchor(string path)
    {
        if (Model is not { } model || model.Rows.FirstOrDefault(node => node.Entry.RelativePath == path) is not { } row) return null;
        var index = model.Rows.IndexOf(row);
        if (ProjectFilesList.ContainerFromIndex(index) is { } realized) return realized;
        ProjectFilesList.ScrollIntoView(index);
        ProjectFilesList.UpdateLayout();
        return ProjectFilesList.ContainerFromIndex(index);
    }

    public void FocusSearch() { FilesSearchBox.Focus(); FilesSearchBox.SelectAll(); }
    internal void ScrollToSelectedFile()
    {
        if (Model?.SelectedRow is { } row) ProjectFilesList.ScrollIntoView(row);
    }
    private void Collapse_Click(object? sender, RoutedEventArgs e) => Model?.CollapseAll();
    private async void Refresh_Click(object? sender, RoutedEventArgs e) { if (Model is { } vm) await vm.RefreshAsync(); }
    private async void Arrow_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ProjectFileNodeViewModel node } && Model is { } vm)
        { await vm.ToggleAsync(node); e.Handled = true; }
    }
    private void Arrow_DoubleTapped(object? sender, TappedEventArgs e) => e.Handled = true;

    private void OpenInNewWindow_Click(object? sender, RoutedEventArgs e)
    {
        if (Model?.SelectedRow is { Entry.IsDirectory: false } node) OpenInNewWindowRequested?.Invoke(node);
    }

    private void Annotate_Click(object? sender, RoutedEventArgs e)
    {
        if (Model?.SelectedRow is { Entry.IsDirectory: false } node) AnnotateRequested?.Invoke(node);
    }

    private async Task OpenSelectedAsync()
    {
        if (Model is not { SelectedRow: { } node } vm) return;
        if (node.Entry.IsDirectory) await vm.ToggleAsync(node);
        else OpenRequested?.Invoke(node);
    }

    private async void Files_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Source is not Avalonia.Visual source || source.GetSelfAndVisualAncestors().OfType<Button>().Any()) return;
        if (source.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext is not ProjectFileNodeViewModel node) return;
        if (Model is { } vm) vm.SelectedRow = node;
        e.Handled = true;
        await OpenSelectedAsync();
    }

    private async void Files_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || Model is not { SelectedRow: { } node } vm) return;
        if (e.Key == Key.Enter)
        { e.Handled = true; await OpenSelectedAsync(); }
        else if (e.Key == Key.Right && !vm.IsSearch)
        {
            e.Handled = true;
            if (node.CanExpand && (!node.IsExpanded || node.HasError)) await vm.ToggleAsync(node);
            else if (node.IsExpanded && node.Children.Count > 0) vm.SelectedRow = node.Children[0];
        }
        else if (e.Key == Key.Left && !vm.IsSearch)
        {
            e.Handled = true;
            if (node.CanExpand && node.IsExpanded) await vm.ToggleAsync(node);
            else if (node.Parent is not null) vm.SelectedRow = node.Parent;
        }
        if (vm.SelectedRow is { } selected) ProjectFilesList.ScrollIntoView(selected);
    }

    private void Panel_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Model is { IsSearch: true } vm)
        { vm.SearchText = ""; e.Handled = true; }
    }

    private void Search_KeyDown(object? sender, KeyEventArgs e)
    {
        if (Model is not { } vm) return;
        if (e.Key == Key.Escape) { vm.SearchText = ""; e.Handled = true; }
        else if (e.Key == Key.Down && vm.Rows.Count > 0)
        { vm.SelectedRow = vm.Rows[0]; ProjectFilesList.Focus(); e.Handled = true; }
    }
}
