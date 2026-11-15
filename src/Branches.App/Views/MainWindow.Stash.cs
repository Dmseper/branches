using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.ViewModels;

namespace Branches.App.Views;

/// <summary>Stash/Shelf window and the Commit window's Stash…/Shelve… actions: dialogs and confirmations.</summary>
public partial class MainWindow : IStashPanelHost
{
    public async Task StashAllAsync() => await GuardAsync(async () =>
    {
        if (await new StashDialog(shelve: false, L.T("stash.stashAllPrompt")).ShowDialog<StashRequest?>(this) is { } request)
            await _viewModel.StashChangesAsync(request);
    });

    public async Task StashFilesAsync(IReadOnlyList<ChangeNodeViewModel> files) => await GuardAsync(async () =>
    {
        if (await new StashDialog(shelve: false, L.T("stash.stashFilesPrompt", files.Count)).ShowDialog<StashRequest?>(this) is { } request)
            await _viewModel.StashChangesAsync(request, files);
    });

    /// <summary>Shelve all local changes (from the Stash/Shelf window).</summary>
    public async Task ShelveAllAsync() => await GuardAsync(async () =>
    {
        await _viewModel.CommitPanel.RefreshAsync();
        var files = _viewModel.CommitPanel.AllFiles.ToList();
        if (files.Count == 0)
        {
            _viewModel.ShowError(L.T("stash.shelveTitle"), L.T("changes.noChanges"));
            return;
        }
        await ShelveFilesAsync(files);
    });

    public async Task ShelveFilesAsync(IReadOnlyList<ChangeNodeViewModel> files) => await GuardAsync(async () =>
    {
        if (await new StashDialog(shelve: true, L.T("stash.shelveFilesPrompt", files.Count)).ShowDialog<StashRequest?>(this) is { } request)
            await _viewModel.ShelveAsync(request.Message, files);
    });

    public async Task ApplyAsync(StashItemViewModel item, bool pop, bool restoreIndex) =>
        await GuardAsync(() => _viewModel.ApplyStashAsync(item, pop, restoreIndex));

    public async Task DropAsync(StashItemViewModel item) => await GuardAsync(async () =>
    {
        if (!await new ConfirmDialog(L.T("stash.dropTitle"), L.T("stash.dropConfirm", item.Stash!.Ref, item.Title), L.T("history.dropButton"), danger: true).ShowDialog<bool>(this)) return;
        await _viewModel.DropStashAsync(item);
    });

    public async Task StashToBranchAsync(StashItemViewModel item) => await GuardAsync(async () =>
    {
        var dialog = new BranchInputDialog(L.T("stash.unstashAsBranch"), L.T("branchDialog.branchName"), L.T("common.create"));
        if (await dialog.ShowDialog<BranchInputResult?>(this) is { Text: { Length: > 0 } name }) await _viewModel.StashToBranchAsync(item, name);
    });

    public async Task UnshelveAsync(StashItemViewModel item, bool remove) => await GuardAsync(() => _viewModel.UnshelveAsync(item, remove));

    public async Task DeleteShelfAsync(StashItemViewModel item) => await GuardAsync(async () =>
    {
        if (!await new ConfirmDialog(L.T("stash.deleteShelfTitle"), L.T("stash.deleteShelfConfirm", item.Title), L.T("common.deleteButton"), danger: true).ShowDialog<bool>(this)) return;
        await _viewModel.DeleteShelfAsync(item);
    });

    public void OpenStashDiff(StashFileViewModel file) => Guard(() =>
    {
        if (_viewModel.StashPanel.CreateDiff(file) is { } diff) _filePreviews.OpenDiff(diff);
    });

    public async Task RefreshStashesAsync() => await GuardAsync(() => _viewModel.StashPanel.RefreshAsync());
}
