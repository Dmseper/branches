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
    private sealed record FileTransfer(string Root, ProjectFileEntry[] Entries, bool Cut);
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
        var cut = transfer is { Cut: true } ? transfer.Entries.ToHashSet() : null;
        foreach (var row in vm.Rows) row.IsCut = cut?.Contains(row.Entry) == true;
    }

    private static bool CanChange(ProjectFileEntry? entry) => entry is { RelativePath.Length: > 0, IsLink: false };

    private ProjectFileEntry[] SelectedEntries() => MultiSelection.Ordered<ProjectFileNodeViewModel>(ProjectFilesList)
        .Select(row => row.Entry).ToArray();

    // Relative paths alone carry no WSL distribution or volume information.
    internal static HashSet<string> RelativePaths(string root) => new(PathUtil.FileNameComparer(root));

    internal static ProjectFileEntry[] TopEntries(string root, ProjectFileEntry[] entries)
    {
        var folders = RelativePaths(root);
        foreach (var entry in entries)
            if (entry.IsDirectory) folders.Add(entry.RelativePath);
        return entries.Where(entry =>
        {
            for (var path = Parent(entry.RelativePath); path.Length > 0; path = Parent(path))
                if (folders.Contains(path)) return false;
            return true;
        }).ToArray();
    }

    private void FilesMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_running || Model is not { RootPath: { } root } vm) { e.Cancel = true; return; }
        var entries = SelectedEntries();
        var single = entries.Length == 1;
        var editable = entries.Length > 0 && TopEntries(root, entries).All(CanChange);
        CutItem.IsEnabled = CopyItem.IsEnabled = MoveItem.IsEnabled = TrashItem.IsEnabled = editable;
        RenameItem.IsEnabled = single && editable;
        AnnotateItem.IsEnabled = OpenWindowItem.IsEnabled = single && vm.CanOpenSelectedFile;
        RelativePathItem.IsEnabled = entries.Length > 0 && entries.All(e => e.RelativePath.Length > 0);
        FolderItem.IsEnabled = entries.Length <= 1;
        PasteItem.IsEnabled = _transfer?.Root == root && entries.Length <= 1;
        PasteItem.Header = _transfer is { } transfer && transfer.Root == root
            ? L.T("common.paste") + (transfer.Entries.Length == 1 ? $" «{transfer.Entries[0].Name}»" : $" ({transfer.Entries.Length})")
            : L.T("common.paste");
    }

    internal bool HandleFileKey(KeyEventArgs e)
    {
        if (!ProjectFilesList.IsKeyboardFocusWithin) return false;
        if (e.Key == Key.A && OsPlatform.IsCommand(e.KeyModifiers) && Model is { } model)
        {
            ProjectFilesList.UnselectAll();
            var first = model.Rows.Count > 0 && model.Rows[0].Entry.RelativePath.Length == 0 ? 1 : 0;
            if (model.Rows.Count > first) ProjectFilesList.Selection.SelectRange(first, model.Rows.Count - 1);
            return true;
        }
        var clearSelection = ProjectFilesList.Selection.Count > (Model?.IsSearch == true ? 1 : 0);
        if (e.Key == Key.Escape && (_drag is not null || _transfer is not null || clearSelection))
        {
            if (_drag is not null) CancelDrag();
            else
            {
                SetTransfer(null);
                ProjectFilesList.UnselectAll();
            }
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
        var entries = SelectedEntries();
        var sources = TopEntries(root, entries);
        if (entries.Length > 1 && (item == RenameItem || item == FolderItem || item == PasteItem && drop is null)) return;
        var folder = destinationFolder ?? (entry is { IsDirectory: true, IsLink: false } ? entry.RelativePath : Parent(entry?.RelativePath ?? ""));
        _running = true;
        vm.Error = null;
        var completed = 0;
        var total = 0;
        try
        {
            if (item == CopyPathItem || item == RelativePathItem)
            {
                SetTransfer(null);
                if (owner.Clipboard is not { } clipboard) return;
                if (entries.Length == 0)
                {
                    if (item == CopyPathItem) await clipboard.SetTextAsync(ProjectFilesService.FullPath(root, ""));
                    return;
                }
                var paths = entries.Select(e => item == CopyPathItem ? ProjectFilesService.FullPath(root, e.RelativePath) : e.RelativePath);
                await clipboard.SetTextAsync(string.Join(Environment.NewLine, paths));
                return;
            }
            if (item == FolderItem)
            {
                ShellLauncher.OpenFolder(ProjectFilesService.FullPath(root, folder));
                return;
            }

            ProjectFileOperation? operation = null;
            List<ProjectFileOperation> batch = [];
            if (item == NewFileItem || item == NewFolderItem)
            {
                var action = item == NewFolderItem ? ProjectFileAction.NewFolder : ProjectFileAction.NewFile;
                operation = await AskNameAsync(owner, root, folder, action, null, "");
            }
            else if (item == PasteItem)
            {
                if ((drop ?? _transfer) is not { } transfer || transfer.Root != root) return;
                batch = await PlanTransferAsync(owner, root, folder, transfer.Entries, transfer.Cut);
            }
            else if (entry is null || sources.Length == 0 || !sources.All(CanChange)) return;
            else if (item == CutItem || item == CopyItem)
            {
                SetTransfer(new(root, sources, item == CutItem));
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
                batch = await PlanTransferAsync(owner, root, target, sources, true);
            }
            else if (item == TrashItem)
            {
                if (sources.Length > 1)
                {
                    var dialog = new ChoiceDialog(L.T("common.deleteButton"), L.T("projectFiles.trashMany", sources.Length),
                        [L.T("projectFiles.trash")], string.Join(Environment.NewLine, sources.Select(e => e.RelativePath)), danger: true);
                    if (await dialog.ChooseAsync(owner) != 0) return;
                }
                else
                {
                    var source = sources[0];
                    var message = source.IsDirectory ? L.T("projectFiles.confirmFolder", source.RelativePath)
                        : L.T("projectFiles.confirmFile", source.RelativePath);
                    if (!await new ConfirmDialog(L.T("common.deleteButton"), message, L.T("projectFiles.trash"),
                        danger: true).ShowDialog<bool>(owner)) return;
                }
                batch = sources.Select(source => new ProjectFileOperation(root, ProjectFileAction.Trash, source, null)).ToList();
            }
            else return;

            if (operation is not null) batch.Add(operation);
            if (batch.Count == 0 || root != vm.RootPath || ApplyOperationAsync is null) return;
            total = batch.Count;
            vm.IsApplying = true;
            foreach (var edit in batch)
            {
                if (root != vm.RootPath) return;
                if (!await ApplyOperationAsync(edit))
                {
                    if (completed > 0 && root == vm.RootPath) vm.Error = L.T("projectFiles.partial", completed, total);
                    return;
                }
                if (root != vm.RootPath) return;
                completed++;
                if (edit.Action is ProjectFileAction.Move or ProjectFileAction.Trash &&
                    _transfer is { } pending && pending.Entries.Any(e => edit.RelativeToSource(pending.Root, e.RelativePath) is not null))
                    SetTransfer(null);
            }
            ScrollToSelectedFile();
        }
        catch (Exception ex)
        {
            if (root == vm.RootPath)
                vm.Error = completed == 0 ? ex.Message : L.T("projectFiles.partial", completed, total) + " " + ex.Message;
        }
        finally { vm.IsApplying = false; _running = false; }
    }

    // Resolve every collision before applying the first edit. The service rechecks at execution.
    private static async Task<List<ProjectFileOperation>> PlanTransferAsync(Window owner, string root, string folder,
        ProjectFileEntry[] sources, bool move)
    {
        var action = move ? ProjectFileAction.Move : ProjectFileAction.Copy;
        var reserved = RelativePaths(root);
        var edits = new List<ProjectFileOperation>();
        foreach (var source in sources)
        {
            var destination = Child(folder, source.Name);
            if (move && reserved.Comparer.Equals(destination, source.RelativePath)) continue;
            var edit = new ProjectFileOperation(root, action, source, destination);
            if (reserved.Contains(destination) || await Task.Run(() => Path.Exists(ProjectFilesService.FullPath(root, destination))))
            {
                var extension = source.IsDirectory || Path.GetFileNameWithoutExtension(source.Name).Length == 0 ? "" : Path.GetExtension(source.Name);
                var suggestion = source.Name[..^extension.Length] + " (2)" + extension;
                edit = await AskNameAsync(owner, root, folder, action, source, suggestion, reserved);
                if (edit is null) return [];
            }
            if (await Task.Run(edit.CheckDestination) is { } error) throw new IOException(error);
            reserved.Add(edit.Destination!);
            edits.Add(edit);
        }
        if (!move || edits.Count == 0) return edits;
        if (edits.Count > 1)
        {
            var details = string.Join(Environment.NewLine, edits.Select(e => $"{e.Source!.RelativePath} → {e.Destination}"));
            var dialog = new ChoiceDialog(L.T("projectFiles.move"), L.T("projectFiles.moveMany", edits.Count),
                [L.T("projectFiles.move")], details);
            return await dialog.ChooseAsync(owner) == 0 ? edits : [];
        }
        var single = edits[0];
        var title = single.Source!.IsDirectory ? L.T("projectFiles.moveFolder") : L.T("projectFiles.moveFile");
        var message = L.T("projectFiles.movePaths", single.Source.RelativePath, single.Destination);
        var confirm = new ConfirmDialog(title, message, L.T("projectFiles.move"), focusCancel: true);
        return await confirm.ShowDialog<bool>(owner) ? edits : [];
    }

    private static async Task<ProjectFileOperation?> AskNameAsync(Window owner, string root, string folder,
        ProjectFileAction action, ProjectFileEntry? source, string initial, HashSet<string>? reserved = null)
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
                if (reserved?.Contains(Child(folder, name)) == true) return L.T("projectFiles.exists", name);
                try { return Build(name).CheckDestination(); }
                catch (Exception ex) { return ex.Message; }
            }));
        if (source is { IsDirectory: false } && Path.GetFileNameWithoutExtension(initial).Length is > 0 and var length)
            dialog.Opened += (_, _) => dialog.FindControl<TextBox>("InputBox")!.SelectionEnd = length;
        return await dialog.ShowDialog<BranchInputResult?>(owner) is { } result ? Build(result.Text) : null;
    }
}
