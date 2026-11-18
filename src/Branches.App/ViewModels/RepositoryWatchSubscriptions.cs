using Branches.App.Git;
using Branches.App.Services;

namespace Branches.App.ViewModels;

internal sealed class RepositoryWatchSubscriptions(
    IRepositoryWatcherFactory? factory, SynchronizationContext? context, Action refresh, Action<Exception>? logger)
    : IDisposable
{
    private sealed class Subscription(IRepositoryWatcher watcher, string gitDir)
    {
        public IRepositoryWatcher Watcher { get; } = watcher;
        public string GitDir { get; } = gitDir;
        public Action Changed { get; set; } = null!;
        public volatile bool Attached = true;
    }

    private readonly object _gate = new();
    private readonly Dictionary<ProjectMember, Subscription> _subscriptions = new();
    private volatile bool _active = true;
    private bool _disposed;

    public void SetActive(bool active)
    {
        lock (_gate)
        {
            _active = active;
            foreach (var subscription in _subscriptions.Values) subscription.Watcher.Paused = !active;
        }
    }

    public void Ensure(ProjectMember member)
    {
        lock (_gate)
        {
            if (_disposed || factory is null || member.State?.GitDir is not { } gitDir) return;
            if (_subscriptions.TryGetValue(member, out var existing) &&
                string.Equals(existing.GitDir, gitDir, PathUtil.Comparison)) return;
            if (_subscriptions.Remove(member, out var replaced)) Detach(replaced);

            try
            {
                var watcher = factory.Create(gitDir);
                var subscription = new Subscription(watcher, gitDir);
                subscription.Changed = () =>
                {
                    if (context is not null) context.Post(_ => RefreshIfAttached(subscription), null);
                    else RefreshIfAttached(subscription);
                };
                try
                {
                    watcher.Paused = !_active;
                    watcher.Changed += subscription.Changed;
                    _subscriptions.Add(member, subscription);
                }
                catch
                {
                    Detach(subscription);
                    throw;
                }
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                logger?.Invoke(ex);
            }
        }
    }

    private void RefreshIfAttached(Subscription subscription)
    {
        if (_active && subscription.Attached) refresh();
    }

    private static void Detach(Subscription subscription)
    {
        subscription.Attached = false;
        subscription.Watcher.Changed -= subscription.Changed;
        subscription.Watcher.Dispose();
    }

    public void Clear()
    {
        lock (_gate)
        {
            foreach (var subscription in _subscriptions.Values) Detach(subscription);
            _subscriptions.Clear();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            Clear();
        }
    }
}
