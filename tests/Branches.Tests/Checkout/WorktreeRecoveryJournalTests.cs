using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class WorktreeRecoveryJournalTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-worktree-recovery");

    [Fact]
    public async Task ReopeningReportsBothVersionsWhenCheckoutCannotRollBackANewerWrite()
    {
        var (repo, source) = PrepareBranches();
        var live = Path.Combine(repo, "file.txt");
        File.WriteAllText(live, "original working draft");
        var writer = new InterruptPublication(live);
        var service = new GitService(runnerFor: _ => writer);

        await Assert.ThrowsAsync<IOException>(() => service.ForceCheckoutAsync(repo, new BranchInfo("topic", BranchKind.Local)));

        Assert.True(writer.Interrupted);
        Assert.Equal("later working draft", File.ReadAllText(live));
        Assert.Equal(source, TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim());
        var backup = Assert.Single(Directory.GetFiles(repo, ".branches-checkout-*"));
        Assert.Equal("original working draft", File.ReadAllText(backup));

        await new GitService().GetStateAsync(repo);

        var journal = Assert.Single(Directory.GetFiles(Path.Combine(repo, ".git"), "branches-worktree-recovery-*.json"));
        Assert.Contains(Path.GetFileName(backup), File.ReadAllText(journal));
        Assert.Contains(backup, File.ReadAllText(AppLog.FilePath));
        Assert.Equal("later working draft", File.ReadAllText(live));
    }

    [Fact]
    public async Task CompletedCheckoutClearsItsRecoveryJournal()
    {
        var (repo, _) = PrepareBranches();

        await new GitService().CheckoutAsync(repo, new BranchInfo("topic", BranchKind.Local));

        Assert.Equal("target file", File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.Empty(Directory.GetFiles(Path.Combine(repo, ".git"), "branches-worktree-recovery-*"));
    }

    private (string Repo, string Source) PrepareBranches()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var source = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "target file");
        TestGit.Run(repo, "commit", "-am", "change file");
        TestGit.Run(repo, "switch", "main");
        return (repo, source);
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);

    private sealed class InterruptPublication(string path) : IGitRunner
    {
        private readonly NativeGitRunner _native = new();

        public bool Interrupted { get; private set; }

        public Task<GitResult> RunPreparedReferenceTransactionAsync(string directory, string updates, Func<CancellationToken, Task<bool>> canCommit,
            TimeSpan timeout, CancellationToken token, string? reflogMessage = null, bool createReflog = false)
        {
            Interrupted = true;
            File.WriteAllText(path, "later working draft");
            return Task.FromException<GitResult>(new IOException("Interrupt after publishing working files."));
        }

        public Task<GitResult> RunWithInputAsync(string directory, IReadOnlyList<string> args, string input, TimeSpan timeout,
            CancellationToken token, int? outputLimit = null, string? indexFile = null) =>
            _native.RunWithInputAsync(directory, args, input, timeout, token, outputLimit, indexFile);

        public Task<BinaryGitResult> RunBinaryAsync(string? directory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken token, int outputLimit, string? indexFile = null) =>
            _native.RunBinaryAsync(directory, args, timeout, token, outputLimit, indexFile);

        public Task<GitResult> RunAsync(string? directory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken token, int? outputLimit = null, string? indexFile = null, IReadOnlySet<int>? outputLines = null) =>
            _native.RunAsync(directory, args, timeout, token, outputLimit, indexFile, outputLines);
    }
}
