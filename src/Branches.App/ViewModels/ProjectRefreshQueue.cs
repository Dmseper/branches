namespace Branches.App.ViewModels;

/// <summary>Combines requests for the same project selection until their queued refresh starts.</summary>
internal sealed class ProjectRefreshQueue(
    Func<Func<Task>, Task> enqueueOperation,
    Func<RepositoryItemViewModel, long, bool, bool, Task> refresh)
{
    private sealed class PendingRefresh(bool silent, bool notify)
    {
        internal bool Silent { get; set; } = silent;
        internal bool Notify { get; set; } = notify;
        internal TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly Dictionary<(RepositoryItemViewModel Repository, long Selection), PendingRefresh> _pending = new();

    internal Task EnqueueAsync(RepositoryItemViewModel repository, long selection, bool silent, bool notify = false)
    {
        var key = (repository, selection);
        PendingRefresh pending;
        lock (_pending)
        {
            if (_pending.TryGetValue(key, out var waiting))
            {
                waiting.Silent &= silent;
                waiting.Notify |= notify;
                return waiting.Completion.Task;
            }
            pending = new PendingRefresh(silent, notify);
            _pending.Add(key, pending);
        }

        _ = RunAsync(key, pending);
        return pending.Completion.Task;
    }

    private async Task RunAsync((RepositoryItemViewModel Repository, long Selection) key, PendingRefresh pending)
    {
        try
        {
            await enqueueOperation(async () =>
            {
                lock (_pending)
                {
                    // A request received during I/O can schedule the next refresh.
                    _pending.Remove(key);
                }
                await refresh(key.Repository, key.Selection, pending.Silent, pending.Notify);
            });
            pending.Completion.SetResult();
        }
        catch (Exception ex)
        {
            lock (_pending)
            {
                if (ReferenceEquals(_pending.GetValueOrDefault(key), pending)) _pending.Remove(key);
            }
            pending.Completion.SetException(ex);
        }
    }
}
