using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Input.TextInput;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Services;
using Branches.App.Views.Controls;

namespace Branches.Tests;

public sealed class CodeEditorInputTests
{
    [AvaloniaFact]
    public void PageKeysScrollVisibleRowsWithoutMovingTheCaretOrShapingTheLongLine()
    {
        var lines = Enumerable.Range(1, 100).Select(line => $"line {line}").ToArray();
        lines[0] = new string('x', 100_000);
        var original = string.Join('\n', lines);
        var input = new TextBox { AcceptsReturn = true, Width = 1, Height = 1, Opacity = 0 };
        var rows = new ListBox { ItemsSource = Enumerable.Range(1, lines.Length).ToArray() };
        var editor = new CodeEditorInput(input, () => original, () => "\n", _ => { }, () => Task.FromResult(true));
        editor.Attach(new CodeSelection(rows, (row, _) => row is int line ? lines[line - 1] : null), (row, _) => row as int?);
        var window = new Window { Height = 360, Content = new Grid { Children = { rows, input } } };
        window.Show();
        try
        {
            DesignSystemTests.Settle(window);
            editor.MoveToLine(1);
            input.CaretIndex = 50_000;
            input.SelectionStart = 49_999;
            input.SelectionEnd = 50_000;
            DesignSystemTests.Settle(window);
            Assert.True(input.IsFocused);
            var scroll = Assert.Single(rows.GetVisualDescendants().OfType<ScrollViewer>());
            Assert.Equal(0, scroll.Offset.Y);

            window.KeyPress(Key.PageDown, RawInputModifiers.None, PhysicalKey.PageDown, null);
            DesignSystemTests.Settle(window);
            Assert.InRange(scroll.Offset.Y, scroll.Viewport.Height * 0.8, scroll.Viewport.Height * 1.2);
            Assert.Equal(50_000, input.CaretIndex);
            Assert.Equal("x", input.SelectedText);

            window.KeyPress(Key.PageUp, RawInputModifiers.None, PhysicalKey.PageUp, null);
            DesignSystemTests.Settle(window);
            Assert.Equal(0, scroll.Offset.Y);
            Assert.Equal(50_000, input.CaretIndex);
            Assert.Equal("x", input.SelectedText);
            var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
            var shaped = presenter.TextLayout.TextLines.SelectMany(line => line.TextRuns).OfType<ShapedTextRun>().Sum(run => run.Length);
            Assert.InRange(shaped, 1, 16_384);
        }
        finally
        {
            editor.Reset();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void LargeDocumentFormatsOnlyNearbyLinesAndKeepsNativeEditing()
    {
        const int rowCount = 42000;
        var rowsText = Enumerable.Range(1, rowCount).Select(line => $"{line:D5} line with enough text to match a large code document").ToArray();
        var original = string.Join("\r\n", rowsText);
        var model = original;
        var input = new TextBox { AcceptsReturn = true, Width = 1, Height = 1, Opacity = 0 };
        var rows = new ListBox { ItemsSource = Enumerable.Range(1, rowCount).ToArray() };
        var window = new Window { Content = new Grid { Children = { rows, input } } };
        var editor = new CodeEditorInput(input, () => model, () => "\r\n", text => model = text, () => Task.FromResult(true));
        editor.Attach(new CodeSelection(rows, (row, _) => row is int line ? rowsText[line - 1] : null), (row, _) => row as int?);
        var middle = original.IndexOf(rowsText[rowCount / 2], StringComparison.Ordinal);
        window.Show();
        try
        {
            DesignSystemTests.Settle(window);
            editor.MoveToLine(rowCount / 2 + 1);
            Assert.Equal(middle, input.CaretIndex);
            Assert.Equal(original, input.Text);
            var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
            Assert.InRange(presenter.TextLayout.TextLines.Count, 1, 99);

            var lineLength = rowsText[0].Length + 2;
            for (var i = 1; i <= 10; i++)
            {
                window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                Assert.Equal(middle + i * lineLength, input.CaretIndex);
            }
            for (var i = 9; i >= 0; i--)
            {
                window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
                Assert.Equal(middle + i * lineLength, input.CaretIndex);
            }
            for (var i = 1; i <= 10; i++)
            {
                window.KeyPress(Key.Down, RawInputModifiers.Shift, PhysicalKey.ArrowDown, null);
                Assert.Equal(middle, input.SelectionStart);
                Assert.Equal(middle + i * lineLength, input.SelectionEnd);
            }
            editor.MoveToLine(rowCount / 2 + 1);

            var imeRequest = new TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
            input.RaiseEvent(imeRequest);
            var ime = Assert.IsAssignableFrom<TextInputMethodClient>(imeRequest.Client);
            Assert.Equal(original, ime.SurroundingText);
            Assert.Equal(new TextSelection(middle, middle), ime.Selection);
            ime.SetPreeditText("にほんご", 2);
            DesignSystemTests.Settle(window);
            Assert.Equal("にほんご", presenter.PreeditText);
            Assert.True(ime.CursorRectangle.Height > 0);
            Assert.Equal(original, model);

            const string committed = "日本語 🚀";
            window.KeyTextInput(committed);
            Assert.Equal(original.Insert(middle, committed), model);
            Assert.Equal(middle + committed.Length, input.CaretIndex);

            window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
            Assert.Equal(middle + committed.Length - 2, input.CaretIndex);
            input.Undo();
            Assert.Equal(original, model);
            input.Redo();
            Assert.Equal(original.Insert(middle, committed), model);

            input.CaretIndex = model.Length;
            window.KeyTextInput("!");
            Assert.EndsWith(rowsText[^1] + "!", model);
            Assert.Equal(model.Length, input.CaretIndex);

            var end = model.Length - rowsText[^1].Length - 1;
            input.SelectionStart = middle;
            input.SelectionEnd = end;
            Assert.Equal(model[middle..end], input.SelectedText);
            window.KeyTextInput("replacement\r\n");
            Assert.Equal(original[..middle] + "replacement\r\n" + rowsText[^1] + "!", model);
            Assert.Equal(middle + "replacement\r\n".Length, input.CaretIndex);
        }
        finally
        {
            editor.Reset();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AutoSaveWaitsForTheLatestEditAndQueuesInputDuringAWrite()
    {
        var model = "";
        var input = new TextBox();
        var rows = new ListBox { ItemsSource = new[] { "line" } };
        var window = new Window { Content = new StackPanel { Children = { rows, input } } };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<(string Text, TimeSpan Delay)> saves = [];
        var lastInput = Stopwatch.GetTimestamp();
        var editor = new CodeEditorInput(input, () => model, () => "\n", text => model = text, async () =>
        {
            saves.Add((model, Stopwatch.GetElapsedTime(lastInput)));
            if (saves.Count == 1)
            {
                started.SetResult();
                await finishFirst.Task;
            }
            return true;
        });
        editor.Attach(new CodeSelection(rows, (row, _) => row as string), (_, _) => 1);
        window.Show();
        try
        {
            DesignSystemTests.Settle(window);
            editor.MoveToLine(1);
            Edit("first");
            Edit("second");
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("second", saves[0].Text);
            Assert.True(saves[0].Delay >= TimeSpan.FromMilliseconds(195));

            Edit("typed during save");
            await Task.Delay(240);
            Assert.Single(saves);
            finishFirst.SetResult();
            for (var i = 0; i < 300 && saves.Count < 2; i++) await Task.Delay(10);
            Assert.Collection(saves, saved => Assert.Equal("second", saved.Text),
                saved => Assert.Equal("typed during save", saved.Text));
        }
        finally
        {
            finishFirst.TrySetResult();
            editor.Reset();
            window.Close();
        }

        void Edit(string text)
        {
            lastInput = Stopwatch.GetTimestamp();
            input.Text = text;
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(1000)]
    public void EditsCannotChangeCollapsedLinesThroughTheNativeTextInput(int hiddenLineCount)
    {
        var hiddenLines = string.Concat(Enumerable.Repeat("hidden\n", hiddenLineCount));
        var original = "visible\n" + hiddenLines + "last";
        var model = original;
        var input = new TextBox();
        var rows = new ListBox { ItemsSource = new[] { 1, hiddenLineCount + 2 } };
        var window = new Window { Content = new StackPanel { Children = { rows, input } } };
        var editor = new CodeEditorInput(input, () => model, () => "\n", text => model = text, () => Task.FromResult(true));
        editor.Attach(new CodeSelection(rows, (row, _) => row?.ToString()), (row, _) => row as int?, restrictToVisible: true);
        window.Show();
        try
        {
            DesignSystemTests.Settle(window);
            editor.MoveToLine(1);
            input.Text = "visible\nchanged\n" + hiddenLines["hidden\n".Length..] + "last";
            Assert.Equal(original, model);
            Assert.Equal(model, input.Text);

            input.Text = "edited\n" + hiddenLines + "last";
            Assert.Equal("edited\n" + hiddenLines + "last", model);
        }
        finally
        {
            editor.Reset();
            window.Close();
        }
    }

    [Fact]
    public async Task SavingAgainUsesTheLastSavedBytesAndProtectsExternalChanges()
    {
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "file.txt");
        await File.WriteAllTextAsync(path, "before\r\n");
        var original = await WorkingFileEdit.OpenAsync(folder.Path, "file.txt", CancellationToken.None);
        var first = await original.SaveAsync("first\r\n");
        var second = await first.SaveAsync("second\r\n");
        Assert.Equal("second\r\n", await File.ReadAllTextAsync(path));

        await File.WriteAllTextAsync(path, "external\r\n");
        await Assert.ThrowsAsync<IOException>(() => second.SaveAsync("draft\r\n"));
        Assert.Equal("external\r\n", await File.ReadAllTextAsync(path));
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("branches-autosave-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
