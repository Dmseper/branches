using Avalonia;
using Avalonia.Controls;
using Branches.App.Models;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Branches.App.Platform;
using Branches.App.ViewModels;

namespace Branches.App.Views;

/// <summary>Commit window actions: diff, commit, Push, confirmed deletion and rollback, and IDE.</summary>
public interface ICommitPanelHost
{
    void OpenWorkingDiff(ChangeNodeViewModel file);
    void OpenInIde(ChangeNodeViewModel file);
    Task CommitAsync(bool push);
    void ExcludeFromCommit(IReadOnlyList<ChangeNodeViewModel> files);
    Task RollbackAsync(IReadOnlyList<ChangeNodeViewModel> files);
    Task DeleteUntrackedAsync(IReadOnlyList<ChangeNodeViewModel> files);
    Task PushAsync();
    Task AddToVcsAsync(IReadOnlyList<ChangeNodeViewModel> files);
    Task IgnoreAsync(IReadOnlyList<ChangeNodeViewModel> files);
    Task RefreshChangesAsync();
    Task StashFilesAsync(IReadOnlyList<ChangeNodeViewModel> files);
    Task ShelveFilesAsync(IReadOnlyList<ChangeNodeViewModel> files);
}

/// <summary>
/// Commit window (left panel): change tree with checkboxes, message, Amend, Commit, and Commit and Push.
/// Double-click or F4 opens the file diff (including block checkboxes); Ctrl/⌘+Enter in the message commits.
/// </summary>
public partial class CommitPanelView : UserControl
{
    public static readonly StyledProperty<bool> HasUnpushedCommitsProperty =
        AvaloniaProperty.Register<CommitPanelView, bool>(nameof(HasUnpushedCommits));
    public bool HasUnpushedCommits { get => GetValue(HasUnpushedCommitsProperty); set => SetValue(HasUnpushedCommitsProperty, value); }

    public static readonly StyledProperty<bool> CanPushProperty = AvaloniaProperty.Register<CommitPanelView, bool>(nameof(CanPush));
    public bool CanPush { get => GetValue(CanPushProperty); set => SetValue(CanPushProperty, value); }

    public static readonly StyledProperty<FileViewingSettings?> FileViewingProperty =
        AvaloniaProperty.Register<CommitPanelView, FileViewingSettings?>(nameof(FileViewing));
    public FileViewingSettings? FileViewing { get => GetValue(FileViewingProperty); set => SetValue(FileViewingProperty, value); }

    private ICommitPanelHost? _host;
    private CommitPanelViewModel? _selectionSource;
    private (bool IsFile, string Key)[] _selectionBeforeRefresh = [];
    private ItemsViewport? _viewportBeforeRefresh;
    private bool _autoScrollBeforeRefresh;

    public CommitPanelView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => TrackSelectionSource();
        TrackSelectionSource();
        MessageBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || !OsPlatform.IsCommand(e.KeyModifiers)) return;
            e.Handled = true;
            _ = CommitAsync(push: false);
        }, RoutingStrategies.Tunnel);
        ChangesTree.KeyDown += (_, e) =>
        {
            if (e.Key == Key.F4 && SelectedFiles().FirstOrDefault() is { } file)
            {
                _host?.OpenWorkingDiff(file);
                e.Handled = true;
            }
            else if (e.Key == Key.Space && Selected().Count > 0)
            {
                // Space toggles the checkboxes of selected rows, as in IDEA.
                var target = Selected().Any(n => n.IsChecked != true);
                foreach (var node in Selected()) node.IsChecked = target;
                e.Handled = true;
            }
        };
    }

    public void Attach(ICommitPanelHost host) => _host = host;

    private CommitPanelViewModel? Model => DataContext as CommitPanelViewModel;

    private void TrackSelectionSource()
    {
        if (ReferenceEquals(_selectionSource, Model)) return;
        if (_selectionSource is { } previous)
        {
            previous.TreeChanging -= SaveRowSelection;
            previous.TreeChanged -= RestoreRowSelection;
        }
        _selectionSource = Model;
        _selectionBeforeRefresh = [];
        if (_selectionSource is { } current)
        {
            current.TreeChanging += SaveRowSelection;
            current.TreeChanged += RestoreRowSelection;
        }
    }

    private void SaveRowSelection(object? sender, EventArgs e)
    {
        _selectionBeforeRefresh = Selected().Select(n => (n.IsFile, n.Key)).ToArray();
        _viewportBeforeRefresh = ItemsViewport.Capture(ChangesTree, ChangesTree.GetVisualDescendants().OfType<TreeViewItem>(),
            item => (item.DataContext as ChangeNodeViewModel)?.Key);
        _autoScrollBeforeRefresh = ChangesTree.AutoScrollToSelectedItem;
        ChangesTree.SetCurrentValue(TreeView.AutoScrollToSelectedItemProperty, false);
    }

    private void RestoreRowSelection(object? sender, EventArgs e)
    {
        var selected = _selectionBeforeRefresh.ToHashSet();
        _selectionBeforeRefresh = [];
        try
        {
            ChangesTree.SelectedItems.Clear();
            var nodes = AllNodes(Model?.Nodes ?? []).ToList();
            foreach (var node in nodes.Where(n => selected.Contains((n.IsFile, n.Key))))
                ChangesTree.SelectedItems.Add(node);

            _viewportBeforeRefresh?.Restore(ChangesTree, key => nodes.FirstOrDefault(node => node.Key == key) is { } row
                ? ChangesTree.TreeContainerFromItem(row) : null);
        }
        finally
        {
            ChangesTree.SetCurrentValue(TreeView.AutoScrollToSelectedItemProperty, _autoScrollBeforeRefresh);
            _viewportBeforeRefresh = null;
        }
    }

    private static IEnumerable<ChangeNodeViewModel> AllNodes(IEnumerable<ChangeNodeViewModel> nodes) =>
        nodes.SelectMany(n => new[] { n }.Concat(AllNodes(n.Children)));

    /// <summary>Selected tree rows.</summary>
    private IReadOnlyList<ChangeNodeViewModel> Selected() => ChangesTree.SelectedItems.OfType<ChangeNodeViewModel>().ToList();

    /// <summary>Files under selected rows (all files for a section); if nothing is selected, use checked files.</summary>
    private IReadOnlyList<ChangeNodeViewModel> SelectedFiles(bool fallbackToChecked = true)
    {
        var selected = Selected();
        if (selected.Count == 0 && fallbackToChecked) return Model?.CheckedFiles() ?? [];
        return selected.SelectMany(n => n.Files()).Distinct().ToList();
    }

    private async Task CommitAsync(bool push)
    {
        if (_host is null || Model is not { CanCommit: true }) return;
        await _host.CommitAsync(push);
    }

    private async void Commit_Click(object? sender, RoutedEventArgs e) => await CommitAsync(push: false);

    private async void CommitAndPush_Click(object? sender, RoutedEventArgs e) => await CommitAsync(push: true);

    private async void Refresh_Click(object? sender, RoutedEventArgs e)
    {
        if (_host is not null) await _host.RefreshChangesAsync();
    }

    private async void Rollback_Click(object? sender, RoutedEventArgs e)
    {
        if (_host is not null && SelectedFiles(fallbackToChecked: sender is not MenuItem) is { Count: > 0 } files)
            await _host.RollbackAsync(files);
    }

    private void ExcludeFromCommit_Click(object? sender, RoutedEventArgs e)
    {
        if (_host is not null && SelectedFiles(fallbackToChecked: false) is { Count: > 0 } files)
            _host.ExcludeFromCommit(files);
    }

    private void ShowDiff_Click(object? sender, RoutedEventArgs e)
    {
        if (SelectedFiles().FirstOrDefault() is { } file) _host?.OpenWorkingDiff(file);
    }

    private void OpenInIde_Click(object? sender, RoutedEventArgs e)
    {
        if (SelectedFiles().FirstOrDefault() is { } file) _host?.OpenInIde(file);
    }

    private async void DeleteUntracked_Click(object? sender, RoutedEventArgs e)
    {
        if (_host is not null && SelectedFiles() is { Count: > 0 } files && files.All(f => f.IsUntracked))
            await _host.DeleteUntrackedAsync(files);
    }

    private async void Push_Click(object? sender, RoutedEventArgs e)
    {
        if (CanPush && _host is not null) await _host.PushAsync();
    }

    private async void AddToVcs_Click(object? sender, RoutedEventArgs e)
    {
        if (_host is not null && SelectedFiles().Where(f => f.IsUntracked).ToList() is { Count: > 0 } files) await _host.AddToVcsAsync(files);
    }

    private async void Ignore_Click(object? sender, RoutedEventArgs e)
    {
        if (_host is not null && SelectedFiles().Where(f => f.IsUntracked).ToList() is { Count: > 0 } files) await _host.IgnoreAsync(files);
    }

    private async void StashSelected_Click(object? sender, RoutedEventArgs e)
    {
        if (_host is not null && SelectedFiles() is { Count: > 0 } files) await _host.StashFilesAsync(files);
    }

    private async void ShelveSelected_Click(object? sender, RoutedEventArgs e)
    {
        if (_host is not null && SelectedFiles() is { Count: > 0 } files) await _host.ShelveFilesAsync(files);
    }

    private void ChangesTree_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ChangesTree.SelectedItem is ChangeNodeViewModel { IsFile: true } file) _host?.OpenWorkingDiff(file);
    }

    private void ChangesMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var files = SelectedFiles(fallbackToChecked: false);
        if (files.Count == 0) e.Cancel = true;
        DiffItem.IsEnabled = files.Count > 0;
        OpenItem.IsEnabled = files.Count > 0 && files[0] is { IsDeleted: false };
        ExcludeFromCommitItem.IsEnabled = files.Any(f => f.IsChecked != false);
        RollbackItem.IsEnabled = files.Count > 0;
        DeleteUntrackedItem.IsVisible = files.Count > 0 && files.All(f => f.IsUntracked);
        DeleteUntrackedItem.IsEnabled = DeleteUntrackedItem.IsVisible;
        AddItem.IsEnabled = files.Any(f => f.IsUntracked);
        IgnoreItem.IsEnabled = files.Any(f => f.IsUntracked);
        StashItem.IsEnabled = files.Count > 0;
        ShelveItem.IsEnabled = files.Count > 0;
    }

    /// <summary>Recent commit messages: selecting one fills the text field.</summary>
    private void History_Opening(object? sender, EventArgs e)
    {
        if (Model is not { } model || sender is not MenuFlyout flyout) return;
        flyout.Items.Clear();
        if (model.RecentMessages.Count == 0)
            flyout.Items.Add(new MenuItem { Header = Localization.L.T("changes.noRecentMessages"), IsEnabled = false });
        foreach (var text in model.RecentMessages)
        {
            var item = new MenuItem { Header = text.Split('\n')[0] };
            item.Click += (_, _) => model.Message = text;
            flyout.Items.Add(item);
        }
    }
}
