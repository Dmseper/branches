using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

/// <summary>M5 operations with real git: conflicts, continue and abort, pull and push with a bare remote, stash, comparison.</summary>
public sealed class OperationsIntegrationTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-ops");
    private readonly GitService _git = new();

    public void Dispose() => TestGit.DeleteDirectory(Path.GetDirectoryName(_root)!);

    [Fact]
    public async Task MergeConflict_ThenResolveAndContinue()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.PrepareConflict(repo);

        var outcome = await _git.MergeAsync(repo, "refs/heads/other", MergeMode.Default);
        Assert.True(outcome.HasConflicts);
        Assert.Equal(["file.txt"], await _git.GetConflictedFilesAsync(repo));
        var state = await _git.GetStateAsync(repo);
        Assert.Equal(RepositoryOperation.Merge, state.Operation);

        File.WriteAllText(Path.Combine(repo, "file.txt"), "resolved");
        await _git.StageFileAsync(repo, "file.txt");
        Assert.Empty(await _git.GetConflictedFilesAsync(repo));
        var done = await _git.ContinueOperationAsync(repo, RepositoryOperation.Merge);
        Assert.False(done.HasConflicts);
        Assert.Equal(RepositoryOperation.None, (await _git.GetStateAsync(repo)).Operation);
    }

    [Fact]
    public async Task MergeConflict_Abort()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.PrepareConflict(repo);
        Assert.True((await _git.MergeAsync(repo, "refs/heads/other", MergeMode.NoFastForward)).HasConflicts);
        await _git.AbortOperationAsync(repo, RepositoryOperation.Merge);
        Assert.Equal(RepositoryOperation.None, (await _git.GetStateAsync(repo)).Operation);
        Assert.Equal("main side", File.ReadAllText(Path.Combine(repo, "file.txt")));
    }

    [Fact]
    public async Task RebaseConflict_SkipFinishes()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.PrepareConflict(repo);
        TestGit.Run(repo, "switch", "other");

        var outcome = await _git.RebaseAsync(repo, "refs/heads/main");
        Assert.True(outcome.HasConflicts);
        Assert.Equal(RepositoryOperation.Rebase, (await _git.GetStateAsync(repo)).Operation);
        var skipped = await _git.SkipOperationAsync(repo, RepositoryOperation.Rebase);
        Assert.False(skipped.HasConflicts);
        Assert.Equal(RepositoryOperation.None, (await _git.GetStateAsync(repo)).Operation);
    }

    [Fact]
    public async Task Merge_DirtyFileOverwritten_IsAnErrorNotConflict()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.PrepareConflict(repo);
        File.WriteAllText(Path.Combine(repo, "file.txt"), "local edit");
        var ex = await Assert.ThrowsAsync<GitOperationException>(() => _git.MergeAsync(repo, "refs/heads/other", MergeMode.Default));
        Assert.Contains("overwritten", ex.Result.StandardError);
    }

    [Fact]
    public async Task Squash_LeavesStagedChangesWithoutCommit()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(Path.Combine(repo, "new.txt"), "n");
        TestGit.Run(repo, "add", ".");
        TestGit.Run(repo, "commit", "-m", "topic");
        TestGit.Run(repo, "switch", "main");
        var outcome = await _git.MergeAsync(repo, "refs/heads/topic", MergeMode.Squash);
        Assert.False(outcome.HasConflicts);
        Assert.True(File.Exists(Path.Combine(repo, "new.txt")));
        Assert.Equal("initial", TestGit.TryRun(repo, "log", "-1", "--format=%s").Stdout.Trim());
    }

    [Fact]
    public async Task PushPullAndPreview_WithBareRemote()
    {
        var bare = Path.Combine(_root, "bare.git");
        Directory.CreateDirectory(bare);
        TestGit.Run(bare, "init", "--bare", "-b", "main");
        var a = TestGit.CreateRepository(_root, "a");
        TestGit.Run(a, "remote", "add", "origin", bare);

        var branch = new BranchInfo("main", BranchKind.Local, true);
        var preview = await _git.GetPushPreviewAsync(a, branch);
        Assert.Equal(["origin"], preview.Remotes);
        Assert.Null(preview.UpstreamRemote);
        Assert.Single(preview.Commits);

        await _git.PushAsync(a, new PushRequest("origin", "main", "main", SetUpstream: true, ForceWithLease: false));
        var state = await _git.GetStateAsync(a);
        var main = state.Branches.Single(b => b is { Kind: BranchKind.Local, Name: "main" });
        Assert.Equal("origin/main", main.Upstream);
        Assert.Empty((await _git.GetPushPreviewAsync(a, main)).Commits);

        // The second clone adds a commit; the first pulls it with pull --rebase while keeping a local edit (autostash).
        var b = Path.Combine(_root, "b");
        TestGit.Run(_root, "clone", bare, b);
        TestGit.Run(b, "config", "user.email", "x@example.invalid");
        TestGit.Run(b, "config", "user.name", "X");
        File.WriteAllText(Path.Combine(b, "other.txt"), "o");
        TestGit.Run(b, "add", ".");
        TestGit.Run(b, "commit", "-m", "from b");
        TestGit.Run(b, "push");

        File.WriteAllText(Path.Combine(a, "file.txt"), "dirty");
        TestGit.Run(a, "fetch");
        var outcome = await _git.PullAsync(a, PullMode.Rebase, autoStash: true);
        Assert.False(outcome.HasConflicts);
        Assert.True(File.Exists(Path.Combine(a, "other.txt")));
        Assert.Equal("dirty", File.ReadAllText(Path.Combine(a, "file.txt")));

        // Delete the remote branch.
        TestGit.Run(a, "push", "origin", "main:refs/heads/tmp");
        TestGit.Run(a, "fetch");
        await _git.DeleteRemoteBranchAsync(a, "origin/tmp");
        Assert.DoesNotContain("tmp", TestGit.TryRun(bare, "branch").Stdout);
    }

    [Fact]
    public async Task StashPushPop_AndConflictKeepsStash()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "mine");
        File.WriteAllText(Path.Combine(repo, "untracked.txt"), "u");
        Assert.True(await _git.StashPushAsync(repo, "test"));
        Assert.Equal("initial", File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.False(File.Exists(Path.Combine(repo, "untracked.txt")));
        Assert.False(await _git.StashPushAsync(repo, "nothing"));

        TestGit.Commit(repo, "upstream change", "A", DateTime.Now, "file.txt", "theirs");
        var pop = await _git.StashPopAsync(repo);
        Assert.True(pop.HasConflicts);
        Assert.Contains("stash@{0}", TestGit.TryRun(repo, "stash", "list").Stdout);
    }

    [Fact]
    public async Task Compare_WorkingTree_UnmergedAndForceDelete()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(Path.Combine(repo, "t.txt"), "t");
        TestGit.Run(repo, "add", ".");
        TestGit.Run(repo, "commit", "-m", "topic work");
        TestGit.Run(repo, "switch", "main");
        TestGit.Commit(repo, "main work", "A", DateTime.Now, "m.txt", "m");

        var compare = await _git.CompareAsync(repo, "HEAD", "refs/heads/topic");
        Assert.Equal(["main work"], compare.OnlyLeft.Select(c => c.Subject));
        Assert.Equal(["topic work"], compare.OnlyRight.Select(c => c.Subject));
        Assert.Equal(["t.txt"], compare.Files.Select(f => f.Path));

        var unmerged = await _git.GetUnmergedCommitsAsync(repo, "topic");
        Assert.Equal(["topic work"], unmerged.Select(c => c.Subject));
        await Assert.ThrowsAsync<GitOperationException>(() => _git.DeleteBranchAsync(repo, "topic"));
        await _git.ForceDeleteBranchAsync(repo, "topic");

        File.WriteAllText(Path.Combine(repo, "file.txt"), "edited");
        var (files, hash) = await _git.GetWorkingTreeChangesAsync(repo, "HEAD");
        Assert.Equal(["file.txt"], files.Select(f => f.Path));
        var diff = await _git.GetDiffAsync(repo, new DiffRequest(hash, files[0], WorkingTree: true));
        Assert.NotEmpty(diff.Hunks);
    }

    [Fact]
    public async Task ForceCheckout_DiscardsChanges()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "topic text");
        TestGit.Run(repo, "commit", "-am", "topic");
        TestGit.Run(repo, "switch", "main");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "dirty");
        var topic = new BranchInfo("topic", BranchKind.Local);
        await Assert.ThrowsAsync<GitOperationException>(() => _git.CheckoutAsync(repo, topic));
        await _git.ForceCheckoutAsync(repo, topic);
        Assert.Equal("topic text", File.ReadAllText(Path.Combine(repo, "file.txt")));
    }

    [Fact]
    public async Task MergeMessages_UseShortNames_LikeGitItself()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.Run(repo, "switch", "-c", "topic");
        TestGit.Commit(repo, "topic work", "A", DateTime.Now, "t.txt", "t");
        TestGit.Run(repo, "switch", "main");

        await _git.MergeAsync(repo, "refs/heads/topic", MergeMode.NoFastForward);
        Assert.Equal("Merge branch 'topic'", TestGit.TryRun(repo, "log", "-1", "--format=%s").Stdout.Trim());

        TestGit.Run(repo, "switch", "-c", "release");
        TestGit.Run(repo, "switch", "-c", "hotfix");
        TestGit.Commit(repo, "fix", "A", DateTime.Now, "h.txt", "h");
        TestGit.Run(repo, "switch", "release");
        TestGit.Run(repo, "tag", "v1", "hotfix");
        await _git.MergeAsync(repo, "refs/tags/v1", MergeMode.NoFastForward);
        Assert.Equal("Merge tag 'v1' into release", TestGit.TryRun(repo, "log", "-1", "--format=%s").Stdout.Trim());
    }
}
