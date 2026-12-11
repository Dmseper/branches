using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Input.TextInput;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;
using Branches.App.Views.Controls;

namespace Branches.Tests;

public sealed class DiffEditorNavigationTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("working-diff-navigation");

    public void Dispose() => TestGit.DeleteDirectory(_root);

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NextChangeMovesTheActiveEditorToTheVisibleWorkingLine(bool split)
    {
        using var diff = await OpenDiffAsync(split, fullFile: true);
        diff.ClickFirstWorkingLine();

        diff.NextChange();
        diff.NextChange();
        DesignSystemTests.Settle(diff.Window);
        diff.AssertScrolledToSecondChange();
        DesignSnapshots.Save(diff.Window, "files", split ? "diff-navigation-split.png" : "diff-navigation-unified.png");
        diff.Window.KeyTextInput("edited ");

        Assert.Equal("first change", diff.Model.WorkingText.Split('\n')[0]);
        Assert.Equal("edited second change", diff.Model.WorkingText.Split('\n')[190]);
        Assert.True(diff.Editor.IsFocused);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImeUsesTheVisibleCaretAfterScrollingToAnotherHunk(bool split)
    {
        using var diff = await OpenDiffAsync(split, fullFile: true);
        diff.ClickFirstWorkingLine();
        var request = new TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
        diff.Editor.RaiseEvent(request);
        var ime = Assert.IsAssignableFrom<TextInputMethodClient>(request.Client);
        var updates = 0;
        ime.CursorRectangleChanged += (_, _) => updates++;

        diff.NextChange();
        diff.NextChange();
        diff.Window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
        DesignSystemTests.Settle(diff.Window);
        diff.AssertScrolledToSecondChange();

        var code = diff.WorkingCode("second change");
        var caret = code.TextLayout.HitTestTextPosition("second change".Length);
        var expected = code.TranslatePoint(caret.Position, diff.Window)!.Value;
        var actual = diff.Editor.TranslatePoint(ime.CursorRectangle.Position, diff.Window)!.Value;
        Assert.InRange(actual.X, expected.X - 1, expected.X + 1);
        Assert.InRange(actual.Y, expected.Y - 1, expected.Y + 1);
        Assert.True(updates > 0);
        DesignSnapshots.Save(diff.Window, "files", split ? "ime-caret-split.png" : "ime-caret-unified.png");
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeletionOnlyChangeReturnsFocusToTheList(bool split)
    {
        using var diff = await OpenDiffAsync(split, deleteSecondLine: true);
        diff.ClickFirstWorkingLine();

        diff.NextChange();
        diff.NextChange();
        DesignSystemTests.Settle(diff.Window);
        diff.Window.KeyTextInput("ignored ");

        Assert.Equal(diff.OriginalWorkingText, diff.Model.WorkingText);
        Assert.True(diff.List.IsKeyboardFocusWithin);
        Assert.False(diff.Editor.IsFocused);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnterFromTheListStartsEditingTheSelectedChange(bool split)
    {
        using var diff = await OpenDiffAsync(split);
        Assert.True(diff.List.Focus(NavigationMethod.Tab));

        diff.NextChange();
        diff.NextChange();
        DesignSystemTests.Settle(diff.Window);
        diff.Window.KeyTextInput("ignored ");
        Assert.Equal(diff.OriginalWorkingText, diff.Model.WorkingText);

        diff.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        diff.Window.KeyTextInput("edited ");

        Assert.Equal("edited second change", diff.Model.WorkingText.Split('\n')[190]);
        Assert.True(diff.Editor.IsFocused);
    }

    [AvaloniaTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task RestoringTheActiveHunkKeepsItsCaretAndAllowsTheNextEdit(bool split, bool fullFile)
    {
        using var diff = await OpenDiffAsync(split, fullFile: fullFile);
        diff.Window.Width = fullFile ? 1240 : 640;
        diff.Window.Height = fullFile ? 780 : 360;
        DesignSystemTests.Settle(diff.Window);
        diff.ClickFirstWorkingLine();
        diff.Window.KeyPress(Key.Home, RawInputModifiers.None, PhysicalKey.Home, null);
        diff.Window.KeyPress(Key.End, RawInputModifiers.Shift, PhysicalKey.End, null);
        diff.Window.KeyTextInput("line 1");

        Assert.StartsWith("line 1\n", diff.Model.WorkingText);
        await WaitForAsync(() => diff.Model.ChangeCount == 1 && !diff.Model.HasUnsavedEdits && !diff.Model.IsSaving
            && (fullFile || diff.Model.CanSelectHunks));
        DesignSystemTests.Settle(diff.Window);

        Assert.True(diff.Editor.IsFocused);
        Assert.False(diff.Editor.IsReadOnly);
        Assert.Equal("line 1".Length, diff.Editor.CaretIndex);
        Assert.Contains(diff.List.Items.OfType<DiffRow>(), row => (row.Right?.Number ?? row.Line?.NewNumber) == 1 && !row.IsChange);
        if (!fullFile)
        {
            Assert.Single(diff.Model.Document!.Hunks);
            Assert.Single(diff.List.Items.OfType<DiffRow>(), row => row.HasToggle);
            Assert.Single(diff.Model.Selection!.Toggles);
        }
        DesignSnapshots.Save(diff.Window, "files", $"restored-diff-caret-{(split ? "split" : "unified")}-{(fullFile ? "whole" : "grouped")}.png");

        diff.Window.KeyTextInput(" edited");
        var expected = diff.OriginalWorkingText.Replace("first change\n", "line 1 edited\n", StringComparison.Ordinal);
        Assert.Equal(expected, diff.Model.WorkingText);
        await WaitForAsync(() => !diff.Model.HasUnsavedEdits && !diff.Model.IsSaving);
        Assert.Equal(expected, await File.ReadAllTextAsync(diff.Path));

        static async Task WaitForAsync(Func<bool> condition)
        {
            for (var i = 0; i < 300 && !condition(); i++) await Task.Delay(10);
            Assert.True(condition());
        }
    }

    [AvaloniaFact]
    public async Task RetainedContextUsesBaseLineNumbersAfterAnEarlierInsertion()
    {
        using var diff = await OpenDiffAsync(split: true, leadingInsertion: true);
        diff.ClickFirstWorkingLine();
        diff.NextChange();
        diff.NextChange();
        DesignSystemTests.Settle(diff.Window);
        diff.Window.KeyPress(Key.End, RawInputModifiers.Shift, PhysicalKey.End, null);
        diff.Window.KeyTextInput("line 191");

        for (var i = 0; i < 300 && (!diff.Model.CanSelectHunks || diff.Model.ChangeCount != 1); i++) await Task.Delay(10);
        DesignSystemTests.Settle(diff.Window);

        var retained = Assert.Single(diff.Model.SplitRows, row => row.Right?.Number == 192);
        Assert.False(retained.IsChange);
        Assert.Equal(191, retained.Left?.Number);
        Assert.Equal("line 191", retained.Left?.Text);
        Assert.Equal("line 191", retained.Right?.Text);
        Assert.False(diff.Editor.IsReadOnly);
        Assert.Equal("first change", diff.Model.WorkingText.Split('\n')[0]);
    }

    [AvaloniaFact]
    public async Task AHiddenLineOutsideTheEditingRangeStaysCollapsedOnRerender()
    {
        using var diff = await OpenDiffAsync(split: true);
        diff.ClickFirstWorkingLine();
        diff.Editor.CaretIndex = diff.OriginalWorkingText.Length;
        diff.Model.ShowWhitespace = true;
        DesignSystemTests.Settle(diff.Window);

        Assert.True(diff.Editor.IsReadOnly);
        Assert.DoesNotContain(diff.Model.SplitRows, row => row.Right?.Number == 201);
        Assert.Equal(diff.OriginalWorkingText, diff.Model.WorkingText);
    }

    [AvaloniaTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task AutosavePreservesManualScrollWhileCaretIsOffscreen(bool split, bool revertFirstChange)
    {
        using var diff = await OpenDiffAsync(split, fullFile: true);
        if (revertFirstChange)
        {
            diff.Window.Width = 1240;
            diff.Window.Height = 780;
            DesignSystemTests.Settle(diff.Window);
        }
        diff.ClickFirstWorkingLine();
        var scroll = diff.List.GetVisualDescendants().OfType<ScrollViewer>().First();
        TaskCompletionSource<(int Line, double Y)> beforeSave = new(TaskCreationOptions.RunContinuationsAsynchronously);
        diff.Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(DiffViewModel.IsSaving) || !diff.Model.IsSaving || beforeSave.Task.IsCompleted) return;
            diff.List.ScrollIntoView(155);
            DesignSystemTests.Settle(diff.Window);
            DesignSnapshots.Save(diff.Window, "files", Frame("before"));
            beforeSave.SetResult(TopWorkingLine());
        };

        if (revertFirstChange)
        {
            diff.Window.KeyPress(Key.Home, RawInputModifiers.None, PhysicalKey.Home, null);
            diff.Window.KeyPress(Key.End, RawInputModifiers.Shift, PhysicalKey.End, null);
        }
        var draft = revertFirstChange ? "line 1" : "edited ";
        diff.Window.KeyTextInput(draft);

        var before = await beforeSave.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(before.Line > 100);
        Assert.True(await diff.Model.SaveWorkingEditAsync());
        DesignSystemTests.Settle(diff.Window);
        Assert.True(diff.Editor.IsFocused);
        Assert.Equal(draft.Length, diff.Editor.CaretIndex);
        Assert.StartsWith(draft, File.ReadAllText(diff.Path));
        var after = TopWorkingLine();
        Assert.Equal(before.Line, after.Line);
        Assert.InRange(after.Y, before.Y - 1, before.Y + 1);
        DesignSnapshots.Save(diff.Window, "files", Frame("after"));

        diff.Window.KeyPress(Key.Home, RawInputModifiers.None, PhysicalKey.Home, null);
        DesignSystemTests.Settle(diff.Window);
        Assert.Equal(0, diff.Editor.CaretIndex);
        Assert.Equal(1, TopWorkingLine().Line);

        (int Line, double Y) TopWorkingLine()
        {
            var candidates = diff.List.GetVisualDescendants().OfType<ListBoxItem>()
                .Select(item => (Line: item.DataContext is DiffRow row ? row.Right?.Number ?? row.Line?.NewNumber : null,
                    Y: item.TranslatePoint(default, scroll.Presenter!)?.Y))
                .Where(row => row.Line.HasValue && row.Y >= 0 && row.Y < scroll.Viewport.Height);
            var top = candidates.MinBy(row => row.Y);
            return (top.Line!.Value, top.Y!.Value);
        }

        string Frame(string state) => $"diff-offscreen-autosave-{(split ? "split" : "unified")}-{(revertFirstChange ? "wide" : "narrow")}-{state}.png";
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EditingACommitDiffKeepsTheWorkingRowInPlaceWhileHunkSelectionIsUnavailable(bool split)
    {
        using var diff = await OpenDiffAsync(split);
        Assert.True(diff.Model.CanSelectHunks);
        var originalY = WorkingRowY("first change");
        var layout = split ? "split" : "unified";
        DesignSnapshots.Save(diff.Window, "files", $"partial-commit-layout-{layout}-saved.png");

        try
        {
            // Set the draft without starting the input timer so the intermediate layout can be measured.
            const string editedLine = "edited first change";
            diff.Model.WorkingText = diff.OriginalWorkingText.Replace("first change", editedLine, StringComparison.Ordinal);
            for (var attempt = 0; attempt < 300 && diff.Model.CanSelectHunks; attempt++) await Task.Delay(10);
            Assert.False(diff.Model.CanSelectHunks);
            DesignSystemTests.Settle(diff.Window);
            Assert.InRange(WorkingRowY(editedLine), originalY - 1, originalY + 1);
            DesignSnapshots.Save(diff.Window, "files", $"partial-commit-layout-{layout}-draft.png");

            Assert.True(await diff.Model.SaveWorkingEditAsync());
            DesignSystemTests.Settle(diff.Window);
            Assert.True(diff.Model.CanSelectHunks);
            Assert.InRange(WorkingRowY(editedLine), originalY - 1, originalY + 1);
        }
        finally
        {
            // Finish the restoration before the fixture closes the window and removes its repository.
            diff.Model.WorkingText = diff.OriginalWorkingText;
            await diff.Model.SaveWorkingEditAsync();
        }

        double WorkingRowY(string text) => diff.WorkingCode(text).TranslatePoint(default, diff.List)!.Value.Y;
    }

    private async Task<OpenDiff> OpenDiffAsync(bool split, bool deleteSecondLine = false, bool fullFile = false, bool leadingInsertion = false)
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        TestGit.Run(repo, "config", "core.autocrlf", "false");
        var path = Path.Combine(repo, "file.txt");
        var lines = Enumerable.Range(1, 200).Select(i => $"line {i}").ToList();
        File.WriteAllText(path, string.Join('\n', lines) + "\n");
        TestGit.Run(repo, "commit", "-am", "200 lines");
        lines[0] = "first change";
        if (deleteSecondLine) lines.RemoveAt(190);
        else lines[190] = "second change";
        if (leadingInsertion)
        {
            lines[0] = "line 1";
            lines.Insert(0, "first change");
        }
        var working = string.Join('\n', lines) + "\n";
        File.WriteAllText(path, working);

        var head = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        var model = new DiffViewModel(new GitService(), repo,
            new DiffRequest(head, new ChangedFile(ChangeKind.Modified, "file.txt"), WorkingTree: true), "HEAD")
        {
            AllowWorkingFileEdit = true,
            SideBySide = split,
            FullFile = fullFile,
            Selection = new HunkSelection(null, _ => { })
        };
        var window = new DiffWindow(model) { Width = 800, Height = 360 };
        var diff = new OpenDiff(window, model, split, working, path);
        window.Show();
        try
        {
            for (var i = 0; i < 300 && !model.CanEditWorkingFile; i++) await Task.Delay(10);
            Assert.True(model.CanEditWorkingFile, model.ActionError ?? model.Error);
            Assert.Equal(2, model.ChangeCount);
            DesignSystemTests.Settle(window);
            return diff;
        }
        catch
        {
            diff.Dispose();
            throw;
        }
    }

    private sealed class OpenDiff(DiffWindow window, DiffViewModel model, bool split, string originalWorkingText, string path) : IDisposable
    {
        public DiffWindow Window => window;
        public DiffViewModel Model => model;
        public string OriginalWorkingText => originalWorkingText;
        public string Path => path;
        public TextBox Editor => window.FindControl<TextBox>("WorkingEditor")!;
        public ListBox List => window.FindControl<ListBox>(split ? "SplitList" : "UnifiedList")!;

        public void NextChange() => window.KeyPress(Key.F7, RawInputModifiers.None, PhysicalKey.F7, null);

        public void ClickFirstWorkingLine()
        {
            var code = WorkingCode("first change");
            var point = code.TranslatePoint(new Point(2, code.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.True(Editor.IsFocused);
        }

        public void AssertScrolledToSecondChange()
        {
            var viewport = Assert.Single(List.GetVisualDescendants().OfType<ScrollContentPresenter>());
            var visible = WorkingCodes().Where(code =>
            {
                var midpoint = code.TranslatePoint(new Point(0, code.Bounds.Height / 2), viewport)!.Value;
                return midpoint.Y > 0 && midpoint.Y < viewport.Bounds.Height;
            }).Select(CodeTextOf).ToArray();
            Assert.DoesNotContain("first change", visible);
            Assert.Contains("second change", visible);
        }

        public CodeText WorkingCode(string text) => Assert.Single(WorkingCodes(), code => CodeTextOf(code) == text);

        private IEnumerable<CodeText> WorkingCodes() => List.GetVisualDescendants().OfType<CodeText>()
            .Where(code => code.IsEffectivelyVisible && code.SelectionColumn == (split ? 1 : 0));

        private static string CodeTextOf(CodeText code) => string.Concat(code.Runs!.Select(run => run.Text));

        public void Dispose()
        {
            model.WorkingText = originalWorkingText;
            window.Close();
        }
    }
}
