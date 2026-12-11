using Branches.App.Git;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class CheckoutRollbackRecoveryTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot(nameof(CheckoutRollbackRecoveryTests));

    [Theory]
    [InlineData("files", false, null)]
    [InlineData("reftable", true, null)]
    [InlineData("files", false, "config")]
    [InlineData("files", false, "branch")]
    [InlineData("files", false, "lock")]
    public async Task RepositoryReadRecoversInterruptedTrackingRollback(string backend, bool linked, string? conflict)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fixture terminates Git from a Unix reference hook.");
        var main = TestGit.CreateRepository(_root, "main");
        if (backend == "reftable")
        {
            var migration = TestGit.TryRun(main, "refs", "migrate", "--ref-format=reftable");
            Assert.SkipWhen(migration.Exit != 0 && migration.Stderr.Contains("not a git command", StringComparison.Ordinal),
                "Git does not support reftable repositories.");
            Assert.Equal(0, migration.Exit);
        }

        TestGit.Run(main, "commit", "--allow-empty", "-m", "later commit");
        var repo = main;
        if (linked)
        {
            repo = Path.Combine(_root, "linked");
            TestGit.Run(main, "worktree", "add", "-b", "linked", repo);
        }
        TestGit.Run(repo, "remote", "add", "origin", ".");
        TestGit.Run(repo, "update-ref", "refs/remotes/origin/topic", "HEAD~1");
        TestGit.Run(repo, "config", "branch.review.remote", "earlier-origin");
        TestGit.Run(repo, "config", "branch.review.merge", "refs/heads/earlier");
        TestGit.Run(repo, "config", "branch.review.description", "keep this");

        var service = new GitService();
        var before = await service.ReadTrackingCheckoutStateAsync(repo, "review");
        TestGit.Run(repo, "branch", "--track", "review", "origin/topic");
        var after = await service.ReadTrackingCheckoutStateAsync(repo, "review");
        var git = Path.Combine(main, ".git");
        var hook = Path.Combine(git, "hooks", "reference-transaction");
        await GitHookScript.WriteAsync(hook, """
            #!/bin/sh
            [ "$1" = committed ] || exit 0
            while read -r old new ref; do
                if [ "$ref" = refs/heads/review ] && [ -z "$(printf %s "$new" | tr -d 0)" ]; then
                    kill -KILL "$PPID"
                fi
            done
            """, default);

        var error = await Record.ExceptionAsync(() => service.RemoveCreatedTrackingBranchAsync(repo, "review", after.LocalBranch("review")!.Tip!, before, after));
        Assert.NotNull(error);
        Assert.Equal(1, TestGit.TryRun(repo, "show-ref", "--verify", "--quiet", "refs/heads/review").Exit);
        Assert.Equal("origin", GetConfig(repo, "branch.review.remote"));
        File.Delete(hook);

        var config = Path.Combine(git, "config");
        var configLock = config + ".lock";
        if (conflict == "config") await File.AppendAllTextAsync(config, "\n[custom]\n\tsetting = user edit\n");
        if (conflict == "branch") TestGit.Run(repo, "branch", "review", "HEAD");
        if (conflict == "lock")
        {
            File.Delete(configLock);
            await File.WriteAllTextAsync(configLock, "unrelated Git lock");
        }
        var currentConfig = await File.ReadAllBytesAsync(config);

        var reopened = new GitService();
        var state = await reopened.GetStateAsync(repo);
        Assert.Equal(before.Repository.HeadCommit, state.HeadCommit);
        var repeated = await reopened.GetStateAsync(repo);
        Assert.Equal(state.HeadCommit, repeated.HeadCommit);
        if (conflict is null)
        {
            Assert.Equal("earlier-origin", GetConfig(repo, "branch.review.remote"));
            Assert.Equal("refs/heads/earlier", GetConfig(repo, "branch.review.merge"));
            Assert.Equal("keep this", GetConfig(repo, "branch.review.description"));
            Assert.False(File.Exists(configLock));
            Assert.Empty(Directory.GetFiles(git, ".branches-checkout-*"));
            TestGit.Run(repo, "config", "custom.setting", "Git can write again");
            TestGit.Run(repo, "branch", "review", "HEAD");
        }
        else
        {
            Assert.Equal(currentConfig, await File.ReadAllBytesAsync(config));
            var prepared = Assert.Single(Directory.GetFiles(git, ".branches-checkout-*"));
            var saved = TestGit.TryRun(repo, "config", "--file", prepared, "--get", "branch.review.remote");
            Assert.Equal("earlier-origin", saved.Stdout.Trim());
            if (conflict == "branch") Assert.Equal(state.HeadCommit, state.Branches.Single(branch => branch.Name == "review").Tip);
            if (conflict == "lock") Assert.Equal("unrelated Git lock", await File.ReadAllTextAsync(configLock));
            else Assert.False(File.Exists(configLock));
        }
    }

    private static string GetConfig(string repo, string key) => TestGit.TryRun(repo, "config", "--get", key).Stdout.Trim();

    public void Dispose() => TestGit.DeleteDirectory(_root);
}
