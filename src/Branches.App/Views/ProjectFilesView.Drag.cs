using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.App.Views;

public partial class ProjectFilesView
{
    private sealed record DragStart(IPointer Pointer, Point Start, string Root, ProjectFileNodeViewModel Row, ProjectFileEntry[] Entries);
    private DragStart? _drag;
    private ListBoxItem? _target;

    private static ListBoxItem? RowAt(object? visual) =>
        (visual as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault();

    private void FilePressed(object? sender, PointerPressedEventArgs e)
    {
        CancelDrag();
        if (_running || Model is not { RootPath: { } root }) return;
        var node = RowAt(e.Source)?.DataContext as ProjectFileNodeViewModel;
        var point = e.GetCurrentPoint(ProjectFilesList);
        if (point.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed)
        {
            if (node is null || !ProjectFilesList.SelectedItems!.Contains(node)) ProjectFilesList.SelectedItem = node;
            return;
        }
        if (point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed || e.Pointer.Type != PointerType.Mouse ||
            node is null || !CanChange(node.Entry) || e.Source is not Visual visual ||
            visual.GetSelfAndVisualAncestors().OfType<Button>().Any()) return;
        var entries = ProjectFilesList.SelectedItems!.Contains(node) ? TopEntries(root, SelectedEntries()) : [node.Entry];
        if (entries.All(CanChange)) _drag = new(e.Pointer, point.Position, root, node, entries);
    }

    private void FileMoved(object? sender, PointerEventArgs e)
    {
        if (_drag is not { } drag || drag.Pointer != e.Pointer) return;
        var point = e.GetCurrentPoint(ProjectFilesList);
        if (!point.Properties.IsLeftButtonPressed || Model?.RootPath != drag.Root) { CancelDrag(); return; }
        var offset = (Vector)(point.Position - drag.Start);
        if (offset.Length < 6 && _target is null) return;
        e.Pointer.Capture(ProjectFilesList);
        var row = RowAt(ProjectFilesList.InputHitTest(point.Position));
        if (row?.DataContext is not ProjectFileNodeViewModel { CanExpand: true } folder || folder == drag.Row)
            row = null;
        if (_target == row) return;
        _target?.Classes.Remove("dropTarget");
        _target = row;
        _target?.Classes.Add("dropTarget");
    }

    private async void FileReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_drag is not { } drag || drag.Pointer != e.Pointer) return;
        var target = _target;
        CancelDrag();
        if (target?.DataContext is not ProjectFileNodeViewModel { CanExpand: true } folder ||
            e.InitialPressMouseButton != MouseButton.Left || target != RowAt(ProjectFilesList.InputHitTest(e.GetPosition(ProjectFilesList))) ||
            Model?.Rows.Contains(drag.Row) != true) return;
        e.Handled = true;
        var copy = e.KeyModifiers.HasFlag(Platform.OsPlatform.IsMac ? KeyModifiers.Alt : KeyModifiers.Control);
        await RunFileActionAsync(PasteItem, new(drag.Root, drag.Entries, !copy), folder.Entry.RelativePath);
    }

    private void CancelDrag()
    {
        _target?.Classes.Remove("dropTarget");
        _target = null;
        var pointer = _drag?.Pointer;
        _drag = null;
        if (pointer is not null && pointer.Captured == ProjectFilesList) pointer.Capture(null);
    }
}
