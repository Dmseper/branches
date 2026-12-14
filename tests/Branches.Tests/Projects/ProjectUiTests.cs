using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

/// <summary>Window for a project with three repositories: the branch menu and widget submenu use the same action model.</summary>
public sealed class ProjectUiTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-project-ui");
    private readonly string _project;

    public ProjectUiTests()
    {
        _project = Path.Combine(_root, "proj");
        var backend = TestGit.CreateRepository(_project, "backend");
        var docker = TestGit.CreateRepository(_project, "docker");
        var vue = TestGit.CreateRepository(_project, "vue");
        foreach (var repo in new[] { backend, vue })
        {
            TestGit.Run(repo, "switch", "-c", "SVK-362");
            TestGit.Commit(repo, "work", "A", DateTime.Now, "b.txt", "b");
        }
        TestGit.Run(backend, "branch", "shared", "main");
        TestGit.Run(docker, "branch", "shared", "main");
    }

    public void Dispose()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                TestGit.DeleteDirectory(_root);
                return;
            }
            catch (IOException) when (attempt < 40)
            {
                Thread.Sleep(100);
            }
        }
    }

    private async Task<(MainWindow Window, MainWindowViewModel ViewModel)> OpenAsync()
    {
        var settings = new AppSettings { Repositories = [_project], SelectedRepository = _project };
        var viewModel = new MainWindowViewModel(new GitService(), new MemorySettingsService(settings));
        var window = new MainWindow(viewModel) { Width = 1300, Height = 760 };
        window.Show();
        // Branch actions remain unavailable while repository state is loading; wait for that as well.
        for (var i = 0; i < 400 && (viewModel.BranchTree.Count == 0 || viewModel.IsBusy); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        return (window, viewModel);
    }

    private static IEnumerable<BranchNodeViewModel> Flatten(IEnumerable<BranchNodeViewModel> nodes) =>
        nodes.SelectMany(n => new[] { n }.Concat(Flatten(n.Children)));

    private static void SelectAndUpdate(MainWindow window, MainWindowViewModel viewModel, string name)
    {
        viewModel.SelectedBranch = Flatten(viewModel.BranchTree).First(n => n.Branch is { Kind: BranchKind.Local } b && b.Name == name);
        window.BranchTreeContent.UpdateBranchMenuState();
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task DraggingEitherSplitterKeepsBranchCountsAndLogFiltersInsideTheirPanels(double scale)
    {
        var git = new FakeGitService
        {
            RootFor = path => path == _project ? null : path,
            StateFor = path => FakeGitService.DefaultState(path) with
            {
                Branches = path.EndsWith("docker") ? [] :
                    [new("main", BranchKind.Local, true, "origin/main", Behind: path.EndsWith("vue") ? 5 : 0)]
            }
        };
        var layout = new LayoutSettings { BranchesPanelWidth = 472, DetailsPanelWidth = 700 };
        var vm = new MainWindowViewModel(git, new MemorySettingsService(new AppSettings
            { Repositories = [_project], SelectedRepository = _project, Layout = layout }));
        var window = new MainWindow(vm) { Width = 1360, Height = 780 };
        window.SetRenderScaling(scale);
        window.Show();
        try
        {
            for (var i = 0; i < 300 && (vm.IncomingCommitCount != 5 || vm.IsBusy); i++) await Task.Delay(10);
            DesignSystemTests.Settle(window);
            var branches = window.FindControl<Border>("BranchesPanel")!;
            var log = window.FindControl<Border>("LogCard")!;
            var details = window.FindControl<Border>("DetailsPanel")!;
            var left = window.FindControl<GridSplitter>("BranchesSplitter")!;
            var right = window.FindControl<GridSplitter>("DetailsSplitter")!;
            var count = Assert.Single(branches.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "↓5");
            var repositories = Assert.Single(branches.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text == "(backend, vue)");
            var filters = window.CommitLogContent.FindControl<Button>("FiltersButton")!;
            var search = window.CommitLogContent.FindControl<TextBox>("LogSearchBox")!;
            var picker = window.CommitLogContent.GetVisualDescendants().OfType<ComboBox>().Single(c => c.IsEffectivelyVisible);
            CheckPanels();
            Drag(right, -220);
            Drag(right, 160);
            Assert.True(log.Bounds.Width > 400);
            Assert.Equal(search.TranslatePoint(default, log)!.Value.Y, picker.TranslatePoint(default, log)!.Value.Y);
            Drag(left, 260);
            Assert.True(branches.Bounds.Width > 600);
            window.Width = 760;
            DesignSystemTests.Settle(window);
            CheckPanels();
            vm.Log.SetBranchFilter(["main"], "main");
            DesignSystemTests.Settle(window);
            CheckPanels();
            Assert.True(picker.TranslatePoint(default, search)!.Value.Y >= search.Bounds.Height);

            void Drag(GridSplitter splitter, double offset)
            {
                var start = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, 70), window)!.Value;
                var end = start + new Vector(offset, 0);
                window.MouseDown(start, MouseButton.Left);
                window.MouseMove(end);
                DesignSystemTests.Settle(window);
                CheckPanels();
                window.MouseUp(end, MouseButton.Left);
                DesignSystemTests.Settle(window);
                CheckPanels();
            }

            void CheckPanels()
            {
                Assert.True(branches.Bounds.Right <= left.Bounds.Left && left.Bounds.Right <= log.Bounds.Left &&
                    log.Bounds.Right <= right.Bounds.Left && right.Bounds.Right <= details.Bounds.Left,
                    $"branches {branches.Bounds}, left {left.Bounds}, log {log.Bounds}, right {right.Bounds}, details {details.Bounds}");
                Assert.True(log.Bounds.Width >= 328);
                Assert.True(details.Bounds.Right <= window.FindControl<Grid>("ContentGrid")!.Bounds.Width + 0.1,
                    $"details {details.Bounds} exceed the grid");
                Assert.True(count.IsEffectivelyVisible && count.Bounds.Width > 0);
                Assert.True(repositories.TranslatePoint(new Point(repositories.Bounds.Width, 0), count)!.Value.X <= 0);
                Assert.True(count.TranslatePoint(new Point(count.Bounds.Width, 0), branches)!.Value.X <= branches.Bounds.Width);
                Assert.True(search.Bounds.Width >= 150);
                Assert.True(filters.TranslatePoint(new Point(filters.Bounds.Width, 0), log)!.Value.X <= log.Bounds.Width);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task RepositoryGroupsNeverOfferBranchActions()
    {
        var (window, vm) = await OpenAsync();
        try
        {
            vm.GroupByRepository = true;
            DesignSystemTests.Settle(window);
            var groups = Flatten(vm.BranchTree).Where(n => n.IsGroup).ToArray();
            Assert.Contains(groups, n => n.IsRepositoryGroup);
            var tree = window.BranchTreeContent.FindControl<TreeView>("BranchTree")!;
            var menu = window.BranchTreeContent.FindControl<ContextMenu>("BranchMenu")!;
            foreach (var group in groups)
            {
                vm.SelectedBranch = group;
                tree.RaiseEvent(new Avalonia.Input.ContextRequestedEventArgs());
                DesignSystemTests.Settle(window);
                Assert.False(menu.IsOpen, group.Key);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task BranchMenu_NamesTheCurrentBranches_OfTheRepositoriesThatHaveTheBranch()
    {
        var (window, viewModel) = await OpenAsync();
        Assert.True(viewModel.IsMultiRepository);

        // main exists everywhere; where main is not current, the current branch is SVK-362 (backend, vue).
        SelectAndUpdate(window, viewModel, "main");
        Assert.Equal("Влить «main» в «SVK-362»…", window.BranchTreeContent.FindControl<MenuItem>("MergeItem")!.Header);
        Assert.True(window.BranchTreeContent.FindControl<MenuItem>("CheckoutItem")!.IsEnabled);

        // shared exists in backend (current: SVK-362) and docker (current: main): their current branches differ.
        SelectAndUpdate(window, viewModel, "shared");
        Assert.Equal("Влить «shared» в текущие ветки…", window.BranchTreeContent.FindControl<MenuItem>("MergeItem")!.Header);
        Assert.Equal("Перебазировать текущие ветки на «shared»…", window.BranchTreeContent.FindControl<MenuItem>("RebaseOntoItem")!.Header);

        // SVK-362 is current wherever it exists: there is nothing to check out, delete, or rename.
        SelectAndUpdate(window, viewModel, "SVK-362");
        Assert.False(window.BranchTreeContent.FindControl<MenuItem>("CheckoutItem")!.IsEnabled);
        Assert.False(window.BranchTreeContent.FindControl<MenuItem>("DeleteItem")!.IsEnabled);
        Assert.False(window.BranchTreeContent.FindControl<MenuItem>("MergeItem")!.IsVisible);
    }

    [AvaloniaFact]
    public async Task WidgetBranchSubmenu_UsesTheSameActions()
    {
        var (window, _) = await OpenAsync();
        var host = (IBranchWidgetHost)window;

        // main exists in every repository: the shared row acts on all of them.
        var main = host.RootItems("main").First(i => i.Kind == WidgetItemKind.Branch);
        Assert.Equal(3, main.Node!.Branches.Count);
        var actions = host.SubmenuItems(main).Where(i => i.Kind == WidgetItemKind.Action).ToList();
        Assert.Contains(actions, a => a.ActionId == "branch:Checkout" && a.IsEnabled);
        Assert.Contains(actions, a => a.ActionId == "branch:Merge" && a.Title == "Влить «main» в «SVK-362»…");
        Assert.DoesNotContain(actions, a => a.ActionId == "branch:DeleteRemote");
        Assert.All(actions, a => Assert.Same(main.Node, a.Node));

        // shared does not exist everywhere: the widget lists it under individual repositories, and each row acts on its repository.
        var shared = host.RootItems("shared").Where(i => i.Kind == WidgetItemKind.Branch).ToList();
        Assert.Equal(2, shared.Count);
        Assert.All(shared, s => Assert.Single(s.Node!.Branches));
        Assert.Contains(host.SubmenuItems(shared[1]), a => a.ActionId == "branch:Merge" && a.Title == "Влить «shared» в «main»…");
    }

    [AvaloniaFact]
    public async Task WidgetOptions_ToggleSynchronousControlAndGrouping()
    {
        var (window, viewModel) = await OpenAsync();
        var host = (IBranchWidgetHost)window;
        var options = host.Options();

        Assert.True(options[0].IsChecked);
        options[0].Toggle();
        Assert.False(viewModel.SyncBranches);
        options[1].Toggle();
        Assert.True(viewModel.GroupByRepository);
        Assert.Contains(viewModel.BranchTree, n => n.IsRepositoryGroup && n.Title.StartsWith("backend"));
    }

    [AvaloniaFact]
    public async Task RepositoryColumn_ExpandsOnClick_AndIsRemembered()
    {
        var settings = new AppSettings
        {
            Repositories = [_project], SelectedRepository = _project,
            Layout = new LayoutSettings { DetailsPanelVisible = false }
        };
        var viewModel = new MainWindowViewModel(new GitService(), new MemorySettingsService(settings));
        var window = new MainWindow(viewModel) { Width = 1300, Height = 760 };
        window.Show();
        for (var i = 0; i < 400 && viewModel.Log.Rows.Select(r => r.RepositoryPath).Distinct().Count() < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        window.UpdateLayout();

        var cell = window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "RepositoryCell" && b.IsEffectivelyVisible);
        Assert.Equal(GraphMetrics.CollapsedRepositoryColumnWidth, cell.Bounds.Width);
        var selected = viewModel.Log.SelectedRow;

        var point = cell.TranslatePoint(new Avalonia.Point(3, 10), window)!.Value;
        window.MouseDown(point, Avalonia.Input.MouseButton.Left);
        window.MouseUp(point, Avalonia.Input.MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.True(viewModel.LogRepositoryColumnExpanded);
        Assert.True(settings.Layout.LogRepositoryColumnExpanded);
        Assert.True(cell.Bounds.Width > 60);
        Assert.Same(selected, viewModel.Log.SelectedRow);
        Assert.False(viewModel.DetailsPanelVisible);
        Assert.Contains(viewModel.Log.Rows, r => r.RepositoryLabel == "vue");
    }

    [AvaloniaFact]
    public async Task WidgetOpens_FromTheBranchButton()
    {
        var (window, viewModel) = await OpenAsync();
        window.FindControl<Button>("BranchButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 10; i++) Dispatcher.UIThread.RunJobs();

        Assert.True(window.FindControl<Avalonia.Controls.Primitives.Popup>("BranchWidgetPopup")!.IsOpen);
        var widget = window.FindControl<BranchWidget>("BranchWidgetView")!;
        Assert.Equal(3, widget.RootItems.Count(i => i.Kind == WidgetItemKind.Repository));
    }
}
