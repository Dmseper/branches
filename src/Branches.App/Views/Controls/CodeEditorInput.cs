using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Branches.App.Localization;
using Branches.App.Platform;
using Branches.App.Services;

namespace Branches.App.Views.Controls;

/// <summary>Routes native text editing and undo to the document while the code rows retain their rendering and gutters.</summary>
internal sealed class CodeEditorInput
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(200);
    private readonly TextBox _input;
    private readonly Func<string?> _readText;
    private readonly Func<string> _readNewLine;
    private readonly Action<string> _writeText;
    private readonly Func<Task<bool>> _save;
    private readonly List<Target> _targets = [];
    private readonly DispatcherTimer _saveTimer = new();
    private Target? _active;
    private long _selectionVersion;
    private CodeInputPresenter? _presenter;
    private CodeEditorImeClient? _imeClient;
    private int _column;
    private bool _synchronizing;
    private bool _refreshQueued;
    private Vector? _revealCaretAt;
    private bool _saving;
    private long? _lastChange;
    private EditRange? _visibleRange;

    public CodeEditorInput(TextBox input, Func<string?> readText, Func<string> readNewLine, Action<string> writeText,
        Func<Task<bool>> save)
    {
        _input = input;
        _readText = readText;
        _readNewLine = readNewLine;
        _writeText = writeText;
        _save = save;
        input.TemplateApplied += (_, e) => _presenter = e.NameScope.Find<CodeInputPresenter>("PART_TextPresenter");
        input.Template = CodeInputPresenter.InputTemplate;
        input.PropertyChanged += OnInputChanged;
        input.LostFocus += (_, _) => _active?.Selection.HideEditorCaret();
        input.PastingFromClipboard += OnPastingFromClipboard;
        input.TextInputMethodClientRequested += OnImeClientRequested;
        input.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        _saveTimer.Tick += async (_, _) => await SavePendingAsync();
    }

    public void Attach(CodeSelection selection, Func<object?, int, int?> workingLine, bool restrictToVisible = false,
        Func<bool>? mappingReady = null)
    {
        var target = new Target(selection, workingLine, restrictToVisible, mappingReady);
        _targets.Add(target);
        selection.SelectionCommitted += (column, anchor, caret) => Select(target, column, anchor, caret);
        selection.RowsChanged += () => Refresh();
        selection.EditorCaretUpdated += () =>
        {
            if (_active?.Selection == selection) UpdateImeCaret();
        };
        if (selection.ContextMenu is { } menu) AddPasteItem(target, menu);
    }

    private void AddPasteItem(Target target, ContextMenu menu)
    {
        var item = new MenuItem { Name = "PasteCodeSelection", Header = L.T("common.paste") };
        Func<Task>? paste = null;
        menu.Opening += (_, e) =>
        {
            paste = PrepareContextPaste(target);
            if (paste is null) menu.Items.Remove(item);
            else
            {
                if (!menu.Items.Contains(item)) menu.Items.Insert(target.Selection.HasSelection ? 1 : 0, item);
                e.Cancel = false;
            }
        };
        item.Click += (_, _) =>
        {
            if (paste is not { } action) return;
            // Let the popup restore focus before moving it to the editable buffer.
            Dispatcher.UIThread.Post(async () => await action(), DispatcherPriority.Background);
        };
    }

    private Func<Task>? PrepareContextPaste(Target target)
    {
        var selection = target.Selection;
        var point = selection.TakeContextPoint();
        if (_readText() is not { } text || target.MappingReady?.Invoke() == false || !selection.IsVisible) return null;
        var version = _selectionVersion;
        if (point is not { } location)
            return _active == target && !_input.IsReadOnly ? PasteAtCaretAsync : null;
        if (selection.ContextSelectionAt(location) is not { } range ||
            !TryGetWorkingRange(target, range.Column, range.Anchor, range.Caret, out _, out _)) return null;
        var anchorRow = selection.RowAt(range.Anchor.Row);
        var caretRow = selection.RowAt(range.Caret.Row);
        return async () =>
        {
            if (!CanStillPaste() || !ReferenceEquals(anchorRow, selection.RowAt(range.Anchor.Row)) ||
                !ReferenceEquals(caretRow, selection.RowAt(range.Caret.Row))) return;
            Select(target, range.Column, range.Anchor, range.Caret);
            await PasteAsync();
        };

        bool CanStillPaste() => _selectionVersion == version && selection.IsVisible && _readText() == text && target.MappingReady?.Invoke() != false;

        async Task PasteAtCaretAsync()
        {
            if (!CanStillPaste() || _active != target || _input.IsReadOnly) return;
            _input.Focus(NavigationMethod.Pointer);
            await PasteAsync();
        }
    }

    public void Reset()
    {
        _lastChange = null;
        _saveTimer.Stop();
        Deactivate();
        Synchronize("");
    }

    public void Deactivate()
    {
        _selectionVersion++;
        _active?.Selection.HideEditorCaret();
        _active = null;
        _visibleRange = null;
        _revealCaretAt = null;
    }

    internal int? ActiveWorkingLine => _active is { } target && _input.IsFocused && _input.Text is { } text
        && (!target.RestrictToVisible || _visibleRange?.Contains(_input.CaretIndex) == true)
        ? WorkingTextLines.Locate(text, _input.CaretIndex).Line : null;

    public void MoveToLine(int number)
    {
        foreach (var target in _targets)
        {
            if (!target.Selection.IsVisible) continue;
            for (var column = 0; column < 2; column++)
            {
                var position = FindRow(target, column, number, 0);
                if (position is not { } caret) continue;
                Select(target, column, caret, caret);
                return;
            }
        }
    }

    private void Select(Target target, int column, CodeSelection.CodePosition anchor, CodeSelection.CodePosition caret)
    {
        if (_readText() is not { } text || target.MappingReady?.Invoke() == false) return;
        if (!TryGetWorkingRange(target, column, anchor, caret, out var startLine, out var endLine))
        {
            Deactivate();
            return;
        }

        _selectionVersion++;
        _active = target;
        _column = column;
        _visibleRange = target.RestrictToVisible ? FindVisibleRange(target, column, caret.Row, endLine, text) : null;
        Synchronize(text);
        _input.Focus(NavigationMethod.Pointer);
        var start = WorkingTextLines.OffsetAt(text, startLine, anchor.Offset);
        var end = WorkingTextLines.OffsetAt(text, endLine, caret.Offset);
        _input.CaretIndex = end;
        _input.SelectionStart = start;
        _input.SelectionEnd = end;
        UpdateInputAccess();
        Refresh(revealCaret: true);
    }

    private void Synchronize(string text)
    {
        _synchronizing = true;
        try
        {
            _input.NewLine = _readNewLine();
            if (_input.Text != text) _input.Text = text;
        }
        finally { _synchronizing = false; }
    }

    private void OnInputChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_synchronizing || _active is not { } target) return;
        if (e.Property == TextBox.TextProperty && _input.Text is { } text && _readText() is { } current && text != current)
        {
            if (target.RestrictToVisible && !AcceptVisibleEdit(current, text))
            {
                Synchronize(current);
                Refresh();
                return;
            }
            _writeText(text);
            _lastChange = Stopwatch.GetTimestamp();
            ScheduleSave();
        }
        if (e.Property == TextBox.TextProperty || e.Property == TextBox.CaretIndexProperty
            || e.Property == TextBox.SelectionStartProperty || e.Property == TextBox.SelectionEndProperty)
        {
            UpdateInputAccess();
            Refresh(revealCaret: true);
        }
    }

    private bool AcceptVisibleEdit(string current, string updated)
    {
        if (_visibleRange is not { } range) return false;
        var newEnd = range.End + updated.Length - current.Length;
        if (newEnd < range.Start || newEnd > updated.Length
            || !current.AsSpan(0, range.Start).SequenceEqual(updated.AsSpan(0, range.Start))
            || !current.AsSpan(range.End).SequenceEqual(updated.AsSpan(newEnd))) return false;
        _visibleRange = range with { End = newEnd };
        return true;
    }

    private void UpdateInputAccess()
    {
        _input.IsReadOnly = _active is { RestrictToVisible: true }
            && (_visibleRange is not { } range || !range.Contains(_input.CaretIndex)
                || !range.Contains(_input.SelectionStart) || !range.Contains(_input.SelectionEnd));
    }

    private void OnImeClientRequested(object? sender, TextInputMethodClientRequestedEventArgs e)
    {
        if (e.Client is not { } nativeClient) return;
        _imeClient ??= new CodeEditorImeClient(_input, nativeClient);
        e.Client = _imeClient;
        UpdateImeCaret();
    }

    private void UpdateImeCaret() => _imeClient?.UpdateCaret(_active?.Selection.GetEditorCaretBounds(_input));

    public void Refresh(bool revealCaret = false)
    {
        if (_active is not { } active) return;
        if (revealCaret) _revealCaretAt = active.Selection.ScrollOffset;
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _refreshQueued = false;
            if (_active is not { } target || !_input.IsFocused || _input.Text is not { } text || !target.Selection.IsVisible) return;
            if (target.MappingReady?.Invoke() == false) return;
            // A draft can finish rendering after the user scrolls away from the edited line.
            var scrollToCaret = _revealCaretAt == target.Selection.ScrollOffset;
            _revealCaretAt = null;
            var (line, offset) = WorkingTextLines.Locate(text, _input.CaretIndex);
            var caret = FindRow(target, _column, line, offset);
            if (caret is not { } position)
            {
                _visibleRange = null;
                UpdateInputAccess();
                target.Selection.HideEditorCaret();
                return;
            }
            if (target.RestrictToVisible)
            {
                _visibleRange = FindVisibleRange(target, _column, position.Row, line, text);
                UpdateInputAccess();
            }
            CodeSelection.CodePosition? anchor = null;
            if (_input.SelectionStart != _input.SelectionEnd)
            {
                var other = _input.CaretIndex == _input.SelectionStart ? _input.SelectionEnd : _input.SelectionStart;
                var (anchorLine, anchorOffset) = WorkingTextLines.Locate(text, other);
                anchor = FindRow(target, _column, anchorLine, anchorOffset);
            }
            target.Selection.ShowEditorSelection(_column, anchor, position, scrollToCaret);
        }, DispatcherPriority.Background);
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        if (_saving || _lastChange is not { } timestamp) return;
        _saveTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, (SaveDelay - Stopwatch.GetElapsedTime(timestamp)).TotalMilliseconds));
        _saveTimer.Start();
    }

    private async Task SavePendingAsync(bool force = false)
    {
        _saveTimer.Stop();
        if (_saving || (!force && _lastChange is null)) return;
        if (!force && _lastChange is { } timestamp && Stopwatch.GetElapsedTime(timestamp) < SaveDelay)
        {
            ScheduleSave();
            return;
        }
        _lastChange = null;
        _saving = true;
        try { await _save(); }
        catch (Exception ex) { AppLog.Write(ex); }
        finally
        {
            _saving = false;
            ScheduleSave();
        }
    }

    private async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.PageUp or Key.PageDown && _active is { } target &&
            Application.Current?.PlatformSettings?.HotkeyConfiguration is { } keymap)
        {
            var down = e.Key == Key.PageDown;
            if ((down ? keymap.PageDown : keymap.PageUp).Any(gesture => gesture.Matches(e)) &&
                target.Selection.ScrollPage(down))
            {
                _revealCaretAt = null;
                e.Handled = true;
                return;
            }
        }

        // Native single-character movement and deletion only need the formatted caret neighborhood.
        // Modified arrows can also map to line or document navigation on some platforms.
        var modified = (e.KeyModifiers & ~KeyModifiers.Shift) != KeyModifiers.None;
        if (!modified && e.Key is (Key.Home or Key.End) && TryMoveToLongLineBoundary(e)) return;
        if (e.Key is Key.Up or Key.Down or Key.Home or Key.End ||
            modified && e.Key is Key.Left or Key.Right or Key.Back or Key.Delete)
            _presenter?.PrepareNavigation();

        if (!OsPlatform.IsCommand(e.KeyModifiers)) return;
        if (e.Key == Key.A && _active is { RestrictToVisible: true })
        {
            if (_visibleRange is { } range)
            {
                _input.CaretIndex = range.End;
                _input.SelectionStart = range.Start;
                _input.SelectionEnd = range.End;
            }
            e.Handled = true;
            return;
        }
        if (e.Key != Key.S) return;
        e.Handled = true;
        await SavePendingAsync(force: true);
    }

    private bool TryMoveToLongLineBoundary(KeyEventArgs e)
    {
        if (_presenter is not { } presenter || Application.Current?.PlatformSettings is not { } settings) return false;
        var keymap = settings.HotkeyConfiguration;
        if (Matches(keymap.MoveCursorToTheStartOfDocument) || Matches(keymap.MoveCursorToTheEndOfDocument) ||
            Matches(keymap.MoveCursorToTheStartOfDocumentWithSelection) || Matches(keymap.MoveCursorToTheEndOfDocumentWithSelection))
            return false;

        var end = e.Key == Key.End;
        var move = Matches(end ? keymap.MoveCursorToTheEndOfLine : keymap.MoveCursorToTheStartOfLine);
        var select = !move && Matches(end ? keymap.MoveCursorToTheEndOfLineWithSelection : keymap.MoveCursorToTheStartOfLineWithSelection);
        if (!move && !select) return false;

        var caret = _input.CaretIndex;
        if (presenter.MoveToLongLineBoundary(caret, end) is not { } destination) return false;
        if (move) _input.SetCurrentValue(TextBox.CaretIndexProperty, destination);
        _input.SetCurrentValue(TextBox.SelectionStartProperty, select ? caret : destination);
        _input.SetCurrentValue(TextBox.SelectionEndProperty, destination);
        e.Handled = true;
        return true;

        bool Matches(IEnumerable<KeyGesture> gestures) => gestures.Any(gesture => gesture.Matches(e));
    }

    private async void OnPastingFromClipboard(object? sender, RoutedEventArgs e)
    {
        if (_active is null) return;
        e.Handled = true;
        await PasteAsync();
    }

    private async Task PasteAsync()
    {
        var selectionVersion = _selectionVersion;
        if (_input.IsReadOnly || TopLevel.GetTopLevel(_input)?.Clipboard is not { } clipboard) return;

        string? text;
        try { text = await clipboard.TryGetTextAsync(); }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or UnauthorizedAccessException or COMException)
        {
            AppLog.Write(ex);
            return;
        }

        // The same input and selection target can be reused for another working file during the clipboard read.
        if (string.IsNullOrEmpty(text) || _selectionVersion != selectionVersion || !_input.IsFocused || _input.IsReadOnly) return;
        _input.SelectedText = WorkingTextLines.NormalizeSeparators(text, _input.NewLine);
    }

    private static bool TryGetWorkingRange(Target target, int column, CodeSelection.CodePosition anchor,
        CodeSelection.CodePosition caret, out int anchorLine, out int caretLine)
    {
        anchorLine = target.WorkingLine(target.Selection.RowAt(anchor.Row), column) ?? 0;
        caretLine = target.WorkingLine(target.Selection.RowAt(caret.Row), column) ?? 0;
        if (anchorLine <= 0 || caretLine <= 0) return false;

        // A selection across collapsed diff context remains available to copy in the list.
        var expected = Math.Min(anchorLine, caretLine);
        for (var row = Math.Min(anchor.Row, caret.Row); row <= Math.Max(anchor.Row, caret.Row); row++)
        {
            if (target.WorkingLine(target.Selection.RowAt(row), column) is not { } line) return false;
            if (line != expected++) return false;
        }
        return true;
    }

    private static EditRange FindVisibleRange(Target target, int column, int row, int line, string text)
    {
        var start = Walk(-1);
        var end = Walk(1);
        return new(WorkingTextLines.OffsetAt(text, start, 0), WorkingTextLines.OffsetAt(text, end, int.MaxValue));

        int Walk(int direction)
        {
            var boundary = line;
            for (var index = row + direction; index >= 0 && index < target.Selection.RowCount; index += direction)
            {
                if (target.WorkingLine(target.Selection.RowAt(index), column) is not { } adjacent) continue;
                if (adjacent != boundary + direction) break;
                boundary = adjacent;
            }
            return boundary;
        }
    }

    private static CodeSelection.CodePosition? FindRow(Target target, int column, int line, int offset)
    {
        for (var row = 0; row < target.Selection.RowCount; row++)
            if (target.WorkingLine(target.Selection.RowAt(row), column) == line) return new(row, offset);
        return null;
    }

    private sealed record Target(CodeSelection Selection, Func<object?, int, int?> WorkingLine, bool RestrictToVisible,
        Func<bool>? MappingReady);

    private readonly record struct EditRange(int Start, int End)
    {
        public bool Contains(int offset) => offset >= Start && offset <= End;
    }
}
