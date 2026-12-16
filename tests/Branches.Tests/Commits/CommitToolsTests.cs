using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

public sealed class DeleteUntrackedIntegrationTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("delete-untracked");
    public void Dispose() => TestGit.DeleteDirectory(_root);

    [Fact]
    public async Task DeletesOnlyLiteralSelectedUntrackedFiles_AndProtectsTrackedStagedAndIgnoredFiles()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        File.WriteAllText(Path.Combine(repo, ".gitignore"), "ignored.txt\n");
        TestGit.Run(repo, "add", ".gitignore");
        TestGit.Run(repo, "commit", "-m", "ignore");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "tracked local edits");
        foreach (var name in new[] { "new [x].txt", "new x.txt", "staged.txt", "ignored.txt" })
            File.WriteAllText(Path.Combine(repo, name), name);
        TestGit.Run(repo, "add", "staged.txt");
        Directory.CreateDirectory(Path.Combine(repo, "nested"));
        File.WriteAllText(Path.Combine(repo, "nested", "remove.txt"), "remove");
        File.WriteAllText(Path.Combine(repo, "nested", "keep.txt"), "keep");
        var git = new GitService();
        await git.DeleteUntrackedFilesAsync(repo, ["new [x].txt", "nested/remove.txt", "file.txt", "staged.txt", "ignored.txt"]);
        Assert.False(File.Exists(Path.Combine(repo, "new [x].txt")));
        Assert.False(File.Exists(Path.Combine(repo, "nested", "remove.txt")));
        Assert.True(File.Exists(Path.Combine(repo, "new x.txt")));
        Assert.True(File.Exists(Path.Combine(repo, "nested", "keep.txt")));
        Assert.Equal("tracked local edits", File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.True(File.Exists(Path.Combine(repo, "staged.txt")));
        Assert.True(File.Exists(Path.Combine(repo, "ignored.txt")));
        Assert.Contains(await git.GetWorkingChangesAsync(repo), c => c.Path == "staged.txt" && c.IsStaged);
    }

    [Fact]
    public async Task EmptySelection_DoesNotCleanOtherFiles()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        File.WriteAllText(Path.Combine(repo, "keep.txt"), "keep");
        await new GitService().DeleteUntrackedFilesAsync(repo, []);
        Assert.True(File.Exists(Path.Combine(repo, "keep.txt")));
    }
}

public sealed class CommitToolsUiTests
{
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Invoke(object target, string method) => target.GetType()
        .GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, [null, new System.ComponentModel.CancelEventArgs()]);

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 250 && !done(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
        Dispatcher.UIThread.RunJobs();
        Assert.True(done());
    }

    private static async Task<(MainWindow Window, MainWindowViewModel Vm)> Open(IGitService git, AppSettings settings,
        ISettingsService? storage = null)
    {
        var vm = new MainWindowViewModel(git, storage ?? new MemorySettingsService(settings));
        var window = new MainWindow(vm) { Width = 1200, Height = 780 };
        window.Show();
        await Until(() => vm.Log.Rows.Count > 0);
        vm.ShowCommitPanel();
        await vm.CommitPanel.RefreshAsync();
        window.UpdateLayout();
        return (window, vm);
    }

    private static AppSettings FakeSettings() => new()
    {
        Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath
    };

    [AvaloniaTheory]
    [InlineData(300)]
    [InlineData(180)]
    public async Task SelectorIsAboveCommitFiles_CompactAndVisibleAtMinimumPanelWidth(int panelWidth)
    {
        var git = new FakeGitService { WorkingChangesFor = _ => [new("file.txt", '.', 'M'), new("new.txt", '?', '?')] };
        var settings = FakeSettings();
        settings.Layout.BranchesPanelWidth = panelWidth;
        var storage = new CountingSettingsService(settings);
        var (window, vm) = await Open(git, settings, storage);
        try
        {
            var panel = window.FindControl<CommitPanelView>("CommitPanelView")!;
            var selector = panel.FindControl<PreviewWindowSelector>("WindowSelector")!;
            var tree = panel.FindControl<ListBox>("ChangesTree")!;
            var position = selector.TranslatePoint(new Point(), panel)!.Value;
            var treePosition = tree.TranslatePoint(new Point(), panel)!.Value;
            Assert.True(selector.IsEffectivelyVisible);
            Assert.Equal(32, selector.Bounds.Height);
            Assert.InRange(position.X + selector.Bounds.Width, 0, panel.Bounds.Width + 0.5);
            Assert.True(position.Y + selector.Bounds.Height <= treePosition.Y);
            var saves = storage.Saves;
            selector.FindControl<MenuItem>("NewWindowItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => storage.Saves > saves);
            Assert.True(vm.FileViewing.OpenFilesInNewWindow);
            var historySelector = window.CommitDetailsContent.FindControl<PreviewWindowSelector>("HistoryWindowSelector")!;
            Assert.Same(vm.FileViewing, historySelector.DataContext);
            Assert.True(historySelector.FindControl<MenuItem>("NewWindowItem")!.IsChecked);
            historySelector.FindControl<MenuItem>("SameWindowItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.False(vm.FileViewing.OpenFilesInNewWindow);
            Assert.True(selector.FindControl<MenuItem>("SameWindowItem")!.IsChecked);
            if (Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR") is { } directory)
            {
                Directory.CreateDirectory(directory);
                Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
#pragma warning disable CS0618
                window.CaptureRenderedFrame()!.Save(Path.Combine(directory, $"commit-tools-{panelWidth}.png"));
#pragma warning restore CS0618
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DeleteMenu_IsAvailableOnlyForAnEntirelyUntrackedSelection()
    {
        var git = new FakeGitService { WorkingChangesFor = _ => [new("tracked.txt", '.', 'M'), new("new.txt", '?', '?')] };
        var (window, vm) = await Open(git, FakeSettings());
        try
        {
            var panel = window.FindControl<CommitPanelView>("CommitPanelView")!;
            var tree = panel.FindControl<ListBox>("ChangesTree")!;
            var menu = panel.FindControl<MenuItem>("DeleteUntrackedItem")!;
            var tracked = vm.CommitPanel.AllFiles.Single(f => !f.IsUntracked);
            var untracked = vm.CommitPanel.AllFiles.Single(f => f.IsUntracked);
            tree.SelectedItem = tracked;
            Invoke(panel, "ChangesMenu_Opening");
            Assert.False(menu.IsVisible);
            tree.SelectedItem = untracked;
            Invoke(panel, "ChangesMenu_Opening");
            Assert.True(menu.IsVisible);
            Assert.True(menu.IsEnabled);
            tree.SelectedItems!.Add(tracked);
            Invoke(panel, "ChangesMenu_Opening");
            Assert.False(menu.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DeleteMenu_ConfirmsAndRefreshesTheList_AndCancelKeepsTheFile()
    {
        var root = TestGit.NewRoot("delete-menu");
        MainWindow? window = null;
        try
        {
            var repo = TestGit.CreateRepository(root, "repo");
            File.WriteAllText(Path.Combine(repo, "new.txt"), "new file");
            File.WriteAllText(Path.Combine(repo, "keep.txt"), "keep");
            var opened = await Open(new GitService(), new AppSettings { Repositories = [repo], SelectedRepository = repo });
            window = opened.Window;
            var vm = opened.Vm;
            var panel = window.FindControl<CommitPanelView>("CommitPanelView")!;
            panel.FindControl<ListBox>("ChangesTree")!.SelectedItem = vm.CommitPanel.AllFiles.Single(f => f.Change!.Path == "new.txt");
            Invoke(panel, "ChangesMenu_Opening");
            var item = panel.FindControl<MenuItem>("DeleteUntrackedItem")!;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => window.OwnedWindows.OfType<ConfirmDialog>().Any());
            var dialog = window.OwnedWindows.OfType<ConfirmDialog>().Single();
            Assert.True(dialog.IsDanger);
            Assert.Contains("new.txt", dialog.FindControl<TextBlock>("MessageText")!.Text);
            Click(dialog.FindControl<Button>("CancelButton")!);
            await Until(() => !window.OwnedWindows.OfType<ConfirmDialog>().Any());
            Assert.True(File.Exists(Path.Combine(repo, "new.txt")));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => window.OwnedWindows.OfType<ConfirmDialog>().Any());
            Click(window.OwnedWindows.OfType<ConfirmDialog>().Single().FindControl<Button>("ConfirmButton")!);
            await Until(() => !File.Exists(Path.Combine(repo, "new.txt")) && !vm.CommitPanel.AllFiles.Any(f => f.Change!.Path == "new.txt"));
            Assert.True(File.Exists(Path.Combine(repo, "keep.txt")));
            Assert.Equal("initial", File.ReadAllText(Path.Combine(repo, "file.txt")));
        }
        finally { window?.Close(); TestGit.DeleteDirectory(root); }
    }

    [AvaloniaFact]
    public async Task DiscardMenu_ConfirmsBeforeRevertingOnlyTheSelectedFile()
    {
        var root = TestGit.NewRoot("discard-menu");
        MainWindow? window = null;
        try
        {
            var repo = TestGit.CreateRepository(root, "repo");
            var selectedPath = Path.Combine(repo, "[x].txt");
            var otherPath = Path.Combine(repo, "x.txt");
            File.WriteAllText(selectedPath, "original");
            File.WriteAllText(otherPath, "original");
            TestGit.Run(repo, "add", ".");
            TestGit.Run(repo, "commit", "-m", "add files");
            File.WriteAllText(selectedPath, "selected edit");
            File.WriteAllText(otherPath, "other edit");
            var (openedWindow, vm) = await Open(new GitService(), new AppSettings { Repositories = [repo], SelectedRepository = repo });
            window = openedWindow;
            var panel = window.FindControl<CommitPanelView>("CommitPanelView")!;
            var selected = vm.CommitPanel.AllFiles.Single(f => f.Change!.Path == "[x].txt");
            panel.FindControl<ListBox>("ChangesTree")!.SelectedItem = selected;
            window.OpenWorkingDiff(selected);
            var preview = Assert.Single(window.OwnedWindows.OfType<DiffWindow>());
            var diff = Assert.IsType<DiffViewModel>(preview.DataContext);
            await Until(() => !diff.IsLoading);
            Assert.Single(diff.Document!.Hunks);
            Assert.NotNull(diff.Selection!.Fingerprint);
            var discard = panel.FindControl<MenuItem>("RollbackItem")!;

            discard.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var confirm = Assert.Single(window.OwnedWindows.OfType<ConfirmDialog>());
            Assert.True(confirm.IsDanger);
            Click(confirm.FindControl<Button>("CancelButton")!);
            await Until(() => !window.OwnedWindows.OfType<ConfirmDialog>().Any());
            Assert.Equal("selected edit", File.ReadAllText(selectedPath));

            discard.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            confirm = Assert.Single(window.OwnedWindows.OfType<ConfirmDialog>());
            Click(confirm.FindControl<Button>("ConfirmButton")!);
            await Until(() => !preview.IsVisible);
            Assert.Equal("original", File.ReadAllText(selectedPath));
            Assert.Equal("other edit", File.ReadAllText(otherPath));
            Assert.Equal("x.txt", Assert.Single(vm.CommitPanel.AllFiles).Change!.Path);
        }
        finally { window?.Close(); TestGit.DeleteDirectory(root); }
    }

    [AvaloniaFact]
    public async Task PushFromCommit_WorksWithoutAMessageOrWorkingChanges()
    {
        var ahead = 1;
        var git = new FakeGitService
        {
            PushPreviewResult = new(["origin"], "origin", "main", [], false),
            StateFor = path => FakeGitService.DefaultState(path) with
            {
                Branches = FakeGitService.DefaultState(path).Branches.Select(b => b.IsCurrent ? b with { Ahead = ahead } : b).ToList()
            }
        };
        var (window, vm) = await Open(git, FakeSettings());
        try
        {
            var panel = window.FindControl<CommitPanelView>("CommitPanelView")!;
            var push = panel.FindControl<Button>("PushButton")!;
            Assert.False(vm.CommitPanel.CanCommit);
            Assert.True(push.IsVisible);
            Assert.DoesNotContain("flat", push.Classes);
            Assert.Equal("Push", Assert.Single(((StackPanel)push.Content!).Children.OfType<TextBlock>()).Text);
            if (Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR") is { } directory)
            {
                Directory.CreateDirectory(directory);
                Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
#pragma warning disable CS0618
                window.CaptureRenderedFrame()!.Save(Path.Combine(directory, "commit-pending-push.png"));
#pragma warning restore CS0618
            }
            Assert.True(push.IsEnabled);
            vm.IsBusy = true;
            Assert.False(push.IsEnabled);
            vm.IsBusy = false;
            vm.ActiveOperation = RepositoryOperation.Rebase;
            Assert.False(push.IsEnabled);
            vm.ActiveOperation = RepositoryOperation.None;
            Assert.True(push.IsEnabled);
            Click(push);
            await Until(() => window.OwnedWindows.OfType<PushDialog>().Any());
            ahead = 0;
            Click(window.OwnedWindows.OfType<PushDialog>().Single().FindControl<Button>("PushButton")!);
            await Until(() => git.Calls.Any(c => c.StartsWith("push:")) && !push.IsVisible);
            Assert.DoesNotContain(git.Calls, c => c.StartsWith("commit:"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task LargeChangesListUpdatesOnlyAffectedRowsAndKeepsViewportAndSelection()
    {
        var changes = Enumerable.Range(0, 700).Select(i => new WorkingChange($"item-{i}.txt", '.', 'M')).ToList();
        changes.Add(new("untracked.txt", '?', '?'));
        var (window, vm) = await Open(new FakeGitService { WorkingChangesFor = _ => changes.ToArray() }, FakeSettings());
        try
        {
            var panel = vm.CommitPanel;
            var list = window.FindControl<CommitPanelView>("CommitPanelView")!.FindControl<ListBox>("ChangesTree")!;
            panel.Nodes[1].IsExpanded = false;
            var file = panel.Rows[350];
            var second = panel.Rows[351];
            file.IsChecked = false;
            panel.SetPartial(second, [1], 2, "patch");
            list.SelectedItems!.Add(file);
            list.SelectedItems.Add(second);
            list.ScrollIntoView(file);
            DesignSystemTests.Settle(window);
            Assert.InRange(list.GetRealizedContainers().Count(), 1, 60);
            double Position() => list.ContainerFromItem(file)!.TranslatePoint(default, list)!.Value.Y;
            var y = Position();
            var notifications = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
            panel.Rows.CollectionChanged += (_, e) => notifications.Add(e.Action);
            changes.Insert(0, new("added.txt", '.', 'M'));
            await panel.RefreshAsync();
            DesignSystemTests.Settle(window);

            Assert.Equal(System.Collections.Specialized.NotifyCollectionChangedAction.Add, Assert.Single(notifications));
            Assert.Same(file, panel.Rows[351]);
            Assert.InRange(Position(), y - 1, y + 1);
            Assert.False(panel.Nodes[1].IsExpanded);
            Assert.DoesNotContain(panel.Rows, row => row.IsUntracked);
            Assert.False(file.IsChecked);
            Assert.Null(second.IsChecked);
            Assert.Equal("patch", panel.PartialFingerprintOf(second));
            Assert.Equal([file, second], list.SelectedItems.Cast<ChangeNodeViewModel>());

            changes[350] = new(file.Change!.Path, '.', 'D');
            await panel.RefreshAsync();
            DesignSystemTests.Settle(window);
            var updated = panel.Rows[351];
            Assert.True(updated.IsDeleted);
            Assert.False(updated.IsChecked);
            Assert.Contains(updated, list.SelectedItems.Cast<ChangeNodeViewModel>());
            Assert.Contains(second, list.SelectedItems.Cast<ChangeNodeViewModel>());
            Assert.InRange(list.GetRealizedContainers().Count(), 1, 60);

            var counts = new List<int>();
            panel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(panel.SelectedCount)) counts.Add(panel.SelectedCount);
            };
            window.ExcludeFromCommit(panel.AllFiles.ToList());
            Assert.Equal(0, Assert.Single(counts));
            Assert.False(panel.Nodes[0].IsChecked);
            Assert.Null(panel.PartialOf(second));
            list.SelectedItem = panel.Nodes[0];
            list.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Space });
            Assert.Equal([0, 701], counts);
            Assert.True(panel.Nodes[0].IsChecked);
            Assert.False(panel.Nodes[1].IsChecked);
        }
        finally { window.Close(); }
    }
}
