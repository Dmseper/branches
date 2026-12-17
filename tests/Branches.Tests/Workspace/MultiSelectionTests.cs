using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.Platform;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;
using Branches.App.Views.Controls;

namespace Branches.Tests;

[Collection(nameof(PlatformCollection))]
public sealed class MultiSelectionTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("multi");
    private static RawInputModifiers Command => Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta
        ? RawInputModifiers.Meta : RawInputModifiers.Control;

    public void Dispose() => TestGit.DeleteDirectory(_root);

    private static async Task Until(Func<bool> ready)
    {
        for (var i = 0; i < 500 && !ready(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Assert.True(ready());
    }

    private static Point At(Window window, ListBox list, int i)
    {
        var row = list.ContainerFromIndex(i)!;
        return row.TranslatePoint(new Point(row.Bounds.Width * 0.65, Math.Min(12, row.Bounds.Height / 2)), window)!.Value;
    }

    private static void Click(Window window, ListBox list, int i, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var p = At(window, list, i);
        window.MouseDown(p, MouseButton.Left, modifiers);
        window.MouseUp(p, MouseButton.Left, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Select(Window window, ListBox list, int start = 0)
    {
        DesignSystemTests.Settle(window);
        Click(window, list, start);
        Click(window, list, start + 2, Command);
        Assert.Equal([start, start + 2], list.Selection.SelectedIndexes.Order());
        Click(window, list, start + 2, Command);
        Assert.Equal(start, Assert.Single(list.Selection.SelectedIndexes));
        Click(window, list, start);
        Click(window, list, start + 2, RawInputModifiers.Shift);
        Assert.Equal([start, start + 1, start + 2], list.Selection.SelectedIndexes.Order());
    }

    private static async Task AssertCopy(Window window, ListBox list, IEnumerable<string> lines)
    {
        await window.Clipboard!.SetTextAsync("before");
        window.KeyPress(Key.C, Command, default, null);
        Assert.Equal(string.Join(Environment.NewLine, lines), await window.Clipboard!.TryGetTextAsync());
        window.KeyPress(Key.Escape, RawInputModifiers.None, default, null);
        Assert.Empty(list.SelectedItems!);
        window.KeyPress(Key.A, Command, default, null);
        Assert.Equal(list.ItemCount, list.Selection.Count);
    }

    [AvaloniaFact]
    public async Task FilesCopyMoveAndTrashUseTheSelectedSet()
    {
        var repo = TestGit.CreateRepository(_root, "files");
        foreach (var name in new[] { "a.txt", "b.txt", "c.txt" }) File.WriteAllText(Path.Combine(repo, name), name);
        Directory.CreateDirectory(Path.Combine(repo, "dest"));
        Directory.CreateDirectory(Path.Combine(repo, "other"));
        var vm = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
            { Repositories = [repo], SelectedRepository = repo }), watchers: new FakeWatcherFactory());
        var window = new MainWindow(vm) { Width = 1150, Height = 760 };
        var view = window.ProjectFilesView;
        var list = view.FindControl<ListBox>("ProjectFilesList")!;
        var files = vm.ProjectFiles;
        int Index(string path) => files.Rows.ToList().FindIndex(r => r.Entry.RelativePath == path);
        void KeyStroke(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            list.Focus();
            window.KeyPress(key, modifiers, default, null);
        }
        window.Show();
        try
        {
            await Until(() => vm.Log.Rows.Count > 0);
            vm.ToggleLeftPanel(LeftPanelMode.Files);
            await Until(() => Index("c.txt") > 0);
            Select(window, list, Index("a.txt"));
            var names = new[] { "a.txt", "b.txt", "c.txt" };
            KeyStroke(Key.C, Command | RawInputModifiers.Shift);
            Assert.Equal(string.Join(Environment.NewLine, names.Select(n => Path.Combine(repo, n))), await window.Clipboard!.TryGetTextAsync());
            var p = At(window, list, Index("b.txt"));
            window.MouseDown(p, MouseButton.Right);
            window.MouseUp(p, MouseButton.Right);
            Assert.Equal(3, list.Selection.Count);
            Assert.True(list.ContextMenu!.IsOpen);
            Assert.False(view.FindControl<MenuItem>("RenameItem")!.IsEnabled);
            view.FindControl<MenuItem>("RelativePathItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            list.ContextMenu.Close();
            Assert.Equal(string.Join(Environment.NewLine, names), await window.Clipboard!.TryGetTextAsync());
            KeyStroke(Key.C, Command);
            Click(window, list, Index("dest"));
            KeyStroke(Key.V, Command);
            await Until(() => !files.IsApplying && Index("dest/c.txt") > 0);
            foreach (var name in names) Assert.Equal(name, File.ReadAllText(Path.Combine(repo, "dest", name)));
            Select(window, list, Index("a.txt"));
            KeyStroke(Key.X, Command);
            Click(window, list, Index("other"));
            KeyStroke(Key.V, Command);
            await Until(() => window.OwnedWindows.OfType<ChoiceDialog>().Any());
            window.OwnedWindows.OfType<ChoiceDialog>().Single().Close(0);
            await Until(() => !files.IsApplying && Index("other/c.txt") > 0);
            foreach (var name in names)
            {
                Assert.False(File.Exists(Path.Combine(repo, name)));
                Assert.Equal(name, File.ReadAllText(Path.Combine(repo, "other", name)));
            }
            Select(window, list, Index("other/a.txt"));
            var calls = new List<ProjectFileOperation>();
            view.ApplyOperationAsync = op => { calls.Add(op); return Task.FromResult(true); };
            KeyStroke(Key.Delete);
            await Until(() => window.OwnedWindows.OfType<ChoiceDialog>().Any());
            window.OwnedWindows.OfType<ChoiceDialog>().Single().Close(-1);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(calls);
            KeyStroke(Key.Delete);
            await Until(() => window.OwnedWindows.OfType<ChoiceDialog>().Any());
            window.OwnedWindows.OfType<ChoiceDialog>().Single().Close(0);
            await Until(() => calls.Count == 3);
            Assert.All(calls, op => Assert.Equal(ProjectFileAction.Trash, op.Action));
            Assert.Equal(names.Select(n => "other/" + n), calls.Select(c => c.Source!.RelativePath));
            calls.Clear();
            view.ApplyOperationAsync = op => { calls.Add(op); return Task.FromResult(calls.Count == 1); };
            KeyStroke(Key.Delete);
            await Until(() => window.OwnedWindows.OfType<ChoiceDialog>().Any());
            window.OwnedWindows.OfType<ChoiceDialog>().Single().Close(0);
            await Until(() => files.Error != null);
            Assert.Equal(2, calls.Count);
            Assert.Contains("1", files.Error);
            Assert.Contains("3", files.Error);
            KeyStroke(Key.A, Command);
            Assert.Equal(files.Rows.Count - 1, list.Selection.Count);
            KeyStroke(Key.Escape);
            Assert.Empty(list.SelectedItems!);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task GroupDragChecksConflictsBeforeWritingAndMovesTheWholeSelection()
    {
        var repo = TestGit.CreateRepository(_root, "drag");
        var dest = Directory.CreateDirectory(Path.Combine(repo, "dest")).FullName;
        var names = new[] { "a.txt", "b.txt", "c.txt" };
        foreach (var name in names) File.WriteAllText(Path.Combine(repo, name), name);
        File.WriteAllText(Path.Combine(dest, "c.txt"), "original");
        var vm = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
            { Repositories = [repo], SelectedRepository = repo }), watchers: new FakeWatcherFactory());
        var window = new MainWindow(vm) { Width = 1150, Height = 760 };
        var list = window.ProjectFilesView.FindControl<ListBox>("ProjectFilesList")!;
        var files = vm.ProjectFiles;
        int Index(string path) => files.Rows.ToList().FindIndex(r => r.Entry.RelativePath == path);
        void Drag(string source, string target, RawInputModifiers modifiers)
        {
            Select(window, list, Index(source));
            var point = At(window, list, Index(target));
            window.MouseDown(At(window, list, Index(source) + 1), MouseButton.Left);
            window.MouseMove(point, RawInputModifiers.LeftMouseButton | modifiers);
            window.MouseUp(point, MouseButton.Left, modifiers);
        }
        window.Show();
        try
        {
            await Until(() => vm.Log.Rows.Count > 0);
            vm.ToggleLeftPanel(LeftPanelMode.Files);
            await Until(() => Index("c.txt") > 0);
            var copy = OperatingSystem.IsMacOS() ? RawInputModifiers.Alt : RawInputModifiers.Control;
            Drag("a.txt", "dest", copy);
            await Until(() => window.OwnedWindows.OfType<BranchInputDialog>().Any());
            var prompt = window.OwnedWindows.OfType<BranchInputDialog>().Single();
            Assert.False(File.Exists(Path.Combine(dest, "a.txt")));
            prompt.FindControl<Button>("AcceptButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => !files.IsApplying && Index("dest/c (2).txt") > 0);
            Assert.Equal("original", File.ReadAllText(Path.Combine(dest, "c.txt")));
            Assert.Equal("c.txt", File.ReadAllText(Path.Combine(dest, "c (2).txt")));
            foreach (var name in names) Assert.True(File.Exists(Path.Combine(repo, name)));
            Directory.CreateDirectory(Path.Combine(repo, "empty"));
            await files.RefreshAsync();
            Drag("a.txt", "empty", RawInputModifiers.None);
            await Until(() => window.OwnedWindows.OfType<ChoiceDialog>().Any());
            window.OwnedWindows.OfType<ChoiceDialog>().Single().Close(0);
            await Until(() => !files.IsApplying && Index("empty/c.txt") > 0);
            foreach (var name in names)
            {
                Assert.False(File.Exists(Path.Combine(repo, name)));
                Assert.Equal(name, File.ReadAllText(Path.Combine(repo, "empty", name)));
            }
        }
        finally { window.Close(); }
    }

    [Fact]
    public void NestedSourcesAreProcessedOnce()
    {
        var entries = ProjectFilesView.TopEntries(_root, [new("abc/x", false), new("a/b/c", false), new("a", true), new("a/b", true)]);
        Assert.Equal(["abc/x", "a"], entries.Select(e => e.RelativePath));
    }

    [Theory]
    [InlineData(OsPlatform.Kind.Windows, @"\\wsl$\Ubuntu\home\User\Repo", true)]
    [InlineData(OsPlatform.Kind.Windows, @"C:\Repo", false)]
    [InlineData(OsPlatform.Kind.Linux, "/repo", true)]
    [InlineData(OsPlatform.Kind.MacOS, null, null)]
    public void BatchPathsUseTheProjectFileSystem(OsPlatform.Kind platform, string? root, bool? sensitive)
    {
        if (root is null)
        {
            root = Directory.CreateDirectory(_root).FullName;
            Directory.CreateDirectory(Path.Combine(root, "Docs"));
            sensitive = !OperatingSystem.IsWindows() && !Directory.Exists(Path.Combine(root, "docs"));
        }
        var previous = OsPlatform.Override;
        try
        {
            OsPlatform.Override = platform;
            var entries = ProjectFilesView.TopEntries(root, [new("Docs", true), new("docs/one.txt", false)]);
            Assert.Equal(sensitive == true ? 2 : 1, entries.Length);
            var reserved = ProjectFilesView.RelativePaths(root);
            reserved.Add("dest/A.txt");
            Assert.Equal(sensitive, reserved.Add("dest/a.txt"));
            Assert.Equal(!sensitive, reserved.Comparer.Equals("Docs/one.txt", "docs/one.txt"));
        }
        finally { OsPlatform.Override = previous; }
    }

    [AvaloniaFact]
    public async Task CommitSpaceAndCopyingHistoryHashesRespectSelectedRows()
    {
        var git = new FakeGitService { WorkingChangesFor = _ => Enumerable.Range(0, 3)
            .Select(i => new WorkingChange($"item-{i}.txt", '.', 'M')).ToArray() };
        var vm = new MainWindowViewModel(git, new MemorySettingsService(new AppSettings
            { Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath }));
        var window = new MainWindow(vm) { Width = 1200, Height = 780 };
        window.Show();
        try
        {
            await Until(() => vm.Log.Rows.Count >= 3);
            var log = window.CommitLogContent.FindControl<ListBox>("LogList")!;
            Select(window, log);
            window.KeyPress(Key.C, Command, default, null);
            Assert.Equal(string.Join(Environment.NewLine, git.LogCommits.Take(3).Select(c => c.Hash)), await window.Clipboard!.TryGetTextAsync());
            vm.ShowCommitPanel();
            await vm.CommitPanel.RefreshAsync();
            var list = window.FindControl<CommitPanelView>("CommitPanelView")!.FindControl<ListBox>("ChangesTree")!;
            Select(window, list, vm.CommitPanel.Rows.ToList().FindIndex(r => r.IsFile));
            Assert.Equal(3, vm.CommitPanel.CheckedFiles().Count);
            window.KeyPress(Key.Space, RawInputModifiers.None, default, null);
            Assert.Empty(vm.CommitPanel.CheckedFiles());
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("revision")]
    [InlineData("search")]
    [InlineData("compare")]
    [InlineData("details")]
    [InlineData("StashList")]
    [InlineData("ShelfList")]
    [InlineData("FilesList")]
    public async Task ReadOnlyListsCopySelectedRowsInOrder(string surface)
    {
        string[] names = ["aa.txt", "bb.txt", "cc.txt", "dd.txt"];
        Window window;
        ListBox list;
        if (surface == "revision")
        {
            window = new RevisionFilesWindow("", "", names, _ => null);
            list = window.FindControl<ListBox>("FilesList")!;
        }
        else if (surface == "search")
        {
            window = new ProjectSearchDialog();
            list = window.FindControl<ListBox>("Results")!;
            list.ItemsSource = names.Select(n => new ProjectFileEntry(n, false)).ToList();
        }
        else if (surface is "compare" or "details")
        {
            var details = new CommitDetailsView();
            window = surface == "compare" ? new CompareWindow() : new Window { Content = details, Width = 580, Height = 700 };
            var tree = (surface == "compare" ? (Control)window : details).FindControl<TreeList>("FilesTree")!;
            tree.Roots = names.Select(n => new FileNodeViewModel(n, new(ChangeKind.Modified, n))).ToArray();
            list = tree;
        }
        else
        {
            var panel = new StashPanelView();
            window = new Window { Content = panel, Width = 600, Height = 900 };
            list = panel.FindControl<ListBox>(surface)!;
            var member = new ProjectMember("repo", "repo", 0);
            list.ItemsSource = surface switch
            {
                "FilesList" => names.Select(n => new StashFileViewModel(new(ChangeKind.Modified, n), null)).ToList(),
                "ShelfList" => names.Select(n => new StashItemViewModel(member, new ShelfEntry(n, n, DateTimeOffset.Now, [], null), false)).ToList(),
                _ => names.Select((n, i) => new StashItemViewModel(member, new StashEntry(i, n, n, DateTimeOffset.Now), false)).ToList()
            };
        }
        window.Show();
        try
        {
            Select(window, list);
            await AssertCopy(window, list, names.Take(3));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ReviewMovesOnlySelectedNotesAndPersistsDeletion()
    {
        var store = new QuestionHistoryStore(_root);
        var history = new QuestionHistoryViewModel(store);
        history.Add(new("repo", [], "original"), true);
        var target = history.Current!;
        foreach (var name in new[] { "first", "second", "third", "fourth" })
            history.Add(new("repo", [new("path", "rev", "1")], name) { Question = "note " + name }, name == "first");
        var source = history.Current!;
        var panel = new QuestionsPanel { DataContext = history, IsWorkspace = true, IsVisible = true };
        var window = new Window { Width = 710, Height = 900, Content = panel };
        window.Show();
        try
        {
            var cards = panel.FindControl<ListBox>("QuestionCards")!;
            Select(window, cards);
            window.KeyPress(Key.C, Command, default, null);
            var markdown = await window.Clipboard!.TryGetTextAsync();
            Assert.Contains("note first", markdown);
            Assert.Contains("note third", markdown);
            Assert.DoesNotContain("note fourth", markdown);
            var move = panel.FindControl<Button>("MoveNotes")!;
            Assert.True(move.IsEffectivelyVisible);
            move.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.OwnedWindows.OfType<ChoiceDialog>().Single().Close(0);
            await Until(() => source.Items.Count == 1);
            Assert.Equal("fourth", source.Items.Single().Excerpt);
            var snapshot = store.Load().Single(r => r.Id == target.Id);
            Assert.Equal(["original", "first", "second", "third"], snapshot.Items.Select(i => i.Excerpt));
            Assert.Equal("rev", snapshot.Items[2].Locations.Single().Revision);
            history.Current = target;
            DesignSystemTests.Settle(window);
            Assert.Empty(cards.SelectedItems!);
            Click(window, cards, 0);
            Click(window, cards, 2, Command);
            window.KeyPress(Key.Delete, RawInputModifiers.None, default, null);
            window.OwnedWindows.OfType<ConfirmDialog>().Single().Close(true);
            await Until(() => target.Items.Count == 2);
            Assert.Equal(["first", "third"], store.Load().Single(r => r.Id == target.Id).Items.Select(i => i.Excerpt));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void StaleDestinationKeepsOriginalNotes()
    {
        var store = new QuestionHistoryStore(_root);
        var history = new QuestionHistoryViewModel(store);
        history.Add(new("repo", [], "target"), true);
        var target = history.Current!;
        history.Add(new("repo", [], "source"), true);
        var source = history.Current!;
        new QuestionHistoryViewModel(store).Lists.Single(l => l.Id == target.Id).Name = "changed";
        Assert.False(source.Transfer(source.Items.ToArray(), target));
        Assert.Equal("source", Assert.Single(source.Items).Excerpt);
        Assert.Equal("target", Assert.Single(target.Items).Excerpt);
        Assert.Equal("source", store.Load().Single(l => l.Id == source.Id).Items.Single().Excerpt);
    }

    [AvaloniaFact]
    public async Task HistoryCopiesTheSelectedListsWithoutGroupHeaders()
    {
        var history = new QuestionHistoryViewModel();
        foreach (var name in new[] { "alpha", "beta", "gamma", "delta" }) history.Add(new("repo", [], name), true);
        var vm = new MainWindowViewModel(new FakeGitService(), new MemorySettingsService(new AppSettings()));
        var window = new MainWindow(vm, history) { Width = 1200, Height = 780 };
        window.Show();
        try
        {
            vm.ToggleLeftPanel(LeftPanelMode.Questions);
            var list = window.FindControl<ListBox>("QuestionLists")!;
            Select(window, list, 1);
            await AssertCopy(window, list, history.NavigationRows.OfType<QuestionListViewModel>().Take(3).Select(l => l.ToMarkdown()));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void StaleSourceRejectsMoveAndDeleteUntilReloaded()
    {
        var store = new QuestionHistoryStore(_root);
        var history = new QuestionHistoryViewModel(store);
        history.Add(new("repo", [], "target"), true);
        var target = history.Current!;
        history.Add(new("repo", [], "source"), true);
        var source = history.Current!;
        var original = source.Items.Single();
        new QuestionHistoryViewModel(store).Lists.Single(l => l.Id == source.Id).Name = "new name";
        Assert.False(source.Transfer([original], target));
        Assert.Same(original, Assert.Single(source.Items));
        Assert.Equal("target", Assert.Single(target.Items).Excerpt);
        Assert.False(source.Transfer([original], null));
        Assert.Same(original, Assert.Single(source.Items));
        var fresh = new QuestionHistoryViewModel(store);
        var reloaded = fresh.Lists.Single(l => l.Id == source.Id);
        var destination = fresh.Lists.Single(l => l.Id == target.Id);
        Assert.Equal("new name", reloaded.Name);
        Assert.Equal("source", Assert.Single(reloaded.Items).Excerpt);
        Assert.Equal("target", Assert.Single(destination.Items).Excerpt);
        Assert.True(reloaded.Transfer(reloaded.Items.ToArray(), destination));
        Assert.Empty(reloaded.Items);
        Assert.Equal(["target", "source"], destination.Items.Select(i => i.Excerpt));
        var records = store.Load();
        Assert.Empty(records.Single(l => l.Id == source.Id).Items);
        Assert.Equal(["target", "source"], records.Single(l => l.Id == target.Id).Items.Select(i => i.Excerpt));
    }

    [AvaloniaFact]
    public async Task EmptySpaceMenuCopiesProjectRoot()
    {
        var repo = TestGit.CreateRepository(_root, "root-path");
        var vm = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
            { Repositories = [repo], SelectedRepository = repo }), watchers: new FakeWatcherFactory());
        var window = new MainWindow(vm) { Width = 1100, Height = 760 };
        window.Show();
        try
        {
            await Until(() => vm.Log.Rows.Count > 0);
            vm.ToggleLeftPanel(LeftPanelMode.Files);
            await Until(() => vm.ProjectFiles.Rows.Count >= 2);
            var view = window.ProjectFilesView;
            var list = view.FindControl<ListBox>("ProjectFilesList")!;
            DesignSystemTests.Settle(window);
            Click(window, list, 1);
            await window.Clipboard!.SetTextAsync("old");
            var point = list.TranslatePoint(new Point(70, list.Bounds.Height - 15), window)!.Value;
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            DesignSystemTests.Settle(window);
            Assert.True(list.ContextMenu!.IsOpen);
            Assert.Empty(list.SelectedItems!);
            view.FindControl<MenuItem>("CopyPathItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            list.ContextMenu.Close();
            Assert.Equal(repo, await window.Clipboard!.TryGetTextAsync());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void EditingSelectedBlankCardUpdatesMoveWithoutReselecting()
    {
        var history = new QuestionHistoryViewModel();
        history.Add(new("repo", [], "target"), true);
        history.Add(new("repo", [], "code"), true);
        var blank = new QuestionItem("", [], "");
        history.Add(blank, false);
        var panel = new QuestionsPanel { DataContext = history, IsWorkspace = true, IsVisible = true };
        var window = new Window { Width = 710, Height = 700, Content = panel };
        window.Show();
        try
        {
            DesignSystemTests.Settle(window);
            var cards = panel.FindControl<ListBox>("QuestionCards")!;
            var move = panel.FindControl<Button>("MoveNotes")!;
            Click(window, cards, 0);
            Click(window, cards, 1, Command);
            Assert.Equal(2, cards.Selection.Count);
            Assert.False(move.IsVisible);
            var editor = cards.ContainerFromIndex(1)!.GetVisualDescendants().OfType<TextBox>().Single();
            editor.Focus();
            foreach (var text in new[] { "ready", "", "again", "   " })
            {
                editor.Text = text;
                DesignSystemTests.Settle(window);
                Assert.Equal(text, blank.Question);
                Assert.Equal(2, cards.Selection.Count);
                Assert.Equal(!string.IsNullOrWhiteSpace(text), move.IsVisible);
            }
        }
        finally { window.Close(); }
    }
}
