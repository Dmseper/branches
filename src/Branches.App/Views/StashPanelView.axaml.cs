using Avalonia;
using Avalonia.Controls;
using Branches.App.Models;
using Avalonia.Input;
using Avalonia.Interactivity;
using Branches.App.ViewModels;

namespace Branches.App.Views;

/// <summary>What the Stash/Shelf window requests from the main window (dialogs, confirmations, and diff windows).</summary>
public interface IStashPanelHost
{
    Task StashAllAsync();
    Task ShelveAllAsync();
    Task ApplyAsync(StashItemViewModel item, bool pop, bool restoreIndex);
    Task DropAsync(StashItemViewModel item);
    Task StashToBranchAsync(StashItemViewModel item);
    Task UnshelveAsync(StashItemViewModel item, bool remove);
    Task DeleteShelfAsync(StashItemViewModel item);
    void OpenStashDiff(StashFileViewModel file);
    Task RefreshStashesAsync();
}

/// <summary>
/// Stash/Shelf window (left panel): stash and shelf lists, and files in the selected entry. Actions use the context menu
/// (an accidental double-click applies nothing); double-clicking a file shows its changes.
/// </summary>
public partial class StashPanelView : UserControl
{
    public static readonly StyledProperty<FileViewingSettings?> FileViewingProperty =
        AvaloniaProperty.Register<StashPanelView, FileViewingSettings?>(nameof(FileViewing));
    public FileViewingSettings? FileViewing { get => GetValue(FileViewingProperty); set => SetValue(FileViewingProperty, value); }

    private IStashPanelHost? _host;

    public StashPanelView()
    {
        InitializeComponent();
        foreach (var list in new[] { StashList, ShelfList })
            MultiSelection.Attach(list, () => string.Join(Environment.NewLine,
                MultiSelection.Ordered<StashItemViewModel>(list).Select(row => row.Title)), "common.copy");
        MultiSelection.Attach(FilesList, () => string.Join(Environment.NewLine,
            MultiSelection.Ordered<StashFileViewModel>(FilesList).Select(row => row.File.Path)));
    }

    public void Attach(IStashPanelHost host) => _host = host;

    private StashPanelViewModel? Model => DataContext as StashPanelViewModel;

    private async Task Run(Func<IStashPanelHost, Task> action)
    {
        if (_host is not null) await action(_host);
    }

    private async void Stash_Click(object? sender, RoutedEventArgs e) => await Run(h => h.StashAllAsync());
    private async void Shelve_Click(object? sender, RoutedEventArgs e) => await Run(h => h.ShelveAllAsync());
    private async void Refresh_Click(object? sender, RoutedEventArgs e) => await Run(h => h.RefreshStashesAsync());

    private async void Apply_Click(object? sender, RoutedEventArgs e) => await WithStash(item => _host!.ApplyAsync(item, pop: false, restoreIndex: false));
    private async void Pop_Click(object? sender, RoutedEventArgs e) => await WithStash(item => _host!.ApplyAsync(item, pop: true, restoreIndex: false));
    private async void ApplyIndex_Click(object? sender, RoutedEventArgs e) => await WithStash(item => _host!.ApplyAsync(item, pop: false, restoreIndex: true));
    private async void ToBranch_Click(object? sender, RoutedEventArgs e) => await WithStash(item => _host!.StashToBranchAsync(item));
    private async void Drop_Click(object? sender, RoutedEventArgs e) => await WithStash(item => _host!.DropAsync(item));

    private async void Unshelve_Click(object? sender, RoutedEventArgs e) => await WithShelf(item => _host!.UnshelveAsync(item, remove: true));
    private async void UnshelveKeep_Click(object? sender, RoutedEventArgs e) => await WithShelf(item => _host!.UnshelveAsync(item, remove: false));
    private async void DeleteShelf_Click(object? sender, RoutedEventArgs e) => await WithShelf(item => _host!.DeleteShelfAsync(item));

    private async Task WithStash(Func<StashItemViewModel, Task> action)
    {
        if (_host is not null && StashList.Selection.Count == 1 && Model?.SelectedStash is { } item) await action(item);
    }

    private async Task WithShelf(Func<StashItemViewModel, Task> action)
    {
        if (_host is not null && ShelfList.Selection.Count == 1 && Model?.SelectedShelf is { } item) await action(item);
    }

    private void StashMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (Model?.SelectedStash is null) e.Cancel = true;
        foreach (var item in new[] { ApplyItem, PopItem, ApplyIndexItem, BranchItem, DropItem }) item.IsEnabled = StashList.Selection.Count == 1;
    }

    private void ShelfMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (Model?.SelectedShelf is null) e.Cancel = true;
        foreach (var item in new[] { UnshelveItem, UnshelveKeepItem, DeleteShelfItem }) item.IsEnabled = ShelfList.Selection.Count == 1;
    }

    private void FilesList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.None && FilesList.SelectedItem is StashFileViewModel file) _host?.OpenStashDiff(file);
    }
}
