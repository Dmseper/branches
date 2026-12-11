using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class StashDropConcurrencyTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-stash-drop");

    public void Dispose() => TestGit.DeleteDirectory(_root);

    [Theory]
    [InlineData("files", "drop", false)]
    [InlineData("reftable", "drop", false)]
    [InlineData("files", "drop", true)]
    [InlineData("reftable", "drop", true)]
    [InlineData("files", "pop", false)]
    [InlineData("reftable", "pop", false)]
    [InlineData("files", "branch", false)]
    [InlineData("reftable", "branch", false)]
    public async Task AConcurrentPushFromALinkedWorktreeCannotChangeWhichStashIsDropped(string backend, string action, bool onlyEntry)
    {
        var repo = CreateRepository(backend);
        var linked = Path.Combine(_root, "linked");
        TestGit.Run(repo, "worktree", "add", "-b", "linked", linked);
        if (!onlyEntry) Push(repo, "oldest");
        Push(repo, "selected");
        if (!onlyEntry) Push(repo, "old top");
        var initial = new GitService();
        var selected = (await initial.GetStashesAsync(repo)).Single(entry => entry.Title == "selected");
        var runner = new StashTestRunner(args => args.Zip(args.Skip(1)).Any(pair => pair is ("stash", "drop")),
            () => Push(linked, "concurrent"));
        var git = new GitService(runnerFor: _ => runner);

        switch (action)
        {
            case "drop": await git.DropStashAsync(repo, selected.Hash); break;
            case "pop": Assert.False((await git.ApplyStashAsync(repo, selected.Hash, pop: true, restoreIndex: false)).HasConflicts); break;
            case "branch": await git.StashToBranchAsync(repo, selected.Hash, "restored"); break;
            default: throw new ArgumentOutOfRangeException(nameof(action));
        }

        Assert.True(runner.Injected);
        var remaining = await git.GetStashesAsync(linked);
        Assert.Equal(onlyEntry ? ["concurrent"] : new[] { "concurrent", "old top", "oldest" }, remaining.Select(entry => entry.Title));
        Assert.DoesNotContain(remaining, entry => entry.Hash == selected.Hash);
        Assert.Equal(action == "drop" ? "base" : "selected", File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.Equal("base", File.ReadAllText(Path.Combine(linked, "file.txt")));
        if (action == "branch") Assert.Equal("restored", TestGit.TryRun(repo, "branch", "--show-current").Stdout.Trim());
    }

    [Fact]
    public async Task RemovingAPackedStashTipLeavesTheSurvivingTipAndClearsItWhenLast()
    {
        var repo = CreateRepository("files");
        Push(repo, "keep");
        Push(repo, "remove");
        TestGit.Run(repo, "pack-refs", "--all");
        var loose = Path.Combine(repo, ".git", "refs", "stash");
        Assert.False(File.Exists(loose));
        var git = new GitService();
        var initial = await git.GetStashesAsync(repo);

        await git.DropStashAsync(repo, initial[0].Hash);

        Assert.Equal(initial[1] with { Index = 0 }, Assert.Single(await git.GetStashesAsync(repo)));
        Assert.Equal(initial[1].Hash, TestGit.TryRun(repo, "rev-parse", "refs/stash").Stdout.Trim());
        TestGit.Run(repo, "pack-refs", "--all");
        Assert.False(File.Exists(loose));

        await git.DropStashAsync(repo, initial[1].Hash);

        Assert.Empty(await git.GetStashesAsync(repo));
        Assert.NotEqual(0, TestGit.TryRun(repo, "rev-parse", "--verify", "refs/stash").Exit);
        Assert.False(File.Exists(Path.Combine(repo, ".git", "logs", "refs", "stash")));
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task LastDropRejectsAReflogChangeThatKeepsTheSameTip(string backend)
    {
        var repo = CreateRepository(backend);
        Push(repo, "selected");
        var initial = new GitService();
        var selected = Assert.Single(await initial.GetStashesAsync(repo));
        var runner = new StashTestRunner(args => args.Contains("update-ref") && args.Contains("--stdin"), () =>
        {
            Push(repo, "intervening");
            TestGit.Run(repo, "stash", "store", "-m", "duplicate", selected.Hash);
        });
        var git = new GitService(runnerFor: _ => runner);

        await Assert.ThrowsAsync<InvalidOperationException>(() => git.DropStashAsync(repo, selected.Hash));

        Assert.True(runner.Injected);
        var entries = await git.GetStashesAsync(repo);
        Assert.Equal(["duplicate", "intervening", "selected"], entries.Select(entry => entry.Title));
        Assert.Equal(selected.Hash, entries[0].Hash);
        Assert.Equal(selected.Hash, entries[2].Hash);
        Assert.Equal(selected.Hash, TestGit.TryRun(repo, "rev-parse", "refs/stash").Stdout.Trim());
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task LastDropRetriesWhenTheTipChangesBeforeGitLocksIt(string backend)
    {
        var repo = CreateRepository(backend);
        Push(repo, "selected");
        var original = new GitService();
        var selected = Assert.Single(await original.GetStashesAsync(repo));
        var runner = new StashTestRunner(args => args.Contains("update-ref") && args.Contains("--stdin"), () => Push(repo, "late"));
        var git = new GitService(runnerFor: _ => runner);

        await git.DropStashAsync(repo, selected.Hash);

        Assert.True(runner.Injected);
        Assert.Equal("late", Assert.Single(await git.GetStashesAsync(repo)).Title);
    }

    [Fact]
    public async Task PopOfTheLatestStashKeepsAStashPushedDuringTheApply()
    {
        var repo = CreateRepository("files");
        var linked = Path.Combine(_root, "linked");
        File.WriteAllText(Path.Combine(repo, ".gitattributes"), "file.txt filter=branches-test\n");
        File.WriteAllText(Path.Combine(repo, "other.txt"), "base");
        TestGit.Run(repo, "add", "--all");
        TestGit.Run(repo, "commit", "-m", "configure test path");
        TestGit.Run(repo, "worktree", "add", "-b", "linked", linked);
        Push(repo, "selected");
        var marker = GitHookScript.Literal(Path.Combine(_root, "pushed").Replace('\\', '/'));
        var other = GitHookScript.Literal(linked.Replace('\\', '/'));
        File.WriteAllText(Path.Combine(linked, "other.txt"), "concurrent draft");
        TestGit.Run(repo, "config", "filter.branches-test.smudge",
            $"if [ ! -f {marker} ]; then : > {marker}; git -C {other} stash push -m concurrent >&2; fi; cat");
        var git = new GitService();

        Assert.False((await git.StashPopAsync(repo)).HasConflicts);

        Assert.True(File.Exists(Path.Combine(_root, "pushed")));
        Assert.Equal("selected", File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.Equal("base", File.ReadAllText(Path.Combine(linked, "other.txt")));
        Assert.Equal("concurrent", Assert.Single(await git.GetStashesAsync(repo)).Title);
    }

    [Fact]
    public async Task AFailedLooseTipPublicationRestoresTheOriginalReflog()
    {
        var repo = CreateRepository("files");
        Push(repo, "oldest");
        Push(repo, "selected");
        var original = new GitService();
        var stashes = await original.GetStashesAsync(repo);
        var loose = Path.Combine(repo, ".git", "refs", "stash");
        var moved = Path.Combine(_root, "original-ref");
        var log = Path.Combine(repo, ".git", "logs", "refs", "stash");
        var originalLog = await File.ReadAllBytesAsync(log);
        var runner = new StashTestRunner(
            args => args.SequenceEqual(["rev-parse", "--verify", "--quiet", "refs/stash"]) && File.Exists(loose + ".lock"),
            () =>
            {
                File.Move(loose, moved);
                Directory.CreateDirectory(loose);
            }, afterCommand: true);
        var git = new GitService(runnerFor: _ => runner);

        try
        {
            var error = await Record.ExceptionAsync(() => git.DropStashAsync(repo, stashes[0].Hash));
            if (!OperatingSystem.IsWindows() || error is not UnauthorizedAccessException)
                Assert.IsAssignableFrom<IOException>(error);
        }
        finally
        {
            if (Directory.Exists(loose)) Directory.Delete(loose);
            if (File.Exists(moved)) File.Move(moved, loose);
        }

        Assert.True(runner.Injected);
        Assert.Equal(originalLog, await File.ReadAllBytesAsync(log));
        Assert.Equal(stashes, await original.GetStashesAsync(repo));
        Assert.False(File.Exists(loose + ".lock"));
        Assert.False(File.Exists(log + ".lock"));
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task LastDropForwardsARejectingHookInASha256RepositoryWithSpecialCharactersInItsPath(string backend)
    {
        var repo = CreateRepository(backend, "sha256", "repo !'\u2028name");
        Push(repo, "selected");
        var git = new GitService();
        var stash = Assert.Single(await git.GetStashesAsync(repo));
        var hooks = Directory.CreateDirectory(Path.Combine(repo, ".git", "external hooks")).FullName;
        var hook = Path.Combine(hooks, "reference-transaction");
        var marker = Path.Combine(repo, ".git", "hook-ran");
        TestGit.Run(repo, "config", "core.hooksPath", hooks.Replace('\\', '/'));
        await GitHookScript.WriteAsync(hook, $"#!/bin/sh\nif [ \"$1\" = prepared ]; then\n  printf rejected > {GitHookScript.Literal(marker.Replace('\\', '/'))}\n  exit 1\nfi", default);

        await Assert.ThrowsAsync<GitOperationException>(() => git.DropStashAsync(repo, stash.Hash));

        Assert.Equal("rejected", File.ReadAllText(marker));
        Assert.Equal(stash, Assert.Single(await git.GetStashesAsync(repo)));
        File.Delete(hook);
        await git.DropStashAsync(repo, stash.Hash);
        Assert.Empty(await git.GetStashesAsync(repo));
        Assert.NotEqual(0, TestGit.TryRun(repo, "rev-parse", "--verify", "refs/stash").Exit);
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task DropKeepsNewReferenceFilesAccessibleToTheRepositoryGroup(string backend)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("This test checks POSIX shared repository modes.");
            return;
        }
        var repo = CreateRepository(backend);
        TestGit.Run(repo, "config", "core.sharedRepository", "0660");
        Push(repo, "oldest");
        Push(repo, "selected");
        var git = new GitService();
        var selected = (await git.GetStashesAsync(repo))[0];
        var gitDir = Path.Combine(repo, ".git");
        var list = Path.Combine(gitDir, "reftable", "tables.list");
        var tables = backend == "reftable" ? File.ReadAllLines(list) : [];
        if (backend == "files") TestGit.Run(repo, "pack-refs", "--all");

        await git.DropStashAsync(repo, selected.Hash);

        var published = backend == "files" ? [Path.Combine(gitDir, "refs", "stash")]
            : File.ReadAllLines(list).Except(tables).Select(name => Path.Combine(gitDir, "reftable", name)).ToArray();
        Assert.NotEmpty(published);
        const UnixFileMode shared = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite;
        foreach (var file in published) Assert.Equal(shared, File.GetUnixFileMode(file));
    }

    private string CreateRepository(string backend, string objectFormat = "sha1", string name = "repo")
    {
        var repo = Path.Combine(_root, name);
        Directory.CreateDirectory(repo);
        if (backend == "files") TestGit.Run(repo, "init", "-b", "main", "--object-format=" + objectFormat);
        else
        {
            var init = TestGit.TryRun(repo, "init", "-b", "main", "--ref-format=reftable", "--object-format=" + objectFormat);
            Assert.SkipWhen(init.Exit != 0, "This Git version has no reftable backend.");
        }
        TestGit.Run(repo, "config", "user.name", "Fixture");
        TestGit.Run(repo, "config", "user.email", "fixture@example.invalid");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "base");
        TestGit.Run(repo, "add", "file.txt");
        TestGit.Run(repo, "commit", "-m", "base");
        return repo;
    }

    private static void Push(string path, string title)
    {
        File.WriteAllText(Path.Combine(path, "file.txt"), title);
        TestGit.Run(path, "stash", "push", "-m", title);
    }

    private sealed class StashTestRunner(Func<IReadOnlyList<string>, bool> matches, Action insert, bool afterCommand = false) : IGitRunner
    {
        private readonly NativeGitRunner _git = new();
        public bool Injected { get; private set; }

        public async Task<GitResult> RunAsync(string? path, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken token,
            int? outputLimit = null, string? indexFile = null, IReadOnlySet<int>? outputLines = null)
        {
            var runFixture = !Injected && matches(args);
            if (runFixture && !afterCommand) InvokeFixture();
            var result = await _git.RunAsync(path, args, timeout, token, outputLimit, indexFile, outputLines);
            if (runFixture && afterCommand && result.Success) InvokeFixture();
            return result;

            void InvokeFixture()
            {
                Injected = true;
                insert();
            }
        }

        public Task<GitResult> RunWithInputAsync(string path, IReadOnlyList<string> args, string input, TimeSpan timeout,
            CancellationToken token, int? outputLimit = null, string? indexFile = null) =>
            _git.RunWithInputAsync(path, args, input, timeout, token, outputLimit, indexFile);

        public Task<GitResult> RunPreparedReferenceTransactionAsync(string path, string updates, Func<CancellationToken, Task<bool>> canCommit,
            TimeSpan timeout, CancellationToken token, string? reflogMessage = null, bool createReflog = false)
        {
            if (!Injected && matches(["update-ref", "--no-deref", "--stdin"]))
            {
                Injected = true;
                insert();
            }
            return _git.RunPreparedReferenceTransactionAsync(path, updates, canCommit, timeout, token, reflogMessage, createReflog);
        }

        public Task<BinaryGitResult> RunBinaryAsync(string? path, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken token, int outputLimit, string? indexFile = null) =>
            _git.RunBinaryAsync(path, args, timeout, token, outputLimit, indexFile);
    }
}
