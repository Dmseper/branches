using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Input.TextInput;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using Branches.App.Views.Controls;

namespace Branches.Tests;

public sealed class LongLineEditorInputTests
{
    [AvaloniaTheory]
    [InlineData("x")]
    [InlineData("日")]
    public void LongLineShapesBoundedEditingContext(string character)
    {
        var original = string.Concat(Enumerable.Repeat(character, 200_000));
        var (window, input) = OpenEditor(original);
        try
        {
            var insertion = original.Length / 2;
            input.CaretIndex = insertion;
            window.KeyTextInput("🚀");
            DesignSystemTests.Settle(window);
            var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
            var shapedLength = presenter.TextLayout.TextLines.SelectMany(line => line.TextRuns)
                .OfType<ShapedTextRun>().Sum(run => run.Length);
            Assert.Equal(original.Insert(insertion, "🚀"), input.Text);
            Assert.Equal(insertion + 2, input.CaretIndex);
            Assert.InRange(shapedLength, 1, 16_384);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void LongLineNavigationUsesDocumentCaretOffsets()
    {
        const string first = "first\r\n";
        var prefix = new string('a', 6_000) + "\t";
        var longLine = prefix + "🚀e\u0301" + new string('b', 6_000);
        var original = first + longLine + "\r\n" + longLine + "\r\nlast";
        var (window, input) = OpenEditor(original);
        try
        {
            var beforeEmoji = first.Length + prefix.Length;
            var nextLine = first.Length + longLine.Length + 2;
            input.CaretIndex = beforeEmoji;
            Press(Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(nextLine + prefix.Length, input.CaretIndex);
            Press(Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal(beforeEmoji, input.CaretIndex);
            Press(Key.Right, PhysicalKey.ArrowRight);
            Assert.Equal(beforeEmoji + 2, input.CaretIndex);
            Press(Key.Left, PhysicalKey.ArrowLeft);
            Assert.Equal(beforeEmoji, input.CaretIndex);
            Press(Key.End, PhysicalKey.End, RawInputModifiers.Shift);
            Assert.Equal(beforeEmoji, input.SelectionStart);
            Assert.Equal(nextLine - 2, input.SelectionEnd);
            Press(Key.Home, PhysicalKey.Home);
            Assert.Equal(first.Length, input.CaretIndex);
            Press(Key.End, PhysicalKey.End);
            Assert.Equal(nextLine - 2, input.CaretIndex);
            Press(Key.PageDown, PhysicalKey.PageDown);
            Press(Key.PageUp, PhysicalKey.PageUp);
            Assert.Equal(nextLine - 2, input.CaretIndex);
            Press(Key.Right, PhysicalKey.ArrowRight);
            Assert.Equal(nextLine, input.CaretIndex);
            Press(Key.Home, PhysicalKey.Home, RawInputModifiers.Control);
            Assert.Equal(0, input.CaretIndex);
            Press(Key.End, PhysicalKey.End, RawInputModifiers.Control);
            Assert.Equal(original.Length, input.CaretIndex);
            Assert.Equal(original, input.Text);
        }
        finally { window.Close(); }

        void Press(Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None) =>
            window.KeyPress(key, modifiers, physicalKey, null);
    }

    [AvaloniaFact]
    public void HorizontalEditingKeepsTheLongLineLayoutBounded()
    {
        var prefix = new string('x', 100_000);
        var original = prefix + "🚀" + new string('y', 100_000) + "\r\nlast";
        var (window, input) = OpenEditor(original);
        try
        {
            input.CaretIndex = prefix.Length;
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            Assert.Equal(prefix.Length + 2, input.CaretIndex);
            AssertBounded();

            window.KeyPress(Key.Left, RawInputModifiers.Shift, PhysicalKey.ArrowLeft, null);
            Assert.Equal("🚀", input.SelectedText);
            AssertBounded();
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            Assert.Equal(original.Remove(prefix.Length, 2), input.Text);

            input.Undo();
            input.CaretIndex = prefix.Length + 2;
            window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
            Assert.Equal(original.Remove(prefix.Length, 2), input.Text);
            AssertBounded();
        }
        finally { window.Close(); }

        void AssertBounded()
        {
            var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
            var shapedLength = presenter.TextLayout.TextLines.SelectMany(line => line.TextRuns)
                .OfType<ShapedTextRun>().Sum(run => run.Length);
            Assert.InRange(shapedLength, 1, 16_384);
        }
    }

    [AvaloniaTheory]
    [InlineData(Key.Home, PhysicalKey.Home, RawInputModifiers.None)]
    [InlineData(Key.End, PhysicalKey.End, RawInputModifiers.None)]
    [InlineData(Key.Home, PhysicalKey.Home, RawInputModifiers.Shift)]
    [InlineData(Key.End, PhysicalKey.End, RawInputModifiers.Shift)]
    public void LongLineBoundaryNavigationDoesNotShapeTheWholeLine(Key key, PhysicalKey physicalKey,
        RawInputModifiers modifiers)
    {
        const string previousLine = "short previous line\r\n";
        var line = "\t🚀" + new string('x', 200_000) + "e\u0301 \t";
        var original = previousLine + line + "\r\nshort next line";
        var (window, input) = OpenEditor(original);
        try
        {
            var caret = previousLine.Length + line.Length / 2;
            input.CaretIndex = caret;
            input.SelectionStart = caret - 2;
            input.SelectionEnd = caret;

            window.KeyPress(key, modifiers, physicalKey, null);

            var destination = previousLine.Length + (key == Key.End ? line.Length : 0);
            var selecting = modifiers == RawInputModifiers.Shift;
            Assert.Equal(selecting ? caret : destination, input.CaretIndex);
            Assert.Equal(selecting ? caret : destination, input.SelectionStart);
            Assert.Equal(destination, input.SelectionEnd);
            Assert.Equal(original, input.Text);
            var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
            Assert.Equal(destination, presenter.CaretIndex);
            var shapedLength = presenter.TextLayout.TextLines.SelectMany(textLine => textLine.TextRuns)
                .OfType<ShapedTextRun>().Sum(run => run.Length);
            Assert.InRange(shapedLength, 1, 16_384);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void LongLineSupportsImeTabAndUndoAtTheNativeCaret()
    {
        var original = new string('x', 36_000);
        const int insertion = 14_000;
        var (window, input) = OpenEditor(original);
        try
        {
            input.CaretIndex = insertion;
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            var withTab = original.Insert(insertion, "\t");
            Assert.Equal(withTab, input.Text);
            Assert.Equal(insertion + 1, input.CaretIndex);

            var request = new TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
            input.RaiseEvent(request);
            var ime = Assert.IsAssignableFrom<TextInputMethodClient>(request.Client);
            Assert.Equal(withTab, ime.SurroundingText);
            Assert.Equal(new TextSelection(insertion + 1, insertion + 1), ime.Selection);
            ime.SetPreeditText("にほんご", 2);
            DesignSystemTests.Settle(window);
            Assert.Equal(withTab, input.Text);
            Assert.True(ime.CursorRectangle.Height > 0);

            const string committed = "日本語 🚀";
            window.KeyTextInput(committed);
            Assert.Equal(withTab.Insert(insertion + 1, committed), input.Text);
            Assert.Equal(insertion + 1 + committed.Length, input.CaretIndex);
            window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
            Assert.Equal(withTab.Insert(insertion + 1, "日本語 "), input.Text);
            input.Undo();
            Assert.Equal(withTab.Insert(insertion + 1, committed), input.Text);
            input.Redo();
            Assert.Equal(withTab.Insert(insertion + 1, "日本語 "), input.Text);
        }
        finally { window.Close(); }
    }

    private static (Window Window, TextBox Input) OpenEditor(string text)
    {
        var input = new TextBox { Text = text, AcceptsReturn = true, AcceptsTab = true, Width = 1, Height = 1, Opacity = 0 };
        _ = new CodeEditorInput(input, () => input.Text, () => "\r\n", _ => { }, () => Task.FromResult(true));
        var window = new Window { Content = input };
        window.Show();
        Assert.True(input.Focus());
        return (window, input);
    }
}
