using Branches.App.Models;
using Branches.App.ViewModels;

namespace Branches.Tests;

/// <summary>Branch tree and log integration: branch selection, repository changes, refresh when refs move.</summary>
public sealed class MainWindowLogTests
{
    private static readonly string RepoPath = FakeGitService.RepoPath;
    private static readonly string OtherPath = TestPaths.P(@"C:\code\other");

    private static AppSettings Settings(params string[] extraRepositories) => new()
    {
        Repositories = [RepoPath, .. extraRepositories],
        SelectedRepository = RepoPath
    };

    private static int LogCalls(FakeGitService git) => git.Calls.Count(c => c.StartsWith("log:"));

    private static IEnumerable<BranchNodeViewModel> Flatten(IEnumerable<BranchNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in Flatten(node.Children)) yield return child;
        }
    }

    private static BranchNodeViewModel NodeOf(MainWindowViewModel viewModel, string name, BranchKind kind = BranchKind.Local) =>
        Flatten(viewModel.BranchTree).First(n => n.Branch?.Name == name && n.Branch.Kind == kind);

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition(), "Условие не выполнилось за 3 секунды");
    }

    private static async Task<(MainWindowViewModel ViewModel, FakeGitService Git)> OpenAsync(FakeGitService? git = null, AppSettings? settings = null)
    {
        git ??= new FakeGitService();
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(settings ?? Settings()));
        await viewModel.InitializeAsync();
        return (viewModel, git);
    }

    [Fact]
    public async Task Log_IsLoadedForTheSelectedRepository()
    {
        var (viewModel, git) = await OpenAsync(new FakeGitService { LogCommits = FakeGitService.LinearCommits(4) });

        await WaitUntil(() => viewModel.Log.Rows.Count == 4);

        Assert.Equal(RepoPath, viewModel.Log.RepositoryPath);
        Assert.Equal(1, LogCalls(git));
    }

    [Fact]
    public async Task SelectingABranch_FiltersTheLogByItsFullRef()
    {
        var (viewModel, git) = await OpenAsync();

        viewModel.SelectedBranch = NodeOf(viewModel, "feature/one");
        await WaitUntil(() => git.Calls.Any(c => c.Contains("refs/heads/feature/one")));
        Assert.Equal(["refs/heads/feature/one"], viewModel.Log.BranchRefs);
        Assert.Equal("feature/one", viewModel.Log.BranchFilterLabel);

        viewModel.SelectedBranch = NodeOf(viewModel, "origin/feature/one", BranchKind.Remote);
        await WaitUntil(() => git.Calls.Any(c => c.Contains("refs/remotes/origin/feature/one")));
        Assert.Equal(["refs/remotes/origin/feature/one"], viewModel.Log.BranchRefs);
    }

    [Fact]
    public async Task SelectingHeadOrASection_ShowsHeadOrEverything()
    {
        var (viewModel, _) = await OpenAsync();

        viewModel.SelectedBranch = viewModel.BranchTree.Single(n => n.IsHead);
        await WaitUntil(() => viewModel.Log.BranchRefs.Count == 1);
        Assert.Equal(["HEAD"], viewModel.Log.BranchRefs);

        viewModel.SelectedBranch = viewModel.BranchTree.Single(n => n.Key == "L");
        await WaitUntil(() => viewModel.Log.BranchRefs.Count == 0);
        Assert.False(viewModel.Log.HasBranchFilter);
    }

    [Fact]
    public async Task RebuildingTheTree_DoesNotDropTheBranchFilter()
    {
        var (viewModel, _) = await OpenAsync();
        viewModel.SelectedBranch = NodeOf(viewModel, "feature/one");
        await WaitUntil(() => viewModel.Log.HasBranchFilter);

        viewModel.SearchText = "feature";
        viewModel.SearchText = "";
        viewModel.GroupByDirectory = false;

        Assert.Equal(["refs/heads/feature/one"], viewModel.Log.BranchRefs);
        Assert.Equal("feature/one", viewModel.SelectedBranch?.Branch?.Name);
    }

    [Fact]
    public async Task SwitchingRepository_ResetsTheLogAndLoadsTheOtherOne()
    {
        var (viewModel, git) = await OpenAsync(settings: Settings(OtherPath));
        viewModel.SelectedBranch = NodeOf(viewModel, "feature/one");
        await WaitUntil(() => viewModel.Log.HasBranchFilter);

        viewModel.SelectedRepository = viewModel.Repositories.Single(r => r.Path == OtherPath);
        await WaitUntil(() => git.Calls.Any(c => c.StartsWith($"log:{OtherPath}")));

        Assert.Equal(OtherPath, viewModel.Log.RepositoryPath);
        Assert.False(viewModel.Log.HasBranchFilter);
    }

    [Fact]
    public async Task MovedBranchTip_ReloadsTheLog_ButAnUnchangedStateDoesNot()
    {
        var (viewModel, git) = await OpenAsync();
        await WaitUntil(() => LogCalls(git) == 1);

        await viewModel.RefreshAsync();
        await Task.Delay(50);
        Assert.Equal(1, LogCalls(git)); // Nothing changed: the log was not reloaded.

        git.StateFor = path => FakeGitService.DefaultState(path) with { HeadCommit = "new-head" };
        await viewModel.RefreshAsync();
        await WaitUntil(() => LogCalls(git) == 2);
    }

    [Fact]
    public async Task MovedTipOfABranch_IsEnoughToReloadTheLog()
    {
        var (viewModel, git) = await OpenAsync();
        await WaitUntil(() => LogCalls(git) == 1);

        git.StateFor = path => FakeGitService.DefaultState(path) with
        {
            Branches = FakeGitService.DefaultState(path).Branches.Select(b => b.Name == "origin/main" ? b with { Tip = "fetched" } : b).ToList()
        };
        await viewModel.RefreshAsync();

        await WaitUntil(() => LogCalls(git) == 2);
    }

    [Fact]
    public async Task DeletedBranchInTheFilter_IsDroppedInsteadOfBreakingTheLog()
    {
        var (viewModel, git) = await OpenAsync();
        viewModel.SelectedBranch = NodeOf(viewModel, "feature/one");
        await WaitUntil(() => viewModel.Log.HasBranchFilter);

        git.StateFor = path => FakeGitService.DefaultState(path) with
        {
            Branches = FakeGitService.DefaultState(path).Branches.Where(b => b.Name != "feature/one").ToList(),
            HeadCommit = "after-delete"
        };
        await viewModel.RefreshAsync();

        await WaitUntil(() => !viewModel.Log.HasBranchFilter);
        Assert.False(viewModel.Log.HasError);
    }

    [Fact]
    public async Task EmptyRepository_DoesNotAskGitForALog()
    {
        var git = new FakeGitService
        {
            StateFor = path => FakeGitService.DefaultState(path) with { HasCommits = false, Branches = [], CurrentBranch = null }
        };

        var (viewModel, _) = await OpenAsync(git);

        Assert.Equal(0, LogCalls(git));
        Assert.Empty(viewModel.Log.Rows);
    }

    [Fact]
    public async Task LogFailure_IsShownInTheLogAndDoesNotTouchTheBranchPanel()
    {
        var git = new FakeGitService { LogException = new InvalidOperationException("журнал недоступен") };

        var (viewModel, _) = await OpenAsync(git);
        await WaitUntil(() => viewModel.Log.HasError);

        Assert.Equal("журнал недоступен", viewModel.Log.Error);
        Assert.False(viewModel.HasError);
        Assert.NotEmpty(viewModel.BranchTree);
    }

    [Fact]
    public async Task Tags_AreListedInTheirOwnSectionAndCannotBeCheckedOut()
    {
        var git = new FakeGitService
        {
            StateFor = path => FakeGitService.DefaultState(path, new BranchInfo("v1.0", BranchKind.Tag), new BranchInfo("rel/v2", BranchKind.Tag))
        };
        var (viewModel, _) = await OpenAsync(git);

        var tags = viewModel.BranchTree.Single(n => n.Key == "T");
        Assert.Equal("Метки", tags.Title);
        Assert.False(tags.IsExpanded); // Hundreds of tags must not expand automatically.
        var tag = NodeOf(viewModel, "v1.0", BranchKind.Tag);
        Assert.True(tag.IsTag);

        viewModel.SelectedBranch = tag;
        Assert.False(viewModel.CheckoutCommand.CanExecute(null));
        await viewModel.CheckoutBranchAsync(tag.Branch!);
        Assert.DoesNotContain(git.Calls, c => c.StartsWith("checkout:"));
        Assert.Equal(["refs/tags/v1.0"], viewModel.Log.BranchRefs);
    }

    [Fact]
    public async Task StatusBar_CountsBranchesButNotTags()
    {
        var git = new FakeGitService
        {
            StateFor = path => FakeGitService.DefaultState(path, new BranchInfo("v1", BranchKind.Tag), new BranchInfo("v2", BranchKind.Tag))
        };
        var (viewModel, _) = await OpenAsync(git);

        await viewModel.RefreshAsync();

        Assert.Equal("4 веток", viewModel.StatusText);
    }

    [Fact]
    public async Task HeadNode_IsFirstInTheTreeAndHiddenWhileSearching()
    {
        var (viewModel, _) = await OpenAsync();

        var head = viewModel.BranchTree[0];
        Assert.True(head.IsHead);
        Assert.Equal("HEAD (текущая ветка)", head.Title);
        Assert.False(head.IsSubGroup);

        viewModel.SearchText = "main";
        await Task.Delay(400);
        Assert.DoesNotContain(viewModel.BranchTree, n => n.IsHead);
    }
}
