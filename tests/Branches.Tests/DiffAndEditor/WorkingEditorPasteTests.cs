using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;
using Branches.App.Views.Controls;

namespace Branches.Tests;

public sealed class WorkingEditorPasteTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("working-editor-paste");

    public void Dispose() => TestGit.DeleteDirectory(_root);

    [AvaloniaTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task PasteUsesTheWorkingFilesLineEndingAndCanBeUndone(bool split, bool fromMenu)
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        TestGit.Run(repo, "config", "core.autocrlf", "false");
        var path = Path.Combine(repo, "file.txt");
        File.WriteAllText(path, "original\r\nexisting\nlast");
        TestGit.Run(repo, "commit", "-am", "original lines");

        const string working = "changed\r\nexisting\nlast";
        File.WriteAllText(path, working);
        var revision = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        var model = new DiffViewModel(new GitService(), repo,
            new DiffRequest(revision, new ChangedFile(ChangeKind.Modified, "file.txt"), WorkingTree: true), "HEAD")
        {
            AllowWorkingFileEdit = true,
            SideBySide = split
        };
        var window = new DiffWindow(model) { Width = 800, Height = 360 };
        window.Show();
        try
        {
            await UntilAsync(() => model.CanMapWorkingRows);
            DesignSystemTests.Settle(window);
            var list = window.FindControl<ListBox>(split ? "SplitList" : "UnifiedList")!;
            var first = Assert.Single(list.GetVisualDescendants().OfType<CodeText>(), code => code.IsEffectivelyVisible
                && string.Concat(code.Runs!.Select(run => run.Text)) == "changed");
            var point = first.TranslatePoint(new Point(2, first.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.True(window.FindControl<TextBox>("WorkingEditor")!.IsFocused);

            window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
            window.KeyTextInput(" typed");
            await UntilAsync(() => model.WorkingText == "changed typed\r\nexisting\nlast");
            const string clipboardText = " one\ntwo\rthree\r\nfour";
            var clipboard = Assert.IsAssignableFrom<IClipboard>(window.Clipboard);
            await clipboard.SetTextAsync(clipboardText);
            var modifier = TextBox.PasteGesture?.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
            if (fromMenu)
            {
                await UntilAsync(() => model.CanMapWorkingRows);
                DesignSystemTests.Settle(window);
                var oldLine = FindCode(list, "original");
                RightClick(window, oldLine, 2);
                Assert.False(list.ContextMenu!.IsOpen);
                PasteFromMenu(window, list, FindCode(list, "changed typed"), "changed typed".Length);
            }
            else window.KeyPress(Key.V, modifier, PhysicalKey.V, "v");

            await UntilAsync(() => model.WorkingText.Contains("four", StringComparison.Ordinal));
            const string pasted = "changed typed one\r\ntwo\r\nthree\r\nfour\r\nexisting\nlast";
            Assert.Equal(pasted, model.WorkingText);
            Assert.Equal(clipboardText, await clipboard.TryGetTextAsync());
            await UntilAsync(() => model.CanMapWorkingRows && !model.IsSaving && TestGit.HasFileText(path, pasted));
            DesignSystemTests.Settle(window);
            if (!fromMenu)
                DesignSnapshots.Save(window, "files", split ? "working-editor-paste-split.png" : "working-editor-paste-unified.png");

            window.KeyPress(Key.Z, modifier, PhysicalKey.Z, "z");
            const string beforePaste = "changed typed\r\nexisting\nlast";
            Assert.Equal(beforePaste, model.WorkingText);
            await UntilAsync(() => !model.IsSaving && TestGit.HasFileText(path, beforePaste));
            // The canonical diff refresh still uses the repository after the autosave writes the file.
            Assert.True(await model.SaveWorkingEditAsync());
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PasteMenuUsesTheClickedPositionOrSelectionInAWorkingFile(bool replaceSelection)
    {
        Directory.CreateDirectory(_root);
        const string filename = "example.txt";
        var path = Path.Combine(_root, filename);
        await File.WriteAllTextAsync(path, "left-right\r\nlast");
        var model = new FileViewViewModel(new ProjectFilesService(), _root, filename) { AllowWorkingFileEdit = true };
        await model.LoadAsync();
        var window = new FileViewWindow(model) { Width = 800, Height = 360 };
        window.Show();
        try
        {
            await UntilAsync(() => model.CanEditWorkingFile);
            DesignSystemTests.Settle(window);
            var list = Assert.Single(window.GetVisualDescendants().OfType<ListBox>());
            await window.Clipboard!.SetTextAsync("one\ntwo");
            var code = FindCode(list, "left-right");
            if (replaceSelection)
            {
                var start = PointAt(window, code, 5);
                var end = PointAt(window, code, 10);
                window.MouseDown(start, MouseButton.Left);
                window.MouseMove(end);
                window.MouseUp(end, MouseButton.Left);
            }
            PasteFromMenu(window, list, code, replaceSelection ? 7 : 5,
                replaceSelection ? "working-file-copy-paste-menu.png" : "working-file-paste-menu.png");

            var expected = replaceSelection ? "left-one\r\ntwo\r\nlast" : "left-one\r\ntworight\r\nlast";
            await UntilAsync(() => !model.IsSaving && TestGit.HasFileText(path, expected));
            Assert.Equal(expected, model.WorkingText);
            await model.WaitForWorkingSaveAsync();
        }
        finally { window.Close(); }
    }

    private static CodeText FindCode(ListBox list, string text) => Assert.Single(list.GetVisualDescendants().OfType<CodeText>(),
        code => code.IsEffectivelyVisible && string.Concat(code.Runs!.Select(run => run.Text)) == text);

    private static void RightClick(Window window, CodeText code, int offset)
    {
        var point = PointAt(window, code, offset);
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
    }

    private static Point PointAt(Window window, CodeText code, int offset)
    {
        var caret = code.GetCaretBounds(offset);
        return code.TranslatePoint(new Point(caret.X, caret.Center.Y), window)!.Value;
    }

    private static void PasteFromMenu(Window window, ListBox list, CodeText code, int offset, string? snapshot = null)
    {
        RightClick(window, code, offset);
        var menu = list.ContextMenu!;
        Assert.True(menu.IsOpen);
        var paste = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "PasteCodeSelection");
        Assert.True(paste.IsEnabled);
        if (snapshot is not null)
        {
            DesignSystemTests.Settle(window);
            DesignSnapshots.Save(TopLevel.GetTopLevel(paste)!, "files", snapshot);
        }
        paste.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingClipboardReadCannotPasteIntoAnotherWorkingFile(bool fromMenu)
    {
        Directory.CreateDirectory(_root);
        var first = await OpenModelAsync("first.txt", "first");
        var second = await OpenModelAsync("second.txt", "second");
        var viewer = new FileContentView { DataContext = first };
        var window = new Window { Content = viewer, Width = 800, Height = 360 };
        window.Show();
        try
        {
            FocusCode("first");
            var delayed = new DelayedText();
            var clipboard = Assert.IsAssignableFrom<IClipboard>(window.Clipboard);
            await clipboard.SetDataAsync(delayed);
            var modifier = TextBox.PasteGesture?.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
            if (fromMenu)
            {
                var list = Assert.Single(viewer.GetVisualDescendants().OfType<ListBox>());
                PasteFromMenu(window, list, FindCode(list, "first"), 2);
            }
            else window.KeyPress(Key.V, modifier, PhysicalKey.V, "v");
            await delayed.Reading.Task.WaitAsync(TimeSpan.FromSeconds(3));

            viewer.DataContext = second;
            FocusCode("second");
            delayed.Complete.SetResult("unexpected");
            await Task.Delay(300);
            Assert.Equal("second", second.WorkingText);
            Assert.Equal("second", await File.ReadAllTextAsync(Path.Combine(_root, "second.txt")));
        }
        finally { window.Close(); }

        async Task<FileViewViewModel> OpenModelAsync(string name, string contents)
        {
            await File.WriteAllTextAsync(Path.Combine(_root, name), contents);
            var model = new FileViewViewModel(new ProjectFilesService(), _root, name) { AllowWorkingFileEdit = true };
            await model.LoadAsync();
            Assert.True(model.CanEditWorkingFile);
            return model;
        }

        void FocusCode(string contents)
        {
            DesignSystemTests.Settle(window);
            var code = Assert.Single(viewer.GetVisualDescendants().OfType<CodeText>(), c =>
                c.IsEffectivelyVisible && string.Concat(c.Runs!.Select(run => run.Text)) == contents);
            var point = code.TranslatePoint(new Point(2, code.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.True(viewer.FindControl<TextBox>("WorkingEditor")!.IsFocused);
        }
    }

    private sealed class DelayedText : IAsyncDataTransfer, IAsyncDataTransferItem
    {
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<object?> Complete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IReadOnlyList<DataFormat> Formats => [DataFormat.Text];
        public IReadOnlyList<IAsyncDataTransferItem> Items => [this];
        public Task<object?> TryGetRawAsync(DataFormat format)
        {
            Reading.TrySetResult();
            return Complete.Task;
        }
        public void Dispose() { }
    }

    private static async Task UntilAsync(Func<bool> ready)
    {
        for (var attempt = 0; attempt < 300 && !ready(); attempt++) await Task.Delay(10);
        Assert.True(ready());
    }
}
