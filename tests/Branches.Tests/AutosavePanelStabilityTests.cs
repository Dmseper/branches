using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;
using Branches.App.Views.Controls;

namespace Branches.Tests;

public sealed class AutosavePanelStabilityTests : IAsyncDisposable
{
    private const string EditedName = "item-080.txt";
    private const int EditedLine = 140;
    private readonly string _root = TestGit.NewRoot("branches-autosave-panel");

    public ValueTask DisposeAsync() => new(Task.Run(() => TestGit.DeleteDirectory(_root)));

    [AvaloniaTheory]
    [InlineData(760, 480, false)]
    [InlineData(1200, 720, true)]
    public async Task EditingInFilesRetainsTheTreeViewportAndCaret(int width, int height, bool search)
    {
        var (repo, path) = PrepareFiles();
        var (window, model) = Open(repo, width, height);
        try
        {
            await Until(() => model.Log.Rows.Count > 0 && !model.IsBusy);
            model.ToggleLeftPanel(LeftPanelMode.Files);
            await Until(() => model.ProjectFiles.Rows.Count > 120 && !model.ProjectFiles.IsRefreshing);
            if (search)
            {
                model.ProjectFiles.SearchText = "item-";
                await model.ProjectFiles.SearchTask;
            }
            else
                await model.ProjectFiles.ToggleAsync(model.ProjectFiles.Rows.Single(row => row.Name == "folder"));

            var files = window.FindControl<ProjectFilesView>("ProjectFilesView")!.FindControl<ListBox>("ProjectFilesList")!;
            var node = model.ProjectFiles.Rows.Single(row => row.Name == EditedName);
            model.ProjectFiles.SelectedRow = node;
            files.ScrollIntoView(model.ProjectFiles.Rows.IndexOf(node));
            files.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Until(() => model.WorkingFile?.CanEditWorkingFile == true);

            var preview = window.FindControl<FileContentView>("InlineFilePreview")!;
            var lines = preview.FindControl<ListBox>("LinesList")!;
            await Until(() => lines.ItemCount >= EditedLine && lines.Bounds.Height > 0);
            DesignSystemTests.Settle(window);
            lines.ScrollIntoView(EditedLine - 1);
            await Until(() => lines.ContainerFromIndex(EditedLine - 1) is not null);
            Click(window, Assert.Single(lines.ContainerFromIndex(EditedLine - 1)!.GetVisualDescendants().OfType<CodeText>()));
            var editor = preview.FindControl<TextBox>("WorkingEditor")!;
            await Until(() => editor.IsFocused);
            var fileScroll = Scroll(files);
            var lineScroll = Scroll(lines);
            var fileOffset = fileScroll.Offset.Y;
            Assert.True(fileOffset > 0);
            var rowNotifications = 0;
            model.ProjectFiles.Rows.CollectionChanged += (_, _) => rowNotifications++;
            window.KeyTextInput("draft ");
            var caret = editor.CaretIndex;
            var expected = editor.Text;
            DesignSystemTests.Settle(window);
            var lineOffset = lineScroll.Offset.Y;
            DesignSnapshots.Save(window, "autosave", $"files-{width}-typing.png");

            await Until(() => model.WorkingFile is { HasUnsavedEdits: false, IsSaving: false } &&
                node.GitStatus == ProjectFileStatus.Modified && !model.ProjectFiles.IsRefreshing);
            await model.ProjectFiles.RefreshGitStatusAsync();
            if (search) await model.ProjectFiles.SearchTask;
            DesignSystemTests.Settle(window);

            Assert.Equal(expected, File.ReadAllText(path));
            Assert.Equal(0, rowNotifications);
            Assert.Same(node, model.ProjectFiles.SelectedRow);
            Assert.InRange(fileScroll.Offset.Y, fileOffset - 1, fileOffset + 1);
            Assert.InRange(lineScroll.Offset.Y, lineOffset - 1, lineOffset + 1);
            Assert.True(editor.IsFocused);
            Assert.Equal(caret, editor.CaretIndex);
            if (!search) Assert.True(model.ProjectFiles.Rows.Single(row => row.Name == "folder").IsExpanded);
            DesignSnapshots.Save(window, "autosave", $"files-{width}-saved.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task SavingIgnoreRulesUpdatesFilesWithoutMovingTheVisibleRows()
    {
        var (repo, _) = PrepareFiles();
        Directory.CreateDirectory(Path.Combine(repo, "hide-this"));
        var rules = Path.Combine(repo, ".gitignore");
        File.WriteAllText(rules, "# local rules\n");
        TestGit.Run(repo, "add", "--", ".gitignore");
        TestGit.Run(repo, "commit", "-m", "local rules");
        var (window, model) = Open(repo, 760, 480);
        try
        {
            await Until(() => model.Log.Rows.Count > 0 && !model.IsBusy);
            model.ToggleLeftPanel(LeftPanelMode.Files);
            await Until(() => model.ProjectFiles.Rows.Any(row => row.Name == "hide-this") && !model.ProjectFiles.IsRefreshing);
            var files = window.FindControl<ProjectFilesView>("ProjectFilesView")!.FindControl<ListBox>("ProjectFilesList")!;
            model.ProjectFiles.SelectedRow = model.ProjectFiles.Rows.Single(row => row.Name == ".gitignore");
            files.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Until(() => model.WorkingFile?.CanEditWorkingFile == true);
            var preview = window.FindControl<FileContentView>("InlineFilePreview")!;
            var lines = preview.FindControl<ListBox>("LinesList")!;
            DesignSystemTests.Settle(window);
            Click(window, Assert.Single(lines.ContainerFromIndex(0)!.GetVisualDescendants().OfType<CodeText>()));
            Scroll(files).Offset = new Vector(0, 1600);
            DesignSystemTests.Settle(window);
            var (anchor, anchorY) = FirstVisibleFile(files);
            Assert.StartsWith("item-", anchor.Name);
            var editor = preview.FindControl<TextBox>("WorkingEditor")!;
            Assert.True(editor.IsFocused);

            window.KeyPress(Key.Home, RawInputModifiers.None, PhysicalKey.Home, null);
            window.KeyTextInput("hide-this/");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            var caret = editor.CaretIndex;
            DesignSnapshots.Save(window, "autosave", "files-ignore-rules-typing.png");
            await Until(() => !model.ProjectFiles.IsRefreshing && !model.ProjectFiles.Rows.Any(row => row.Name == "hide-this"));
            DesignSystemTests.Settle(window);

            Assert.StartsWith("hide-this/\n", File.ReadAllText(rules));
            var (current, currentY) = FirstVisibleFile(files);
            Assert.Same(anchor, current);
            Assert.InRange(currentY, anchorY - 1, anchorY + 1);
            Assert.Equal(".gitignore", model.ProjectFiles.SelectedRow?.Name);
            Assert.True(editor.IsFocused);
            Assert.Equal(caret, editor.CaretIndex);
            DesignSnapshots.Save(window, "autosave", "files-ignore-rules-saved.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task EditingFromCommitRetainsTheChangesTreeAndDiffCaret(bool split, bool removeChange)
    {
        var (repo, path) = PrepareFiles();
        for (var i = 0; i < 120; i++)
        {
            if (i == 80) continue;
            File.WriteAllText(Path.Combine(repo, $"item-{i:D3}.txt"), "changed");
        }
        File.WriteAllText(path, File.ReadAllText(path).Replace($"line {EditedLine}\n", "existing change\n"));
        var (window, model) = Open(repo, 1200, 720);
        try
        {
            await Until(() => model.Log.Rows.Count > 0 && !model.IsBusy);
            model.ShowCommitPanel();
            await model.CommitPanel.RefreshAsync();
            await Until(() => model.CommitPanel.AllFiles.Count() == 120);
            var tree = window.FindControl<CommitPanelView>("CommitPanelView")!.FindControl<TreeView>("ChangesTree")!;
            var node = model.CommitPanel.AllFiles.Single(file => file.Change!.Path == EditedName);
            var selection = removeChange ? model.CommitPanel.AllFiles.Single(file => file.Change!.Path == "item-090.txt") : node;
            tree.SelectedItem = selection;
            tree.Focus();
            DesignSystemTests.Settle(window);
            var changesScroll = Scroll(tree);
            changesScroll.Offset = new Vector(0, 1550);
            DesignSystemTests.Settle(window);
            var changesOffset = changesScroll.Offset.Y;
            Assert.True(changesOffset > 0);
            var rebuilds = 0;
            model.CommitPanel.TreeChanged += (_, _) => rebuilds++;
            window.OpenWorkingDiff(node);

            var diff = Assert.Single(window.OwnedWindows.OfType<DiffWindow>());
            var viewModel = Assert.IsType<DiffViewModel>(diff.DataContext);
            viewModel.SideBySide = split;
            viewModel.FullFile = true;
            diff.Width = 900;
            diff.Height = 420;
            var list = diff.FindControl<ListBox>(split ? "SplitList" : "UnifiedList")!;
            await Until(() => !viewModel.IsLoading && viewModel.CanEditWorkingFile && list.ItemCount >= EditedLine);
            DesignSystemTests.Settle(diff);
            var rows = list.Items.OfType<DiffRow>().ToList();
            var index = rows.FindIndex(row => (row.Right?.Number ?? row.Line?.NewNumber) == EditedLine);
            Assert.True(index >= 0);
            list.ScrollIntoView(index);
            DesignSystemTests.Settle(diff);
            await Until(() => list.ContainerFromIndex(index) is not null);
            var code = Assert.Single(list.ContainerFromIndex(index)!.GetVisualDescendants().OfType<CodeText>(),
                item => item.SelectionColumn == (split ? 1 : 0));
            Click(diff, code);
            var editor = diff.FindControl<TextBox>("WorkingEditor")!;
            await Until(() => editor.IsFocused);
            var diffScroll = Scroll(list);
            if (removeChange)
            {
                diff.KeyPress(Key.Home, RawInputModifiers.None, PhysicalKey.Home, null);
                diff.KeyPress(Key.End, RawInputModifiers.Shift, PhysicalKey.End, null);
                diff.KeyTextInput($"line {EditedLine}");
            }
            else diff.KeyTextInput("draft ");
            var expected = viewModel.WorkingText;
            var caret = editor.CaretIndex;
            var screenshot = removeChange ? "commit-restored" : $"commit-{split}";
            DesignSystemTests.Settle(diff);
            var diffOffset = diffScroll.Offset.Y;
            DesignSnapshots.Save(diff, "autosave", $"{screenshot}-typing.png");
            await Until(() => !viewModel.HasUnsavedEdits && !viewModel.IsSaving && TestGit.HasFileText(path, expected));
            if (removeChange)
                // A watcher refresh may supersede another request. Wait for the visible result of autosave.
                await Until(() => model.CommitPanel.AllFiles.All(file => file.Change!.Path != EditedName));
            else
                await model.CommitPanel.RefreshAsync();
            DesignSystemTests.Settle(window);
            DesignSystemTests.Settle(diff);

            Assert.Equal(removeChange ? 1 : 0, rebuilds);
            if (!removeChange) Assert.Same(node, tree.SelectedItem);
            Assert.Equal(selection.Key, Assert.IsType<ChangeNodeViewModel>(tree.SelectedItem).Key);
            Assert.InRange(changesScroll.Offset.Y, changesOffset - 1, changesOffset + 1);
            Assert.InRange(diffScroll.Offset.Y, diffOffset - 1, diffOffset + 1);
            Assert.True(editor.IsFocused);
            Assert.Equal(caret, editor.CaretIndex);
            DesignSnapshots.Save(diff, "autosave", $"{screenshot}-saved.png");
            DesignSnapshots.Save(window, "autosave", $"{screenshot}-tree.png");
        }
        finally { window.Close(); }
    }

    private (string Repo, string Path) PrepareFiles()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        TestGit.Run(repo, "config", "core.autocrlf", "false");
        Directory.CreateDirectory(Path.Combine(repo, "folder"));
        File.WriteAllText(Path.Combine(repo, "folder", "leaf.txt"), "file in a folder");
        for (var i = 0; i < 120; i++) File.WriteAllText(Path.Combine(repo, $"item-{i:D3}.txt"), "initial");
        var path = Path.Combine(repo, EditedName);
        File.WriteAllText(path, string.Concat(Enumerable.Range(1, 280).Select(i => $"line {i}\n")));
        TestGit.Run(repo, "add", "--all");
        TestGit.Run(repo, "commit", "-m", "working fixture");
        return (repo, path);
    }

    private static (MainWindow Window, MainWindowViewModel Model) Open(string repo, int width, int height)
    {
        var model = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
        {
            Repositories = [repo], SelectedRepository = repo, Layout = new LayoutSettings { BranchesPanelWidth = 240 }
        }));
        var window = new MainWindow(model) { Width = width, Height = height };
        window.Show();
        return (window, model);
    }

    private static ScrollViewer Scroll(Control parent) => parent.GetVisualDescendants().OfType<ScrollViewer>().First();

    private static (ProjectFileNodeViewModel Row, double Y) FirstVisibleFile(ListBox list)
    {
        var viewport = Assert.IsType<ScrollContentPresenter>(Scroll(list).Presenter);
        var top = list.GetVisualDescendants().OfType<ListBoxItem>()
            .Select(item => (Item: item, Point: item.TranslatePoint(default, viewport)))
            .Where(row => row.Point is { } point && point.Y + row.Item.Bounds.Height > 0 && point.Y < viewport.Bounds.Height)
            .MinBy(row => row.Point!.Value.Y);
        return (Assert.IsType<ProjectFileNodeViewModel>(top.Item.DataContext), top.Point!.Value.Y);
    }

    private static void Click(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Assert.True(condition());
    }
}
