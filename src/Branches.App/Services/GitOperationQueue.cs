namespace Branches.App.Services;

internal sealed class GitOperationQueue
{
    private readonly object _gate = new();
    private Task _tail = Task.CompletedTask;
    private int _pending;
    private CancellationTokenSource? _current;

    public event Action? StateChanged;

    public bool IsBusy { get { lock (_gate) return _pending > 0; } }
    public bool CanCancel { get { lock (_gate) return _current is not null; } }

    public void CancelCurrent()
    {
        lock (_gate) _current?.Cancel();
    }

    public async Task EnqueueAsync(Func<CancellationToken, Task> operation, bool cancellable)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous;
        lock (_gate)
        {
            previous = _tail;
            _tail = completed.Task;
            _pending++;
        }

        try
        {
            StateChanged?.Invoke();
            await previous;
            using var cancellation = cancellable ? new CancellationTokenSource() : null;
            if (cancellation is not null)
            {
                lock (_gate) _current = cancellation;
            }
            try
            {
                if (cancellation is not null) StateChanged?.Invoke();
                await operation(cancellation?.Token ?? CancellationToken.None);
            }
            finally
            {
                if (cancellation is not null)
                {
                    lock (_gate) _current = null;
                }
            }
        }
        finally
        {
            lock (_gate) _pending--;
            try { StateChanged?.Invoke(); }
            finally { completed.SetResult(); }
        }
    }
}
