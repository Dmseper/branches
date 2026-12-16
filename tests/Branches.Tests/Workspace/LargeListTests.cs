using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

public sealed class LargeListTests
{
    [AvaloniaFact]
    public async Task CommitSwitchAndExpansionBatchRows()
    {
        var changes = Enumerable.Range(0, 700).Select(i => new WorkingChange($"item-{i}.txt", '.', 'M')).ToArray();
        var git = new FakeGitService { WorkingChangesFor = _ => changes };
        static ProjectMember Member(string path) => new(path, path, 0) { State = FakeGitService.DefaultState(path) };
        var member = Member("first");
        var panel = new CommitPanelViewModel(git, () => [member]);
        var view = new CommitPanelView { DataContext = panel };
        var window = new Window { Width = 400, Height = 600, Content = view };
        window.Show();
        try
        {
            await panel.RefreshAsync();
            DesignSystemTests.Settle(window);
            var list = view.FindControl<ListBox>("ChangesTree")!;
            list.SelectedItem = panel.Rows[350];
            list.ScrollIntoView(350);
            DesignSystemTests.Settle(window);
            var notifications = 0;
            panel.Rows.CollectionChanged += (_, _) => notifications++;
            var selected = panel.Rows[350];
            double Position() => list.ContainerFromItem(selected)!.TranslatePoint(default, list)!.Value.Y;
            var original = Position();
            changes[0] = new WorkingChange("first.txt", '.', 'M');
            changes[^1] = new WorkingChange("last.txt", '.', 'M');
            await panel.RefreshAsync();
            DesignSystemTests.Settle(window);
            Assert.InRange(notifications, 1, 2);
            Assert.Same(selected, list.SelectedItem);
            Assert.InRange(Position(), original - 1, original + 1);

            notifications = 0;
            member = Member("second");
            await panel.RefreshAsync();
            DesignSystemTests.Settle(window);
            Assert.Null(panel.Error);
            Assert.InRange(notifications, 1, 2);
            Assert.Equal(701, panel.Rows.Count);
            Assert.Empty(list.SelectedItems!);
            foreach (var expanded in new[] { false, true })
            {
                notifications = 0;
                panel.Nodes[0].IsExpanded = expanded;
                DesignSystemTests.Settle(window);
                Assert.Equal(1, notifications);
                Assert.Equal(expanded ? 701 : 1, list.ItemCount);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ResolvingOneOfSevenHundredConflictsPreservesOtherRows()
    {
        var git = new FakeGitService
        {
            StateFor = path => FakeGitService.DefaultState(path) with { Operation = RepositoryOperation.Merge },
            ConflictedFiles = Enumerable.Range(0, 700).Select(i => $"item-{i}").ToArray()
        };
        var vm = new MainWindowViewModel(git, new MemorySettingsService(new AppSettings
            { Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath }));
        var window = new MainWindow(vm);
        window.Show();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (vm.ConflictedFiles.Count != 700) await Task.Delay(10, timeout.Token);
            DesignSystemTests.Settle(window);
            var last = vm.ConflictedFiles[^1];
            var notifications = 0;
            vm.ConflictedFiles.CollectionChanged += (_, _) => notifications++;
            git.ConflictedFiles = git.ConflictedFiles.Where((_, i) => i != 350).ToArray();
            await vm.RefreshSilentAsync();
            DesignSystemTests.Settle(window);
            Assert.Equal(1, notifications);
            Assert.Same(last, vm.ConflictedFiles[^1]);
            Assert.Equal(git.ConflictedFiles, vm.ConflictedFiles.Select(row => row.Path));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void TabReachesTheLastRepositoryAcrossVirtualizedRows()
    {
        var names = Enumerable.Range(0, 700).Select(i => $"repo{i}").ToArray();
        Traverse(new ChoiceDialog("Choose", "Project", names), "LongChoices");
        Traverse(new BranchInputDialog("Branch", "Name", "Create",
            repositories: names.Select(n => new BranchRepositoryOption(n, n, "")).ToArray()), "RepositoryChoices");
        Traverse(new MultiPushDialog(names.Select(n => new PushEntry(n, n, Avalonia.Media.Brushes.Blue,
            new BranchInfo("main", BranchKind.Local), new PushPreview(["origin"], "origin", "main", [], false))).ToArray()), "EntriesPanel");

        static void Traverse(Window window, string name)
        {
            window.Show();
            try
            {
                DesignSystemTests.Settle(window);
                var rows = window.FindControl<ItemsControl>(name)!;
                Button? Item(int i) => rows.ContainerFromIndex(i)?.GetVisualDescendants().OfType<Button>().Single();
                Assert.True(Item(0)!.Focus());
                for (var i = 1; i < 700; i++)
                {
                    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    Assert.True(Item(i)?.IsFocused == true, $"{name} at {i}");
                }
                window.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, null);
                Assert.True(Item(698)!.IsFocused);
                Assert.InRange(rows.GetRealizedContainers().Count(), 1, 50);
            }
            finally { window.Close(); }
        }
    }

    [AvaloniaFact]
    public void TabTraversesSettingsConflictsAndNoteActionsInOrder()
    {
        var names = Enumerable.Range(0, 700).Select(i => $"item{i}").ToArray();
        var vm = new MainWindowViewModel(new FakeGitService(), new MemorySettingsService(new AppSettings()));
        var settings = new SettingsWindow(new SettingsViewModel(vm.Editor, new EditorSettings(), null,
            projectRepositories: names.Select(n => (n, n, false)).ToArray(), rescanProject: () => Task.CompletedTask));
        Traverse(settings, settings.FindControl<ItemsControl>("RepositoryRows")!, 1);

        var history = new QuestionHistoryViewModel();
        foreach (var name in names) history.Add(new QuestionItem("repo", [], name), name == names[0]);
        var notes = new QuestionsPanel { DataContext = history, IsWorkspace = true, IsVisible = true };
        Traverse(new Window { Width = 600, Height = 600, Content = notes }, notes.FindControl<ItemsControl>("QuestionCards")!, 2);

        var main = new MainWindow(vm);
        vm.ActiveOperation = RepositoryOperation.Merge;
        foreach (var name in names) vm.ConflictedFiles.Add(new ConflictFileItem(name, () => { }, () => { }, merge: () => { }));
        Traverse(main, main.FindControl<ItemsControl>("ConflictRows")!, 3);

        static void Traverse(Window window, ItemsControl rows, int count)
        {
            window.Show();
            try
            {
                DesignSystemTests.Settle(window);
                Control[] Stops(int i) => rows.ContainerFromIndex(i)?.GetVisualDescendants().OfType<Control>()
                    .Where(c => c is Button or TextBox && c.IsEffectivelyVisible && c.IsEffectivelyEnabled && c.Focusable).ToArray() ?? [];
                void Tab(bool back = false)
                {
                    var modifiers = back ? RawInputModifiers.Shift : RawInputModifiers.None;
                    window.KeyPress(Key.Tab, modifiers, PhysicalKey.Tab, null);
                    window.KeyRelease(Key.Tab, modifiers, PhysicalKey.Tab, null);
                }
                Assert.Equal(700, rows.ItemCount);
                Assert.True(Stops(0)[0].Focus());
                for (var i = 0; i < rows.ItemCount; i++)
                {
                    var stops = Stops(i);
                    Assert.Equal(count, stops.Length);
                    foreach (var stop in stops)
                    {
                        Assert.True(stop.IsFocused, $"{rows.Name} row {i}, {stop.GetType().Name}");
                        Tab();
                    }
                }
                Assert.False(rows.IsKeyboardFocusWithin);
                Assert.InRange(rows.GetRealizedContainers().Count(), 1, 50);
                Assert.True(Stops(699)[0].Focus());
                for (var i = 698; i >= 680; i--)
                {
                    for (var j = count - 1; j >= 0; j--)
                    {
                        Tab(back: true);
                        Assert.True(Stops(i)[j].IsFocused, $"{rows.Name} row {i}, action {j}");
                    }
                }
            }
            finally { window.Close(); }
        }
    }
}
