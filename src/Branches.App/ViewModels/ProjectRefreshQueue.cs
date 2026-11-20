namespace Branches.App.ViewModels;

/// <summary>Combines requests for the same project selection until their queued refresh starts.</summary>
internal sealed class ProjectRefreshQueue(
    Func<Func<Task>, Task> enqueueOperation,
    Func<RepositoryItemViewModel, long, bool, Task> refresh)
{
    private sealed class PendingRefresh(bool silent)
    {
        internal bool Silent { get; set; } = silent;
        internal TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly Dictionary<(RepositoryItemViewModel Repository, long Selection), PendingRefresh> _pending = new();

    internal Task EnqueueAsync(RepositoryItemViewModel repository, long selection, bool silent)
    {
        var key = (repository, selection);
        PendingRefresh pending;
        lock (_pending)
        {
            if (_pending.TryGetValue(key, out var waiting))
            {
                waiting.Silent &= silent;
                return waiting.Completion.Task;
            }
            pending = new PendingRefresh(silent);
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
                bool silent;
                lock (_pending)
                {
                    // A request received during I/O can schedule the next refresh.
                    _pending.Remove(key);
                    silent = pending.Silent;
                }
                await refresh(key.Repository, key.Selection, silent);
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
