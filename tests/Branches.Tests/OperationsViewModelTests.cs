using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.Tests;

/// <summary>End-to-end M5 checks: ViewModel with real git (conflicts and banner, Smart Checkout, Update).</summary>
public sealed class OperationsViewModelTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-opsvm");

    public void Dispose()
    {
        // A background log reload may still have git running in the repository directory: retry deletion several times.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                TestGit.DeleteDirectory(Path.GetDirectoryName(_root)!);
                return;
            }
            catch (IOException) when (attempt < 40)
            {
                Thread.Sleep(100);
            }
        }
    }

    private static async Task<MainWindowViewModel> OpenAsync(string repo, OperationSettings? operations = null)
    {
        var settings = new AppSettings { Repositories = [repo], SelectedRepository = repo, Operations = operations ?? new OperationSettings() };
        var viewModel = new MainWindowViewModel(new GitService(), new MemorySettingsService(settings));
        await viewModel.InitializeAsync();
        return viewModel;
    }

    private static BranchInfo Local(MainWindowViewModel viewModel, string name) =>
        Flatten(viewModel.BranchTree).Select(n => n.Branch).First(b => b is { Kind: BranchKind.Local } && b.Name == name)!;

    private static IEnumerable<BranchNodeViewModel> Flatten(IEnumerable<BranchNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in Flatten(node.Children)) yield return child;
        }
    }

    [Fact]
    public async Task MergeConflict_ShowsBanner_ThenResolveAndContinue()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.PrepareConflict(repo);
        var viewModel = await OpenAsync(repo);

        await viewModel.MergeAsync(Local(viewModel, "other"), MergeMode.Default);

        Assert.False(viewModel.HasError);
        Assert.True(viewModel.HasOperation);
        Assert.Equal(RepositoryOperation.Merge, viewModel.ActiveOperation);
        Assert.Equal(["file.txt"], viewModel.ConflictedFiles.Select(f => f.Path));
        Assert.False(viewModel.CanSkipOperation);

        File.WriteAllText(Path.Combine(repo, "file.txt"), "resolved");
        viewModel.ConflictedFiles[0].MarkResolvedCommand.Execute(null);
        await WaitAsync(() => viewModel.ConflictedFiles.Count == 0);

        await viewModel.ContinueOperationAsync();
        Assert.False(viewModel.HasOperation);
        Assert.False(viewModel.HasError);
    }

    [Fact]
    public async Task RebaseConflict_AbortRestoresRepository()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.PrepareConflict(repo);
        TestGit.Run(repo, "switch", "other");
        var viewModel = await OpenAsync(repo);

        await viewModel.RebaseOntoAsync(Local(viewModel, "main"));
        Assert.Equal(RepositoryOperation.Rebase, viewModel.ActiveOperation);
        Assert.True(viewModel.CanSkipOperation);

        await viewModel.AbortOperationAsync();
        Assert.False(viewModel.HasOperation);
        Assert.Equal("other side", File.ReadAllText(Path.Combine(repo, "file.txt")));
    }

    [Fact]
    public async Task Checkout_WithLocalChanges_SmartCheckoutCarriesChangesAcross()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "topic text");
        TestGit.Run(repo, "commit", "-am", "topic");
        TestGit.Run(repo, "switch", "main");
        File.WriteAllText(Path.Combine(repo, "unrelated.txt"), "keep me");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "dirty");
        TestGit.Run(repo, "add", "unrelated.txt");

        var viewModel = await OpenAsync(repo);
        LocalChangesRequest? asked = null;
        viewModel.LocalChangesPrompt = request =>
        {
            asked = request;
            return Task.FromResult(LocalChangesChoice.Smart);
        };

        await viewModel.CheckoutBranchAsync(Local(viewModel, "topic"));

        Assert.NotNull(asked);
        Assert.Equal("topic", asked!.BranchName);
        Assert.Equal("topic", viewModel.CurrentBranchName);
        // file.txt differs between branches, so restoring the change conflicts and keeps the stash; unrelated.txt was restored.
        Assert.True(File.Exists(Path.Combine(repo, "unrelated.txt")));
    }

    [Fact]
    public async Task Checkout_WithLocalChanges_CancelLeavesEverythingAsItWas()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "topic text");
        TestGit.Run(repo, "commit", "-am", "topic");
        TestGit.Run(repo, "switch", "main");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "dirty");

        var viewModel = await OpenAsync(repo);
        viewModel.LocalChangesPrompt = _ => Task.FromResult(LocalChangesChoice.Cancel);

        await viewModel.CheckoutBranchAsync(Local(viewModel, "topic"));

        Assert.Equal("main", viewModel.CurrentBranchName);
        Assert.Equal("dirty", File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.False(viewModel.HasError);
    }

    [Fact]
    public async Task Delete_UnmergedBranch_AsksThenForceDeletes()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(Path.Combine(repo, "t.txt"), "t");
        TestGit.Run(repo, "add", ".");
        TestGit.Run(repo, "commit", "-m", "topic work");
        TestGit.Run(repo, "switch", "main");

        var viewModel = await OpenAsync(repo);
        UnmergedDeleteRequest? asked = null;
        viewModel.UnmergedDeletePrompt = request =>
        {
            asked = request;
            return Task.FromResult(true);
        };
        viewModel.SelectedBranch = Flatten(viewModel.BranchTree).First(n => n.Branch?.Name == "topic");

        await viewModel.DeleteSelectedAsync();

        Assert.Equal(["topic work"], asked!.Commits.Select(c => c.Subject));
        Assert.DoesNotContain(Flatten(viewModel.BranchTree), n => n.Branch?.Name == "topic");
    }

    [Fact]
    public async Task Update_PullsFromUpstream_AndPushPublishesNewBranch()
    {
        var bare = Path.Combine(_root, "bare.git");
        Directory.CreateDirectory(bare);
        TestGit.Run(bare, "init", "--bare", "-b", "main");
        var a = TestGit.CreateRepository(_root, "a");
        TestGit.Run(a, "remote", "add", "origin", bare);
        TestGit.Run(a, "push", "-u", "origin", "main");

        var b = Path.Combine(_root, "b");
        TestGit.Run(_root, "clone", bare, b);
        TestGit.Run(b, "config", "user.email", "x@example.invalid");
        TestGit.Run(b, "config", "user.name", "X");
        File.WriteAllText(Path.Combine(b, "from-b.txt"), "b");
        TestGit.Run(b, "add", ".");
        TestGit.Run(b, "commit", "-m", "from b");
        TestGit.Run(b, "push");

        var viewModel = await OpenAsync(a);
        await viewModel.UpdateCommand.ExecuteAsync(null);
        Assert.False(viewModel.HasError);
        Assert.True(File.Exists(Path.Combine(a, "from-b.txt")));

        TestGit.Run(a, "switch", "-c", "feature");
        await viewModel.RefreshAsync();
        await viewModel.PushAsync(new PushRequest("origin", "feature", "feature", SetUpstream: true, ForceWithLease: false));
        Assert.False(viewModel.HasError);
        Assert.Contains("feature", TestGit.TryRun(bare, "branch").Stdout);
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(25);
        Assert.True(condition());
    }
}
