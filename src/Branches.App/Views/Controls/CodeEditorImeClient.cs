using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.TextInput;

namespace Branches.App.Views.Controls;

/// <summary>Keeps native text editing on the hidden TextBox and places the IME at the painted caret.</summary>
internal sealed class CodeEditorImeClient : TextInputMethodClient
{
    private readonly TextBox _input;
    private readonly TextInputMethodClient _native;
    private Rect? _caret;

    internal CodeEditorImeClient(TextBox input, TextInputMethodClient native)
    {
        _input = input;
        _native = native;
        // The adapter and the native client both belong to the same TextBox for its entire lifetime.
        native.CursorRectangleChanged += (_, _) => RaiseCursorRectangleChanged();
        native.TextViewVisualChanged += (_, _) => RaiseTextViewVisualChanged();
        native.SurroundingTextChanged += (_, _) => RaiseSurroundingTextChanged();
        native.SelectionChanged += (_, _) => RaiseSelectionChanged();
        native.ResetRequested += (_, _) => RequestReset();
        native.InputPaneActivationRequested += (_, _) => RaiseInputPaneActivationRequested();
    }

    public override Visual TextViewVisual => _input;
    public override Rect CursorRectangle => _caret ?? _native.CursorRectangle;
    public override bool SupportsPreedit => _native.SupportsPreedit;
    public override bool SupportsSurroundingText => _native.SupportsSurroundingText;
    public override string SurroundingText => _native.SurroundingText;

    public override TextSelection Selection
    {
        get => _native.Selection;
        set => _native.Selection = value;
    }

    public override void SetPreeditText(string? preeditText) => _native.SetPreeditText(preeditText);
    public override void SetPreeditText(string? preeditText, int? cursorPos) => _native.SetPreeditText(preeditText, cursorPos);
    public override void ExecuteContextMenuAction(ContextMenuAction action) => _native.ExecuteContextMenuAction(action);

    internal void UpdateCaret(Rect? caret)
    {
        if (_caret == caret) return;
        _caret = caret;
        RaiseCursorRectangleChanged();
    }
}
