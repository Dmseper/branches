using Avalonia.Headless.XUnit;
using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.Tests;

public sealed class MainWindowViewModelTests
{
    private static readonly string RepoPath = FakeGitService.RepoPath;
    private static readonly string OtherPath = TestPaths.P(TestPaths.P(@"C:\code\other"));

    [AvaloniaFact]
    public async Task Search_BurstRebuildsOnlyOnceForLatestQuery_AndClearCancelsPendingSearch()
    {
        var viewModel = CreateViewModel();
        await viewModel.InitializeAsync();
        var roots = viewModel.BranchTree.ToArray();
        var resets = 0;
        viewModel.BranchTree.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++;
        };

        viewModel.SearchText = "f";
        viewModel.SearchText = "fea";
        viewModel.SearchText = "feature";

        Assert.Equal(roots, viewModel.BranchTree);
        await WaitUntil(() => Names(viewModel).SequenceEqual(new[] { "feature/one", "origin/feature/one" }));
        Assert.Equal(1, resets);

        viewModel.SearchText = "missing";
        viewModel.SearchText = "";
        Assert.Contains("main", Names(viewModel));
        var resetsAfterClear = resets;
        await Task.Delay(400);
        Assert.Contains("main", Names(viewModel));
        Assert.Equal(resetsAfterClear, resets);
    }

    [AvaloniaFact]
    public async Task Search_FiltersHierarchyAndKeepsMatchingBranch()
    {
        var viewModel = CreateViewModel();
        await viewModel.InitializeAsync();

        viewModel.SearchText = "feature";
        await WaitUntil(() => !Names(viewModel).Contains("main"));

        var names = Flatten(viewModel.BranchTree).Where(n => n.IsBranch).Select(n => n.Branch!.Name).ToList();
        Assert.Equal(["feature/one", "origin/feature/one"], names);
    }

    [AvaloniaFact]
    public async Task Search_ExpandsEveryGroupSoMatchesAreVisible()
    {
        var viewModel = CreateViewModel();
        await viewModel.InitializeAsync();

        viewModel.SearchText = "feature";
        await WaitUntil(() => !Names(viewModel).Contains("main"));

        var groups = Flatten(viewModel.BranchTree).Where(n => n.IsGroup).ToList();
        Assert.NotEmpty(groups);
        Assert.All(groups, g => Assert.True(g.IsExpanded, $"{g.Title} свёрнута"));
    }

    [Fact]
    public async Task Favorite_IsPersistedAndPinnedAboveBranchSections()
    {
        var settings = new MemorySettingsService(CreateSettings());
        var viewModel = new MainWindowViewModel(new FakeGitService(), settings);
        await viewModel.InitializeAsync();
        viewModel.SelectedBranch = Flatten(viewModel.BranchTree).Single(n => n.Branch?.Name == "feature/one" && n.IsLocal);

        await viewModel.ToggleFavoriteCommand.ExecuteAsync(null);

        Assert.Equal("Избранное", viewModel.BranchTree.First(n => n.Key == "F").Title);
        Assert.True(viewModel.BranchTree[0].IsHead);
        Assert.Contains("Local:feature/one", settings.Value.Favorites[RepoPath]);
    }

    [Fact]
    public async Task CheckoutCommand_IsDisabledForCurrentBranchAndEnabledForOtherBranch()
    {
        var viewModel = CreateViewModel();
        await viewModel.InitializeAsync();
        viewModel.SelectedBranch = Flatten(viewModel.BranchTree).First(n => n.Branch?.Name == "main");
        Assert.False(viewModel.CheckoutCommand.CanExecute(null));

        viewModel.SelectedBranch = Flatten(viewModel.BranchTree).First(n => n.Branch?.Name == "feature/one");
        Assert.True(viewModel.CheckoutCommand.CanExecute(null));
    }

    [Fact]
    public async Task SwitchingCancelsThePreviousAutoFetchAndRefreshDoesNotFetchAgain()
    {
        var settings = CreateSettings();
        settings.Repositories.Add(OtherPath);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var git = new FakeGitService { FetchGate = gate };
        var vm = new MainWindowViewModel(git, new MemorySettingsService(settings));
        await vm.InitializeAsync();
        await vm.RefreshSilentAsync();
        Assert.DoesNotContain(git.Calls, call => call.StartsWith("fetch:"));
        var first = vm.SelectedRepository!;
        try
        {
            await vm.SelectRepositoryAsync(vm.Repositories.Single(r => r.Path == OtherPath));
            await WaitUntil(() => git.Calls.Contains($"fetch:{OtherPath}"));
            Assert.Equal("main", vm.CurrentBranchName);
            git.FetchGate = null;
            await vm.SelectRepositoryAsync(first);
            await WaitUntil(() => git.Calls.Contains($"fetch:{RepoPath}") && !vm.IsBusy);
            await vm.SelectRepositoryAsync(first);
            await vm.RefreshAsync();
            Assert.Equal([$"fetch:{OtherPath}", $"fetch:{RepoPath}"], git.Calls.Where(c => c.StartsWith("fetch:")));
            Assert.False(vm.HasError);
        }
        finally { gate.TrySetResult(); }
    }

    [Fact]
    public async Task OperationStartedWhileBusy_IsQueuedNotDropped()
    {
        var git = new FakeGitService { FetchGate = new TaskCompletionSource() };
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(CreateSettings()));
        await viewModel.InitializeAsync();

        var fetch = viewModel.FetchCommand.ExecuteAsync(null);
        var create = viewModel.CreateBranchAsync("topic", checkout: false);

        Assert.False(create.IsCompleted);
        Assert.DoesNotContain(git.Calls, c => c.StartsWith("create:"));

        git.FetchGate.SetResult();
        await Task.WhenAll(fetch, create);

        Assert.Contains($"create:{RepoPath}:topic:main:False", git.Calls);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task ManualRefresh_UpgradesAWaitingBackgroundRefreshAndWaitsForIt()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rootReads = 0;
        var git = new FakeGitService { FetchGate = gate, RootFor = path => { rootReads++; return path; } };
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(CreateSettings()));
        await viewModel.InitializeAsync();

        var fetch = viewModel.FetchCommand.ExecuteAsync(null);
        var background = viewModel.RefreshSilentAsync();
        var manual = viewModel.RefreshAsync();
        try
        {
            Assert.False(background.IsCompleted);
            Assert.False(manual.IsCompleted);
        }
        finally { gate.TrySetResult(); }

        await Task.WhenAll(fetch, background, manual);
        Assert.Equal(2, rootReads);
    }

    [Fact]
    public async Task ConflictsFromBeforeSwitchingAwayAndBack_AreNeverPublished()
    {
        var git = new FakeGitService();
        var settings = CreateSettings();
        settings.Repositories.Add(OtherPath);
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(settings));
        await viewModel.InitializeAsync();
        var first = viewModel.SelectedRepository;
        var second = viewModel.Repositories.Single(r => r.Path == OtherPath);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        git.StateFor = path => FakeGitService.DefaultState(path) with { Operation = RepositoryOperation.Merge };
        git.ConflictedFilesFor = _ => { entered.TrySetResult(); return result.Task; };
        var published = new CallLog();
        viewModel.ConflictedFiles.CollectionChanged += (_, args) =>
        {
            if (args.NewItems is not null)
                foreach (ConflictFileItem item in args.NewItems) published.Add(item.Path);
        };

        var refresh = viewModel.RefreshSilentAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        git.StateFor = path => FakeGitService.DefaultState(path);
        viewModel.SelectedRepository = second;
        viewModel.SelectedRepository = first;
        result.SetResult(["old-conflict.txt"]);
        await refresh;
        await viewModel.RefreshAsync();

        Assert.DoesNotContain("old-conflict.txt", published);
        Assert.Empty(viewModel.ConflictedFiles);
    }

    [Fact]
    public async Task SwitchingRepositoryDuringOperation_NeverShowsForeignBranches()
    {
        var git = new FakeGitService
        {
            FetchGate = new TaskCompletionSource(),
            StateFor = path => FakeGitService.DefaultState(path, new BranchInfo(path == RepoPath ? "only-in-a" : "only-in-b", BranchKind.Local))
        };
        var settings = CreateSettings();
        settings.Repositories.Add(OtherPath);
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(settings));
        await viewModel.InitializeAsync();

        var fetch = viewModel.FetchCommand.ExecuteAsync(null);
        viewModel.SelectedRepository = viewModel.Repositories.Single(r => r.Path == OtherPath);
        git.FetchGate.SetResult();
        await fetch;
        await WaitUntil(() => Names(viewModel).Contains("only-in-b"));

        Assert.DoesNotContain("only-in-a", Names(viewModel));
    }

    [Fact]
    public async Task Refresh_KeepsSelectionAndCollapsedGroups()
    {
        var git = new FakeGitService();
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(CreateSettings()));
        await viewModel.InitializeAsync();
        viewModel.BranchTree.Single(n => n.Key == "R").IsExpanded = false;
        viewModel.SelectedBranch = Flatten(viewModel.BranchTree).Single(n => n.Branch?.Name == "feature/one" && n.IsLocal);

        git.StateFor = path => FakeGitService.DefaultState(path, new BranchInfo("hotfix", BranchKind.Local));
        await viewModel.RefreshAsync();

        Assert.Contains("hotfix", Names(viewModel));
        Assert.Equal("feature/one", viewModel.SelectedBranch?.Branch?.Name);
        Assert.False(viewModel.BranchTree.Single(n => n.Key == "R").IsExpanded);
    }

    [Fact]
    public async Task Rename_MovesFavoriteToNewName()
    {
        var settings = CreateSettings();
        settings.Favorites[RepoPath] = ["Local:feature/one"];
        var memory = new MemorySettingsService(settings);
        var git = new FakeGitService();
        var viewModel = new MainWindowViewModel(git, memory);
        await viewModel.InitializeAsync();
        viewModel.SelectedBranch = Flatten(viewModel.BranchTree).First(n => n.Branch?.Name == "feature/one" && n.IsLocal);

        await viewModel.RenameSelectedAsync("feature/renamed");

        Assert.Contains($"rename:{RepoPath}:feature/one:feature/renamed", git.Calls);
        Assert.Contains("Local:feature/renamed", memory.Value.Favorites[RepoPath]);
        Assert.DoesNotContain("Local:feature/one", memory.Value.Favorites[RepoPath]);
    }

    [Fact]
    public async Task Checkout_OfBranchInAnotherWorktree_ExplainsWhereWithoutCallingGit()
    {
        var git = new FakeGitService
        {
            StateFor = path => FakeGitService.DefaultState(path, new BranchInfo("wt-branch", BranchKind.Local, WorktreePath: TestPaths.P(@"C:\code\wt")))
        };
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(CreateSettings()));
        await viewModel.InitializeAsync();
        var node = Flatten(viewModel.BranchTree).Single(n => n.Branch?.Name == "wt-branch");
        viewModel.SelectedBranch = node;

        await viewModel.CheckoutBranchAsync(node.Branch!);

        Assert.Equal("Ветка открыта в другом worktree", viewModel.ErrorTitle);
        Assert.Contains(TestPaths.P(@"C:\code\wt"), viewModel.ErrorDetails);
        Assert.DoesNotContain(git.Calls, c => c.StartsWith("checkout:"));
    }

    [Fact]
    public async Task MissingRepositoryFolder_IsMarkedUnavailable()
    {
        var git = new FakeGitService { StateException = new RepositoryUnavailableException("нет папки") };
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(CreateSettings()));

        await viewModel.InitializeAsync();

        Assert.False(viewModel.SelectedRepository!.IsAvailable);
        Assert.Equal("Папка недоступна", viewModel.SelectedRepository.Subtitle);
        Assert.True(viewModel.HasError);
        Assert.Empty(viewModel.BranchTree);
    }

    [Fact]
    public async Task AddingSubfolder_SelectsRepositoryRootWithoutDuplicates()
    {
        var git = new FakeGitService { RootFor = _ => RepoPath };
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(CreateSettings()));
        await viewModel.InitializeAsync();

        await viewModel.AddRepositoryAsync(RepoPath + @"\src\deep");
        await viewModel.AddRepositoryAsync(RepoPath + @"\");

        Assert.Single(viewModel.Repositories);
    }

    [Fact]
    public async Task AddingNonRepository_ShowsError()
    {
        var git = new FakeGitService { RootFor = _ => null };
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(CreateSettings()));
        await viewModel.InitializeAsync();

        await viewModel.AddRepositoryAsync(TestPaths.P(@"C:\temp"));

        Assert.Equal("Это не Git-репозиторий", viewModel.ErrorTitle);
        Assert.Single(viewModel.Repositories);
    }

    [Fact]
    public async Task GitFailure_IsExplainedWithAffectedFiles()
    {
        var git = new FakeGitService
        {
            CheckoutException = new GitOperationException("Не удалось переключить ветку.", new GitResult(false, "",
                "error: Your local changes to the following files would be overwritten by checkout:\n\tsrc/a.cs\n\tsrc/b.cs\nPlease commit", 1))
        };
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(CreateSettings()));
        await viewModel.InitializeAsync();
        var node = Flatten(viewModel.BranchTree).First(n => n.Branch?.Name == "feature/one");
        viewModel.SelectedBranch = node;

        await viewModel.CheckoutBranchAsync(node.Branch!);

        Assert.Equal("Локальные изменения мешают операции", viewModel.ErrorTitle);
        Assert.Contains("src/a.cs", viewModel.ErrorDetails);
        Assert.Contains("src/b.cs", viewModel.ErrorDetails);
    }

    [Fact]
    public async Task SilentRefresh_DoesNotClearVisibleError()
    {
        var git = new FakeGitService();
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(CreateSettings()));
        await viewModel.InitializeAsync();
        git.RootFor = _ => null;
        await viewModel.AddRepositoryAsync(TestPaths.P(@"C:\temp"));
        Assert.True(viewModel.HasError);

        await viewModel.RefreshSilentAsync();

        Assert.True(viewModel.HasError);
    }

    [Fact]
    public async Task BranchNodes_ShowAheadBehindAndGoneUpstream()
    {
        var git = new FakeGitService
        {
            StateFor = path => FakeGitService.DefaultState(path,
                new BranchInfo("diverged", BranchKind.Local, Upstream: "origin/diverged", Ahead: 2, Behind: 1),
                new BranchInfo("stale", BranchKind.Local, Upstream: "origin/stale", IsGone: true))
        };
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(CreateSettings()));
        await viewModel.InitializeAsync();
        var nodes = Flatten(viewModel.BranchTree).Where(n => n.IsBranch).ToList();

        Assert.Equal("↑2 ↓1", nodes.First(n => n.Branch!.Name == "diverged").SyncLabel);
        Assert.Equal("upstream удалён", nodes.First(n => n.Branch!.Name == "stale").SyncLabel);
        Assert.False(nodes.First(n => n.Branch!.Name == "main").HasSync);
    }

    [Fact]
    public async Task Watcher_IsCreatedForGitDirAndTriggersSilentRefresh()
    {
        var git = new FakeGitService();
        var watchers = new FakeWatcherFactory();
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(CreateSettings()), watchers: watchers);
        await viewModel.InitializeAsync();
        var watcher = Assert.Single(watchers.Created);
        Assert.Equal(RepoPath + @"\.git", watcher.GitDir);
        var before = git.Calls.Count(c => c.StartsWith("state:"));

        watcher.Raise();

        await WaitUntil(() => git.Calls.Count(c => c.StartsWith("state:")) > before);
    }

    [Fact]
    public async Task Watcher_IsReplacedWhenRepositoryChangesAndPausedWhenWindowInactive()
    {
        var watchers = new FakeWatcherFactory();
        var settings = CreateSettings();
        settings.Repositories.Add(OtherPath);
        var viewModel = new MainWindowViewModel(new FakeGitService(), new MemorySettingsService(settings), watchers: watchers);
        await viewModel.InitializeAsync();
        var first = Assert.Single(watchers.Created);

        viewModel.SetWindowActive(false);
        Assert.True(first.Paused);
        viewModel.SetWindowActive(true);
        Assert.False(first.Paused);

        viewModel.SelectedRepository = viewModel.Repositories.Single(r => r.Path == OtherPath);
        await WaitUntil(() => watchers.Created.Count == 2);

        Assert.True(first.Disposed);
        Assert.Equal(OtherPath + @"\.git", watchers.Created[1].GitDir);
    }

    [AvaloniaFact]
    public async Task Watcher_DelayedNotificationIsIgnoredAfterSelectionAndWindowClose()
    {
        var git = new FakeGitService();
        var watchers = new FakeWatcherFactory();
        var settings = CreateSettings();
        settings.Repositories.Add(OtherPath);
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(settings), watchers: watchers);
        var window = new Branches.App.Views.MainWindow(viewModel) { ShowActivated = false };
        window.Show();
        await WaitUntil(() => watchers.Created.Count == 1 && !viewModel.IsBusy);
        var obsolete = Assert.Single(watchers.Created).CaptureNotification();
        Assert.NotNull(obsolete);
        viewModel.SelectedRepository = viewModel.Repositories.Single(repo => repo.Path == OtherPath);
        await WaitUntil(() => watchers.Created.Count == 2 && !viewModel.IsBusy);
        var current = watchers.Created[1].CaptureNotification();
        Assert.NotNull(current);
        var calls = git.Calls.Count(call => call.StartsWith("state:"));
        obsolete();
        window.Close();
        current();
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);

        Assert.All(watchers.Created, watcher => Assert.True(watcher.Disposed));
        Assert.Equal(calls, git.Calls.Count(call => call.StartsWith("state:")));
    }

    [Theory]
    [InlineData(RepositoryOperation.Merge, "идёт merge")]
    [InlineData(RepositoryOperation.Rebase, "идёт rebase")]
    [InlineData(RepositoryOperation.CherryPick, "идёт cherry-pick")]
    [InlineData(RepositoryOperation.Revert, "идёт revert")]
    public async Task UnfinishedOperation_IsShownNextToBranch(RepositoryOperation operation, string text)
    {
        var git = new FakeGitService { StateFor = path => FakeGitService.DefaultState(path) with { Operation = operation } };
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(CreateSettings()));

        await viewModel.InitializeAsync();

        Assert.Equal($"main · {text}", viewModel.CurrentBranchLabel);
    }

    [Fact]
    public async Task Layout_IsRestoredFromSettingsWithoutRewritingThem()
    {
        var settings = CreateSettings();
        settings.Layout = new LayoutSettings { BranchesPanelWidth = 412, BranchesPanelVisible = false, GroupByDirectory = false };
        var memory = new CountingSettingsService(settings);
        var viewModel = new MainWindowViewModel(new FakeGitService(), memory);

        await viewModel.InitializeAsync();

        Assert.Equal(412, viewModel.BranchesPanelWidth);
        Assert.False(viewModel.BranchesPanelVisible);
        Assert.False(viewModel.GroupByDirectory);
        Assert.True(memory.Saves <= 1, $"Раскладка не должна перезаписываться при загрузке, сохранений: {memory.Saves}");
    }

    [Fact]
    public async Task Layout_ChangesArePersisted()
    {
        var memory = new MemorySettingsService(CreateSettings());
        var viewModel = new MainWindowViewModel(new FakeGitService(), memory);
        await viewModel.InitializeAsync();

        viewModel.BranchesPanelVisible = false;
        viewModel.BranchesPanelWidth = 350;
        viewModel.GroupByDirectory = false;

        Assert.False(memory.Value.Layout.BranchesPanelVisible);
        Assert.Equal(350, memory.Value.Layout.BranchesPanelWidth);
        Assert.False(memory.Value.Layout.GroupByDirectory);
    }

    [Fact]
    public async Task PanelWidth_IsClampedSoItCannotDisappear()
    {
        var memory = new MemorySettingsService(CreateSettings());
        var viewModel = new MainWindowViewModel(new FakeGitService(), memory);
        await viewModel.InitializeAsync();

        viewModel.BranchesPanelWidth = 5;
        Assert.Equal(LayoutSettings.MinPanelWidth, memory.Value.Layout.BranchesPanelWidth);

        viewModel.BranchesPanelWidth = 5000;
        Assert.Equal(LayoutSettings.MaxPanelWidth, memory.Value.Layout.BranchesPanelWidth);
    }

    [Fact]
    public async Task FlatMode_ShowsFullBranchNamesWithoutFolders()
    {
        var viewModel = CreateViewModel();
        await viewModel.InitializeAsync();

        viewModel.GroupByDirectory = false;

        var nodes = Flatten(viewModel.BranchTree).ToList();
        Assert.DoesNotContain(nodes, n => n.IsSubGroup);
        Assert.Contains(nodes, n => n.IsBranch && n.Title == "feature/one");
        Assert.Contains(nodes, n => n.IsBranch && n.Title == "origin/feature/one");
    }

    [Fact]
    public async Task Selection_SurvivesSwitchingBetweenFlatAndGroupedMode()
    {
        var viewModel = CreateViewModel();
        await viewModel.InitializeAsync();
        viewModel.SelectedBranch = Flatten(viewModel.BranchTree).First(n => n.Branch?.Name == "feature/one" && n.IsLocal);

        viewModel.GroupByDirectory = false;
        Assert.Equal("feature/one", viewModel.SelectedBranch?.Branch?.Name);

        viewModel.GroupByDirectory = true;
        Assert.Equal("feature/one", viewModel.SelectedBranch?.Branch?.Name);
    }

    [Fact]
    public async Task NodeToolTip_ExplainsUpstreamSyncAndWorktree()
    {
        var git = new FakeGitService
        {
            StateFor = path => FakeGitService.DefaultState(path,
                new BranchInfo("busy", BranchKind.Local, Upstream: "origin/busy", Ahead: 2, Behind: 1, WorktreePath: TestPaths.P(@"C:\wt")))
        };
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(CreateSettings()));
        await viewModel.InitializeAsync();

        var tip = Flatten(viewModel.BranchTree).First(n => n.Branch?.Name == "busy").ToolTipText!;

        Assert.Contains("origin/busy", tip);
        Assert.Contains("Впереди upstream на 2", tip);
        Assert.Contains("Позади upstream на 1", tip);
        Assert.Contains(TestPaths.P(@"C:\wt"), tip);
        Assert.Null(Flatten(viewModel.BranchTree).First(n => n.IsGroup).ToolTipText);
    }

    [AvaloniaFact]
    public async Task Roots_AreMarkedSoTheViewCanStyleThemApartFromFolders()
    {
        var viewModel = CreateViewModel();
        await viewModel.InitializeAsync();
        viewModel.SearchText = "feature";
        await WaitUntil(() => !Names(viewModel).Contains("main"));

        var nodes = Flatten(viewModel.BranchTree).Where(n => n.IsGroup).ToList();

        Assert.All(nodes.Where(n => n.Key is "L" or "R"), n => Assert.True(n.IsRoot));
        Assert.All(nodes.Where(n => n.Key.Contains('/')), n => Assert.True(n.IsSubGroup));
    }

    private static MainWindowViewModel CreateViewModel() =>
        new(new FakeGitService(), new MemorySettingsService(CreateSettings()));

    private static AppSettings CreateSettings() => new()
    {
        Repositories = [RepoPath],
        SelectedRepository = RepoPath
    };

    private static List<string> Names(MainWindowViewModel viewModel) =>
        Flatten(viewModel.BranchTree).Where(n => n.IsBranch).Select(n => n.Branch!.Name).ToList();

    private static IEnumerable<BranchNodeViewModel> Flatten(IEnumerable<BranchNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in Flatten(node.Children)) yield return child;
        }
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition(), "Условие не выполнилось за 3 секунды");
    }
}
