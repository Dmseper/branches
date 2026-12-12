using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class MergePublicationTests : IDisposable
{
    private const string Draft = "external edit after Git prepared the result\n";
    private readonly string _root = TestGit.NewRoot("branches-merge-publication");

    [Fact]
    public async Task FastForwardKeepsANewerWriteAndLeavesHeadAndIndexIntact()
    {
        var repo = CreateFastForward();
        var current = ReadRef(repo, "HEAD");
        var index = ReadIndex(repo);
        var writer = new WriteAfterPreparation(repo, abort: false);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new GitService(runnerFor: _ => writer).MergeAsync(repo, "refs/heads/next", MergeMode.Default));

        Assert.True(writer.Wrote);
        Assert.Equal(Draft, File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.Equal(index, ReadIndex(repo));
        Assert.Equal(current, ReadRef(repo, "HEAD"));
    }

    [Fact]
    public async Task FastForwardUpdatesHeadOrigHeadAndTheNativeReflog()
    {
        var repo = CreateFastForward();
        var current = ReadRef(repo, "HEAD");
        var next = ReadRef(repo, "next");

        var outcome = await new GitService().MergeAsync(repo, "refs/heads/next", MergeMode.Default);

        Assert.False(outcome.HasConflicts);
        Assert.Equal(next, ReadRef(repo, "HEAD"));
        Assert.Equal(current, ReadRef(repo, "ORIG_HEAD"));
        Assert.Equal("merge refs/heads/next: Fast-forward (no commit created; -m option ignored)",
            TestGit.TryRun(repo, "reflog", "-1", "--format=%gs").Stdout.Trim());
        Assert.Equal("next\n", File.ReadAllText(Path.Combine(repo, "file.txt")));
    }

    [Theory]
    [InlineData(MergeMode.Default, false)]
    [InlineData(MergeMode.NoFastForward, false)]
    [InlineData(MergeMode.Default, true)]
    [InlineData(MergeMode.Squash, false)]
    [InlineData(MergeMode.Squash, true)]
    public async Task MergeProtectsANewerWriteAfterNativePreparation(MergeMode mode, bool conflict)
    {
        var repo = CreateDiverged(conflict);
        var current = ReadRef(repo, "HEAD");
        var orig = ReadRef(repo, "ORIG_HEAD");
        var index = ReadIndex(repo);
        var writer = new WriteAfterPreparation(repo, abort: false);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new GitService(runnerFor: _ => writer).MergeAsync(repo, "refs/heads/next", mode));

        Assert.True(writer.Wrote);
        Assert.Equal(Draft, File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.Equal(index, ReadIndex(repo));
        Assert.Equal(current, ReadRef(repo, "HEAD"));
        Assert.Equal(orig, ReadRef(repo, "ORIG_HEAD"));
        Assert.Empty(ReadRef(repo, "MERGE_HEAD"));
        Assert.Empty(ReadRef(repo, "AUTO_MERGE"));
        Assert.False(File.Exists(Path.Combine(repo, ".git", "SQUASH_MSG")));
    }

    [Theory]
    [InlineData(MergeMode.Default)]
    [InlineData(MergeMode.NoFastForward)]
    [InlineData(MergeMode.Squash)]
    public async Task NativeMergePublishesNewObjectsAndExpectedHistory(MergeMode mode)
    {
        var repo = CreateDiverged(conflict: false);
        var current = ReadRef(repo, "HEAD");
        var next = ReadRef(repo, "next");
        var reflog = TestGit.TryRun(repo, "reflog", "--format=%gs").Stdout;

        var outcome = await new GitService().MergeAsync(repo, "refs/heads/next", mode);

        Assert.False(outcome.HasConflicts);
        Assert.Equal(current, ReadRef(repo, "ORIG_HEAD"));
        Assert.Equal("ours\n2\n3\n4\n5\n6\n7\n8\ntheirs\n", File.ReadAllText(Path.Combine(repo, "file.txt")));
        TestGit.Run(repo, "fsck", "--no-dangling");
        if (mode == MergeMode.Squash)
        {
            Assert.Equal(current, ReadRef(repo, "HEAD"));
            Assert.Equal(reflog, TestGit.TryRun(repo, "reflog", "--format=%gs").Stdout);
            Assert.Equal("M  file.txt", TestGit.TryRun(repo, "status", "--porcelain").Stdout.Trim());
            Assert.True(File.Exists(Path.Combine(repo, ".git", "SQUASH_MSG")));
        }
        else
        {
            Assert.Equal($"{current} {next}", TestGit.TryRun(repo, "show", "-s", "--format=%P", "HEAD").Stdout.Trim());
            Assert.Contains("Merge made by", TestGit.TryRun(repo, "reflog", "-1", "--format=%gs").Stdout);
            Assert.Empty(TestGit.TryRun(repo, "status", "--porcelain").Stdout);
        }
    }

    [Theory]
    [InlineData(MergeMode.Default, true)]
    [InlineData(MergeMode.Squash, false)]
    public async Task NativeConflictPublishesStagesAndModeSpecificState(MergeMode mode, bool pendingMerge)
    {
        var repo = CreateDiverged(conflict: true);
        var current = ReadRef(repo, "HEAD");
        var next = ReadRef(repo, "next");
        var reflog = TestGit.TryRun(repo, "reflog", "--format=%gs").Stdout;
        var git = new GitService();

        var outcome = await git.MergeAsync(repo, "refs/heads/next", mode);

        Assert.True(outcome.HasConflicts);
        Assert.Equal(["file.txt"], await git.GetConflictedFilesAsync(repo));
        Assert.Contains("<<<<<<< HEAD", File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.NotEmpty(ReadRef(repo, "AUTO_MERGE"));
        TestGit.Run(repo, "cat-file", "-e", "AUTO_MERGE:file.txt");
        Assert.Equal(pendingMerge ? next : "", ReadRef(repo, "MERGE_HEAD"));
        Assert.Equal(current, ReadRef(repo, "HEAD"));
        Assert.Equal(reflog, TestGit.TryRun(repo, "reflog", "--format=%gs").Stdout);
    }

    [Fact]
    public async Task AutostashReappliesLocalChangesAfterAFastForward()
    {
        var repo = CreateFastForward();
        TestGit.Run(repo, "config", "merge.autostash", "true");
        var next = ReadRef(repo, "next");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "initial");
        // A staged file outside the incoming changes must be included in Git's autostash.
        File.WriteAllText(Path.Combine(repo, "local.txt"), Draft);
        TestGit.Run(repo, "add", "local.txt");

        var outcome = await new GitService().MergeAsync(repo, "refs/heads/next", MergeMode.Default);

        Assert.False(outcome.HasConflicts);
        Assert.Contains("Created autostash", outcome.Output);
        Assert.Equal(next, ReadRef(repo, "HEAD"));
        Assert.Empty(ReadRef(repo, "MERGE_AUTOSTASH"));
        Assert.Equal(Draft, File.ReadAllText(Path.Combine(repo, "local.txt")));
        Assert.Equal("next\n", File.ReadAllText(Path.Combine(repo, "file.txt")));
        TestGit.Run(repo, "fsck", "--no-dangling");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutostashAbortProtectsANewerWriteAndCanBeRetried(bool interrupted)
    {
        var repo = CreateDiverged(conflict: true);
        TestGit.Run(repo, "config", "merge.autostash", "true");
        File.WriteAllText(Path.Combine(repo, "unrelated.txt"), "original local draft\n");
        var git = new GitService();
        Assert.True((await git.MergeAsync(repo, "refs/heads/next", MergeMode.Default)).HasConflicts);
        var saved = ReadRef(repo, "MERGE_AUTOSTASH");
        Assert.NotEmpty(saved);
        Assert.Equal("base\n", File.ReadAllText(Path.Combine(repo, "unrelated.txt")));
        TestGit.Run(repo, "cat-file", "-e", "MERGE_AUTOSTASH:unrelated.txt");
        var index = ReadIndex(repo);
        var writer = new WriteAfterPreparation(repo, abort: true);

        if (interrupted)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => new GitService(runnerFor: _ => writer)
                .AbortOperationAsync(repo, RepositoryOperation.Merge));
            Assert.True(writer.Wrote);
            Assert.Equal(Draft, File.ReadAllText(Path.Combine(repo, "file.txt")));
            Assert.Equal(index, ReadIndex(repo));
            Assert.Equal(saved, ReadRef(repo, "MERGE_AUTOSTASH"));
        }

        await git.AbortOperationAsync(repo, RepositoryOperation.Merge);
        Assert.Equal("original local draft\n", File.ReadAllText(Path.Combine(repo, "unrelated.txt")));
        Assert.Empty(ReadRef(repo, "MERGE_AUTOSTASH"));
        Assert.Empty(ReadRef(repo, "MERGE_HEAD"));
    }

    [Fact]
    public async Task BuiltInConfiguredMergeStrategyRunsWithThePreparedIndex()
    {
        var repo = CreateDiverged(conflict: true);
        TestGit.Run(repo, "config", "pull.twohead", "ours");
        var current = ReadRef(repo, "HEAD");
        var next = ReadRef(repo, "next");

        var outcome = await new GitService().MergeAsync(repo, "refs/heads/next", MergeMode.Default);

        Assert.False(outcome.HasConflicts);
        Assert.Contains("'ours' strategy", outcome.Output);
        Assert.Equal($"{current} {next}", TestGit.TryRun(repo, "show", "-s", "--format=%P").Stdout.Trim());
        Assert.Equal("ours\n", File.ReadAllText(Path.Combine(repo, "file.txt")));
    }

    [Fact]
    public async Task NoFastForwardCreatesTwoParentsEvenWhenAFastForwardIsPossible()
    {
        var repo = CreateFastForward();
        var current = ReadRef(repo, "HEAD");
        var next = ReadRef(repo, "next");
        TestGit.Run(repo, "config", "merge.ff", "only");

        var outcome = await new GitService().MergeAsync(repo, "refs/heads/next", MergeMode.NoFastForward);

        Assert.False(outcome.HasConflicts);
        Assert.Equal($"{current} {next}", TestGit.TryRun(repo, "show", "-s", "--format=%P").Stdout.Trim());
        Assert.Equal("next\n", File.ReadAllText(Path.Combine(repo, "file.txt")));
    }

    [Fact]
    public async Task ConfiguredMergeHooksRetainTheirNativeWorkingDirectoryAndMessages()
    {
        var repo = CreateDiverged(conflict: false);
        TestGit.Run(repo, "config", "core.hooksPath", "./merge hooks");
        var hooks = Directory.CreateDirectory(Path.Combine(repo, "merge hooks")).FullName;
        await GitHookScript.WriteAsync(Path.Combine(hooks, "commit-msg"), """
            #!/bin/sh
            printf '\nchanged by commit-msg\n' >> "$1"
            """, default);
        await GitHookScript.WriteAsync(Path.Combine(hooks, "post-merge"), """
            #!/bin/sh
            { printf '%s\n' "$1"; git rev-parse HEAD; cat file.txt; } > hook-output
            """, default);

        var outcome = await new GitService().MergeAsync(repo, "refs/heads/next", MergeMode.Default);

        Assert.False(outcome.HasConflicts);
        Assert.Contains("changed by commit-msg", TestGit.TryRun(repo, "log", "-1", "--format=%B").Stdout);
        Assert.Equal(["0", ReadRef(repo, "HEAD"), "ours", "2", "3", "4", "5", "6", "7", "8", "theirs"],
            File.ReadAllLines(Path.Combine(repo, "hook-output")));
    }

    [Fact]
    public async Task AbortKeepsANewerWriteAndLeavesMergeStateIntact()
    {
        var repo = TestGit.CreateRepository(_root, "abort");
        TestGit.PrepareConflict(repo);
        Assert.NotEqual(0, TestGit.TryRun(repo, "merge", "other").Exit);
        var current = ReadRef(repo, "HEAD");
        var mergeHead = ReadRef(repo, "MERGE_HEAD");
        var autoMerge = ReadRef(repo, "AUTO_MERGE");
        var index = ReadIndex(repo);
        var writer = new WriteAfterPreparation(repo, abort: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new GitService(runnerFor: _ => writer).AbortOperationAsync(repo, RepositoryOperation.Merge));

        Assert.True(writer.Wrote);
        Assert.Equal(Draft, File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.Equal(index, ReadIndex(repo));
        Assert.Equal(current, ReadRef(repo, "HEAD"));
        Assert.Equal(mergeHead, ReadRef(repo, "MERGE_HEAD"));
        Assert.Equal(autoMerge, ReadRef(repo, "AUTO_MERGE"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AbortRestoresTheConflictPathsAndLeavesAnUnrelatedEditIntact(bool splitIndex)
    {
        var repo = TestGit.CreateRepository(_root, "abort");
        TestGit.Commit(repo, "unrelated file", "Merge test", DateTime.Now, "unrelated.txt", "base\n");
        TestGit.PrepareConflict(repo);
        var current = ReadRef(repo, "HEAD");
        var file = Path.Combine(repo, "file.txt");
        var original = await File.ReadAllTextAsync(file);
        var unrelated = Path.Combine(repo, "unrelated.txt");
        await File.WriteAllTextAsync(unrelated, Draft);
        Assert.NotEqual(0, TestGit.TryRun(repo, "merge", "other").Exit);
        if (splitIndex) TestGit.Run(repo, "update-index", "--split-index");

        await new GitService().AbortOperationAsync(repo, RepositoryOperation.Merge);

        Assert.Equal(current, ReadRef(repo, "HEAD"));
        Assert.Equal(current, ReadRef(repo, "ORIG_HEAD"));
        Assert.Equal("", ReadRef(repo, "MERGE_HEAD"));
        Assert.Equal("", ReadRef(repo, "AUTO_MERGE"));
        Assert.Equal(original, await File.ReadAllTextAsync(file));
        Assert.Equal(Draft, await File.ReadAllTextAsync(unrelated));
        Assert.Equal("M unrelated.txt", TestGit.TryRun(repo, "status", "--porcelain").Stdout.Trim());
        Assert.Equal(splitIndex, TestGit.TryRun(repo, "rev-parse", "--shared-index-path").Stdout.Trim().Length > 0);
    }

    private string CreateFastForward()
    {
        var repo = TestGit.CreateRepository(_root, "merge");
        TestGit.Run(repo, "config", "core.autocrlf", "false");
        TestGit.Run(repo, "switch", "-c", "next");
        TestGit.Commit(repo, "next", "Merge test", DateTime.Now, "file.txt", "next\n");
        TestGit.Run(repo, "switch", "main");
        return repo;
    }

    private string CreateDiverged(bool conflict)
    {
        var repo = TestGit.CreateRepository(_root, "diverged");
        TestGit.Run(repo, "config", "core.autocrlf", "false");
        TestGit.Commit(repo, "base file", "Merge test", DateTime.Now, "file.txt",
            conflict ? "base\n" : "1\n2\n3\n4\n5\n6\n7\n8\n9\n");
        TestGit.Commit(repo, "unrelated file", "Merge test", DateTime.Now, "unrelated.txt", "base\n");
        TestGit.Run(repo, "switch", "-c", "next");
        TestGit.Commit(repo, "next", "Merge test", DateTime.Now, "file.txt",
            conflict ? "theirs\n" : "1\n2\n3\n4\n5\n6\n7\n8\ntheirs\n");
        TestGit.Run(repo, "switch", "main");
        TestGit.Commit(repo, "main change", "Merge test", DateTime.Now, "file.txt",
            conflict ? "ours\n" : "ours\n2\n3\n4\n5\n6\n7\n8\n9\n");
        return repo;
    }

    private static string ReadRef(string repo, string name) => TestGit.TryRun(repo, "rev-parse", "--verify", name).Stdout.Trim();

    private static byte[] ReadIndex(string repo) => File.ReadAllBytes(Path.Combine(repo, ".git", "index"));

    public void Dispose() => TestGit.DeleteDirectory(_root);

    private sealed class WriteAfterPreparation(string repo, bool abort) : IGitRunner
    {
        private readonly NativeGitRunner _native = new();
        private readonly string _file = Path.Combine(repo, "file.txt");
        private readonly string _original = File.ReadAllText(Path.Combine(repo, "file.txt"));
        public bool Wrote { get; private set; }

        public async Task<GitResult> RunAsync(string? directory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken token, int? outputLimit = null, string? indexFile = null, IReadOnlySet<int>? outputLines = null)
        {
            var result = await _native.RunAsync(directory, args, timeout, token, outputLimit, indexFile, outputLines);
            var preparation = abort ? args.Contains("merge") && args.Contains("--abort") :
                args.Contains("read-tree") && args.Contains("-u") || args.Contains("merge") && args.Contains("refs/heads/next");
            if (!result.TimedOut && !Wrote && preparation)
            {
                Assert.Equal(_original, await File.ReadAllTextAsync(_file, token));
                await File.WriteAllTextAsync(_file, Draft, token);
                Wrote = true;
            }
            return result;
        }

        public Task<BinaryGitResult> RunBinaryAsync(string? directory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken token, int outputLimit, string? indexFile = null) =>
            _native.RunBinaryAsync(directory, args, timeout, token, outputLimit, indexFile);

        public Task<GitResult> RunPreparedReferenceTransactionAsync(string directory, string updates,
            Func<CancellationToken, Task<bool>> canCommit, TimeSpan timeout, CancellationToken token,
            string? reflogMessage = null, bool createReflog = false) =>
            _native.RunPreparedReferenceTransactionAsync(directory, updates, canCommit, timeout, token, reflogMessage, createReflog);
    }
}
