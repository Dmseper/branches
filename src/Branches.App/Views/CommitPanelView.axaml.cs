using Avalonia;
using Avalonia.Controls;
using Branches.App.Models;
using Avalonia.Input;
using Avalonia.Interactivity;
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

    public CommitPanelView()
    {
        InitializeComponent();
        MultiSelection.Attach(ChangesTree);
        DataContextChanged += (_, _) => TrackSelectionSource();
        TrackSelectionSource();
        MessageBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || !OsPlatform.IsCommand(e.KeyModifiers)) return;
            e.Handled = true;
            _ = CommitAsync(push: false);
        }, RoutingStrategies.Tunnel);
        ChangesTree.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F4 && SelectedFiles().FirstOrDefault() is { } file)
            {
                _host?.OpenWorkingDiff(file);
                e.Handled = true;
            }
            else if (e.Key == Key.Space && Selected() is { Count: > 0 } selected)
            {
                // Space toggles the checkboxes of selected rows, as in IDEA.
                Model?.SetChecked(selected, selected.Any(n => n.IsChecked != true));
                e.Handled = true;
            }
            else if (e.Key is Key.Left or Key.Right && ChangesTree.SelectedItem is ChangeNodeViewModel row)
            {
                var right = e.Key == Key.Right;
                if (!row.IsFile && row.IsExpanded != right) row.IsExpanded = right;
                else if ((right ? row.Children.FirstOrDefault() : row.Parent) is { } target)
                {
                    ChangesTree.SelectedItem = target;
                    ChangesTree.ScrollIntoView(target);
                }
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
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
        _viewportBeforeRefresh = ItemsViewport.Capture(ChangesTree, ChangesTree.GetRealizedContainers(),
            item => (item.DataContext as ChangeNodeViewModel)?.Key);
    }

    private void RestoreRowSelection(object? sender, EventArgs e)
    {
        var selected = _selectionBeforeRefresh.ToHashSet();
        _selectionBeforeRefresh = [];
        var viewport = _viewportBeforeRefresh;
        _viewportBeforeRefresh = null;
        var rows = Model?.Rows;
        if (rows is null) return;
        foreach (var node in rows.Where(n => selected.Contains((n.IsFile, n.Key))))
            if (!ChangesTree.SelectedItems!.Contains(node)) ChangesTree.SelectedItems.Add(node);
        viewport?.Restore(ChangesTree, key =>
        {
            if (rows.FirstOrDefault(row => row.Key == key) is not { } anchor) return null;
            if (ChangesTree.ContainerFromItem(anchor) is null)
            {
                ChangesTree.ScrollIntoView(anchor);
                ChangesTree.UpdateLayout();
            }
            return ChangesTree.ContainerFromItem(anchor);
        });
    }

    /// <summary>Selected tree rows.</summary>
    private IReadOnlyList<ChangeNodeViewModel> Selected() => ChangesTree.SelectedItems!.OfType<ChangeNodeViewModel>().ToList();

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

    private void Expand_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ChangeNodeViewModel row }) row.IsExpanded = !row.IsExpanded;
        e.Handled = true;
    }

    private void Expand_DoubleTapped(object? sender, TappedEventArgs e) => e.Handled = true;

    private void ChangesTree_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Source is not Control { DataContext: ChangeNodeViewModel row }) return;
        if (row.IsFile) _host?.OpenWorkingDiff(row);
        else row.IsExpanded = !row.IsExpanded;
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
