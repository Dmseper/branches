using System.Security.Cryptography;
using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class RecursiveCheckoutReplayMetadataTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-replay-metadata");

    [Theory]
    [InlineData(false, "HEAD", false)]
    [InlineData(false, "refs/heads/target", false)]
    [InlineData(false, "refs/heads/main", true)]
    [InlineData(true, "HEAD", false)]
    [InlineData(true, "refs/heads/target", false)]
    [InlineData(true, "refs/heads/main", true)]
    public async Task CompletesPreparedIndexAndReferencesWithAnOwnedStaleLock(bool reftable, string destination, bool reset)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Only Unix records the lock's filesystem identity.");
        var repo = CreateRepository(reftable, destination, reset);
        var path = repo.Index + ".lock";
        using (var stale = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            repo = repo with { IndexLockIdentity = WorkingTreeFile.CaptureIdentity(stale) };
        Assert.NotNull(repo.IndexLockIdentity);
        var service = new GitService();

        using (var prepared = await service.PrepareRecursiveCheckoutReplayMetadataAsync(repo, CancellationToken.None))
        {
            Assert.Equal(GitService.RecursiveCheckoutReplayState.Source, prepared.State);
            Assert.True(File.Exists(path));
            await prepared.VerifyAsync(CancellationToken.None);
            await prepared.CompleteAsync();
        }

        Assert.Equal(repo.DestinationCommit, Git(repo.Worktree, "rev-parse", "HEAD"));
        var immediate = TestGit.TryRun(repo.Worktree, "symbolic-ref", "--quiet", "HEAD");
        Assert.Equal(destination == "HEAD" ? 1 : 0, immediate.Exit);
        if (destination != "HEAD") Assert.Equal(destination, immediate.Stdout.Trim());
        if (reset) Assert.Equal(repo.SourceCommit, Git(repo.Worktree, "rev-parse", "ORIG_HEAD"));
        Assert.Equal(File.ReadAllBytes(repo.PreparedIndex), File.ReadAllBytes(repo.Index));
        Assert.False(File.Exists(path));

        using var repeat = await service.PrepareRecursiveCheckoutReplayMetadataAsync(repo, CancellationToken.None);
        Assert.Equal(GitService.RecursiveCheckoutReplayState.Destination, repeat.State);
        Assert.False(File.Exists(path));
        await repeat.CompleteAsync();
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task RechecksTheAlreadyCompletedEndpointWithoutCreatingAnIndexLock()
    {
        var repo = CreateRepository(false, "HEAD");
        File.Copy(repo.PreparedIndex, repo.Index, overwrite: true);
        TestGit.Run(repo.Worktree, "update-ref", "--no-deref", "HEAD", repo.DestinationCommit, repo.SourceCommit);
        using var prepared = await new GitService().PrepareRecursiveCheckoutReplayMetadataAsync(repo, CancellationToken.None);
        Assert.Equal(GitService.RecursiveCheckoutReplayState.Destination, prepared.State);
        Assert.False(File.Exists(repo.Index + ".lock"));
        File.Copy(repo.OriginalIndex, repo.Index, overwrite: true);

        await Assert.ThrowsAnyAsync<IOException>(prepared.CompleteAsync);

        Assert.Equal(File.ReadAllBytes(repo.OriginalIndex), File.ReadAllBytes(repo.Index));
        Assert.False(File.Exists(repo.Index + ".lock"));
    }

    [Fact]
    public async Task RemovesOnlyAKnownStaleIndexLockOnAnAlreadyCompletedEndpoint()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Only Unix records the lock's filesystem identity.");
        var repo = CreateRepository(false, "HEAD");
        File.Copy(repo.PreparedIndex, repo.Index, overwrite: true);
        TestGit.Run(repo.Worktree, "update-ref", "--no-deref", "HEAD", repo.DestinationCommit, repo.SourceCommit);
        var path = repo.Index + ".lock";
        using (var stale = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            repo = repo with { IndexLockIdentity = WorkingTreeFile.CaptureIdentity(stale) };

        using (var prepared = await new GitService().PrepareRecursiveCheckoutReplayMetadataAsync(repo, CancellationToken.None))
        {
            Assert.Equal(GitService.RecursiveCheckoutReplayState.Destination, prepared.State);
            Assert.True(File.Exists(path));
            await prepared.CompleteAsync();
        }

        Assert.False(File.Exists(path));
        Assert.Equal(File.ReadAllBytes(repo.PreparedIndex), File.ReadAllBytes(repo.Index));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KeepsTheIdentifiedStaleLockWhenTheIndexIsPublishedButTheRefCommitIsInterrupted(bool reftable)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Only Unix records the lock's filesystem identity.");
        var repo = CreateRepository(reftable, "HEAD");
        var path = repo.Index + ".lock";
        using (var stale = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            repo = repo with { IndexLockIdentity = WorkingTreeFile.CaptureIdentity(stale) };

        var runner = new AbortAfterIndexPublication();
        using (var interrupted = await new GitService(runnerFor: _ => runner)
            .PrepareRecursiveCheckoutReplayMetadataAsync(repo, CancellationToken.None))
        {
            await Assert.ThrowsAnyAsync<IOException>(interrupted.CompleteAsync);
        }

        Assert.True(runner.IndexPublished);
        Assert.True(File.Exists(path));
        Assert.Equal(repo.IndexLockIdentity, WorkingTreeFile.CapturePathIdentity(path));
        Assert.Equal(repo.SourceCommit, Git(repo.Worktree, "rev-parse", "HEAD"));
        Assert.Equal(File.ReadAllBytes(repo.PreparedIndex), File.ReadAllBytes(repo.Index));

        using (var resumed = await new GitService().PrepareRecursiveCheckoutReplayMetadataAsync(repo, CancellationToken.None))
        {
            Assert.Equal(GitService.RecursiveCheckoutReplayState.IndexPublished, resumed.State);
            await resumed.CompleteAsync();
        }

        Assert.False(File.Exists(path));
        Assert.Equal(repo.DestinationCommit, Git(repo.Worktree, "rev-parse", "HEAD"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletesOnlyRefWhenPreparedIndexIsAlreadyLive(bool reftable)
    {
        var repo = CreateRepository(reftable, "HEAD");
        File.Copy(repo.PreparedIndex, repo.Index, overwrite: true);
        var service = new GitService();

        using var prepared = await service.PrepareRecursiveCheckoutReplayMetadataAsync(repo, CancellationToken.None);
        Assert.Equal(GitService.RecursiveCheckoutReplayState.IndexPublished, prepared.State);
        await prepared.CompleteAsync();

        Assert.Equal(repo.DestinationCommit, Git(repo.Worktree, "rev-parse", "HEAD"));
        Assert.Equal(File.ReadAllBytes(repo.PreparedIndex), File.ReadAllBytes(repo.Index));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ResumesWithAnIndexLockCreatedByAnInterruptedRecovery(bool reftable, bool indexPublished)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Only Unix records the lock's filesystem identity.");
        var repo = CreateRepository(reftable, "HEAD");
        if (indexPublished) File.Copy(repo.PreparedIndex, repo.Index, overwrite: true);
        var path = repo.Index + ".lock";
        Assert.False(File.Exists(path));
        Assert.Null(repo.IndexLockIdentity);

        using var abandoned = await new GitService().PrepareRecursiveCheckoutReplayMetadataAsync(repo, CancellationToken.None);
        var created = WorkingTreeFile.CapturePathIdentity(path);
        // Leave the first operation's native lock and scratch files in place, as on process death.
        using (var resumed = await new GitService().PrepareRecursiveCheckoutReplayMetadataAsync(repo, CancellationToken.None))
        {
            Assert.Equal(indexPublished ? GitService.RecursiveCheckoutReplayState.IndexPublished :
                GitService.RecursiveCheckoutReplayState.Source, resumed.State);
            Assert.Equal(created, WorkingTreeFile.CapturePathIdentity(path));
            await resumed.CompleteAsync();
        }

        Assert.False(File.Exists(path));
        Assert.Equal(repo.DestinationCommit, Git(repo.Worktree, "rev-parse", "HEAD"));
        Assert.Equal(File.ReadAllBytes(repo.PreparedIndex), File.ReadAllBytes(repo.Index));
    }

    [Fact]
    public async Task RefusesAndPreservesACopyOfTheRecoveredIndexLock()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Only Unix records the lock's filesystem identity.");
        var repo = CreateRepository(false, "HEAD");
        var path = repo.Index + ".lock";
        WorkingTreeFile.FileIdentity? foreign;

        using (var abandoned = await new GitService().PrepareRecursiveCheckoutReplayMetadataAsync(repo, CancellationToken.None))
        {
            var displaced = path + ".displaced";
            File.Move(path, displaced);
            File.Copy(displaced, path);
            foreign = WorkingTreeFile.CapturePathIdentity(path);

            await Assert.ThrowsAnyAsync<IOException>(() =>
                new GitService().PrepareRecursiveCheckoutReplayMetadataAsync(repo, CancellationToken.None));
        }

        Assert.Equal(foreign, WorkingTreeFile.CapturePathIdentity(path));
        Assert.Equal(repo.SourceCommit, Git(repo.Worktree, "rev-parse", "HEAD"));
        Assert.Equal(File.ReadAllBytes(repo.OriginalIndex), File.ReadAllBytes(repo.Index));
    }

    [Fact]
    public async Task RefusesSameBytesAtADifferentLockWithoutRemovingIt()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Only Unix records the lock's filesystem identity.");
        var repo = CreateRepository(false, "HEAD");
        var path = repo.Index + ".lock";
        using (var obsolete = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            repo = repo with { IndexLockIdentity = WorkingTreeFile.CaptureIdentity(obsolete) };
        File.Move(path, path + ".obsolete");
        File.WriteAllBytes(path, []);

        await Assert.ThrowsAnyAsync<IOException>(() =>
            new GitService().PrepareRecursiveCheckoutReplayMetadataAsync(repo, CancellationToken.None));

        Assert.True(File.Exists(path));
        Assert.Empty(File.ReadAllBytes(path));
        Assert.Equal(repo.SourceCommit, Git(repo.Worktree, "rev-parse", "HEAD"));
        Assert.Equal(File.ReadAllBytes(repo.OriginalIndex), File.ReadAllBytes(repo.Index));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefusesDestinationBranchDriftAfterPreparing(bool reftable)
    {
        var repo = CreateRepository(reftable, "refs/heads/target");
        var service = new GitService();
        using (var prepared = await service.PrepareRecursiveCheckoutReplayMetadataAsync(repo, CancellationToken.None))
        {
            TestGit.Run(repo.Worktree, "update-ref", "refs/heads/target", repo.SourceCommit);
            await Assert.ThrowsAnyAsync<IOException>(prepared.CompleteAsync);
        }

        Assert.Equal(repo.SourceCommit, Git(repo.Worktree, "rev-parse", "HEAD"));
        Assert.Equal("refs/heads/main", Git(repo.Worktree, "symbolic-ref", "HEAD"));
        Assert.Equal(File.ReadAllBytes(repo.OriginalIndex), File.ReadAllBytes(repo.Index));
        Assert.False(File.Exists(repo.Index + ".lock"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefusesAnUnverifiedNativeReferenceLock(bool reftable)
    {
        var repo = CreateRepository(reftable, "HEAD");
        var nativeLock = reftable
            ? Path.Combine(repo.GitDirectory, "reftable", "tables.list.lock")
            : Path.Combine(repo.GitDirectory, "HEAD.lock");
        File.WriteAllText(nativeLock, "other Git process");

        await Assert.ThrowsAnyAsync<IOException>(() =>
            new GitService().PrepareRecursiveCheckoutReplayMetadataAsync(repo, CancellationToken.None));

        Assert.Equal("other Git process", File.ReadAllText(nativeLock));
        Assert.Equal(repo.SourceCommit, Git(repo.Worktree, "rev-parse", "HEAD"));
        Assert.Equal(File.ReadAllBytes(repo.OriginalIndex), File.ReadAllBytes(repo.Index));
        Assert.False(File.Exists(repo.Index + ".lock"));
    }

    [Fact]
    public async Task RefusesAValidButDifferentPreparedIndex()
    {
        var repo = CreateRepository(false, "HEAD");
        repo = repo with
        {
            OriginalIndexHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(repo.OriginalIndex))),
            PreparedIndexHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(repo.PreparedIndex)))
        };
        File.Copy(repo.OriginalIndex, repo.PreparedIndex, overwrite: true);

        await Assert.ThrowsAnyAsync<IOException>(() =>
            new GitService().PrepareRecursiveCheckoutReplayMetadataAsync(repo, CancellationToken.None));

        Assert.Equal(repo.SourceCommit, Git(repo.Worktree, "rev-parse", "HEAD"));
        Assert.Equal(File.ReadAllBytes(repo.OriginalIndex), File.ReadAllBytes(repo.Index));
        Assert.False(File.Exists(repo.Index + ".lock"));
    }

    private GitService.RecursiveCheckoutReplayRepository CreateRepository(bool reftable, string destination, bool reset = false)
    {
        var worktree = TestGit.CreateRepository(_root, "repo");
        var source = Git(worktree, "rev-parse", "HEAD");
        TestGit.Run(worktree, "switch", "-c", "target");
        TestGit.Commit(worktree, "target", "Branches Tests", DateTime.Now, "file.txt", "target");
        var target = Git(worktree, "rev-parse", "HEAD");
        if (reftable)
        {
            var migration = TestGit.TryRun(worktree, "refs", "migrate", "--ref-format=reftable");
            Assert.SkipWhen(migration.Exit != 0, "Git needs reftable support.");
        }

        var git = Git(worktree, "rev-parse", "--absolute-git-dir");
        var index = Path.Combine(git, "index");
        var scratch = Path.Combine(git, "branches-recursive-leaf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        var original = Path.Combine(scratch, "original-index");
        var prepared = Path.Combine(scratch, "index");
        File.Copy(index, prepared);
        TestGit.Run(worktree, "switch", "main");
        File.Copy(index, original);
        return new(worktree, git, git, index, original, prepared, "refs/heads/main", source, destination, target, HardReset: reset);
    }

    private static string Git(string path, params string[] args)
    {
        var (exit, output, error) = TestGit.TryRun(path, args);
        Assert.True(exit == 0, error);
        return output.Trim();
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);

    private sealed class AbortAfterIndexPublication : IGitRunner
    {
        private readonly NativeGitRunner _git = new();

        public bool IndexPublished { get; private set; }

        public Task<GitResult> RunAsync(string? directory, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken token,
            int? outputLimit = null, string? indexFile = null, IReadOnlySet<int>? outputLines = null) =>
            _git.RunAsync(directory, args, timeout, token, outputLimit, indexFile, outputLines);

        public Task<BinaryGitResult> RunBinaryAsync(string? directory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken token, int outputLimit, string? indexFile = null) =>
            _git.RunBinaryAsync(directory, args, timeout, token, outputLimit, indexFile);

        public Task<GitResult> RunWithInputAsync(string directory, IReadOnlyList<string> args, string input,
            TimeSpan timeout, CancellationToken token, int? outputLimit = null, string? indexFile = null) =>
            _git.RunWithInputAsync(directory, args, input, timeout, token, outputLimit, indexFile);

        public Task<GitResult> RunPreparedReferenceTransactionAsync(string directory, string updates,
            Func<CancellationToken, Task<bool>> canCommit, TimeSpan timeout, CancellationToken token,
            string? reflogMessage = null, bool createReflog = false) =>
            _git.RunPreparedReferenceTransactionAsync(directory, updates, async checkToken =>
            {
                IndexPublished = await canCommit(checkToken);
                return false;
            }, timeout, token, reflogMessage, createReflog);
    }
}
