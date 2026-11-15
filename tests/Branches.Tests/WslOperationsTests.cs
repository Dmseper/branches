using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

/// <summary>
/// M5–M6 operations in a WSL repository. Also verifies that GIT_EDITOR and GIT_MERGE_AUTOEDIT reach git in the distribution:
/// without them, merge --continue and rebase --continue would try to open an editor.
/// </summary>
public sealed class WslOperationsTests : IDisposable
{
    private readonly string _linuxDir = "/tmp/branches-ops-" + Guid.NewGuid().ToString("N");
    private readonly GitService _git = new();
    private readonly WslGitRunner _runner = new();

    private string WindowsPath(string name) => $@"\\wsl.localhost\{WslEnvironment.Distro}" + _linuxDir.Replace('/', '\\') + "\\" + name;

    private string Repo => WindowsPath("repo");

    public void Dispose()
    {
        if (WslEnvironment.Distro is not null) WslEnvironment.Exec("rm", "-rf", _linuxDir);
    }

    private void Write(string relative, string content, string repo = "repo") =>
        WslEnvironment.Exec("sh", "-c", $"printf '%s\\n' '{content}' > {_linuxDir}/{repo}/{relative}");

    private string Read(string relative) => WslEnvironment.Exec("cat", $"{_linuxDir}/repo/{relative}").Output.Trim();

    private string Git(string path, params string[] args)
    {
        var result = _runner.RunAsync(path, args, TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();
        Assert.True(result.Success, $"wsl git {string.Join(' ', args)} failed\n{result.StandardOutput}\n{result.StandardError}");
        return result.StandardOutput.Trim();
    }

    private void CreateRepository(string name = "repo")
    {
        WslEnvironment.Exec("mkdir", "-p", $"{_linuxDir}/{name}");
        var path = WindowsPath(name);
        Git(path, "init", "-b", "main");
        Git(path, "config", "user.email", "branches-tests@example.invalid");
        Git(path, "config", "user.name", "Branches Tests");
        Write("file.txt", "initial", name);
        Git(path, "add", ".");
        Git(path, "commit", "-m", "initial");
    }

    private void Commit(string file, string content, string message)
    {
        Write(file, content);
        Git(Repo, "add", ".");
        Git(Repo, "commit", "-m", message);
    }

    private void PrepareConflict()
    {
        Git(Repo, "switch", "-c", "other");
        Commit("file.txt", "other side", "other change");
        Git(Repo, "switch", "main");
        Commit("file.txt", "main side", "main change");
    }

    [WslFact]
    public async Task MergeConflict_ResolveAndContinue_WithoutAnEditor()
    {
        CreateRepository();
        PrepareConflict();

        var outcome = await _git.MergeAsync(Repo, "refs/heads/other", MergeMode.Default);
        Assert.True(outcome.HasConflicts);
        Assert.Equal(["file.txt"], await _git.GetConflictedFilesAsync(Repo));
        Assert.Equal(RepositoryOperation.Merge, (await _git.GetStateAsync(Repo)).Operation);

        Write("file.txt", "resolved");
        await _git.StageFileAsync(Repo, "file.txt");
        var done = await _git.ContinueOperationAsync(Repo, RepositoryOperation.Merge);

        Assert.False(done.HasConflicts);
        Assert.Equal(RepositoryOperation.None, (await _git.GetStateAsync(Repo)).Operation);
        Assert.Equal("Merge branch 'other'", Git(Repo, "log", "-1", "--format=%s"));
    }

    [WslFact]
    public async Task RebaseConflict_ResolveAndContinue_KeepsTheCommitMessage()
    {
        CreateRepository();
        PrepareConflict();
        Git(Repo, "switch", "other");

        Assert.True((await _git.RebaseAsync(Repo, "refs/heads/main")).HasConflicts);
        Write("file.txt", "resolved");
        await _git.StageFileAsync(Repo, "file.txt");
        var done = await _git.ContinueOperationAsync(Repo, RepositoryOperation.Rebase);

        Assert.False(done.HasConflicts);
        Assert.Equal("other change", Git(Repo, "log", "-1", "--format=%s"));
        Assert.Equal(RepositoryOperation.None, (await _git.GetStateAsync(Repo)).Operation);
    }

    [WslFact]
    public async Task PushPullAndRemoteDelete_WithABareRemoteInsideWsl()
    {
        CreateRepository();
        WslEnvironment.Exec("git", "init", "--bare", "-b", "main", $"{_linuxDir}/bare.git");
        Git(Repo, "remote", "add", "origin", $"{_linuxDir}/bare.git");

        await _git.PushAsync(Repo, new PushRequest("origin", "main", "main", SetUpstream: true, ForceWithLease: false));
        var main = (await _git.GetStateAsync(Repo)).Branches.Single(b => b is { Kind: BranchKind.Local, Name: "main" });
        Assert.Equal("origin/main", main.Upstream);

        WslEnvironment.Exec("git", "clone", $"{_linuxDir}/bare.git", $"{_linuxDir}/second");
        var second = WindowsPath("second");
        Git(second, "config", "user.email", "x@example.invalid");
        Git(second, "config", "user.name", "X");
        Write("other.txt", "from second", "second");
        Git(second, "add", ".");
        Git(second, "commit", "-m", "from second");
        Git(second, "push");

        Write("file.txt", "dirty");
        var outcome = await _git.PullAsync(Repo, PullMode.Rebase, autoStash: true);
        Assert.False(outcome.HasConflicts);
        Assert.Equal("from second", Read("other.txt"));
        Assert.Equal("dirty", Read("file.txt"));

        Git(Repo, "push", "origin", "main:refs/heads/tmp");
        Git(Repo, "fetch");
        await _git.DeleteRemoteBranchAsync(Repo, "origin/tmp");
        Assert.DoesNotContain("tmp", WslEnvironment.Exec("git", "-C", $"{_linuxDir}/bare.git", "branch").Output);
    }

    [WslFact]
    public async Task StashCherryPickRevertAndTags_WorkInsideWsl()
    {
        CreateRepository();
        Git(Repo, "switch", "-c", "topic");
        Commit("topic.txt", "topic", "topic work");
        var topic = Git(Repo, "rev-parse", "HEAD");
        Git(Repo, "switch", "main");

        Write("file.txt", "mine");
        Assert.True(await _git.StashPushAsync(Repo, "test"));
        Assert.Equal("initial", Read("file.txt"));
        Assert.False((await _git.StashPopAsync(Repo)).HasConflicts);
        Assert.Equal("mine", Read("file.txt"));
        Git(Repo, "checkout", "--", "file.txt");

        Assert.False((await _git.CherryPickAsync(Repo, [topic], mainlineParent: false)).HasConflicts);
        Assert.Equal("topic work", Git(Repo, "log", "-1", "--format=%s"));
        var picked = Git(Repo, "rev-parse", "HEAD");
        Assert.False((await _git.RevertAsync(Repo, [picked], mainlineParent: false)).HasConflicts);
        Assert.StartsWith("Revert", Git(Repo, "log", "-1", "--format=%s"));

        await _git.CreateTagAsync(Repo, "v1.0", picked, "notes");
        Assert.Equal("tag", Git(Repo, "cat-file", "-t", "v1.0"));
        Assert.NotNull(await _git.ValidateTagNameAsync(Repo, "v1.0"));
    }

    [WslFact]
    public async Task ResetPatchRevisionAndCompare_WorkInsideWsl()
    {
        CreateRepository();
        var first = Git(Repo, "rev-parse", "HEAD");
        Commit("second.txt", "2", "second");
        var second = Git(Repo, "rev-parse", "HEAD");

        Assert.Contains("Subject: [PATCH] second", await _git.CreatePatchAsync(Repo, [second]));
        Assert.Equal(["file.txt"], await _git.GetRevisionFilesAsync(Repo, first));

        var (changes, hash) = await _git.GetWorkingTreeChangesAsync(Repo, first);
        Assert.Equal(first, hash);
        Assert.Equal(["second.txt"], changes.Select(c => c.Path));

        Git(Repo, "branch", "side", first);
        var compare = await _git.CompareAsync(Repo, "HEAD", "refs/heads/side");
        Assert.Equal(["second"], compare.OnlyLeft.Select(c => c.Subject));
        Assert.Empty(compare.OnlyRight);

        var preview = await _git.GetResetPreviewAsync(Repo, first);
        Assert.Equal(["second"], preview.Dropped.Select(c => c.Subject));
        await _git.ResetAsync(Repo, first, ResetMode.Hard);
        Assert.Equal(first, Git(Repo, "rev-parse", "HEAD"));

        await _git.CheckoutRevisionAsync(Repo, second, force: false);
        Assert.True((await _git.GetStateAsync(Repo)).IsDetached);
    }
}
