using System.Diagnostics;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class GitServiceIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Branches.Tests", Guid.NewGuid().ToString("N"));
    private readonly GitService _git = new();

    [Fact]
    public async Task CreateRenameCheckoutAndDelete_LocalBranches()
    {
        var repo = CreateRepository("repo");
        await _git.CreateBranchAsync(repo, "feature/one", "main", checkout: false);

        var created = await _git.GetStateAsync(repo);
        Assert.Contains(created.Branches, b => b.Name == "feature/one" && b.Kind == BranchKind.Local);

        var feature = created.Branches.Single(b => b.Name == "feature/one");
        await _git.CheckoutAsync(repo, feature);
        await _git.CheckoutAsync(repo, (await _git.GetStateAsync(repo)).Branches.Single(b => b.Name == "main"));
        await _git.RenameBranchAsync(repo, "feature/one", "feature/renamed");
        await _git.DeleteBranchAsync(repo, "feature/renamed");

        Assert.DoesNotContain((await _git.GetStateAsync(repo)).Branches, b => b.Name == "feature/renamed");
    }

    [Fact]
    public async Task RenameCurrentBranch_PreservesHeadUpstreamAndUncommittedChanges()
    {
        var repo = CreateRepository("rename-current");
        Run(repo, "branch", "upstream");
        Run(repo, "branch", "--set-upstream-to=upstream", "main");
        var before = await _git.GetStateAsync(repo);
        File.WriteAllText(Path.Combine(repo, "file.txt"), "local edit");
        File.WriteAllText(Path.Combine(repo, "untracked.txt"), "untracked edit");

        await _git.RenameBranchAsync(repo, "main", "feature/renamed");

        var after = await _git.GetStateAsync(repo);
        Assert.Equal("feature/renamed", after.CurrentBranch);
        Assert.Equal(before.HeadCommit, after.HeadCommit);
        var renamed = Assert.Single(after.Branches, b => b.Kind == BranchKind.Local && b.IsCurrent);
        Assert.Equal("upstream", renamed.Upstream);
        Assert.DoesNotContain(after.Branches, b => b.Kind == BranchKind.Local && b.Name == "main");
        Assert.Equal("local edit", File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.Equal("untracked edit", File.ReadAllText(Path.Combine(repo, "untracked.txt")));
    }

    [Fact]
    public async Task FetchAndCheckoutRemote_CreatesTrackingBranch()
    {
        var source = CreateRepository("source");
        var bare = Path.Combine(_root, "remote.git");
        Run(null, "init", "--bare", bare);
        Run(source, "remote", "add", "origin", bare);
        Run(source, "push", "-u", "origin", "main");
        Run(source, "switch", "-c", "feature/remote");
        File.WriteAllText(Path.Combine(source, "remote.txt"), "remote");
        Run(source, "add", ".");
        Run(source, "commit", "-m", "remote branch");
        Run(source, "push", "-u", "origin", "feature/remote");

        var clone = Path.Combine(_root, "clone");
        Run(null, "clone", bare, clone);
        await _git.FetchAsync(clone);
        var remote = (await _git.GetStateAsync(clone)).Branches.Single(b => b.Name == "origin/feature/remote");
        await _git.CheckoutAsync(clone, remote, "feature/local");

        var state = await _git.GetStateAsync(clone);
        var local = state.Branches.Single(b => b.Name == "feature/local");
        Assert.True(local.IsCurrent);
        Assert.Equal("origin/feature/remote", local.Upstream);
    }

    [Fact]
    public async Task CheckoutWithConflictingChanges_FailsWithoutLosingWork()
    {
        var repo = CreateRepository("conflict");
        Run(repo, "switch", "-c", "other");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "other branch");
        Run(repo, "commit", "-am", "change on other");
        Run(repo, "switch", "main");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "my uncommitted work");

        var other = (await _git.GetStateAsync(repo)).Branches.Single(b => b.Name == "other");
        var error = await Assert.ThrowsAsync<GitOperationException>(() => _git.CheckoutAsync(repo, other));

        Assert.Contains("overwritten", error.Result.StandardError, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("file.txt", GitErrorFormatter.Describe(error).Details);
        Assert.Equal("my uncommitted work", File.ReadAllText(Path.Combine(repo, "file.txt")));
    }

    [Fact]
    public async Task EmptyRepository_IsReportedWithoutBranches()
    {
        var repo = Path.Combine(_root, "empty");
        Directory.CreateDirectory(repo);
        Run(repo, "init", "-b", "main");

        var state = await _git.GetStateAsync(repo);

        Assert.False(state.HasCommits);
        Assert.Empty(state.Branches);
    }

    [Fact]
    public async Task DetachedHead_IsReported()
    {
        var repo = CreateRepository("detached");
        Run(repo, "switch", "--detach");

        var state = await _git.GetStateAsync(repo);

        Assert.True(state.IsDetached);
        Assert.Null(state.CurrentBranch);
        Assert.DoesNotContain(state.Branches, b => b.IsCurrent);
    }

    [Fact]
    public async Task DeleteUnmergedBranch_IsRefusedAndBranchSurvives()
    {
        var repo = CreateRepository("unmerged");
        Run(repo, "switch", "-c", "wip");
        File.WriteAllText(Path.Combine(repo, "wip.txt"), "work");
        Run(repo, "add", ".");
        Run(repo, "commit", "-m", "wip");
        Run(repo, "switch", "main");

        var error = await Assert.ThrowsAsync<GitOperationException>(() => _git.DeleteBranchAsync(repo, "wip"));

        Assert.Contains("not fully merged", error.Result.StandardError);
        Assert.Contains((await _git.GetStateAsync(repo)).Branches, b => b.Name == "wip");
        Assert.Equal("Ветка не слита", GitErrorFormatter.Describe(error).Title);
    }

    [Theory]
    [InlineData("-x")]
    [InlineData("a b")]
    [InlineData("bad..name")]
    [InlineData("@{-1}")]
    [InlineData("HEAD")]
    [InlineData("")]
    public async Task InvalidBranchNames_AreRejected(string name)
    {
        var repo = CreateRepository("names");

        Assert.NotNull(await _git.ValidateBranchNameAsync(repo, name));
        await Assert.ThrowsAsync<ArgumentException>(() => _git.CreateBranchAsync(repo, name, "main", checkout: false));
    }

    [Theory]
    [InlineData("feature/ok")]
    [InlineData("fix-123")]
    [InlineData("релиз/один")]
    public async Task ValidBranchNames_AreAccepted(string name)
    {
        var repo = CreateRepository("names-ok");

        Assert.Null(await _git.ValidateBranchNameAsync(repo, name));
    }

    [Fact]
    public async Task RepositoryRoot_IsResolvedFromSubfolderAndRejectedForPlainFolder()
    {
        var repo = CreateRepository("root");
        var sub = Path.Combine(repo, "a", "b");
        Directory.CreateDirectory(sub);
        var plain = Path.Combine(_root, "plain");
        Directory.CreateDirectory(plain);

        var root = await _git.GetRepositoryRootAsync(sub);

        Assert.True(PathUtil.SameLocation(repo, root));
        Assert.Null(await _git.GetRepositoryRootAsync(plain));
    }

    [Fact]
    public async Task AheadAndGoneUpstream_AreReported()
    {
        var source = CreateRepository("track-source");
        var bare = Path.Combine(_root, "track.git");
        Run(null, "init", "--bare", bare);
        Run(source, "remote", "add", "origin", bare);
        Run(source, "push", "-u", "origin", "main");
        Run(source, "switch", "-c", "short-lived");
        Run(source, "push", "-u", "origin", "short-lived");
        Run(source, "switch", "main");
        File.WriteAllText(Path.Combine(source, "local.txt"), "ahead");
        Run(source, "add", ".");
        Run(source, "commit", "-m", "ahead of origin");
        Run(source, "push", "origin", "--delete", "short-lived");

        await _git.FetchAsync(source);
        var branches = (await _git.GetStateAsync(source)).Branches;

        Assert.Equal(1, branches.Single(b => b.Name == "main").Ahead);
        Assert.True(branches.Single(b => b.Name == "short-lived").IsGone);
    }

    [Fact]
    public async Task BranchInAnotherWorktree_ExposesItsPath()
    {
        var repo = CreateRepository("wt-main");
        var other = Path.Combine(_root, "wt-other");
        Run(repo, "worktree", "add", "-b", "elsewhere", other);

        var branch = (await _git.GetStateAsync(repo)).Branches.Single(b => b.Name == "elsewhere");

        Assert.False(branch.IsCurrent);
        Assert.True(PathUtil.SameLocation(other, branch.WorktreePath));
        var error = await Assert.ThrowsAsync<GitOperationException>(() => _git.CheckoutAsync(repo, branch));
        Assert.Equal("Ветка открыта в другом worktree", GitErrorFormatter.Describe(error).Title);
    }

    [Fact]
    public async Task HungGitProcess_IsKilledOnTimeout()
    {
        var started = DateTime.UtcNow;

        var result = await new Branches.App.Git.NativeGitRunner().RunAsync(null, ["-c", "alias.slow=!sleep 30", "slow"], TimeSpan.FromSeconds(1), CancellationToken.None);

        Assert.True(result.TimedOut);
        Assert.False(result.Success);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task CancelledGitProcess_ThrowsPromptly()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var started = DateTime.UtcNow;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new Branches.App.Git.NativeGitRunner().RunAsync(null, ["-c", "alias.slow=!sleep 30", "slow"], TimeSpan.FromMinutes(1), cts.Token));

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(15));
    }

    private string CreateRepository(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        Run(path, "init", "-b", "main");
        Run(path, "config", "user.email", "branches-tests@example.invalid");
        Run(path, "config", "user.name", "Branches Tests");
        File.WriteAllText(Path.Combine(path, "file.txt"), "initial");
        Run(path, "add", ".");
        Run(path, "commit", "-m", "initial");
        return path;
    }

    private static void Run(string? workingDirectory, params string[] args)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', args)} failed\n{stdout}\n{stderr}");
    }

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }
}

