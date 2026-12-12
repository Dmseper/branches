using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class BranchUpdateIntegrationTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-update");
    private readonly GitService _git = new();
    public void Dispose() => TestGit.DeleteDirectory(_root);

    private string Repository()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        TestGit.Run(repo, "branch", "topic");
        TestGit.Run(repo, "branch", "upstream");
        TestGit.Run(repo, "branch", "--set-upstream-to=upstream", "topic");
        TestGit.Run(repo, "switch", "upstream");
        TestGit.Commit(repo, "incoming", "A", DateTime.Now, "incoming.txt", "incoming");
        TestGit.Run(repo, "switch", "main");
        return repo;
    }

    private static string Tip(string repo, string branch) => TestGit.TryRun(repo, "rev-parse", branch).Stdout.Trim();

    [Fact]
    public async Task InactiveBranch_FastForwardsWithoutSwitchingOrTouchingDirtyFiles()
    {
        var repo = Repository();
        File.WriteAllText(Path.Combine(repo, "file.txt"), "unsaved changes");
        await _git.FastForwardBranchAsync(repo, "topic");
        Assert.Equal(Tip(repo, "upstream"), Tip(repo, "topic"));
        Assert.Equal("main", TestGit.TryRun(repo, "branch", "--show-current").Stdout.Trim());
        Assert.Equal("unsaved changes", File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.False(File.Exists(Path.Combine(repo, "incoming.txt")));
    }

    [Fact]
    public async Task DivergedBranch_IsRejectedWithoutLosingLocalCommits()
    {
        var repo = Repository();
        TestGit.Run(repo, "switch", "topic");
        TestGit.Commit(repo, "local", "A", DateTime.Now, "local.txt", "local");
        TestGit.Run(repo, "switch", "main");
        var before = Tip(repo, "topic");
        await Assert.ThrowsAsync<GitOperationException>(() => _git.FastForwardBranchAsync(repo, "topic"));
        Assert.Equal(before, Tip(repo, "topic"));
    }

    [Fact]
    public async Task BranchAheadOfUpstream_KeepsLocalCommits()
    {
        var repo = Repository();
        TestGit.Run(repo, "branch", "-f", "topic", "upstream");
        TestGit.Run(repo, "switch", "topic");
        TestGit.Commit(repo, "local", "A", DateTime.Now, "local.txt", "local");
        TestGit.Run(repo, "switch", "main");
        var before = Tip(repo, "topic");
        await _git.FastForwardBranchAsync(repo, "topic");
        Assert.Equal(before, Tip(repo, "topic"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckedOutBranch_IsRejected(bool otherWorktree)
    {
        var repo = Repository();
        if (otherWorktree) TestGit.Run(repo, "worktree", "add", Path.Combine(_root, "worktree"), "topic");
        else TestGit.Run(repo, "switch", "topic");
        var before = Tip(repo, "topic");
        await Assert.ThrowsAsync<GitOperationException>(() => _git.FastForwardBranchAsync(repo, "topic"));
        Assert.Equal(before, Tip(repo, "topic"));
    }
}
