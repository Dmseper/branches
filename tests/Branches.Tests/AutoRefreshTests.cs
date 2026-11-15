using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.Tests;

/// <summary>End-to-end check without fakes: real git, real watcher, external changes as if made from a terminal or IDEA.</summary>
public sealed class AutoRefreshTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("Branches.AutoRefresh.Tests");

    private async Task<(MainWindowViewModel ViewModel, string Repo)> OpenAsync()
    {
        var repo = TestGit.CreateRepository(_root, "auto");
        var settings = new AppSettings { Repositories = [repo], SelectedRepository = repo };
        var viewModel = new MainWindowViewModel(new GitService(), new MemorySettingsService(settings), watchers: new RepositoryWatcherFactory());
        await viewModel.InitializeAsync();
        await WaitUntil(() => viewModel.Log.Rows.Count == 1);
        return (viewModel, repo);
    }

    private static async Task WaitUntil(Func<bool> condition, int seconds = 15)
    {
        for (var i = 0; i < seconds * 100 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition(), "Условие не выполнилось вовремя");
    }

    [Fact]
    public async Task CommitMadeOutside_AppearsInTheLogAndKeepsTheSelection()
    {
        var (viewModel, repo) = await OpenAsync();
        var original = viewModel.Log.Rows[0];
        viewModel.Log.SelectedRow = original;

        TestGit.Run(repo, "commit", "--allow-empty", "-m", "сделано снаружи");

        await WaitUntil(() => viewModel.Log.Rows.Count == 2);
        Assert.Equal("сделано снаружи", viewModel.Log.Rows[0].Subject);
        Assert.Equal(original.Commit.Hash, viewModel.Log.SelectedRow!.Commit.Hash);
        Assert.Contains(viewModel.Log.Rows[0].Labels, l => l.IsCurrentBranch && l.Text == "main");
        // The new commit is highlighted; the old one is not.
        Assert.True(viewModel.Log.Rows[0].IsNew);
        Assert.False(viewModel.Log.Rows[1].IsNew);
    }

    [Fact]
    public async Task BranchCreatedOutside_ShowsUpInTheTreeAndAsALabel()
    {
        var (viewModel, repo) = await OpenAsync();

        TestGit.Run(repo, "branch", "from-terminal");

        await WaitUntil(() => viewModel.BranchTree.SelectMany(n => n.Children).Any(n => n.Branch?.Name == "from-terminal"));
        await WaitUntil(() => viewModel.Log.Rows[0].Labels.Any(l => l.Text == "from-terminal"));
    }

    [Fact]
    public async Task TagCreatedOutside_ShowsUpInTheLogLabels()
    {
        var (viewModel, repo) = await OpenAsync();

        TestGit.Run(repo, "tag", "v-outside");

        await WaitUntil(() => viewModel.Log.Rows[0].Labels.Any(l => l is { IsTag: true, Text: "v-outside" }));
    }

    [Fact]
    public async Task CheckoutOutside_MovesTheCurrentBranchMarker()
    {
        var (viewModel, repo) = await OpenAsync();
        TestGit.Run(repo, "branch", "topic");
        await WaitUntil(() => viewModel.Log.Rows[0].Labels.Any(l => l.Text == "topic"));

        TestGit.Run(repo, "switch", "topic");

        await WaitUntil(() => viewModel.Log.Rows[0].Labels.Any(l => l is { IsCurrentBranch: true, Text: "topic" }));
        Assert.Equal("topic", viewModel.CurrentBranchName);
    }

    [Fact]
    public async Task MergeFromOutside_ShowsTheMergeCommitWithTwoParents()
    {
        var (viewModel, repo) = await OpenAsync();
        TestGit.Run(repo, "switch", "-c", "feature");
        File.WriteAllText(Path.Combine(repo, "f.txt"), "f");
        TestGit.Run(repo, "add", ".");
        TestGit.Run(repo, "commit", "-m", "feature work");
        TestGit.Run(repo, "switch", "main");
        File.WriteAllText(Path.Combine(repo, "m.txt"), "m");
        TestGit.Run(repo, "add", ".");
        TestGit.Run(repo, "commit", "-m", "main work");
        await WaitUntil(() => viewModel.Log.Rows.Count == 3);

        TestGit.Run(repo, "merge", "--no-ff", "feature", "-m", "слияние");

        await WaitUntil(() => viewModel.Log.Rows.Count == 4);
        var merge = viewModel.Log.Rows[0];
        Assert.Equal(2, merge.Commit.Parents.Count);
        Assert.True(merge.Graph.ColumnCount >= 2);
        GraphAssertions.Continuity(viewModel.Log.Rows.Select(r => r.Graph).ToList());
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);
}
