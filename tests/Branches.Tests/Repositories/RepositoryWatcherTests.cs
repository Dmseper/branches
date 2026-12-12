using Branches.App.Git;

namespace Branches.Tests;

public sealed class RepositoryWatcherTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("Branches.Watcher.Tests");

    [Theory]
    [InlineData(false)] // FileSystemWatcher
    [InlineData(true)]  // Polling, as for WSL.
    public async Task BranchCreation_RaisesChanged(bool poll)
    {
        var repo = TestGit.CreateRepository(_root, "watched");
        using var watcher = CreateWatcher(repo, poll);
        var raised = Listen(watcher);

        TestGit.Run(repo, "branch", "topic");

        Assert.True(await raised.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Checkout_RaisesChanged(bool poll)
    {
        var repo = TestGit.CreateRepository(_root, "checkout");
        TestGit.Run(repo, "branch", "topic");
        using var watcher = CreateWatcher(repo, poll);
        var raised = Listen(watcher);

        TestGit.Run(repo, "switch", "topic");

        Assert.True(await raised.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MergeConflict_RaisesChanged(bool poll)
    {
        var repo = TestGit.CreateRepository(_root, "merge");
        TestGit.PrepareConflict(repo);
        using var watcher = CreateWatcher(repo, poll);
        var raised = Listen(watcher);

        TestGit.TryRun(repo, "merge", "other");

        Assert.True(await raised.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkingTreeEdits_DoNotRaiseChanged(bool poll)
    {
        var repo = TestGit.CreateRepository(_root, "quiet");
        using var watcher = CreateWatcher(repo, poll);
        var raised = Listen(watcher);

        File.WriteAllText(Path.Combine(repo, "file.txt"), "edited");
        TestGit.Run(repo, "add", ".");
        TestGit.Run(repo, "status");

        await Task.Delay(1200);
        Assert.False(raised.Task.IsCompleted);
    }

    [Fact]
    public async Task PausedWatcher_StaysSilent()
    {
        var repo = TestGit.CreateRepository(_root, "paused");
        using var watcher = CreateWatcher(repo, poll: false);
        watcher.Paused = true;
        var raised = Listen(watcher);

        TestGit.Run(repo, "branch", "topic");

        await Task.Delay(1200);
        Assert.False(raised.Task.IsCompleted);
    }

    [Fact]
    public async Task BurstOfChanges_IsDebouncedIntoOneEvent()
    {
        var repo = TestGit.CreateRepository(_root, "burst");
        using var watcher = CreateWatcher(repo, poll: false);
        var count = 0;
        watcher.Changed += () => Interlocked.Increment(ref count);

        // Create the burst by writing refs directly instead of launching git five times: each process takes tens of milliseconds to start,
        // and under load the interval can easily exceed the debounce window, making the test flaky.
        var head = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        for (var i = 0; i < 5; i++) File.WriteAllText(Path.Combine(repo, ".git", "refs", "heads", $"b{i}"), head + "\n");
        for (var i = 0; i < 500 && Volatile.Read(ref count) == 0; i++) await Task.Delay(10);
        await Task.Delay(700);

        Assert.InRange(Volatile.Read(ref count), 1, 2);
    }

    /// <summary>Lost events (FileSystemWatcher buffer overflow) trigger a refresh instead of leaving a stale log.</summary>
    [Fact]
    public async Task Invalidate_RaisesChanged_EvenWithoutFileEvents()
    {
        var repo = TestGit.CreateRepository(_root, "overflow");
        using var watcher = CreateWatcher(repo, poll: false);
        var raised = Listen(watcher);

        watcher.Invalidate();

        Assert.True(await raised.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private static RepositoryWatcher CreateWatcher(string repo, bool poll) =>
        new(Path.Combine(repo, ".git"), poll, debounce: TimeSpan.FromMilliseconds(100), pollInterval: TimeSpan.FromMilliseconds(150));

    private static TaskCompletionSource<bool> Listen(RepositoryWatcher watcher)
    {
        var source = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.Changed += () => source.TrySetResult(true);
        return source;
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);
}
