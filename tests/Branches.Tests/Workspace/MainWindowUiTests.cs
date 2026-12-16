using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

public sealed class MainWindowUiTests
{
    [AvaloniaFact]
    public async Task CtrlF_OpensProjectSearchWithQueryFocused()
    {
        var (window, _) = await OpenAsync();

        window.KeyPress(Key.F, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control, PhysicalKey.F, "f");

        var dialog = Assert.Single(window.OwnedWindows.OfType<ProjectSearchDialog>());
        Assert.True(dialog.FindControl<TextBox>("Query")!.IsKeyboardFocusWithin);
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.Empty(window.OwnedWindows);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Enter_OnBranch_OpensActionMenuWithApplicableItems()
    {
        var (window, viewModel) = await OpenAsync();
        Expand(window, viewModel, "L/feature");
        FocusNode(window, viewModel, Flatten(viewModel.BranchTree).First(n => n.Branch?.Name == "feature/one" && n.IsLocal));

        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);

        var menu = window.BranchTreeContent.FindControl<ContextMenu>("BranchMenu")!;
        Assert.True(menu.IsOpen);
        Assert.True(window.BranchTreeContent.FindControl<MenuItem>("CheckoutItem")!.IsEnabled);
        Assert.True(window.BranchTreeContent.FindControl<MenuItem>("DeleteItem")!.IsEnabled);

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.False(menu.IsOpen);
    }

    [AvaloniaFact]
    public async Task Menu_DisablesInapplicableActionsForCurrentBranch()
    {
        var (window, viewModel) = await OpenAsync();
        FocusNode(window, viewModel, Flatten(viewModel.BranchTree).First(n => n.Branch is { IsCurrent: true } && n.Key.StartsWith("L")));

        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);

        Assert.False(window.BranchTreeContent.FindControl<MenuItem>("CheckoutItem")!.IsEnabled);
        Assert.False(window.BranchTreeContent.FindControl<MenuItem>("DeleteItem")!.IsEnabled);
        Assert.True(window.BranchTreeContent.FindControl<MenuItem>("RenameItem")!.IsEnabled);
        var flyout = window.BuildBranchFlyout(viewModel.SelectedBranch!);
        Assert.Contains(flyout.Items.OfType<MenuItem>(), i => Equals(i.Header, "Переименовать…") && i.IsEnabled);
        Assert.Contains(flyout.Items.OfType<MenuItem>(), i => Equals(i.Header, "Удалить…") && !i.IsEnabled);
        Assert.True(window.BranchTreeContent.FindControl<MenuItem>("FavoriteItem")!.IsEnabled);
    }

    [AvaloniaFact]
    public async Task Enter_OnGroup_TogglesExpansionInsteadOfOpeningMenu()
    {
        var (window, viewModel) = await OpenAsync();
        var group = viewModel.BranchTree.First(n => n.Key == "L");
        FocusNode(window, viewModel, group);

        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);

        Assert.False(group.IsExpanded);
        Assert.False(window.BranchTreeContent.FindControl<ContextMenu>("BranchMenu")!.IsOpen);
    }

    [AvaloniaFact]
    public async Task BranchModifiersSelectRows_AndContextMenuDeletesOnlyEligibleLocalBranches()
    {
        var git = new FakeGitService
        {
            StateFor = path => FakeGitService.DefaultState(path,
                new BranchInfo("hotfix", BranchKind.Local), new BranchInfo("release", BranchKind.Local))
        };
        var (window, viewModel) = await OpenAsync(git);
        try
        {
            var content = window.BranchTreeContent;
            var tree = content.FindControl<ListBox>("BranchTree")!;
            var menu = content.FindControl<ContextMenu>("BranchMenu")!;
            var local = viewModel.BranchTree.Single(n => n.Key == "L");
            var hotfix = local.Children.Single(n => n.Title == "hotfix");
            var main = local.Children.Single(n => n.Title == "main");
            var release = local.Children.Single(n => n.Title == "release");
            void ClickRow(BranchNodeViewModel node, MouseButton button, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                var row = tree.GetVisualDescendants().OfType<ListBoxItem>().Single(i => ReferenceEquals(i.DataContext, node));
                var label = row.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == node.Title);
                var point = label.TranslatePoint(new Point(label.Bounds.Width / 2, label.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, button, modifiers);
                window.MouseUp(point, button, modifiers);
                Dispatcher.UIThread.RunJobs();
            }

            ClickRow(hotfix, MouseButton.Left);
            var command = Application.Current!.PlatformSettings!.HotkeyConfiguration.CommandModifiers == KeyModifiers.Meta
                ? RawInputModifiers.Meta : RawInputModifiers.Control;
            ClickRow(release, MouseButton.Left, command);
            Assert.Equal(2, tree.SelectedItems!.Count);
            Assert.DoesNotContain(main, tree.SelectedItems!.Cast<object>());
            ClickRow(release, MouseButton.Left, command);
            Assert.Same(hotfix, Assert.Single(tree.SelectedItems));
            ClickRow(main, MouseButton.Left);
            ClickRow(release, MouseButton.Left, RawInputModifiers.Shift);
            Assert.Contains(main, tree.SelectedItems!.Cast<object>());
            Assert.Contains(hotfix, tree.SelectedItems!.Cast<object>());
            Assert.Contains(release, tree.SelectedItems!.Cast<object>());
            var numberSelected = tree.SelectedItems!.Count;

            await viewModel.RefreshSilentAsync();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(numberSelected, tree.SelectedItems!.Count);
            release = viewModel.BranchTree.Single(n => n.Key == "L").Children.Single(n => n.Title == "release");
            ClickRow(release, MouseButton.Right);
            Assert.True(menu.IsOpen);
            Assert.Equal(numberSelected, tree.SelectedItems!.Count);
            Assert.False(content.FindControl<MenuItem>("CheckoutItem")!.IsVisible);
            var delete = content.FindControl<MenuItem>("DeleteBranchesItem")!;
            Assert.True(delete.IsVisible && delete.IsEnabled);
            delete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();

            var dialog = Assert.Single(window.OwnedWindows.OfType<ChoiceDialog>());
            Assert.Equal(["hotfix", "release"], dialog.FindControl<TextBox>("DetailsBox")!.Text!.Split('\n').Order());
            Assert.DoesNotContain(git.Calls, call => call.StartsWith("delete:", StringComparison.Ordinal));
            dialog.FindControl<Panel>("ButtonsPanel")!.Children.OfType<Button>().Single(b => !b.IsCancel)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (var i = 0; i < 100 && git.Calls.Count(call => call.StartsWith("delete:", StringComparison.Ordinal)) < 2; i++)
                await Task.Delay(10);
            Assert.Equal(new[] { $"delete:{FakeGitService.RepoPath}:hotfix", $"delete:{FakeGitService.RepoPath}:release" },
                git.Calls.Where(call => call.StartsWith("delete:", StringComparison.Ordinal)).Order());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ConfirmedBatchDeleteWaitsForTheActivationRefresh()
    {
        var root = TestGit.NewRoot("branch-delete-ui");
        var repo = TestGit.CreateRepository(root, "repo");
        TestGit.Run(repo, "branch", "hotfix");
        TestGit.Run(repo, "branch", "release");
        var runner = new BranchRefreshRunner();
        var viewModel = new MainWindowViewModel(new GitService(runnerFor: _ => runner),
            new MemorySettingsService(new AppSettings { Repositories = [repo], SelectedRepository = repo }));
        var window = new MainWindow(viewModel);
        var releaseRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task refresh = Task.CompletedTask;
        Task deletion = Task.CompletedTask;
        window.Show();
        try
        {
            for (var attempt = 0; attempt < 300 && (viewModel.IsBusy || viewModel.BranchTree.Count == 0); attempt++)
                await Task.Delay(10);
            Assert.False(viewModel.IsBusy);
            var selected = Flatten(viewModel.BranchTree)
                .Where(n => n.Branch?.Name is "hotfix" or "release").ToList();
            Assert.Equal(2, selected.Count);
            deletion = window.DeleteNodesAsync(selected);
            var dialog = Assert.Single(window.OwnedWindows.OfType<ChoiceDialog>());

            // Returning focus to the main window may start this refresh before the dialog continuation runs.
            runner.RefreshGate = releaseRefresh.Task;
            refresh = viewModel.RefreshSilentAsync();
            Assert.True(viewModel.IsBusy);
            dialog.FindControl<Panel>("ButtonsPanel")!.Children.OfType<Button>().Single(b => !b.IsCancel)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(deletion.IsCompleted, "Confirmed deletion must wait for the active refresh.");

            releaseRefresh.SetResult();
            await Task.WhenAll(refresh, deletion).WaitAsync(TimeSpan.FromSeconds(15));
            Assert.False(viewModel.HasError, viewModel.ErrorDetails);
            Assert.Equal("main", TestGit.TryRun(repo, "branch", "--format=%(refname:short)").Stdout.Trim());
            Assert.DoesNotContain(Flatten(viewModel.BranchTree), n => n.Branch?.Name is "hotfix" or "release");
        }
        finally
        {
            releaseRefresh.TrySetResult();
            window.Close();
            await Task.WhenAll(refresh, deletion).WaitAsync(TimeSpan.FromSeconds(15));
            TestGit.DeleteDirectory(root);
        }
    }

    private sealed class BranchRefreshRunner : IGitRunner
    {
        private readonly NativeGitRunner _git = new();

        internal Task? RefreshGate { get; set; }

        public async Task<GitResult> RunAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken cancellationToken, int? outputLimit = null, string? indexFile = null, IReadOnlySet<int>? outputLines = null)
        {
            if (args[0] == "for-each-ref" && RefreshGate is { } gate)
                await gate.WaitAsync(cancellationToken);
            return await _git.RunAsync(workingDirectory, args, timeout, cancellationToken, outputLimit, indexFile, outputLines);
        }

        public Task<BinaryGitResult> RunBinaryAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken cancellationToken, int outputLimit, string? indexFile = null) =>
            _git.RunBinaryAsync(workingDirectory, args, timeout, cancellationToken, outputLimit, indexFile);
    }

    [AvaloniaFact]
    public async Task Search_RealisesMatchingBranchesInsideCollapsedGroups()
    {
        var (window, viewModel) = await OpenAsync();

        viewModel.SearchText = "feature/one";
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var items = window.GetVisualDescendants().OfType<ListBoxItem>().Select(i => i.DataContext).OfType<BranchNodeViewModel>().ToList();
        Assert.Contains(items, n => n.IsBranch && n.Branch!.Name == "feature/one");
    }

    [AvaloniaFact]
    public async Task RootGroups_AreExpandedOnOpenAndAfterRefreshWithChanges()
    {
        var git = new FakeGitService();
        var (window, viewModel) = await OpenAsync(git);
        Assert.All(RootItems(window), i => Assert.True(((BranchNodeViewModel)i.DataContext!).IsExpanded, $"{i.DataContext} свёрнут при открытии"));

        git.StateFor = path => FakeGitService.DefaultState(path, new BranchInfo("hotfix", BranchKind.Local));
        await viewModel.RefreshSilentAsync();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.Contains(viewModel.BranchTree.SelectMany(n => n.Children), n => n.Branch?.Name == "hotfix");
        Assert.All(RootItems(window), i => Assert.True(((BranchNodeViewModel)i.DataContext!).IsExpanded, $"{i.DataContext} свёрнут после обновления"));
    }

    [AvaloniaFact]
    public async Task SavedPanelWidth_IsAppliedOnOpen()
    {
        var (window, _) = await OpenAsync(layout: new LayoutSettings { BranchesPanelWidth = 412 });

        var column = window.FindControl<Grid>("ContentGrid")!.ColumnDefinitions[1];

        Assert.Equal(412, column.Width.Value);
        Assert.True(window.FindControl<Border>("BranchesPanel")!.IsVisible);
    }

    [AvaloniaFact]
    public async Task HidingBranchesPanel_CollapsesItsColumnAndSplitter_AndRestoresWidth()
    {
        var (window, viewModel) = await OpenAsync(layout: new LayoutSettings { BranchesPanelWidth = 360 });
        var column = window.FindControl<Grid>("ContentGrid")!.ColumnDefinitions[1];

        viewModel.BranchesPanelVisible = false;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(0, column.Width.Value);
        Assert.False(window.FindControl<Border>("BranchesPanel")!.IsVisible);
        Assert.False(window.FindControl<GridSplitter>("BranchesSplitter")!.IsVisible);

        viewModel.BranchesPanelVisible = true;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(360, column.Width.Value);
        Assert.True(window.FindControl<Border>("BranchesPanel")!.IsVisible);
    }

    [AvaloniaFact]
    public async Task RepositoryFlyout_ListsRepositoriesFromViewModel()
    {
        var other = TestPaths.P(@"C:\code\another-repository-with-a-very-long-name");
        var git = new FakeGitService();
        var (window, viewModel) = await OpenAsync(git, repositories: [FakeGitService.RepoPath, other]);
        try
        {
            window.Width = 760;
            var panel = window.FindControl<StackPanel>("RepoPanel")!;
            Assert.Same(viewModel, panel.DataContext);
            Assert.Equal(2, viewModel.Repositories.Count);
            const string branch = "feature/another-branch-name-too-long-for-the-toolbar";
            git.StateFor = path => FakeGitService.DefaultState(path) with
            {
                CurrentBranch = branch,
                Branches = [new(branch, BranchKind.Local, true, "origin/main", Behind: git.Calls.Contains($"fetch:{path}") ? 3 : 0)]
            };
            var button = window.FindControl<Button>("RepoButton")!;
            button.Flyout!.ShowAt(button);
            DesignSystemTests.Settle(window);
            window.FindControl<ListBox>("RepositoryList")!.SelectedIndex = 1;
            for (var i = 0; i < 300 && viewModel.IncomingCommitCount != 3; i++) await Task.Delay(10);
            DesignSystemTests.Settle(window);
            Assert.Equal(other, viewModel.SelectedRepository?.Path);
            Assert.Equal(3, viewModel.IncomingCommitCount);
            var update = window.FindControl<Button>("UpdateButton")!;
            Assert.Contains(update.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == "3");
            var create = window.FindControl<TextBlock>("NewBranchLabel")!.GetVisualAncestors().OfType<Button>().First();
            var refresh = window.FindControl<Button>("RefreshButton")!;
            Assert.True(create.TranslatePoint(default, refresh)!.Value.X + create.Bounds.Width <= 0);
            DesignSnapshots.Save(window, "alignment", "toolbar-long-names.png");
        }
        finally { window.Close(); }
    }

    private static List<ListBoxItem> RootItems(MainWindow window) =>
        window.GetVisualDescendants().OfType<ListBoxItem>()
            .Where(i => i.DataContext is BranchNodeViewModel { Key: "L" or "R" }).ToList();

    [AvaloniaFact]
    public async Task DownBeforeSearchDelay_SelectsTheLatestMatchingBranch()
    {
        var (window, viewModel) = await OpenAsync();
        var box = window.BranchTreeContent.FindControl<TextBox>("SearchBox")!;
        box.Focus();
        box.Text = "feature/one";
        Dispatcher.UIThread.RunJobs();

        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);

        Assert.Equal("feature/one", viewModel.SelectedBranch?.Branch?.Name);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Escape_InSearchBox_ClearsQuery()
    {
        var (window, viewModel) = await OpenAsync();
        viewModel.SearchText = "feature";
        window.BranchTreeContent.FindControl<TextBox>("SearchBox")!.Focus();

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);

        Assert.Equal("", viewModel.SearchText);
    }

    private static async Task<(MainWindow Window, MainWindowViewModel ViewModel)> OpenAsync(
        FakeGitService? git = null, LayoutSettings? layout = null, string[]? repositories = null)
    {
        var viewModel = new MainWindowViewModel(git ?? new FakeGitService(), new MemorySettingsService(new AppSettings
        {
            Repositories = [.. repositories ?? [FakeGitService.RepoPath]],
            SelectedRepository = FakeGitService.RepoPath,
            Layout = layout ?? new LayoutSettings()
        }));
        var window = new MainWindow(viewModel);
        window.Show();
        for (var i = 0; i < 300 && viewModel.BranchTree.Count == 0; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return (window, viewModel);
    }

    private static void Expand(MainWindow window, MainWindowViewModel viewModel, string key)
    {
        Flatten(viewModel.BranchTree).Single(n => n.Key == key).IsExpanded = true;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    /// <summary>As with a mouse click: select the node and focus its container.</summary>
    private static void FocusNode(MainWindow window, MainWindowViewModel viewModel, BranchNodeViewModel node)
    {
        viewModel.SelectedBranch = node;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var item = window.GetVisualDescendants().OfType<ListBoxItem>().Single(i => ReferenceEquals(i.DataContext, node));
        Assert.True(item.Focus());
    }

    private static IEnumerable<BranchNodeViewModel> Flatten(IEnumerable<BranchNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in Flatten(node.Children)) yield return child;
        }
    }

    [AvaloniaFact]
    public async Task LargeBranchAndFileTreesRealizeOnlyTheViewportAndReachTheLastRow()
    {
        var files = Enumerable.Range(0, 700).Select(i => new ChangedFile(ChangeKind.Modified, $"file{i:D3}.cs")).ToArray();
        var git = new FakeGitService
        {
            StateFor = path => FakeGitService.DefaultState(path, files.Select(f => new BranchInfo(f.Path, BranchKind.Local)).ToArray()),
            DetailsFor = (hash, index) => new(hash, [], "subject", "", "author", "", default, "", "", default, files, index)
        };
        var (window, vm) = await OpenAsync(git);
        var comparison = new CompareViewModel("t", "s", [], "", [], "", files, "Files", false, _ => null, false) { FlatFiles = true };
        var compare = new CompareWindow(comparison);
        try
        {
            var labels = files.Select(file => new RefLabel(file.Path, RefKind.Tag, false)).ToList();
            await vm.Details.ShowAsync(FakeGitService.RepoPath, git.LogCommits[0], labels);
            Assert.Empty(vm.Details.LabelChips);
            Assert.Contains(labels[^1].Text, vm.Details.LabelText);
            compare.Show();
            DesignSystemTests.Settle(window);
            DesignSystemTests.Settle(compare);
            var branches = window.BranchTreeContent.FindControl<ListBox>("BranchTree")!;
            var local = vm.BranchTree.Single(n => n.Key == "L");
            CheckToggle(window, branches, local);
            var details = window.CommitDetailsContent.FindControl<ListBox>("FilesTree")!;
            var filesTree = compare.FindControl<ListBox>("FilesTree")!;
            CheckToggle(window, details, vm.Details.Files[0]);
            comparison.FlatFiles = false;
            DesignSystemTests.Settle(compare);
            CheckToggle(compare, filesTree, comparison.Files[0]);
            comparison.FlatFiles = true;
            DesignSystemTests.Settle(compare);
            CheckViewport(window, branches);
            CheckViewport(window, details);
            CheckViewport(compare, filesTree);
        }
        finally { compare.Close(); window.Close(); }

        static void CheckToggle(Window owner, ListBox list, ITreeRow group)
        {
            foreach (var expanded in new[] { false, true })
            {
                var header = list.ContainerFromItem(group)!.GetVisualDescendants().OfType<TextBlock>()
                    .First(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text));
                var point = header.TranslatePoint(new Point(3, 4), owner)!.Value;
                for (var i = 0; i < 2; i++)
                {
                    owner.MouseDown(point, MouseButton.Left);
                    owner.MouseUp(point, MouseButton.Left);
                }
                DesignSystemTests.Settle(owner);
                Assert.Equal(expanded, group.IsExpanded);
                Assert.Equal(expanded, list.ItemCount >= 700);
            }
        }

        static void CheckViewport(Window owner, ListBox list)
        {
            Assert.True(list.ItemCount >= 700);
            Assert.InRange(list.GetRealizedContainers().Count(), 1, 80);
            list.ScrollIntoView(list.ItemCount - 1);
            DesignSystemTests.Settle(owner);
            Assert.Same(list.Items[^1], list.ContainerFromIndex(list.ItemCount - 1)!.DataContext);
            Assert.InRange(list.GetRealizedContainers().Count(), 1, 80);
        }
    }
}
