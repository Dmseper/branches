using System.Diagnostics;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class MergeAutostashRecoveryTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-merge-autostash-recovery");

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task ReopeningFindsAndRestoresTheRetainedDraftWithoutChangingStash(string format)
    {
        var (repo, pin, snapshot) = CreateRetainedDraft(format);
        var ordinaryStash = Output(repo, "stash", "list");

        var reopened = new GitService();
        var recovered = Assert.Single(await reopened.GetShelvesAsync(repo));
        Assert.Equal(Output(repo, "rev-parse", "HEAD"), recovered.BaseCommit);
        Assert.Equal(["file.txt"], recovered.Files);
        var preview = Assert.Single(await reopened.GetShelfChangesAsync(repo, recovered.Id));
        Assert.Equal("file.txt", preview.File.Path);
        Assert.True(preview.Diff.Hunks.Count > 0);
        Assert.Equal(snapshot, Output(repo, "rev-parse", pin));
        Assert.Equal(ordinaryStash, Output(repo, "stash", "list"));

        var result = await reopened.UnshelveAsync(repo, recovered.Id, remove: true);

        Assert.False(result.HasConflicts);
        Assert.Equal("staged merge draft", Output(repo, "show", ":file.txt"));
        Assert.Equal("staged merge draft\nworking draft\n", File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.Empty(await reopened.GetShelvesAsync(repo));
        Assert.Equal(1, TestGit.TryRun(repo, "rev-parse", "--verify", "--quiet", pin).Exit);
        Assert.Equal(ordinaryStash, Output(repo, "stash", "list"));
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task AlreadyTransferredDraftAppearsOnlyInTheStashStack(string format)
    {
        var (repo, pin, snapshot) = CreateRetainedDraft(format);
        var service = new GitService();
        var recovered = Assert.Single(await service.GetShelvesAsync(repo));
        TestGit.Run(repo, "stash", "store", "-m", "autostash", snapshot);
        var nativeEntries = Output(repo, "stash", "list");

        Assert.Empty(await service.GetShelvesAsync(repo));
        Assert.Contains(await service.GetStashesAsync(repo), entry => entry.Hash == snapshot);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UnshelveAsync(repo, recovered.Id, remove: true));
        Assert.Equal("initial", File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.Equal(snapshot, Output(repo, "rev-parse", pin));
        Assert.Equal(nativeEntries, Output(repo, "stash", "list"));
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task StaleShelfSelectionCannotDeleteAReplacedRecoveryRef(string format)
    {
        var (repo, pin, snapshot) = CreateRetainedDraft(format);
        var service = new GitService();
        var recovered = Assert.Single(await service.GetShelvesAsync(repo));
        var other = Output(repo, "rev-parse", "refs/stash");
        TestGit.Run(repo, "update-ref", pin, other, snapshot);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteShelfAsync(repo, recovered.Id));

        Assert.Equal(other, Output(repo, "rev-parse", pin));
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task ALinkedWorktreeFindsTheDraftOnlyAfterThePublishingProcessDies(string format)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && File.Exists("/usr/bin/flock"), "Requires the Linux flock utility.");
        var (repo, pin, snapshot) = CreateRetainedDraft(format);
        var linked = Path.Combine(_root, "linked");
        TestGit.Run(repo, "worktree", "add", "--detach", linked, "HEAD");
        var service = new GitService();
        var entry = Assert.Single(await service.GetShelvesAsync(linked));
        var operation = pin[(pin.LastIndexOf('/') + 1)..];
        var start = new ProcessStartInfo("/usr/bin/flock")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        foreach (var argument in new[] { "-x", Path.Combine(repo, ".git", operation + ".lease"), "sh", "-c", "echo ready; read finish" })
            start.ArgumentList.Add(argument);
        using var publisher = Process.Start(start)!;
        try
        {
            Assert.Equal("ready", await publisher.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Empty(await service.GetShelvesAsync(linked));
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.UnshelveAsync(linked, entry.Id, remove: true));
            Assert.Equal(snapshot, Output(repo, "rev-parse", pin));
        }
        finally
        {
            if (!publisher.HasExited) publisher.Kill(entireProcessTree: true);
            await publisher.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }

        Assert.Equal(entry.Id, Assert.Single(await new GitService().GetShelvesAsync(linked)).Id);
    }

    private (string Repo, string Pin, string Snapshot) CreateRetainedDraft(string format)
    {
        var repo = Directory.CreateDirectory(Path.Combine(_root, "recovery")).FullName;
        if (format == "files") TestGit.Run(repo, "init", "-b", "main");
        else Assert.SkipUnless(TestGit.TryRun(repo, "init", "-b", "main", "--ref-format=" + format).Exit == 0,
            "This Git version does not support reftable repositories.");
        TestGit.Run(repo, "config", "user.email", "branches-tests@example.invalid");
        TestGit.Run(repo, "config", "user.name", "Branches Tests");
        TestGit.Run(repo, "config", "core.autocrlf", "false");
        var path = Path.Combine(repo, "file.txt");
        File.WriteAllText(path, "initial");
        TestGit.Run(repo, "add", "--", "file.txt");
        TestGit.Run(repo, "commit", "-m", "initial");
        File.WriteAllText(path, "ordinary draft\n");
        TestGit.Run(repo, "stash", "push", "-m", "ordinary stash");
        File.WriteAllText(path, "staged merge draft\n");
        TestGit.Run(repo, "add", "--", "file.txt");
        File.AppendAllText(path, "working draft\n");
        var snapshot = Output(repo, "stash", "create", "autostash");
        var pin = "refs/branches/merge-autostash/branches-merge-operation-" + Guid.NewGuid().ToString("N");
        TestGit.Run(repo, "update-ref", pin, snapshot);
        TestGit.Run(repo, "reset", "--hard", "HEAD", "--");
        return (repo, pin, snapshot);
    }

    private static string Output(string path, params string[] args) => TestGit.TryRun(path, args).Stdout.Trim();

    public void Dispose() => TestGit.DeleteDirectory(_root);
}
