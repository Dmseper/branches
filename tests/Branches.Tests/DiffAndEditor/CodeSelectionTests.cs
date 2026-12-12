using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Platform;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;
using Branches.App.Views.Controls;

namespace Branches.Tests;

public sealed class CodeSelectionTests
{
    [AvaloniaTheory]
    [InlineData(1024, 700)]
    [InlineData(760, 480)]
    public async Task FilePreview_CopiesPartialLinesAndOriginalWhitespace(int width, int height)
    {
        var git = new FakeGitService { FileContentFor = (_, _) => new FileContent(false, false, ["pre\tпривет", "", "next line"]) };
        var preview = new FileViewViewModel(git, FakeGitService.RepoPath, "h01", new ChangedFile(ChangeKind.Modified, "a.cs"), false, 0, "commit")
        {
            ShowWhitespace = true
        };
        var window = new FileViewWindow(preview) { Width = width, Height = height };
        window.Show();
        try
        {
            await Until(() => preview.Rows.Count == 3, window);
            var list = Assert.Single(window.GetVisualDescendants().OfType<ListBox>());
            var start = At(window, Code(list, 0), 3);
            var end = At(window, Code(list, 2), 4);
            Drag(window, start, end);

            await CopyShortcut(window);
            Assert.Equal("\tпривет\n\nnext", await window.Clipboard!.TryGetTextAsync());
            DesignSnapshots.Save(window, "files", $"selection-{width}.png");

            await window.Clipboard!.SetTextAsync("old clipboard");
            window.MouseDown(end, MouseButton.Right);
            window.MouseUp(end, MouseButton.Right);
            Assert.True(list.ContextMenu!.IsOpen);
            var copy = Assert.Single(list.ContextMenu.Items.OfType<MenuItem>(), item => item.Name == "CopyCodeSelection");
            copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal("\tпривет\n\nnext", await window.Clipboard!.TryGetTextAsync());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FilePreview_AutoScrollKeepsTheSelectionAcrossVirtualizedRows()
    {
        var lines = Enumerable.Range(0, 150).Select(i => $"row {i}").ToArray();
        var git = new FakeGitService { FileContentFor = (_, _) => new FileContent(false, false, lines) };
        var preview = new FileViewViewModel(git, FakeGitService.RepoPath, "h01", new ChangedFile(ChangeKind.Modified, "a.cs"), false, 0, "commit");
        var window = new FileViewWindow(preview) { Width = 760, Height = 480 };
        window.Show();
        try
        {
            await Until(() => preview.Rows.Count == lines.Length, window);
            var list = Assert.Single(window.GetVisualDescendants().OfType<ListBox>());
            var scroll = Assert.Single(list.GetVisualDescendants().OfType<ScrollViewer>());
            var viewport = Assert.Single(scroll.GetVisualDescendants().OfType<ScrollContentPresenter>());
            var start = At(window, Code(list, 0), 4);
            var below = viewport.TranslatePoint(new Point(start.X, viewport.Bounds.Height - 2), window)!.Value;
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(below, RawInputModifiers.LeftMouseButton);
            await Until(() => scroll.Offset.Y > 40, window);

            // Leave the auto-scroll zone before measuring the target row, keeping the drag active.
            var middle = viewport.TranslatePoint(new Rect(viewport.Bounds.Size).Center, window)!.Value;
            window.MouseMove(middle, RawInputModifiers.LeftMouseButton);
            DesignSystemTests.Settle(window);

            var target = list.GetRealizedContainers().OfType<ListBoxItem>()
                .Single(row => row.TranslatePoint(new Point(0, row.Bounds.Height / 2), viewport) is { Y: >= 80 and < 100 });
            var index = list.IndexFromContainer(target);
            Assert.True(index > 4);
            var end = At(window, Code(list, index), lines[index].Length);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left);

            await CopyShortcut(window);
            Assert.Equal(string.Join('\n', new[] { "0" }.Concat(lines[1..(index + 1)])), await window.Clipboard!.TryGetTextAsync());
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Diff_CopiesCodeRowsWithoutHeadersOrMissingCells(bool split)
    {
        var git = new FakeGitService
        {
            DiffFor = _ => new DiffDocument(false,
            [
                new DiffHunk("@@ -1,3 +1,2 @@", 1, 1,
                [
                    new DiffLine(DiffLineKind.Removed, 1, null, "old line"),
                    new DiffLine(DiffLineKind.Removed, 2, null, "only old"),
                    new DiffLine(DiffLineKind.Added, null, 1, "new\tline"),
                    new DiffLine(DiffLineKind.Context, 3, 2, "shared")
                ]),
                new DiffHunk("@@ -10,1 +9,1 @@", 10, 9, [new DiffLine(DiffLineKind.Context, 10, 9, "tail")])
            ])
        };
        var diff = new DiffViewModel(git, FakeGitService.RepoPath, new DiffRequest("h01", new ChangedFile(ChangeKind.Modified, "a.cs")), "commit")
        {
            SideBySide = split
        };
        var window = new DiffWindow(diff) { Width = 900, Height = 480 };
        window.Show();
        try
        {
            await Until(() => diff.Document is not null, window);
            var list = window.FindControl<ListBox>(split ? "SplitList" : "UnifiedList")!;
            var start = split ? At(window, Code(list, 1, 1), 3) : At(window, Code(list, 1), 4);
            // In split view jump the divider while dragging; the other column must stay out of the selection.
            var end = split ? At(window, Code(list, 5), 4) : At(window, Code(list, 6), 2);
            Drag(window, start, end);

            await CopyShortcut(window);
            Assert.Equal(split ? "\tline\nshared\n" : "line\nonly old\nnew\tline\nshared\nta",
                await window.Clipboard!.TryGetTextAsync());
            DesignSnapshots.Save(window, "files", split ? "selection-diff-split.png" : "selection-diff-unified.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(900)]
    [InlineData(760)]
    public async Task IgnoringWhitespace_SplitDiffCopiesOriginalContextFromEachSide(int width)
    {
        var root = TestGit.NewRoot("Branches.DiffClipboard.Tests");
        var repo = TestGit.CreateRepository(root, "repo");
        const string file = "sample.cs";
        File.WriteAllText(Path.Combine(repo, file), "\treturn 1;\nold();\n");
        TestGit.Run(repo, "add", "--", file);
        TestGit.Run(repo, "commit", "-m", "old code");
        File.WriteAllText(Path.Combine(repo, file), "    return 1;\nupdated();\n");
        TestGit.Run(repo, "commit", "-am", "updated code");
        var head = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        var request = new DiffRequest(head, new ChangedFile(ChangeKind.Modified, file));
        var diff = new DiffViewModel(new GitService(), repo, request, "updated code") { ShowWhitespace = true };
        var window = new DiffWindow(diff) { Width = width, Height = 480 };
        window.Show();
        try
        {
            await Until(() => diff.SplitRows.Count != 0, window);
            var ignore = Assert.Single(window.GetVisualDescendants().OfType<ToggleButton>(),
                button => Equals(button.Content, L.T("diff.ignoreWhitespace")));
            var toggle = ignore.TranslatePoint(new Point(ignore.Bounds.Width / 2, ignore.Bounds.Height / 2), window)!.Value;
            window.MouseDown(toggle, MouseButton.Left);
            window.MouseUp(toggle, MouseButton.Left);
            await Until(() => diff.IgnoreWhitespace && !diff.IsLoading && diff.SplitRows.Count == 3, window);
            var list = window.FindControl<ListBox>("SplitList")!;
            Drag(window, At(window, Code(list, 1), 0), At(window, Code(list, 2), 0));
            await CopyShortcut(window);
            Assert.Equal("\treturn 1;\n", await window.Clipboard!.TryGetTextAsync());

            Drag(window, At(window, Code(list, 1, 1), 0), At(window, Code(list, 2, 1), 0));
            await CopyShortcut(window);
            Assert.Equal("    return 1;\n", await window.Clipboard!.TryGetTextAsync());
            DesignSnapshots.Save(window, "files", $"selection-diff-ignored-whitespace-{width}.png");

            diff.SideBySide = false;
            window.UpdateLayout();
            var unifiedList = window.FindControl<ListBox>("UnifiedList")!;
            Drag(window, At(window, Code(unifiedList, 1), 0), At(window, Code(unifiedList, 2), 0));
            await CopyShortcut(window);
            Assert.Equal("    return 1;\n", await window.Clipboard!.TryGetTextAsync());
        }
        finally
        {
            window.Close();
            TestGit.DeleteDirectory(root);
        }
    }

    [Fact]
    public void IgnoringWhitespace_DraftDiffUsesOriginalContextInBothColumns()
    {
        var request = new DiffRequest("deadbeef", new ChangedFile(ChangeKind.Modified, "sample.cs"), IgnoreWhitespace: true);
        var document = LiveWorkingDiff.Build(["\treturn 1;", "old();"], true, "    return 1;\nupdated();\n", request, default);
        var row = DiffRowBuilder.SideBySide(document)[1];

        Assert.Equal("\treturn 1;", row.LeftText);
        Assert.Equal("    return 1;", row.RightText);
    }

    [AvaloniaFact]
    public async Task SplitDiff_DragBeyondColumnScrollsAndCopiesNewlyRevealedTextFromThatColumn()
    {
        var oldLine = string.Concat(Enumerable.Range(0, 90).Select(i => $"{i:D2} "));
        var git = new FakeGitService
        {
            DiffFor = _ => new DiffDocument(false,
            [
                new DiffHunk("@@ -1 +1 @@", 1, 1,
                [
                    new DiffLine(DiffLineKind.Removed, 1, null, oldLine),
                    new DiffLine(DiffLineKind.Added, null, 1, "independent column")
                ])
            ])
        };
        var diff = new DiffViewModel(git, FakeGitService.RepoPath, new DiffRequest("h01", new ChangedFile(ChangeKind.Modified, "a.cs")), "commit");
        var window = new DiffWindow(diff) { Width = 900, Height = 480 };
        window.Show();
        try
        {
            await Until(() => diff.Document is not null, window);
            var list = window.FindControl<ListBox>("SplitList")!;
            var code = Code(list, 1);
            var clip = Assert.IsType<ScrollClip>(code.GetVisualParent());
            var edge = clip.TranslatePoint(new Point(clip.Bounds.Width, clip.Bounds.Height / 2), window)!.Value;
            var start = At(window, code, 3);
            const int endOffset = 80;
            var initialEnd = At(window, code, endOffset);
            Assert.True(initialEnd.X > edge.X);

            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(edge + new Vector(18, 0), RawInputModifiers.LeftMouseButton);
            await Until(() => window.HScroll.Offset > initialEnd.X - edge.X + 30, window);

            // Stop scrolling at the column edge before measuring the pointer position for the last character.
            window.MouseMove(edge - new Vector(clip.Bounds.Width / 2, 0), RawInputModifiers.LeftMouseButton);
            DesignSystemTests.Settle(window);
            var end = At(window, code, endOffset);
            Assert.InRange(end.X, edge.X - clip.Bounds.Width, edge.X);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left);

            await CopyShortcut(window);
            Assert.Equal(oldLine[3..endOffset], await window.Clipboard!.TryGetTextAsync());
        }
        finally { window.Close(); }
    }

    private static CodeText Code(ListBox list, int row, int column = 0) => list.ContainerFromIndex(row)!
        .GetVisualDescendants().OfType<CodeText>().Where(text => text.IsEffectivelyVisible).ElementAt(column);

    private static Point At(Window window, CodeText code, int offset) => code.TranslatePoint(
        new Point(code.TextLayout.HitTestTextPosition(offset).X + 0.1, code.Bounds.Height / 2), window)!.Value;

    private static void Drag(Window window, Point start, Point end)
    {
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task CopyShortcut(Window window)
    {
        await window.Clipboard!.SetTextAsync("old clipboard");
        var modifier = OsPlatform.IsMac ? RawInputModifiers.Meta : RawInputModifiers.Control;
        window.KeyPress(Key.C, modifier, PhysicalKey.C, "c");
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task Until(Func<bool> done, Window window)
    {
        for (var i = 0; i < 100 && !done(); i++) await Task.Delay(10);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.True(done());
    }
}
