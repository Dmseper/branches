using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class WorktreePublicationOperationTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-operation-worktree");
    private const string Draft = "newer independent draft\n";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MergeResolutionKeepsANewerWriteAndLeavesTheConflictUnresolved(bool takeSide)
    {
        var repo = TestGit.CreateRepository(_root, "merge");
        TestGit.PrepareConflict(repo);
        Assert.NotEqual(0, TestGit.TryRun(repo, "merge", "other").Exit);
        var file = Path.Combine(repo, "file.txt");
        var stages = ReadIndex(repo);
        var expected = await new GitService().GetMergeConflictAsync(repo, "file.txt");
        var writer = new WriteAfterCommand(takeSide ? ["checkout", "--theirs"] : ["add", "--", "file.txt"], file);
        var git = new GitService(runnerFor: _ => writer);

        if (takeSide)
            await Assert.ThrowsAsync<InvalidOperationException>(() => git.ResolveWithSideAsync(repo, "file.txt", false, expected: expected));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => git.SaveMergeResultAsync(repo, "file.txt", "merge draft\n", false, expected: expected));

        Assert.True(writer.Wrote);
        Assert.Equal(Draft, await File.ReadAllTextAsync(file));
        Assert.Equal(stages, ReadIndex(repo));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HardResetKeepsANewerWriteAfterGitPreparedItsResult(bool recurse)
    {
        var repo = TestGit.CreateRepository(_root, "reset");
        if (recurse) TestGit.Run(repo, "config", "submodule.recurse", "true");
        var file = Path.Combine(repo, "file.txt");
        var target = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        TestGit.Commit(repo, "current", "Reset test", DateTime.Now, "file.txt", "current\n");
        var current = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        var preview = await new GitService().GetResetPreviewAsync(repo, target);
        var index = ReadIndex(repo);
        var writer = new WriteAfterCommand(["read-tree", "--reset", "-u"], file);
        var git = new GitService(runnerFor: _ => writer);

        await Assert.ThrowsAsync<InvalidOperationException>(() => git.ResetAsync(repo, target, ResetMode.Hard, preview: preview));

        Assert.True(writer.Wrote);
        Assert.Equal(Draft, await File.ReadAllTextAsync(file));
        Assert.Equal(index, ReadIndex(repo));
        Assert.Equal(current, TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task HardResetKeepsTheIndexAndWorktreeWhenHeadChangesBeforeTheReferenceUpdate(bool linkedReftable, bool switchBranch)
    {
        var (repo, branch) = CreateResetRepository(linkedReftable);
        var file = Path.Combine(repo, "file.txt");
        var target = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        TestGit.Commit(repo, "current", "Reset test", DateTime.Now, "file.txt", "current\n");
        var current = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        var tree = TestGit.TryRun(repo, "rev-parse", "HEAD^{tree}").Stdout.Trim();
        var newer = TestGit.TryRun(repo, "commit-tree", tree, "-p", current, "-m", "newer commit").Stdout.Trim();
        TestGit.Run(repo, "update-ref", "ORIG_HEAD", target);
        TestGit.Run(repo, "branch", "other");
        await File.WriteAllTextAsync(file, Draft);
        var preview = await new GitService().GetResetPreviewAsync(repo, target);
        var index = ReadIndex(repo);
        var mover = new MoveHeadBeforeReset(() =>
        {
            if (switchBranch) TestGit.Run(repo, "symbolic-ref", "HEAD", "refs/heads/other");
            else TestGit.Run(repo, "update-ref", "HEAD", newer, current);
        });
        var git = new GitService(runnerFor: _ => mover);

        var error = await Record.ExceptionAsync(() => git.ResetAsync(repo, target, ResetMode.Hard, preview: preview));

        Assert.True(mover.Moved);
        Assert.Equal(switchBranch ? current : newer, TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim());
        Assert.Equal(switchBranch ? "refs/heads/other" : branch, TestGit.TryRun(repo, "symbolic-ref", "HEAD").Stdout.Trim());
        Assert.Equal(target, TestGit.TryRun(repo, "rev-parse", "ORIG_HEAD").Stdout.Trim());
        Assert.Equal(Draft, await File.ReadAllTextAsync(file));
        Assert.Equal(index, ReadIndex(repo));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task HardResetPublishesTheTargetAndWritesResetMetadata(bool linkedReftable, bool detached)
    {
        var (repo, branch) = CreateResetRepository(linkedReftable);
        var file = Path.Combine(repo, "file.txt");
        var target = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        TestGit.Commit(repo, "current", "Reset test", DateTime.Now, "file.txt", "current\n");
        var current = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        if (detached) TestGit.Run(repo, "switch", "--detach");
        await File.WriteAllTextAsync(file, Draft);

        await new GitService().ResetAsync(repo, target, ResetMode.Hard);

        var head = TestGit.TryRun(repo, "symbolic-ref", "--quiet", "HEAD");
        Assert.Equal(detached ? 1 : 0, head.Exit);
        if (!detached) Assert.Equal(branch, head.Stdout.Trim());
        Assert.Equal(target, TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim());
        Assert.Equal(current, TestGit.TryRun(repo, "rev-parse", "ORIG_HEAD").Stdout.Trim());
        Assert.Equal($"reset: moving to {target}", TestGit.TryRun(repo, "reflog", "-1", "--format=%gs").Stdout.Trim());
        Assert.Equal("initial", await File.ReadAllTextAsync(file));
        Assert.Equal("", TestGit.TryRun(repo, "status", "--porcelain").Stdout.Trim());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShelfRestoreKeepsANewerWriteAndLeavesTheShelfAndIndexIntact(bool snapshot)
    {
        var repo = TestGit.CreateRepository(_root, "shelf");
        var file = Path.Combine(repo, "file.txt");
        var other = Path.Combine(repo, "other.txt");
        TestGit.Commit(repo, "other", "Shelf test", DateTime.Now, "other.txt", "original other\n");
        await File.WriteAllTextAsync(file, "shelved file\n");
        await File.WriteAllTextAsync(other, "shelved other\n");
        var service = new GitService();
        string id;
        if (snapshot)
        {
            TestGit.Run(repo, "add", "file.txt");
            id = (await service.ShelveAsync(repo, "recoverable", await service.GetWorkingChangesAsync(repo))).Id;
        }
        else
        {
            id = "legacy";
            var shelf = Directory.CreateDirectory(Path.Combine(repo, ".git", "branches-shelf", id));
            TestGit.Run(repo, "diff", "--binary", "--output=" + Path.Combine(shelf.FullName, "changes.patch"), "HEAD");
            TestGit.Run(repo, "reset", "--hard", "HEAD");
        }
        var index = ReadIndex(repo);
        var originalOther = await File.ReadAllBytesAsync(other);
        var writer = new WriteAfterCommand(snapshot ? ["stash", "apply"] : ["apply", "--3way"], file);
        var git = new GitService(runnerFor: _ => writer);

        await Assert.ThrowsAsync<InvalidOperationException>(() => git.UnshelveAsync(repo, id, remove: true));

        Assert.True(writer.Wrote);
        Assert.Equal(Draft, await File.ReadAllTextAsync(file));
        Assert.Equal(originalOther, await File.ReadAllBytesAsync(other));
        Assert.Equal(index, ReadIndex(repo));
        Assert.True(Directory.Exists(Path.Combine(repo, ".git", "branches-shelf", id)));
    }

    private (string Repo, string Branch) CreateResetRepository(bool linkedReftable)
    {
        var repo = TestGit.CreateRepository(_root, "reset");
        if (!linkedReftable) return (repo, "refs/heads/main");
        var migrated = TestGit.TryRun(repo, "refs", "migrate", "--ref-format=reftable");
        Assert.SkipWhen(migrated.Exit != 0, "Git does not support migrating to reftable.");
        var layout = Path.Combine(_root, "linked");
        TestGit.Run(repo, "worktree", "add", "-b", "linked", layout);
        return (layout, "refs/heads/linked");
    }

    private static byte[] ReadIndex(string repo) => File.ReadAllBytes(Path.Combine(
        TestGit.TryRun(repo, "rev-parse", "--absolute-git-dir").Stdout.Trim(), "index"));

    public void Dispose() => TestGit.DeleteDirectory(_root);

    private sealed class MoveHeadBeforeReset(Action move) : IGitRunner
    {
        private readonly NativeGitRunner _native = new();
        public bool Moved { get; private set; }

        public Task<GitResult> RunAsync(string? directory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken token, int? outputLimit = null, string? indexFile = null, IReadOnlySet<int>? outputLines = null)
        {
            if (args.Contains("reset") && args.Contains("--soft")) Move();
            return _native.RunAsync(directory, args, timeout, token, outputLimit, indexFile, outputLines);
        }

        public Task<GitResult> RunPreparedReferenceTransactionAsync(string directory, string updates,
            Func<CancellationToken, Task<bool>> canCommit, TimeSpan timeout, CancellationToken token,
            string? reflogMessage = null, bool createReflog = false)
        {
            Move();
            return _native.RunPreparedReferenceTransactionAsync(directory, updates, canCommit, timeout, token, reflogMessage, createReflog);
        }

        public Task<BinaryGitResult> RunBinaryAsync(string? directory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken token, int outputLimit, string? indexFile = null) =>
            _native.RunBinaryAsync(directory, args, timeout, token, outputLimit, indexFile);

        private void Move()
        {
            move();
            Moved = true;
        }
    }

    private sealed class WriteAfterCommand(string[] command, string file) : IGitRunner
    {
        private readonly NativeGitRunner _native = new();
        private readonly string _original = File.ReadAllText(file);
        public bool Wrote { get; private set; }

        public async Task<GitResult> RunAsync(string? directory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken token, int? outputLimit = null, string? indexFile = null, IReadOnlySet<int>? outputLines = null)
        {
            var result = await _native.RunAsync(directory, args, timeout, token, outputLimit, indexFile, outputLines);
            if (result.Success && !Wrote && command.All(args.Contains))
            {
                Assert.Equal(_original, await File.ReadAllTextAsync(file, token));
                await File.WriteAllTextAsync(file, Draft, token);
                Wrote = true;
            }
            return result;
        }

        public Task<BinaryGitResult> RunBinaryAsync(string? directory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken token, int outputLimit, string? indexFile = null) =>
            _native.RunBinaryAsync(directory, args, timeout, token, outputLimit, indexFile);

        public Task<GitResult> RunWithInputAsync(string directory, IReadOnlyList<string> args, string input, TimeSpan timeout,
            CancellationToken token, int? outputLimit = null, string? indexFile = null) =>
            _native.RunWithInputAsync(directory, args, input, timeout, token, outputLimit, indexFile);
    }
}
