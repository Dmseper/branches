using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class RepositoryStateTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("Branches.State.Tests");

    [Fact]
    public async Task State_IsReadWithTwoGitCalls()
    {
        var repo = TestGit.CreateRepository(_root, "calls");
        var runner = new CountingRunner(new NativeGitRunner());
        var git = new GitService(runnerFor: _ => runner);

        var state = await git.GetStateAsync(repo);

        Assert.Equal(["rev-parse", "for-each-ref"], runner.Commands);
        Assert.Equal("main", state.CurrentBranch);
        Assert.True(state.HasCommits);
        Assert.True(PathUtil.SameLocation(Path.Combine(repo, ".git"), state.GitDir));
    }

    [Fact]
    public async Task UnbornBranch_HasNoCommitsButStillReportsGitDir()
    {
        var repo = Path.Combine(_root, "unborn");
        Directory.CreateDirectory(repo);
        TestGit.Run(repo, "init", "-b", "main");

        var state = await new GitService().GetStateAsync(repo);

        Assert.False(state.HasCommits);
        Assert.False(state.IsDetached);
        Assert.Empty(state.Branches);
        Assert.NotNull(state.GitDir);
    }

    [Fact]
    public async Task PlainFolder_IsReportedAsUnavailable()
    {
        var plain = Path.Combine(_root, "plain");
        Directory.CreateDirectory(plain);

        await Assert.ThrowsAsync<RepositoryUnavailableException>(() => new GitService().GetStateAsync(plain));
    }

    [Fact]
    public async Task CleanRepository_HasNoOperation()
    {
        var repo = TestGit.CreateRepository(_root, "clean");

        Assert.Equal(RepositoryOperation.None, (await new GitService().GetStateAsync(repo)).Operation);
    }

    [Fact]
    public async Task ConflictingMerge_IsReportedAndClearedAfterAbort()
    {
        var repo = TestGit.CreateRepository(_root, "merge");
        TestGit.PrepareConflict(repo);
        TestGit.TryRun(repo, "merge", "other");

        Assert.Equal(RepositoryOperation.Merge, (await new GitService().GetStateAsync(repo)).Operation);

        TestGit.Run(repo, "merge", "--abort");
        Assert.Equal(RepositoryOperation.None, (await new GitService().GetStateAsync(repo)).Operation);
    }

    [Fact]
    public async Task ConflictingRebase_IsReported()
    {
        var repo = TestGit.CreateRepository(_root, "rebase");
        TestGit.PrepareConflict(repo);
        TestGit.Run(repo, "switch", "other");
        TestGit.TryRun(repo, "rebase", "main");

        Assert.Equal(RepositoryOperation.Rebase, (await new GitService().GetStateAsync(repo)).Operation);
    }

    [Fact]
    public async Task ConflictingCherryPick_IsReported()
    {
        var repo = TestGit.CreateRepository(_root, "pick");
        TestGit.PrepareConflict(repo);
        TestGit.TryRun(repo, "cherry-pick", "other");

        Assert.Equal(RepositoryOperation.CherryPick, (await new GitService().GetStateAsync(repo)).Operation);
    }

    [Fact]
    public async Task ConflictingRevert_IsReported()
    {
        var repo = TestGit.CreateRepository(_root, "revert");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "second");
        TestGit.Run(repo, "commit", "-am", "second");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "third");
        TestGit.Run(repo, "commit", "-am", "third");
        TestGit.TryRun(repo, "revert", "HEAD~1");

        Assert.Equal(RepositoryOperation.Revert, (await new GitService().GetStateAsync(repo)).Operation);
    }

    [Fact]
    public async Task LinkedWorktree_UsesItsOwnGitDirAndOperationState()
    {
        var repo = TestGit.CreateRepository(_root, "wt-main");
        var other = Path.Combine(_root, "wt-linked");
        TestGit.Run(repo, "worktree", "add", "-b", "linked", other);
        File.WriteAllText(Path.Combine(other, "file.txt"), "linked side");
        TestGit.Run(other, "commit", "-am", "linked change");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "main side");
        TestGit.Run(repo, "commit", "-am", "main change");
        TestGit.TryRun(other, "merge", "main");

        var linked = await new GitService().GetStateAsync(other);
        var main = await new GitService().GetStateAsync(repo);

        Assert.Equal(RepositoryOperation.Merge, linked.Operation);
        Assert.Equal(RepositoryOperation.None, main.Operation);
        Assert.False(PathUtil.Same(main.GitDir, linked.GitDir));
    }

    private static string Head(string repo) => TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();

    [Fact]
    public async Task State_ReportsHeadCommitAndBranchTips()
    {
        var repo = TestGit.CreateRepository(_root, "tips");
        TestGit.Run(repo, "tag", "v1");

        var state = await new GitService().GetStateAsync(repo);

        Assert.Equal(Head(repo), state.HeadCommit);
        Assert.Equal(Head(repo), state.Branches.Single(b => b is { Kind: BranchKind.Local, Name: "main" }).Tip);
        Assert.NotNull(state.Branches.Single(b => b.Kind == BranchKind.Tag).Tip);
    }

    [Fact]
    public async Task NewCommit_ChangesTheStateSoDependentViewsKnowToRefresh()
    {
        var repo = TestGit.CreateRepository(_root, "moves");
        var git = new GitService();
        var before = await git.GetStateAsync(repo);

        File.WriteAllText(Path.Combine(repo, "file.txt"), "second");
        TestGit.Run(repo, "commit", "-am", "second");
        var after = await git.GetStateAsync(repo);

        Assert.NotEqual(before.HeadCommit, after.HeadCommit);
        Assert.NotEqual(before.Branches.Single(b => b.Name == "main").Tip, after.Branches.Single(b => b.Name == "main").Tip);
        Assert.False(before.Branches.SequenceEqual(after.Branches)); // Otherwise SameState would consider the states equal.
    }

    [Fact]
    public async Task DetachedHead_HasACommitButNoBranch()
    {
        var repo = TestGit.CreateRepository(_root, "detached-head");
        TestGit.Run(repo, "switch", "--detach");

        var state = await new GitService().GetStateAsync(repo);

        Assert.True(state.IsDetached);
        Assert.Equal(Head(repo), state.HeadCommit);
    }

    [Fact]
    public async Task UnbornBranch_HasNoHeadCommit()
    {
        var repo = Path.Combine(_root, "unborn-head");
        Directory.CreateDirectory(repo);
        TestGit.Run(repo, "init", "-b", "main");

        Assert.Null((await new GitService().GetStateAsync(repo)).HeadCommit);
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);
}
