using System.Text;

namespace Branches.App.Git;

public interface IRepositoryWatcher : IDisposable
{
    /// <summary>Raised on a background thread when branches, HEAD, or operation state change.</summary>
    event Action? Changed;

    /// <summary>Ignores changes while true (the window is inactive and will refresh when reactivated).</summary>
    bool Paused { get; set; }
}

public interface IRepositoryWatcherFactory
{
    IRepositoryWatcher Create(string gitDir);
}

public sealed class RepositoryWatcherFactory : IRepositoryWatcherFactory
{
    public IRepositoryWatcher Create(string gitDir) => new RepositoryWatcher(gitDir);
}

/// <summary>
/// Watches the files in .git that affect branches and operation state.
/// Uses FileSystemWatcher for Windows directories and modification-time polling for WSL, where inotify does not work over network paths.
/// </summary>
public sealed class RepositoryWatcher : IRepositoryWatcher
{
    private static readonly string[] WatchedFiles = ["HEAD", "packed-refs", "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD"];
    private static readonly string[] WatchedDirectories = ["refs", "rebase-merge", "rebase-apply"];

    private readonly string _gitDir;
    private readonly TimeSpan _debounce;
    private readonly FileSystemWatcher? _watcher;
    private readonly Timer? _pollTimer;
    private readonly Timer _debounceTimer;
    private readonly RepositoryWatcher? _commonWatcher;
    private bool _paused;
    private volatile string _signature = "";
    private int _polling;
    private volatile bool _disposed;

    public RepositoryWatcher(string gitDir, bool? poll = null, TimeSpan? debounce = null, TimeSpan? pollInterval = null)
        : this(gitDir, poll, debounce, pollInterval, watchCommon: true) { }

    private RepositoryWatcher(string gitDir, bool? poll, TimeSpan? debounce, TimeSpan? pollInterval, bool watchCommon)
    {
        _gitDir = gitDir;
        _debounce = debounce ?? TimeSpan.FromMilliseconds(300);
        _debounceTimer = new Timer(_ => Fire());

        // Poll instead of relying on notifications: WSL sends none over network paths, while recursive watching on Linux
        // creates an inotify watch for each .git/objects directory and quickly exhausts the system limit.
        var linux = Platform.OsPlatform.IsLinux;
        if (poll ?? (RepositoryLocation.Parse(gitDir).IsWsl || linux))
        {
            _signature = ComputeSignature();
            var interval = pollInterval ?? TimeSpan.FromSeconds(linux ? 1 : 2);
            _pollTimer = new Timer(_ => Poll(), null, interval, interval);
        }
        else
        {
            _watcher = new FileSystemWatcher(gitDir)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            _watcher.Created += (_, e) => OnFileSystemEvent(e.FullPath);
            _watcher.Changed += (_, e) => OnFileSystemEvent(e.FullPath);
            _watcher.Deleted += (_, e) => OnFileSystemEvent(e.FullPath);
            _watcher.Renamed += (_, e) => OnFileSystemEvent(e.FullPath);
            // Large operations overflow the buffer (fetch and merge write hundreds of objects), losing events
            // and otherwise leaving the log stale. An overflow means anything may have changed.
            _watcher.Error += (_, _) => Invalidate();
            _watcher.EnableRaisingEvents = true;
        }

        if (!watchCommon) return;
        try
        {
            var commonFile = Path.Combine(gitDir, "commondir");
            if (!File.Exists(commonFile)) return;
            var common = File.ReadAllText(commonFile).TrimEnd('\r', '\n');
            if (common.Length == 0) return;
            var location = RepositoryLocation.Parse(gitDir);
            var commonDir = location.IsWsl && common.StartsWith('/')
                ? location.FromLinuxPath(common) : Path.GetFullPath(Path.Combine(gitDir, common));
            if (Services.PathUtil.Same(gitDir, commonDir)) return;
            _commonWatcher = new RepositoryWatcher(commonDir, poll, debounce, pollInterval, watchCommon: false);
            _commonWatcher.Changed += Invalidate;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // An inaccessible shared directory does not prevent watching the worktree's own HEAD.
        }
    }

    public event Action? Changed;

    public bool Paused
    {
        get => _paused;
        set { _paused = value; if (_commonWatcher is not null) _commonWatcher.Paused = value; }
    }

    private void OnFileSystemEvent(string fullPath)
    {
        if (_disposed || Paused || fullPath.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) return;
        var relative = Path.GetRelativePath(_gitDir, fullPath);
        var first = relative.Split(Path.DirectorySeparatorChar, 2)[0];
        // objects, logs, index, and FETCH_HEAD change on every operation without affecting the branch list.
        if (WatchedFiles.Contains(first, StringComparer.Ordinal) || WatchedDirectories.Contains(first, StringComparer.Ordinal))
            Invalidate();
    }

    /// <summary>Assumes everything changed after lost watcher events; refreshes after the normal debounce delay.</summary>
    public void Invalidate()
    {
        if (_disposed || Paused) return;
        try { _debounceTimer.Change(_debounce, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
    }

    private void Poll()
    {
        if (_disposed || Paused) return;
        // Traversing a network directory may take longer than the polling interval; do not start another poll while one is running.
        if (Interlocked.Exchange(ref _polling, 1) == 1) return;
        try
        {
            var signature = ComputeSignature();
            if (signature == _signature || _disposed) return;
            _signature = signature;
            _debounceTimer.Change(_debounce, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            Volatile.Write(ref _polling, 0);
        }
    }

    private string ComputeSignature()
    {
        var builder = new StringBuilder();
        try
        {
            foreach (var name in WatchedFiles) Append(builder, Path.Combine(_gitDir, name));
            foreach (var name in WatchedDirectories)
            {
                var directory = Path.Combine(_gitDir, name);
                if (!Directory.Exists(directory)) continue;
                builder.Append(name).Append(';');
                foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                    Append(builder, file);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return builder.ToString();
    }

    private static void Append(StringBuilder builder, string file)
    {
        var info = new FileInfo(file);
        if (info.Exists) builder.Append(file).Append(':').Append(info.LastWriteTimeUtc.Ticks).Append(':').Append(info.Length).Append(';');
    }

    private void Fire()
    {
        if (_disposed || Paused) return;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _disposed = true;
        _commonWatcher?.Dispose();
        _watcher?.Dispose();
        _pollTimer?.Dispose();
        _debounceTimer.Dispose();
    }
}
