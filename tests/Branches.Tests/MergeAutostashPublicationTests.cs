using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class MergeAutostashPublicationTests : IDisposable
{
    private const string Draft = "original local draft\n";
    private const string LaterDraft = "newer concurrent draft\n";
    private readonly string _root = TestGit.NewRoot("branches-autostash-publication");

    [Theory]
    [InlineData("files", false)]
    [InlineData("files", true)]
    [InlineData("reftable", false)]
    [InlineData("reftable", true)]
    public async Task ConflictingAutostashDoesNotRerunTheMergeInTheLiveWorktree(string format, bool existingStash)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The Git filter fixture compares Unix worktree paths.");
        var repo = CreateConflict(format);
        if (!existingStash) TestGit.Run(repo, "stash", "clear");
        var file = Path.Combine(repo, ".git", "filter.sh");
        var marker = Path.Combine(repo, ".git", "late-write");
        await File.WriteAllTextAsync(file, $$"""
            #!/bin/sh
            if [ "$PWD" = "$1" ] && test -z "${GIT_INDEX_FILE:-}" &&
                git rev-parse --verify MERGE_AUTOSTASH >/dev/null 2>&1 && test ! -e "$1/.git/late-write"; then
                printf '%s\n' '{{LaterDraft.TrimEnd()}}' > "$1/z-target.txt"
                touch "$1/.git/late-write"
            fi
            cat
            """);
        TestGit.Run(repo, "config", "filter.race.smudge", $"sh {Quote(file)} {Quote(repo)}");

        var result = await new GitService().MergeAsync(repo, "refs/heads/next", MergeMode.Default);

        Assert.False(File.Exists(marker), "The live merge reran after private preparation and discarded the concurrent draft.");
        Assert.True(result.HasConflicts);
        Assert.Equal(Draft, Output(repo, "show", "refs/stash:z-target.txt"));
        Assert.Contains("UU z-target.txt", Output(repo, "status", "--short"));
        Assert.Equal(existingStash ? "autostash\nOn main: ordinary stash\n" : "autostash\n",
            Output(repo, "reflog", "--format=%gs", "refs/stash"));
        Assert.Equal("merge refs/heads/next: Fast-forward (no commit created; -m option ignored)\n",
            Output(repo, "reflog", "-1", "--format=%gs", "HEAD"));
        Assert.Equal(Output(repo, "rev-parse", "next"), Output(repo, "rev-parse", "HEAD"));
        Assert.Empty(RecoveryRefs(repo));
        TestGit.Run(repo, "fsck", "--no-dangling");
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task MergeAppendsTheSavedDraftAfterAConcurrentLinkedWorktreeStash(string format)
    {
        var repo = CreateConflict(format);
        var other = Path.Combine(_root, "other");
        TestGit.Run(repo, "worktree", "add", "--detach", other, "HEAD");
        var runner = new InterceptStashTransfer(() =>
        {
            File.WriteAllText(Path.Combine(other, "z-target.txt"), LaterDraft);
            TestGit.Run(other, "stash", "push", "-m", "concurrent stash");
            return null;
        });

        var result = await new GitService(runnerFor: _ => runner).MergeAsync(repo, "refs/heads/next", MergeMode.Default);

        Assert.True(result.HasConflicts);
        Assert.Equal(2, runner.Attempts);
        Assert.Empty(RecoveryRefs(repo));
        Assert.Equal("autostash\nOn (no branch): concurrent stash\nOn main: ordinary stash\n",
            Output(repo, "reflog", "--format=%gs", "refs/stash"));
        Assert.Equal(Draft, Output(repo, "show", "refs/stash:z-target.txt"));
        Assert.Equal(LaterDraft, Output(repo, "show", "refs/stash@{1}:z-target.txt"));
        Assert.Equal("ordinary draft\n", Output(repo, "show", "refs/stash@{2}:z-target.txt"));
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task FailedStashTransferReportsDurableRecoveryAfterTheMergeCommits(string format)
    {
        var repo = CreateConflict(format);
        var before = Output(repo, "rev-parse", "refs/stash");
        var runner = new InterceptStashTransfer(() => new GitResult(false, "", "fatal: failed to publish stash", 128));

        var error = await Assert.ThrowsAsync<IOException>(() =>
            new GitService(runnerFor: _ => runner).MergeAsync(repo, "refs/heads/next", MergeMode.Default));

        var recovery = Assert.Single(RecoveryRefs(repo).Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains(recovery, error.Message);
        Assert.Equal(1, runner.Attempts);
        Assert.Equal(before, Output(repo, "rev-parse", "refs/stash"));
        Assert.Equal(Output(repo, "rev-parse", "next"), Output(repo, "rev-parse", "HEAD"));
        Assert.Equal(Draft, Output(repo, "show", recovery + ":z-target.txt"));
        Assert.Contains("UU z-target.txt", Output(repo, "status", "--short"));
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task MergeLeavesASymbolicStashAndItsTargetIntact(string format)
    {
        var repo = CreateConflict(format);
        const string aliasTarget = "refs/tags/foreign-stash";
        var before = Output(repo, "rev-parse", "refs/stash");
        TestGit.Run(repo, "update-ref", aliasTarget, before.Trim());
        TestGit.Run(repo, "symbolic-ref", "refs/stash", aliasTarget);

        var error = await Assert.ThrowsAsync<IOException>(() => new GitService().MergeAsync(repo, "refs/heads/next", MergeMode.Default));

        var recovery = Assert.Single(RecoveryRefs(repo).Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains(recovery, error.Message);
        Assert.Equal(aliasTarget + "\n", Output(repo, "symbolic-ref", "refs/stash"));
        Assert.Equal(before, Output(repo, "rev-parse", aliasTarget));
        Assert.Equal(Draft, Output(repo, "show", recovery + ":z-target.txt"));
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task MergeKeepsAStashChangedToASymbolicRefWithTheSameObjectId(string format)
    {
        var repo = CreateConflict(format);
        const string aliasTarget = "refs/tags/concurrent-stash";
        var before = Output(repo, "rev-parse", "refs/stash");
        TestGit.Run(repo, "update-ref", aliasTarget, before.Trim());
        var runner = new InterceptStashTransfer(() =>
        {
            TestGit.Run(repo, "symbolic-ref", "refs/stash", aliasTarget);
            return null;
        });

        var error = await Assert.ThrowsAsync<IOException>(() =>
            new GitService(runnerFor: _ => runner).MergeAsync(repo, "refs/heads/next", MergeMode.Default));

        Assert.Equal(1, runner.Attempts);
        Assert.Equal(aliasTarget + "\n", Output(repo, "symbolic-ref", "refs/stash"));
        Assert.Equal(before, Output(repo, "rev-parse", aliasTarget));
        var recovery = Assert.Single(RecoveryRefs(repo).Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains(recovery, error.Message);
        Assert.Equal(Draft, Output(repo, "show", recovery + ":z-target.txt"));
    }

    private string CreateConflict(string format)
    {
        var repo = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        var init = format == "files" ? new[] { "init", "-b", "main" } : ["init", "-b", "main", "--ref-format=" + format];
        var initialized = TestGit.TryRun(repo, init);
        if (format == "reftable") Assert.SkipUnless(initialized.Exit == 0, "This Git version does not support reftable repositories.");
        Assert.Equal(0, initialized.Exit);
        TestGit.Run(repo, "config", "user.email", "branches-tests@example.invalid");
        TestGit.Run(repo, "config", "user.name", "Branches Tests");
        File.WriteAllText(Path.Combine(repo, ".gitattributes"), "a-trigger.txt filter=race\n");
        File.WriteAllText(Path.Combine(repo, "a-trigger.txt"), "original trigger\n");
        TestGit.Commit(repo, "base", "Author", DateTime.Now, "z-target.txt", "original target\n");
        TestGit.Run(repo, "switch", "-c", "next");
        TestGit.Commit(repo, "next", "Author", DateTime.Now, "z-target.txt", "incoming target\n");
        TestGit.Run(repo, "switch", "main");
        File.WriteAllText(Path.Combine(repo, "z-target.txt"), "ordinary draft\n");
        TestGit.Run(repo, "stash", "push", "-m", "ordinary stash");
        File.WriteAllText(Path.Combine(repo, "a-trigger.txt"), "local trigger\n");
        File.WriteAllText(Path.Combine(repo, "z-target.txt"), Draft);
        TestGit.Run(repo, "config", "merge.autostash", "true");
        return repo;
    }

    private static string Quote(string value) => "'" + value.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";

    private static string Output(string repo, params string[] args)
    {
        var result = TestGit.TryRun(repo, args);
        Assert.Equal(0, result.Exit);
        return result.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static string RecoveryRefs(string repo) => Output(repo, "for-each-ref", "--format=%(refname)", "refs/branches/merge-autostash/");

    public void Dispose() => TestGit.DeleteDirectory(_root);

    private sealed class InterceptStashTransfer(Func<GitResult?> firstTransfer) : IGitRunner
    {
        private readonly NativeGitRunner _native = new();
        public int Attempts { get; private set; }

        public Task<GitResult> RunAsync(string? directory, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken token,
            int? outputLimit = null, string? indexFile = null, IReadOnlySet<int>? outputLines = null) =>
            _native.RunAsync(directory, args, timeout, token, outputLimit, indexFile, outputLines);

        public Task<BinaryGitResult> RunBinaryAsync(string? directory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken token, int outputLimit, string? indexFile = null) =>
            _native.RunBinaryAsync(directory, args, timeout, token, outputLimit, indexFile);

        public Task<GitResult> RunPreparedReferenceTransactionAsync(string directory, string updates,
            Func<CancellationToken, Task<bool>> canCommit, TimeSpan timeout, CancellationToken token,
            string? reflogMessage = null, bool createReflog = false)
        {
            if (createReflog && ++Attempts == 1 && firstTransfer() is { } failure) return Task.FromResult(failure);
            return _native.RunPreparedReferenceTransactionAsync(directory, updates, canCommit, timeout, token, reflogMessage, createReflog);
        }
    }
}
