using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Branches.App.Localization;
using Branches.App.Platform;
using Branches.App.Services;
using Branches.App.ViewModels;
using static Branches.App.Services.ProjectFileOperation;

namespace Branches.App.Views;

public partial class ProjectFilesView
{
    internal Func<ProjectFileOperation, Task<bool>>? ApplyOperationAsync { get; set; }
    private sealed record FileTransfer(string Root, ProjectFileEntry Entry, bool Cut);
    private FileTransfer? _transfer;
    private bool _running;

    private void WireFileActions()
    {
        var command = OsPlatform.CommandModifier;
        NewFileItem.InputGesture = new(Key.N, command);
        NewFolderItem.InputGesture = new(Key.N, command | KeyModifiers.Shift);
        CutItem.InputGesture = new(Key.X, command);
        CopyItem.InputGesture = new(Key.C, command);
        PasteItem.InputGesture = new(Key.V, command);
        RenameItem.InputGesture = new(Key.F2);
        TrashItem.InputGesture = new(Key.Delete);
        CopyPathItem.InputGesture = new(Key.C, command | KeyModifiers.Shift);
        ProjectFilesList.AddHandler(PointerPressedEvent, FilePressed, RoutingStrategies.Tunnel);
        ProjectFilesList.AddHandler(PointerMovedEvent, FileMoved, RoutingStrategies.Tunnel);
        ProjectFilesList.AddHandler(PointerReleasedEvent, FileReleased, RoutingStrategies.Tunnel);
        ProjectFilesList.PointerCaptureLost += (_, _) => CancelDrag();
    }

    private void SetTransfer(FileTransfer? transfer)
    {
        _transfer = transfer;
        if (Model is not { } vm) return;
        foreach (var row in vm.Rows)
            row.IsCut = transfer is { Cut: true } && row.Entry == transfer.Entry;
    }

    private static bool CanChange(ProjectFileEntry? entry) => entry is { RelativePath.Length: > 0, IsLink: false };

    private void FilesMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_running || Model is not { RootPath: { } root } vm) { e.Cancel = true; return; }
        var entry = vm.SelectedRow?.Entry;
        CutItem.IsEnabled = CopyItem.IsEnabled = RenameItem.IsEnabled = MoveItem.IsEnabled =
            TrashItem.IsEnabled = CanChange(entry);
        RelativePathItem.IsEnabled = entry is { RelativePath.Length: > 0 };
        PasteItem.IsEnabled = _transfer?.Root == root;
        PasteItem.Header = _transfer is { } transfer && transfer.Root == root
            ? $"{L.T("common.paste")} «{transfer.Entry.Name}»" : L.T("common.paste");
    }

    internal bool HandleFileKey(KeyEventArgs e)
    {
        if (!ProjectFilesList.IsKeyboardFocusWithin) return false;
        if (e.Key == Key.Escape && (_drag is not null || _transfer is not null))
        {
            if (_drag is not null) CancelDrag();
            else SetTransfer(null);
            return true;
        }
        var item = ProjectFilesList.ContextMenu!.Items.OfType<MenuItem>().FirstOrDefault(i => i.InputGesture?.Matches(e) == true);
        if (item is null) return false;
        _ = RunFileActionAsync(item);
        return true;
    }

    private async void NewFile_Click(object? sender, RoutedEventArgs e) => await RunFileActionAsync(NewFileItem);
    private async void NewFolder_Click(object? sender, RoutedEventArgs e) => await RunFileActionAsync(NewFolderItem);
    private async void FileAction_Click(object? sender, RoutedEventArgs e) => await RunFileActionAsync((MenuItem)sender!);

    private async Task RunFileActionAsync(MenuItem item, FileTransfer? drop = null, string? destinationFolder = null)
    {
        if (_running || Model is not { RootPath: { } root } vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        var entry = vm.SelectedRow?.Entry;
        var folder = destinationFolder ?? (entry is { IsDirectory: true, IsLink: false } ? entry.RelativePath : Parent(entry?.RelativePath ?? ""));
        _running = true;
        vm.Error = null;
        try
        {
            if (item == CopyPathItem || item == RelativePathItem)
            {
                SetTransfer(null);
                var path = entry?.RelativePath ?? "";
                if (owner.Clipboard is { } clipboard)
                    await clipboard.SetTextAsync(item == CopyPathItem ? ProjectFilesService.FullPath(root, path) : path);
                return;
            }
            if (item == FolderItem)
            {
                ShellLauncher.OpenFolder(ProjectFilesService.FullPath(root, folder));
                return;
            }

            ProjectFileOperation? operation;
            if (item == NewFileItem || item == NewFolderItem)
            {
                var action = item == NewFolderItem ? ProjectFileAction.NewFolder : ProjectFileAction.NewFile;
                operation = await AskNameAsync(owner, root, folder, action, null, "");
            }
            else if (item == PasteItem)
            {
                if ((drop ?? _transfer) is not { } transfer || transfer.Root != root) return;
                operation = await TransferAsync(owner, root, folder, transfer.Entry, transfer.Cut);
            }
            else if (entry is null || !CanChange(entry)) return;
            else if (item == CutItem || item == CopyItem)
            {
                SetTransfer(new(root, entry, item == CutItem));
                return;
            }
            else if (item == RenameItem)
                operation = await AskNameAsync(owner, root, Parent(entry.RelativePath), ProjectFileAction.Move, entry, entry.Name);
            else if (item == MoveItem)
            {
                var start = ProjectFilesService.FullPath(root, Parent(entry.RelativePath));
                var options = new FolderPickerOpenOptions { Title = L.T("projectFiles.moveTo"),
                    SuggestedStartLocation = await owner.StorageProvider.TryGetFolderFromPathAsync(start) };
                var folders = await owner.StorageProvider.OpenFolderPickerAsync(options);
                if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } selected) return;
                var target = PathUtil.RelativeWithin(PathUtil.Normalize(root), PathUtil.Normalize(selected))
                    ?? throw new IOException(L.T("projectFiles.outside"));
                operation = await TransferAsync(owner, root, target, entry, true);
            }
            else if (item == TrashItem)
            {
                var message = entry.IsDirectory ? L.T("projectFiles.confirmFolder", entry.RelativePath)
                    : L.T("projectFiles.confirmFile", entry.RelativePath);
                if (!await new ConfirmDialog(L.T("common.deleteButton"), message, L.T("projectFiles.trash"),
                    danger: true).ShowDialog<bool>(owner)) return;
                operation = new(root, ProjectFileAction.Trash, entry, null);
            }
            else return;

            if (operation is null || root != vm.RootPath || ApplyOperationAsync is null) return;
            vm.IsApplying = true;
            if (!await ApplyOperationAsync(operation) || root != vm.RootPath) return;
            if (operation.Action is ProjectFileAction.Move or ProjectFileAction.Trash &&
                _transfer is { } pending && operation.RelativeToSource(pending.Root, pending.Entry.RelativePath) is not null)
                SetTransfer(null);
            ScrollToSelectedFile();
        }
        catch (Exception ex)
        {
            if (root == vm.RootPath) vm.Error = ex.Message;
        }
        finally { vm.IsApplying = false; _running = false; }
    }

    private static async Task<ProjectFileOperation?> TransferAsync(Window owner, string root, string folder,
        ProjectFileEntry source, bool move)
    {
        var destination = Child(folder, source.Name);
        if (move && destination == source.RelativePath) return null;
        var action = move ? ProjectFileAction.Move : ProjectFileAction.Copy;
        var operation = new ProjectFileOperation(root, action, source, destination);
        if (await Task.Run(() => Path.Exists(ProjectFilesService.FullPath(root, destination))))
        {
            var extension = source.IsDirectory || Path.GetFileNameWithoutExtension(source.Name).Length == 0 ? "" : Path.GetExtension(source.Name);
            var suggestion = source.Name[..^extension.Length] + " (2)" + extension;
            operation = await AskNameAsync(owner, root, folder, action, source, suggestion);
        }
        if (!move || operation is null) return operation;

        var title = source.IsDirectory ? L.T("projectFiles.moveFolder") : L.T("projectFiles.moveFile");
        var message = L.T("projectFiles.movePaths", source.RelativePath, operation.Destination);
        var confirm = new ConfirmDialog(title, message, L.T("projectFiles.move"), focusCancel: true);
        return await confirm.ShowDialog<bool>(owner) ? operation : null;
    }

    private static async Task<ProjectFileOperation?> AskNameAsync(Window owner, string root, string folder,
        ProjectFileAction action, ProjectFileEntry? source, string initial)
    {
        var title = action switch
        {
            ProjectFileAction.NewFile => L.T("projectFiles.newFile"),
            ProjectFileAction.NewFolder => L.T("projectFiles.newFolder"),
            ProjectFileAction.Copy => L.T("common.copy"),
            _ => L.T("branchActions.renameButton")
        };
        ProjectFileOperation Build(string name) => new(root, action, source, Child(folder, name));
        var prompt = L.T("projectFiles.nameIn", folder.Length > 0 ? folder : Path.GetFileName(PathUtil.TrimSeparators(root)));
        var accept = source is null ? L.T("common.create") : title;
        var dialog = new BranchInputDialog(title, prompt, accept, initialText: initial, placeholder: "",
            validator: name => Task.Run(() =>
            {
                if (!ValidName(name)) return L.T("projectFiles.invalidName");
                try { return Build(name).CheckDestination(); }
                catch (Exception ex) { return ex.Message; }
            }));
        if (source is { IsDirectory: false } && Path.GetFileNameWithoutExtension(initial).Length is > 0 and var length)
            dialog.Opened += (_, _) => dialog.FindControl<TextBox>("InputBox")!.SelectionEnd = length;
        return await dialog.ShowDialog<BranchInputResult?>(owner) is { } result ? Build(result.Text) : null;
    }
}
