using Branches.App.Services;

namespace Branches.Tests;

public sealed class GitOperationQueueTests
{
    [Fact]
    public async Task CancellingTheActiveOperationKeepsLaterOperationsInOrder()
    {
        var queue = new GitOperationQueue();
        var calls = new CallLog();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = queue.EnqueueAsync(async token =>
        {
            calls.Add("first");
            entered.SetResult();
            await Task.Delay(Timeout.Infinite, token);
        }, cancellable: true);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = queue.EnqueueAsync(token =>
        {
            token.ThrowIfCancellationRequested();
            calls.Add("second");
            return Task.CompletedTask;
        }, cancellable: true);
        var third = queue.EnqueueAsync(_ =>
        {
            calls.Add("third");
            return Task.CompletedTask;
        }, cancellable: false);

        try
        {
            Assert.True(queue.IsBusy);
            Assert.True(queue.CanCancel);
            Assert.Equal(["first"], calls);
        }
        finally { queue.CancelCurrent(); }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await Task.WhenAll(second, third).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["first", "second", "third"], calls);
        Assert.False(queue.IsBusy);
        Assert.False(queue.CanCancel);
    }
}
