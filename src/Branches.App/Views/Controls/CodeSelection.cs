using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Highlight;
using Branches.App.Localization;
using Branches.App.Platform;
using Branches.App.Services;
using Branches.App.Styles;

namespace Branches.App.Views.Controls;

/// <summary>Selection spans source positions, independently of the realized code rows and their visual formatting.</summary>
internal sealed class CodeSelection
{
    private readonly ListBox _list;
    private readonly Func<object?, int, string?> _readLine;
    private readonly DispatcherTimer _autoScroll = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private CodePosition? _anchor;
    private CodePosition _caret;
    private CodePosition? _editorCaret;
    private (CodeText Text, int Offset)? _realizedEditorCaret;
    private int _column;
    private Rect _columnBounds;
    private HorizontalScroll? _horizontalScroll;
    private IPointer? _pointer;
    private Point _lastPointerPosition;
    private Point? _contextPoint;
    private MenuFlyout? _selectionActions;

    public CodeSelection(ListBox list, Func<object?, int, string?> readLine)
    {
        _list = list;
        _readLine = readLine;
        // Keep keyboard focus on the list when its virtualized anchor row scrolls out of view.
        list.Focusable = true;
        list.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
        list.PointerCaptureLost += (_, _) => StopDrag();
        list.KeyDown += (_, e) => TryCopy(e);
        list.ItemsView.CollectionChanged += (_, _) =>
        {
            Clear();
            RowsChanged?.Invoke();
        };
        list.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty && !list.IsVisible) Clear();
        };
        list.LayoutUpdated += (_, _) =>
        {
            if (_pointer is not null) MoveCaret(_lastPointerPosition);
            else if (_anchor is not null || _editorCaret is not null) UpdateHighlights();
        };
        list.DetachedFromVisualTree += (_, _) => Clear();
        _autoScroll.Tick += (_, _) => ScrollWhileDragging();
    }

    public bool HasSelection => _list.IsEffectivelyVisible && _anchor is { } anchor && anchor != _caret;
    internal ContextMenu? ContextMenu => _list.ContextMenu;
    internal bool IsVisible => _list.IsEffectivelyVisible;
    internal Vector ScrollOffset => _list.Scroll?.Offset ?? default;
    internal int RowCount => _list.ItemsView.Count;
    internal object? RowAt(int row) => row >= 0 && row < RowCount ? _list.ItemsView[row] : null;
    internal event Action<int, CodePosition, CodePosition>? SelectionCommitted;
    internal event Action? RowsChanged;
    internal event Action? EditorCaretUpdated;

    internal Rect? GetEditorCaretBounds(Visual relativeTo) =>
        _realizedEditorCaret is { } caret && caret.Text.TransformToVisual(relativeTo) is { } transform
            ? caret.Text.GetCaretBounds(caret.Offset).TransformToAABB(transform)
            : null;

    internal void ShowEditorSelection(int column, CodePosition? anchor, CodePosition caret, bool scrollToCaret)
    {
        if (scrollToCaret && _list.ContainerFromIndex(caret.Row) is null) _list.ScrollIntoView(caret.Row);
        _column = column;
        _anchor = anchor;
        _caret = caret;
        _editorCaret = caret;
        if (scrollToCaret)
        {
            foreach (var (row, code) in RealizedCode())
            {
                if (row != caret.Row || code.SelectionColumn != column || ReadLine(row, code) is not { } line
                    || code.GetVisualParent() is not ScrollClip { Scroll: { } scroll } clip) continue;
                var x = code.TextLayout.HitTestTextPosition(DisplayOffset(line, caret.Offset)).X;
                if (x < scroll.Offset) scroll.Offset = x;
                else if (x > scroll.Offset + clip.Bounds.Width - 1) scroll.Offset = x - clip.Bounds.Width + 1;
                break;
            }
        }
        UpdateHighlights();
    }

    internal void HideEditorCaret()
    {
        _editorCaret = null;
        UpdateHighlights();
    }

    internal bool ScrollPage(bool down)
    {
        if (!IsVisible || FindScrollViewer() is not { } scroll) return false;
        if (down) scroll.PageDown();
        else scroll.PageUp();
        return true;
    }

    public MenuItem CreateCopyMenuItem()
    {
        var item = new MenuItem { Name = "CopyCodeSelection", Header = L.T("common.copy") };
        item.Click += async (_, _) => await CopyAsync();
        return item;
    }

    public void AddQuestionActions(ContextMenu menu, Func<bool> hasCurrentList, Action<bool> addQuestion)
    {
        MenuItem CreateItem(bool createNew)
        {
            var item = new MenuItem
            {
                Name = createNew ? "AddCodeQuestionToNew" : "AddCodeQuestion",
                Header = createNew ? L.T("questions.addToNew") : L.T("questions.addSelection")
            };
            item.Click += (_, _) => addQuestion(createNew);
            return item;
        }

        var current = CreateItem(createNew: false);
        var create = CreateItem(createNew: true);
        menu.Opening += (_, _) =>
        {
            UpdateItem(current, HasSelection && hasCurrentList());
            UpdateItem(create, HasSelection);
        };

        void UpdateItem(MenuItem item, bool show)
        {
            if (!show) menu.Items.Remove(item);
            else if (!menu.Items.Contains(item)) menu.Items.Add(item);
        }

        var flyoutCurrent = CreateItem(createNew: false);
        _selectionActions = new MenuFlyout
        {
            ShowMode = FlyoutShowMode.Transient,
            OverlayDismissEventPassThrough = true,
            VerticalOffset = 6,
            Items = { flyoutCurrent, CreateItem(createNew: true) }
        };
        _selectionActions.Opening += (_, _) => flyoutCurrent.IsVisible = hasCurrentList();
    }

    public bool TryCopy(KeyEventArgs e)
    {
        if (!HasSelection || !_list.IsKeyboardFocusWithin || e.Key != Key.C || !OsPlatform.IsCommand(e.KeyModifiers)) return false;
        e.Handled = true;
        _ = CopyAsync();
        return true;
    }

    public void Clear()
    {
        _selectionActions?.Hide();
        if (_anchor is null && _editorCaret is null) return;
        StopDrag();
        _anchor = null;
        _editorCaret = null;
        UpdateHighlights();
    }

    private (CodePosition Start, CodePosition End) Range => _anchor is { } anchor && anchor.CompareTo(_caret) > 0
        ? (_caret, anchor) : (_anchor ?? default, _caret);

    internal Point? TakeContextPoint()
    {
        var point = _contextPoint;
        _contextPoint = null;
        return point;
    }

    internal (int Column, CodePosition Anchor, CodePosition Caret)? ContextSelectionAt(Point point)
    {
        foreach (var (row, code) in RealizedCode())
        {
            if (ReadLine(row, code) is not { } line || GetClipBounds(code) is not { } bounds || !bounds.Contains(point)) continue;
            var position = PositionAt(row, code, line, bounds, point);
            var (start, end) = Range;
            return HasSelection && code.SelectionColumn == _column && position.CompareTo(start) >= 0 && position.CompareTo(end) <= 0
                ? (_column, _anchor!.Value, _caret)
                : (code.SelectionColumn, position, position);
        }
        return null;
    }

    private async Task CopyAsync()
    {
        if (!HasSelection || TopLevel.GetTopLevel(_list)?.Clipboard is not { } clipboard) return;
        var text = string.Join('\n', ReadSelectedRows().Select(row => row.Text));
        try { await clipboard.SetTextAsync(text); }
        catch (Exception ex) { AppLog.Write(ex); }
    }

    internal IEnumerable<SelectedCodeRow> ReadSelectedRows()
    {
        if (!HasSelection) yield break;
        var (start, end) = Range;
        for (var row = start.Row; row <= end.Row; row++)
        {
            var item = _list.ItemsView[row];
            if (_readLine(item, _column) is not { } line) continue;
            var left = row == start.Row ? Math.Min(start.Offset, line.Length) : 0;
            var right = row == end.Row ? Math.Min(end.Offset, line.Length) : line.Length;
            yield return new SelectedCodeRow(item, _column, line[left..right], row < end.Row || left < right);
        }
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Mouse) return;
        var kind = e.GetCurrentPoint(_list).Properties.PointerUpdateKind;
        _contextPoint = kind == PointerUpdateKind.RightButtonPressed ? e.GetPosition(_list) : null;
        if (kind != PointerUpdateKind.LeftButtonPressed) return;
        if (e.Source is Visual source && (source is ScrollBar || source.GetVisualAncestors().OfType<ScrollBar>().Any())) return;
        var point = e.GetPosition(_list);
        foreach (var (row, code) in RealizedCode())
        {
            if (ReadLine(row, code) is not { } line || GetClipBounds(code) is not { } bounds || !bounds.Contains(point)) continue;
            _column = code.SelectionColumn;
            _columnBounds = bounds;
            _horizontalScroll = (code.GetVisualParent() as ScrollClip)?.Scroll;
            _anchor = _caret = PositionAt(row, code, line, bounds, point);
            _lastPointerPosition = point;
            _pointer = e.Pointer;
            _list.SelectedIndex = row;
            _list.Focus(NavigationMethod.Pointer);
            e.Pointer.Capture(_list);
            UpdateHighlights();
            e.Handled = true;
            return;
        }
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, _pointer)) return;
        _lastPointerPosition = e.GetPosition(_list);
        MoveCaret(_lastPointerPosition);
        _autoScroll.Start();
        e.Handled = true;
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, _pointer) || e.InitialPressMouseButton != MouseButton.Left) return;
        MoveCaret(e.GetPosition(_list));
        StopDrag();
        e.Handled = true;
        if (_anchor is { } anchor) SelectionCommitted?.Invoke(_column, anchor, _caret);
        if (HasSelection) _selectionActions?.ShowAt(_list, showAtPointer: true);
    }

    private void StopDrag()
    {
        _autoScroll.Stop();
        var pointer = _pointer;
        _pointer = null;
        _horizontalScroll = null;
        if (pointer?.Captured == _list) pointer.Capture(null);
    }

    private void ScrollWhileDragging()
    {
        if (_pointer is null) return;
        var step = DesignResources.Get<double>("CodeLineHeight");
        if (_horizontalScroll is { IsNeeded: true } horizontal)
        {
            var margin = Math.Min(step / 2, _columnBounds.Width / 2);
            if (_lastPointerPosition.X < _columnBounds.Left + margin) horizontal.Offset -= step;
            else if (_lastPointerPosition.X > _columnBounds.Right - margin) horizontal.Offset += step;
        }

        var scroll = FindScrollViewer();
        var presenter = scroll?.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault();
        if (scroll is null || presenter?.TranslatePoint(default, _list) is not { } top) return;
        var edge = Math.Min(step / 2, presenter.Bounds.Height / 2);
        if (_lastPointerPosition.Y < top.Y + edge) scroll.LineUp();
        else if (_lastPointerPosition.Y > top.Y + presenter.Bounds.Height - edge) scroll.LineDown();
    }

    private ScrollViewer? FindScrollViewer() => _list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    private void MoveCaret(Point point)
    {
        var nearest = double.PositiveInfinity;
        var next = _caret;
        foreach (var (row, code) in RealizedCode())
        {
            if (code.SelectionColumn != _column || ReadLine(row, code) is not { } line || GetClipBounds(code) is not { } bounds) continue;
            var distance = Math.Max(bounds.Top - point.Y, Math.Max(0, point.Y - bounds.Bottom));
            if (distance >= nearest) continue;
            nearest = distance;
            _columnBounds = bounds;
            next = PositionAt(row, code, line, bounds, point);
        }
        _caret = next;
        UpdateHighlights();
    }

    private CodePosition PositionAt(int row, CodeText code, string line, Rect bounds, Point point)
    {
        var x = Math.Clamp(point.X, bounds.Left, bounds.Right);
        var local = _list.TranslatePoint(new Point(x, bounds.Center.Y), code) ?? default;
        var displayOffset = code.TextLayout.HitTestPoint(local).TextPosition;
        var displayStart = 0;
        for (var i = 0; i < line.Length; i++)
        {
            var width = line[i] == '\t' ? RunBuilder.TabWidth : 1;
            if (displayOffset - displayStart < (width + 1) / 2) return new CodePosition(row, i);
            displayStart += width;
        }
        return new CodePosition(row, line.Length);
    }

    private void UpdateHighlights()
    {
        var (start, end) = Range;
        _realizedEditorCaret = null;
        foreach (var (row, code) in RealizedCode(visibleOnly: HasSelection))
        {
            var line = ReadLine(row, code);
            int? caretOffset = _editorCaret is { } caret && caret.Row == row && code.SelectionColumn == _column && line is not null
                ? DisplayOffset(line, caret.Offset) : null;
            code.ShowCaret(caretOffset);
            if (caretOffset is { } offset && code.IsEffectivelyVisible) _realizedEditorCaret = (code, offset);
            if (!HasSelection || code.SelectionColumn != _column || row < start.Row || row > end.Row || line is null)
            {
                code.ShowSelection(0, 0, false);
                continue;
            }
            var left = row == start.Row ? DisplayOffset(line, start.Offset) : 0;
            var right = DisplayOffset(line, row == end.Row ? end.Offset : line.Length);
            code.ShowSelection(left, right - left, row < end.Row);
        }
        EditorCaretUpdated?.Invoke();
    }

    private static int DisplayOffset(string line, int offset)
    {
        offset = Math.Clamp(offset, 0, line.Length);
        var result = offset;
        foreach (var c in line.AsSpan(0, offset))
            if (c == '\t') result += RunBuilder.TabWidth - 1;
        return result;
    }

    private string? ReadLine(int row, CodeText code) => _readLine(_list.ItemsView[row], code.SelectionColumn);

    private Rect? GetClipBounds(CodeText code) => code.GetVisualParent() is ScrollClip clip && clip.TranslatePoint(default, _list) is { } point
        ? new Rect(point, clip.Bounds.Size) : null;

    private IEnumerable<(int Row, CodeText Code)> RealizedCode(bool visibleOnly = true)
    {
        foreach (var container in _list.GetRealizedContainers())
        {
            var row = _list.IndexFromContainer(container);
            if (row < 0 || row >= _list.ItemsView.Count) continue;
            foreach (var code in container.GetVisualDescendants().OfType<CodeText>())
                if (!visibleOnly || code.IsEffectivelyVisible) yield return (row, code);
        }
    }

    internal readonly record struct CodePosition(int Row, int Offset) : IComparable<CodePosition>
    {
        public int CompareTo(CodePosition other) => Row != other.Row ? Row.CompareTo(other.Row) : Offset.CompareTo(other.Offset);
    }

    internal readonly record struct SelectedCodeRow(object? Row, int Column, string Text, bool IncludesLine);
}
