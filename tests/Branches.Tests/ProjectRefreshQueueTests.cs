using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.Tests;

public sealed class ProjectRefreshQueueTests
{
    [Fact]
    public async Task WaitingManualRefreshUpgradesSilentRequestAndRunningRefreshAllowsAnotherRequest()
    {
        var operations = new GitOperationQueue();
        var unlockQueue = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enteredRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocker = operations.EnqueueAsync(_ => unlockQueue.Task, cancellable: false);
        var calls = new List<(long Generation, bool Silent, bool Notify)>();
        var refreshes = new ProjectRefreshQueue(
            action => operations.EnqueueAsync(_ => action(), cancellable: false),
            async (_, generation, silent, notify) =>
            {
                calls.Add((generation, silent, notify));
                if (calls.Count == 1)
                {
                    enteredRefresh.SetResult();
                    await finishRefresh.Task;
                }
            });
        var repo = new RepositoryItemViewModel("repo");

        try
        {
            var first = refreshes.EnqueueAsync(repo, 1, silent: true);
            Assert.Same(first, refreshes.EnqueueAsync(repo, 1, silent: false, notify: true));
            var changedSelection = refreshes.EnqueueAsync(repo, 2, silent: true);
            Assert.NotSame(first, changedSelection);

            unlockQueue.SetResult();
            await enteredRefresh.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var followUp = refreshes.EnqueueAsync(repo, 1, silent: true);
            Assert.NotSame(first, followUp);

            finishRefresh.SetResult();
            await Task.WhenAll(blocker, first, changedSelection, followUp).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal([(1L, false, true), (2L, true, false), (1L, true, false)], calls);
        }
        finally
        {
            unlockQueue.TrySetResult();
            finishRefresh.TrySetResult();
        }
    }
}
