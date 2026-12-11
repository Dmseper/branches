using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Input.TextInput;
using Avalonia.VisualTree;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;
using Branches.App.Views.Controls;

namespace Branches.Tests;

public sealed class WorkingFileImeTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("working-file-ime");

    public void Dispose() => TestGit.DeleteDirectory(_root);

    [AvaloniaFact]
    public async Task FilePanelReportsTheVisibleCaretAfterHorizontalScrollAndKeepsNativeComposition()
    {
        const string fileName = "file.txt";
        var repository = TestGit.CreateRepository(_root, "repo");
        var line = "long line " + new string('x', 200);
        var document = string.Join('\n', Enumerable.Range(0, 200).Select(i => i == 190 ? line : $"line {i}"));
        await File.WriteAllTextAsync(Path.Combine(repository, fileName), document);
        var model = new FileViewViewModel(new ProjectFilesService(), repository, fileName) { AllowWorkingFileEdit = true };
        await model.LoadAsync();
        Assert.True(model.CanEditWorkingFile);
        var view = new FileContentView { DataContext = model };
        var window = new Window { Content = view, Width = 760, Height = 440 };
        window.Show();
        try
        {
            DesignSystemTests.Settle(window);
            var list = view.FindControl<ListBox>("LinesList")!;
            list.ScrollIntoView(190);
            DesignSystemTests.Settle(window);
            var code = Assert.Single(list.GetVisualDescendants().OfType<CodeText>(), item =>
                item.IsEffectivelyVisible && string.Concat(item.Runs!.Select(run => run.Text)) == line);
            var point = code.TranslatePoint(new Point(2, code.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            var editor = view.FindControl<TextBox>("WorkingEditor")!;
            Assert.True(editor.IsFocused);
            var request = new TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
            editor.RaiseEvent(request);
            var ime = Assert.IsAssignableFrom<TextInputMethodClient>(request.Client);

            window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
            for (var i = 0; i < 12; i++) window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
            DesignSystemTests.Settle(window);
            var scroll = Assert.IsType<ScrollClip>(code.GetVisualParent()).Scroll!;
            Assert.True(scroll.Offset > 24);
            var initial = editor.TranslatePoint(ime.CursorRectangle.Position, window)!.Value;
            var reportedAfterScroll = false;
            ime.CursorRectangleChanged += (_, _) => reportedAfterScroll = true;
            scroll.Offset -= 24;
            DesignSystemTests.Settle(window);

            var caret = code.TextLayout.HitTestTextPosition(line.Length - 12);
            var expected = code.TranslatePoint(caret.Position, window)!.Value;
            var actual = editor.TranslatePoint(ime.CursorRectangle.Position, window)!.Value;
            Assert.Equal(24, actual.X - initial.X, precision: 1);
            Assert.InRange(actual.X, expected.X - 1, expected.X + 1);
            Assert.InRange(actual.Y, expected.Y - 1, expected.Y + 1);
            Assert.True(reportedAfterScroll);

            var position = document.IndexOf(line, StringComparison.Ordinal) + line.Length - 12;
            Assert.Equal(new TextSelection(position, position), ime.Selection);
            Assert.Equal(document, ime.SurroundingText);
            ime.SetPreeditText("にほんご", 2);
            DesignSystemTests.Settle(window);
            Assert.Equal("にほんご", Assert.Single(editor.GetVisualDescendants().OfType<TextPresenter>()).PreeditText);
            Assert.Equal(document, model.WorkingText);
            ime.SetPreeditText(null);
            DesignSnapshots.Save(window, "files", "ime-caret-working-file.png");
        }
        finally { window.Close(); }
    }
}
