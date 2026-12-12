using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class GitPathRecordTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-git-path-records");
    private readonly GitService _git = new();

    public void Dispose() => TestGit.DeleteDirectory(_root);

    [Theory]
    [InlineData("root ")]
    [InlineData("root\n")]
    [InlineData("root\r")]
    public async Task RepositoryRootPreservesThePathEnding(string name)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows standard paths cannot end with these characters.");
        var repo = TestGit.CreateRepository(_root, name);
        var nested = Directory.CreateDirectory(Path.Combine(repo, "nested")).FullName;

        Assert.Equal(PathUtil.Canonical(repo), await _git.GetRepositoryRootAsync(nested));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepositoryStateReadsTheCompleteSeparateGitDirectory(bool commit)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "This repository uses a newline in its path.");
        var repo = Directory.CreateDirectory(Path.Combine(_root, "working")).FullName;
        var gitDir = Path.Combine(_root, "metadata\nHEAD ");
        TestGit.Run(repo, "init", "-b", "main", "--separate-git-dir", gitDir);
        if (commit)
        {
            TestGit.Run(repo, "-c", "user.name=Branches Tests", "-c", "user.email=branches-tests@example.invalid",
                "commit", "--allow-empty", "-m", "initial");
            TestGit.Run(repo, "switch", "--detach");
        }

        var state = await _git.GetStateAsync(repo);

        Assert.Equal(PathUtil.Canonical(gitDir), state.GitDir);
        Assert.Equal(commit, state.HasCommits);
        Assert.Equal(commit, state.IsDetached);
        Assert.Equal(commit ? TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim() : null, state.HeadCommit);
    }

    [Fact]
    public async Task RepositoryStateFindsTheActualHeadWhenARefIsAlsoNamedHead()
    {
        var repo = TestGit.CreateRepository(_root, "head-collision");
        var expected = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        TestGit.Run(repo, "update-ref", "refs/heads/HEAD", expected);

        var state = await _git.GetStateAsync(repo);

        Assert.Equal(expected, state.HeadCommit);
        Assert.Equal("main", state.CurrentBranch);
        Assert.Equal("main", Assert.Single(state.Branches, branch => branch.IsCurrent).Name);
    }

    [Fact]
    public async Task LinkedWorktreeDetectsItsMergeWithANewlineInTheGitDirectoryPath()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "This repository uses a newline in its path.");
        var repo = TestGit.CreateRepository(_root, "source\nrepo");
        TestGit.PrepareConflict(repo);
        var linked = Path.Combine(_root, "linked");
        TestGit.Run(repo, "worktree", "add", linked, "other");
        Assert.NotEqual(0, TestGit.TryRun(linked, "merge", "main").Exit);

        var state = await _git.GetStateAsync(linked);

        Assert.Equal(PathUtil.Canonical(Path.Combine(repo, ".git", "worktrees", "linked")), state.GitDir);
        Assert.Equal(RepositoryOperation.Merge, state.Operation);
        Assert.Equal("other", state.CurrentBranch);
        Assert.Equal(RepositoryOperation.None, (await _git.GetStateAsync(repo)).Operation);
    }

    [Fact]
    public async Task ShelfReadsExistingEntriesFromAGitDirectoryEndingInSpace()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows standard paths cannot end with a space.");
        var repo = Directory.CreateDirectory(Path.Combine(_root, "working")).FullName;
        var gitDir = Path.Combine(_root, "metadata ");
        TestGit.Run(repo, "init", "-b", "main", "--separate-git-dir", gitDir);
        var shelf = Directory.CreateDirectory(Path.Combine(gitDir, "branches-shelf", "existing")).FullName;
        File.WriteAllText(Path.Combine(shelf, "meta.json"), """
            {"Name":"saved work","Date":"2026-01-01T00:00:00Z","Files":["file.txt"]}
            """);
        File.WriteAllText(Path.Combine(shelf, "changes.patch"), "");

        var saved = Assert.Single(await _git.GetShelvesAsync(repo));

        Assert.Equal("saved work", saved.Name);
    }

    [Fact]
    public async Task LinkedWorktreeWatchesACommonGitDirectoryEndingInSpace()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows standard paths cannot end with a space.");
        var repo = TestGit.CreateRepository(_root, "source");
        var common = Path.Combine(_root, "metadata ");
        TestGit.Run(repo, "init", "--separate-git-dir", common);
        var linked = Path.Combine(_root, "linked");
        TestGit.Run(repo, "worktree", "add", "-b", "linked", linked);
        var gitDir = Path.Combine(common, "worktrees", "linked");
        File.WriteAllText(Path.Combine(gitDir, "commondir"), common + "\n");
        using var watcher = new RepositoryWatcher(gitDir, poll: true,
            debounce: TimeSpan.FromMilliseconds(25), pollInterval: TimeSpan.FromMilliseconds(50));
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.Changed += () => changed.TrySetResult();

        TestGit.Run(repo, "branch", "new-shared-branch");

        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void WslPathConversionKeepsTheFinalSpace()
    {
        var location = new RepositoryLocation(@"\\wsl.localhost\Ubuntu\home\code", "Ubuntu", "/home/code");

        Assert.Equal(@"\\wsl.localhost\Ubuntu\home\work ", location.FromLinuxPath("/home/work "));
    }
}
