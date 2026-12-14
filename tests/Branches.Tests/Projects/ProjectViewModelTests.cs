using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.Tests;

/// <summary>Multi-repository project with real git: opening, combined tree, synchronized operations, rollback, banner.</summary>
public sealed class ProjectViewModelTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-project");
    private readonly string _project;
    private readonly string _backend;
    private readonly string _docker;
    private readonly string _vue;

    public ProjectViewModelTests()
    {
        _project = Path.Combine(_root, "svk-nuxt");
        _backend = TestGit.CreateRepository(_project, "svk-digital-backend");
        _docker = TestGit.CreateRepository(_project, "svk-digital-docker");
        _vue = TestGit.CreateRepository(_project, "vue");
        foreach (var repo in new[] { _backend, _vue })
        {
            TestGit.Run(repo, "switch", "-c", "SVK-362");
            TestGit.Commit(repo, "SVK-362 work", "A", DateTime.Now.AddMinutes(-10), "b.txt", "svk");
        }
        TestGit.Run(_vue, "branch", "dev", "main");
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

    private static string Current(string repo) => TestGit.TryRun(repo, "branch", "--show-current").Stdout.Trim();

    private async Task<MainWindowViewModel> OpenAsync(AppSettings? settings = null)
    {
        var viewModel = new MainWindowViewModel(new GitService(), new MemorySettingsService(settings ?? new AppSettings()));
        await viewModel.InitializeAsync();
        await viewModel.AddRepositoryAsync(_project);
        return viewModel;
    }

    private static IEnumerable<BranchNodeViewModel> Flatten(IEnumerable<BranchNodeViewModel> nodes) =>
        nodes.SelectMany(n => new[] { n }.Concat(Flatten(n.Children)));

    private static BranchNodeViewModel Node(MainWindowViewModel viewModel, string name, BranchKind kind = BranchKind.Local) =>
        Flatten(viewModel.BranchTree).First(n => n.Branch is { } b && b.Name == name && b.Kind == kind && !n.Key.StartsWith("F"));

    [Fact]
    public async Task FolderWithRepositories_OpensAsOneProject()
    {
        var viewModel = await OpenAsync();

        Assert.False(viewModel.HasError, viewModel.ErrorDetails);
        Assert.True(viewModel.SelectedRepository!.IsProject);
        Assert.True(viewModel.IsMultiRepository);
        Assert.Equal(["svk-digital-backend", "svk-digital-docker", "vue"], viewModel.Members.Select(m => m.Name));
        Assert.Equal("Открыт проект: 3 репозитория", viewModel.StatusText);
        Assert.Equal("SVK-362, main", viewModel.CurrentBranchLabel);
        Assert.Null(viewModel.CurrentBranchName);

        var svk = Node(viewModel, "SVK-362");
        Assert.Equal("(svk-digital-backend, vue)", svk.RepositoryLabel);
        Assert.True(svk.IsCurrentEverywhere);
        Assert.NotNull(svk.CurrentBrush);
        Assert.Equal("", Node(viewModel, "main").RepositoryLabel);
        Assert.Equal("(vue)", Node(viewModel, "dev").RepositoryLabel);
        Assert.Equal(3, Node(viewModel, "main").Branches.Count);

        for (var i = 0; i < 200 && viewModel.Log.Rows.Select(r => r.RepositoryPath).Distinct().Count() < 3; i++) await Task.Delay(25);
        Assert.Equal(3, viewModel.Log.Rows.Select(r => r.RepositoryPath).Distinct().Count());
        Assert.All(viewModel.Log.Rows, r => Assert.True(r.ShowRepository));
    }

    [Fact]
    public async Task Checkout_IsSynchronousAcrossRepositories()
    {
        var viewModel = await OpenAsync();

        await viewModel.CheckoutBranchesAsync(Node(viewModel, "main").Branches);

        Assert.False(viewModel.HasError, viewModel.ErrorDetails);
        Assert.Equal(["main", "main", "main"], new[] { _backend, _docker, _vue }.Select(Current));
        Assert.Equal("main", viewModel.CurrentBranchName);
        Assert.Equal("Текущая ветка: main", viewModel.StatusText);
    }

    [Fact]
    public async Task PartialFailure_IsReportedPerRepository_AndCanBeRolledBack()
    {
        var viewModel = await OpenAsync();
        File.WriteAllText(Path.Combine(_vue, "b.txt"), "local edit");
        string? asked = null;
        viewModel.RollbackPrompt = message =>
        {
            asked = message;
            return Task.FromResult(true);
        };

        await viewModel.CheckoutBranchesAsync(Node(viewModel, "main").Branches);

        Assert.Contains("vue", asked);
        Assert.Equal("Операция выполнена не во всех репозиториях", viewModel.ErrorTitle);
        Assert.Contains("✗ vue", viewModel.ErrorDetails);
        Assert.Contains("✓ svk-digital-backend — возвращён в прежнее состояние", viewModel.ErrorDetails);
        Assert.Equal("SVK-362", Current(_backend));
        Assert.Equal("SVK-362", Current(_vue));
        Assert.Equal("local edit", File.ReadAllText(Path.Combine(_vue, "b.txt")));
    }

    [Fact]
    public async Task PartialFailure_WithoutRollback_LeavesSucceededRepositoriesSwitched()
    {
        var viewModel = await OpenAsync();
        File.WriteAllText(Path.Combine(_vue, "b.txt"), "local edit");
        viewModel.RollbackPrompt = _ => Task.FromResult(false);

        await viewModel.CheckoutBranchesAsync(Node(viewModel, "main").Branches);

        Assert.Equal("main", Current(_backend));
        Assert.Equal("SVK-362", Current(_vue));
        Assert.Contains("✓ svk-digital-backend", viewModel.ErrorDetails);
    }

    [Fact]
    public async Task PartialCheckoutReportsWhenReturningToThePriorBranchFails()
    {
        var viewModel = await OpenAsync();
        File.WriteAllText(Path.Combine(_vue, "b.txt"), "local edit blocks initial checkout");
        var local = Path.Combine(_backend, "b.txt");
        viewModel.RollbackPrompt = _ =>
        {
            File.WriteAllText(local, "local file blocks rollback");
            return Task.FromResult(true);
        };

        await viewModel.CheckoutBranchesAsync(Node(viewModel, "main").Branches);

        Assert.Equal("main", Current(_backend));
        Assert.Equal("local file blocks rollback", File.ReadAllText(local));
        Assert.Contains("✗ svk-digital-backend", viewModel.ErrorDetails);
        Assert.DoesNotContain("svk-digital-backend — возвращён в прежнее состояние", viewModel.ErrorDetails);
    }

    [Fact]
    public async Task PartialCheckoutRestoresTheOriginalDetachedCommit()
    {
        var detached = TestGit.TryRun(_backend, "rev-parse", "HEAD").Stdout.Trim();
        TestGit.Run(_backend, "switch", "--detach", detached);
        var viewModel = await OpenAsync();
        File.WriteAllText(Path.Combine(_vue, "b.txt"), "local edit blocks checkout");
        viewModel.RollbackPrompt = _ => Task.FromResult(true);

        await viewModel.CheckoutBranchesAsync(Node(viewModel, "main").Branches);

        Assert.Equal("", Current(_backend));
        Assert.Equal(detached, TestGit.TryRun(_backend, "rev-parse", "HEAD").Stdout.Trim());
        Assert.Contains("✓ svk-digital-backend — возвращён в прежнее состояние", viewModel.ErrorDetails);
    }

    [Fact]
    public async Task RemoteCheckoutRespectsTheRequestedLocalBranchNameAndReference()
    {
        TestGit.Run(_vue, "remote", "add", "origin", _backend);
        TestGit.Run(_vue, "update-ref", "refs/remotes/origin/main", "main");
        TestGit.Run(_vue, "branch", "--track", "existing", "refs/remotes/origin/main");
        TestGit.Run(_vue, "branch", "origin/main", "SVK-362");
        var viewModel = await OpenAsync();

        await viewModel.CheckoutBranchesAsync(Node(viewModel, "origin/main", BranchKind.Remote).Branches, "chosen-name");

        Assert.False(viewModel.HasError, viewModel.ErrorDetails);
        Assert.Equal("chosen-name", Current(_vue));
        Assert.Equal("refs/remotes/origin/main", TestGit.TryRun(_vue, "rev-parse", "--symbolic-full-name", "@{upstream}").Stdout.Trim());
        Assert.Equal(TestGit.TryRun(_vue, "rev-parse", "refs/remotes/origin/main").Stdout, TestGit.TryRun(_vue, "rev-parse", "HEAD").Stdout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GroupRemoteRollback_RemovesTheNewTrackingBranchAndRestoresTheOriginalConfig(bool priorConfig)
    {
        const string alias = "review.alias";
        var viewModel = await OpenFailingRemoteCheckoutAsync(alias);
        TestGit.Run(_backend, "config", $"branch.{alias}.child.description", "another branch");
        if (priorConfig)
        {
            TestGit.Run(_backend, "config", $"branch.{alias}.remote", "old-origin");
            TestGit.Run(_backend, "config", $"branch.{alias}.merge", "refs/heads/older");
            TestGit.Run(_backend, "config", $"branch.{alias}.description", "original description");
            TestGit.Run(_backend, "config", "branch.autoSetupRebase", "always");
        }
        viewModel.RollbackPrompt = _ =>
        {
            Assert.Equal(alias, Current(_backend));
            Assert.Equal("origin", Config($"branch.{alias}.remote"));
            return Task.FromResult(true);
        };

        await viewModel.CheckoutBranchesAsync(Node(viewModel, "origin/main", BranchKind.Remote).Branches, alias);

        Assert.Equal("SVK-362", Current(_backend));
        Assert.Equal("SVK-362", Current(_vue));
        Assert.NotEqual(0, TestGit.TryRun(_backend, "show-ref", "--verify", "--quiet", "refs/heads/" + alias).Exit);
        Assert.Equal(priorConfig ? "old-origin" : "", Config($"branch.{alias}.remote"));
        Assert.Equal(priorConfig ? "refs/heads/older" : "", Config($"branch.{alias}.merge"));
        Assert.Equal(priorConfig ? "original description" : "", Config($"branch.{alias}.description"));
        Assert.Equal("", Config($"branch.{alias}.rebase"));
        Assert.Equal("another branch", Config($"branch.{alias}.child.description"));
        Assert.Contains("✓ svk-digital-backend — возвращён в прежнее состояние", viewModel.ErrorDetails);
    }

    [Theory]
    [InlineData("branch lock")]
    [InlineData("missing config lock")]
    [InlineData("replaced config lock")]
    public async Task GroupRemoteRollback_ReportsWhichPartsWereRestoredWhenCleanupFails(string failure)
    {
        var failConfigPublication = failure != "branch lock";
        Assert.SkipWhen(failConfigPublication && OperatingSystem.IsWindows(), "The fixture unlinks an open config lock on Unix.");
        const string alias = "review.alias";
        var viewModel = await OpenFailingRemoteCheckoutAsync(alias);
        TestGit.Run(_backend, "config", $"branch.{alias}.remote", "old-origin");
        var git = Path.Combine(_backend, ".git");
        viewModel.RollbackPrompt = async _ =>
        {
            var hook = failConfigPublication ? "reference-transaction" : "post-checkout";
            var replaceLock = failure == "replaced config lock" ? "printf %s replacement > .git/config.lock" : "";
            var script = failConfigPublication ? $$"""
                #!/bin/sh
                [ "$1" = committed ] || exit 0
                while read -r old new ref; do
                    if [ "$ref" = refs/heads/review.alias ] && [ -z "$(printf %s "$new" | tr -d 0)" ]; then
                        rm -f .git/config.lock
                        {{replaceLock}}
                    fi
                done
                """ : """
                #!/bin/sh
                : > .git/refs/heads/review.alias.lock
                """;
            await GitHookScript.WriteAsync(Path.Combine(git, "hooks", hook), script, default);
            return true;
        };

        await viewModel.CheckoutBranchesAsync(Node(viewModel, "origin/main", BranchKind.Remote).Branches, alias);

        Assert.Equal("SVK-362", Current(_backend));
        var branch = TestGit.TryRun(_backend, "show-ref", "--verify", "--quiet", "refs/heads/" + alias);
        Assert.Equal(failConfigPublication ? 1 : 0, branch.Exit);
        Assert.Equal("origin", Config($"branch.{alias}.remote"));
        Assert.Contains("Переключение отменено. Очистка временной ветки review.alias завершилась ошибкой", viewModel.ErrorDetails);
        if (failConfigPublication)
        {
            Assert.Contains("Ветка review.alias удалена. Восстановление настроек отслеживания завершилось ошибкой", viewModel.ErrorDetails);
            var recovery = Assert.Single(Directory.EnumerateFiles(git, ".branches-checkout-*"));
            Assert.Equal("old-origin", TestGit.TryRun(_backend, "config", "--file", recovery, "--get", $"branch.{alias}.remote").Stdout.Trim());
            Assert.Contains(recovery, viewModel.ErrorDetails);
        }
        if (failure == "replaced config lock")
            Assert.Equal("replacement", await File.ReadAllTextAsync(Path.Combine(git, "config.lock")));
    }

    [Theory]
    [InlineData("commit")]
    [InlineData("restored tip")]
    [InlineData("config")]
    [InlineData("worktree")]
    [InlineData("detached")]
    public async Task GroupRemoteRollback_PreservesTheNewBranchWhenItsStateChangesIndependently(string change)
    {
        const string alias = "review.alias";
        var viewModel = await OpenFailingRemoteCheckoutAsync(alias);
        string? newTip = null;
        var otherWorktree = Path.Combine(_root, "other-worktree");
        viewModel.RollbackPrompt = _ =>
        {
            Assert.Equal(alias, Current(_backend));
            switch (change)
            {
                case "commit":
                    TestGit.Run(_backend, "commit", "--allow-empty", "-m", "Independent work");
                    break;
                case "restored tip":
                    var appliedTip = TestGit.TryRun(_backend, "rev-parse", "HEAD").Stdout.Trim();
                    TestGit.Run(_backend, "reset", "--soft", "SVK-362");
                    TestGit.Run(_backend, "reset", "--soft", appliedTip);
                    break;
                case "config":
                    TestGit.Run(_backend, "config", $"branch.{alias}.merge", "refs/heads/independent");
                    break;
                case "worktree":
                    TestGit.Run(_backend, "switch", "SVK-362");
                    TestGit.Run(_backend, "worktree", "add", otherWorktree, alias);
                    break;
                case "detached":
                    TestGit.Run(_backend, "switch", "--detach", "origin/main");
                    break;
            }
            newTip = TestGit.TryRun(_backend, "rev-parse", "refs/heads/" + alias).Stdout;
            return Task.FromResult(true);
        };

        await viewModel.CheckoutBranchesAsync(Node(viewModel, "origin/main", BranchKind.Remote).Branches, alias);

        Assert.NotNull(newTip);
        Assert.Equal(newTip, TestGit.TryRun(_backend, "rev-parse", "refs/heads/" + alias).Stdout);
        Assert.Equal("origin", Config($"branch.{alias}.remote"));
        Assert.Equal(change == "config" ? "refs/heads/independent" : "refs/heads/main", Config($"branch.{alias}.merge"));
        Assert.Equal(change switch { "worktree" => "SVK-362", "detached" => "", _ => alias }, Current(_backend));
        if (change == "worktree") Assert.Equal(alias, Current(otherWorktree));
        Assert.Contains("✗ svk-digital-backend", viewModel.ErrorDetails);
        Assert.DoesNotContain("svk-digital-backend — возвращён в прежнее состояние", viewModel.ErrorDetails);
    }

    private string Config(string key) => TestGit.TryRun(_backend, "config", "--local", "--get", key).Stdout.Trim();

    private async Task<MainWindowViewModel> OpenFailingRemoteCheckoutAsync(string alias)
    {
        foreach (var repo in new[] { _backend, _vue })
        {
            TestGit.Run(repo, "remote", "add", "origin", _docker);
            TestGit.Run(repo, "update-ref", "refs/remotes/origin/main", "main");
            Assert.NotEqual(0, TestGit.TryRun(repo, "show-ref", "--verify", "--quiet", "refs/heads/" + alias).Exit);
        }
        var viewModel = await OpenAsync();
        File.WriteAllText(Path.Combine(_vue, "b.txt"), "local edit blocks checkout");
        return viewModel;
    }

    [Fact]
    public async Task NewBranch_IsCreatedInChosenRepositories_FromTheirCurrentBranches()
    {
        var viewModel = await OpenAsync();

        await viewModel.CreateBranchInAsync("feature/x", checkout: true,
            viewModel.Members.Where(m => m.Name != "svk-digital-docker").Select(m => (m.Path, m.CurrentBranch!)).ToList());

        Assert.Equal("feature/x", Current(_backend));
        Assert.Equal("feature/x", Current(_vue));
        Assert.Equal("main", Current(_docker));
        Assert.Equal("(svk-digital-backend, vue)", Node(viewModel, "feature/x").RepositoryLabel);
    }

    [Fact]
    public async Task ConflictInOneRepository_ShowsTheBannerForIt()
    {
        foreach (var repo in new[] { _backend, _vue })
        {
            TestGit.Run(repo, "switch", "main");
            TestGit.Run(repo, "switch", "-c", "other");
            TestGit.Commit(repo, "other side", "A", DateTime.Now, "file.txt", "other");
            TestGit.Run(repo, "switch", "main");
        }
        // Only vue will have a conflict: main also modifies file.txt there.
        TestGit.Commit(_vue, "main side", "A", DateTime.Now, "file.txt", "main");
        var viewModel = await OpenAsync();

        await viewModel.MergeAsync(Node(viewModel, "other").Branches, MergeMode.Default);

        Assert.False(viewModel.HasError, viewModel.ErrorDetails);
        Assert.Contains("конфликтах в vue", viewModel.StatusText);
        Assert.Equal(RepositoryOperation.Merge, viewModel.ActiveOperation);
        Assert.Equal("Идёт слияние (merge) в vue", viewModel.OperationTitle);
        var file = Assert.Single(viewModel.ConflictedFiles);
        Assert.Equal("vue", file.Repository);
        // No conflict in backend: the merge succeeded (fast-forward), and the changes are present.
        Assert.Equal("other", File.ReadAllText(Path.Combine(_backend, "file.txt")).Trim());

        await viewModel.AbortOperationAsync();
        Assert.False(viewModel.HasOperation);
    }

    [Fact]
    public async Task ExcludedRepository_LeavesTheProject_AndComesBack()
    {
        var settings = new AppSettings();
        var viewModel = await OpenAsync(settings);

        await viewModel.SetRepositoryExcludedAsync(_docker, excluded: true);
        Assert.Equal(["svk-digital-backend", "vue"], viewModel.Members.Select(m => m.Name));
        Assert.Contains(_docker, settings.ProjectExclusions[viewModel.SelectedRepository!.Path]);
        Assert.Contains(await viewModel.ProjectRepositoriesAsync(), r => r.Name == "svk-digital-docker" && r.Excluded);

        await viewModel.SetRepositoryExcludedAsync(_docker, excluded: false);
        Assert.Equal(3, viewModel.Members.Count);
    }

    [Fact]
    public async Task SilentRefresh_KeepsCachedMembersUntilExplicitRescan()
    {
        var viewModel = await OpenAsync();
        // Let the initial Git history read release the repository directory before deleting it.
        for (var i = 0; i < 200 && viewModel.Log.IsLoading; i++) await Task.Delay(25);
        Assert.False(viewModel.Log.IsLoading);

        var project = Assert.IsType<RepositoryItemViewModel>(viewModel.SelectedRepository);
        var cachedMembers = viewModel.Members;
        var backend = Assert.Single(cachedMembers, member => member.Path == _backend);
        var docker = Assert.Single(cachedMembers, member => member.Path == _docker);
        TestGit.DeleteDirectory(_docker);
        var replacement = TestGit.CreateRepository(_project, "replacement");

        await viewModel.RefreshSilentAsync();

        Assert.Same(cachedMembers, viewModel.Members);
        Assert.True(project.IsAvailable);
        Assert.False(docker.IsAvailable);
        Assert.Null(docker.State);
        Assert.Contains(docker.Name, viewModel.ErrorDetails);
        Assert.Equal([_backend, _vue], viewModel.LoadedMembers.Select(member => member.Path));

        await viewModel.RescanProjectAsync();

        Assert.Equal([replacement, _backend, _vue], viewModel.Members.Select(member => member.Path));
        Assert.Same(backend, viewModel.MemberOf(_backend));
        Assert.All(viewModel.Members, member => Assert.True(member.IsAvailable));
        Assert.False(viewModel.HasError, viewModel.ErrorDetails);
    }

    [Fact]
    public async Task RecentBranches_ComeFromReflog()
    {
        TestGit.Run(_vue, "switch", "dev");
        TestGit.Run(_vue, "switch", "SVK-362");
        var viewModel = await OpenAsync();

        var recent = await viewModel.LoadRecentBranchesAsync(viewModel.Members.Single(m => m.Name == "vue"));

        Assert.Equal(["SVK-362", "dev", "main"], recent.Select(b => b.Name));
    }

    [Fact]
    public async Task TagCheckout_InEveryRepository()
    {
        foreach (var repo in new[] { _backend, _docker, _vue }) TestGit.Run(repo, "tag", "v1", "main");
        var viewModel = await OpenAsync();

        var targets = new List<(string, string)>();
        foreach (var member in viewModel.Members) targets.Add((member.Path, (await viewModel.ResolveRevisionAsync("v1", member.Path))!));
        Assert.Null(await viewModel.ResolveRevisionAsync("no-such-tag", _vue));
        await viewModel.CheckoutRevisionInAsync(targets, "v1");

        Assert.False(viewModel.HasError, viewModel.ErrorDetails);
        Assert.All(new[] { _backend, _docker, _vue }, repo => Assert.Equal("", Current(repo)));
        Assert.Equal("detached", viewModel.CurrentBranchLabel);
    }

    [Fact]
    public async Task SwitchingProjectsFetchesCurrentBranchesWithoutMovingHead()
    {
        var start = TestGit.CreateRepository(_root, "start");
        foreach (var repo in new[] { _backend, _vue })
        {
            var remote = Path.Combine(_root, Path.GetFileName(repo) + "-remote");
            TestGit.Run(_root, "clone", "--quiet", repo, remote);
            TestGit.Run(repo, "remote", "add", "origin", remote);
            TestGit.Run(repo, "fetch", "origin");
            TestGit.Run(repo, "branch", "--set-upstream-to=origin/SVK-362");
            TestGit.Commit(remote, "incoming", "A", new DateTime(2026, 10, 20), "incoming.txt");
        }
        var vm = await OpenAsync(new AppSettings { Repositories = [start], SelectedRepository = start });
        Assert.Equal([1, 1], vm.CurrentBranches().Where(b => b.Upstream != null).Select(b => b.Behind));
        Assert.Equal(2, vm.IncomingCommitCount);
        Assert.All(new[] { _backend, _vue }, repo => Assert.False(File.Exists(Path.Combine(repo, "incoming.txt"))));
        await vm.UpdateCommand.ExecuteAsync(null);
        Assert.Equal(0, vm.IncomingCommitCount);
        Assert.All(new[] { _backend, _vue }, repo => Assert.True(File.Exists(Path.Combine(repo, "incoming.txt"))));
    }

    [Fact]
    public async Task Update_WithoutRemotes_FetchesEverywhere_AndSaysWhatWasSkipped()
    {
        var viewModel = await OpenAsync();

        await viewModel.UpdateCommand.ExecuteAsync(null);

        Assert.False(viewModel.HasError, viewModel.ErrorDetails);
        Assert.StartsWith("Обновление завершено (только fetch:", viewModel.StatusText);
    }

    [Fact]
    public async Task CommitActions_RunInTheCommitRepository()
    {
        var viewModel = await OpenAsync();
        for (var i = 0; i < 200 && viewModel.Log.Rows.Count < 5; i++) await Task.Delay(25);
        var row = viewModel.Log.Rows.First(r => r.RepositoryPath == _docker);
        viewModel.Log.SelectedRow = row;
        viewModel.Log.SetSelection([row]);

        Assert.Equal(_docker, viewModel.SelectedCommitsRepository);
        await viewModel.CreateTagAsync("docker-tag", row.Commit.Hash, null, viewModel.SelectedCommitsRepository);

        Assert.Contains(viewModel.Log.Rows.Single(r => r.Key == row.Key).Labels, label => label.Text == "docker-tag");
        Assert.Equal("commit", TestGit.TryRun(_docker, "cat-file", "-t", "docker-tag").Stdout.Trim());
        Assert.NotEqual(0, TestGit.TryRun(_vue, "rev-parse", "--verify", "--quiet", "docker-tag").Exit);

        viewModel.Log.SetSelection([row, viewModel.Log.Rows.First(r => r.RepositoryPath == _vue)]);
        Assert.Null(viewModel.SelectedCommitsRepository);
    }
}
