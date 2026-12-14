using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Localization;

namespace Branches.App.Services;

/// <summary>Real directories, with Git providing ignore semantics rather than a second ignore parser.</summary>
public sealed class ProjectFilesService : IProjectFilesService
{
    private readonly Func<string, IGitRunner> _runnerFor;
    private readonly ConcurrentDictionary<string, Lazy<Task<HashSet<string>>>> _tracked = new(StringComparer.Ordinal);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private const int MaxGitCharacters = 32 * 1024 * 1024;
    public const int MaxTextCharacters = 3_000_000;

    public ProjectFilesService(Func<string, IGitRunner>? runnerFor = null)
    {
        var native = new NativeGitRunner();
        var wsl = new WslGitRunner();
        _runnerFor = runnerFor ?? (path => RepositoryLocation.Parse(path).IsWsl ? wsl : native);
    }

    public void Invalidate() => _tracked.Clear();

    internal static string FullPath(string root, string relative)
    {
        var normalized = PathUtil.Normalize(root);
        var full = Path.GetFullPath(Path.Combine(normalized, relative));
        if (PathUtil.RelativeWithin(normalized, full) is null) throw new ArgumentException(nameof(relative));
        return full;
    }

    private static string Relative(string root, string full) =>
        PathUtil.RelativeWithin(PathUtil.Normalize(root), full) ?? throw new ArgumentException(nameof(full));

    private static string? FindRepository(string directory, string root)
    {
        for (var current = new DirectoryInfo(directory); current is not null; current = current.Parent)
        {
            var gitPath = Path.Combine(current.FullName, ".git");
            // A Git directory has a HEAD file. Worktrees and submodules can use a .git file instead.
            if (File.Exists(Path.Combine(gitPath, "HEAD")) || File.Exists(gitPath)) return current.FullName;
            if (PathUtil.Same(current.FullName, root)) break;
        }
        return null;
    }

    public async Task<IReadOnlyList<ProjectFileEntry>> GetChildrenAsync(string root, string relativeDirectory, bool showIgnored,
        CancellationToken cancellationToken = default)
    {
        var directory = FullPath(root, relativeDirectory);
        var fileNames = PathUtil.FileNameComparer(root);
        var entries = await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = new List<ProjectFileEntry>();
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (fileNames.Equals(Path.GetFileName(path), ".git")) continue;
                try
                {
                    var attributes = File.GetAttributes(path);
                    result.Add(new(Relative(root, path), attributes.HasFlag(FileAttributes.Directory), attributes.HasFlag(FileAttributes.ReparsePoint)));
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
            return result;
        }, cancellationToken).ConfigureAwait(false);

        if (!showIgnored && entries.Count > 0 && FindRepository(directory, root) is { } repository)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var runner = _runnerFor(repository);
            var lookup = _tracked.GetOrAdd(repository, key => new Lazy<Task<HashSet<string>>>(() => ReadTrackedAsync(key, runner)));
            var trackedTask = lookup.Value;
            HashSet<string> tracked;
            try { tracked = await trackedTask.WaitAsync(cancellationToken).ConfigureAwait(false); }
            catch when (trackedTask.IsFaulted || trackedTask.IsCanceled)
            {
                _tracked.TryRemove(new KeyValuePair<string, Lazy<Task<HashSet<string>>>>(repository, lookup));
                throw;
            }
            var candidates = entries.Select(e => Relative(repository, FullPath(root, e.RelativePath)))
                .Where(p => !tracked.Contains(p)).ToList();
            var ignored = new HashSet<string>(StringComparer.Ordinal);
            // Bound stdin/output per process even for exceptionally wide directories.
            foreach (var batch in candidates.Chunk(256))
            {
                var result = await runner.RunWithInputAsync(repository, ["check-ignore", "--stdin", "-z"],
                    string.Join('\0', batch) + '\0', Timeout, cancellationToken, MaxGitCharacters).ConfigureAwait(false);
                if (result.TimedOut || result.OutputTruncated || result.ExitCode is not (0 or 1))
                    throw new GitOperationException(L.T("projectFiles.readFailed"), result);
                ignored.UnionWith(result.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries));
            }
            entries.RemoveAll(e => ignored.Contains(Relative(repository, FullPath(root, e.RelativePath))) && !IsDotEnvFile(e));
        }
        return entries.OrderByDescending(e => e.IsDirectory).ThenBy(e => e.Name, PathUtil.SortComparer).ToList();
    }

    private static bool IsDotEnvFile(ProjectFileEntry entry)
    {
        if (entry.IsDirectory) return false;
        var name = entry.Name;
        return name == ".env" || name.StartsWith(".env.", StringComparison.Ordinal);
    }

    private static async Task<HashSet<string>> ReadTrackedAsync(string repository, IGitRunner runner)
    {
        var result = await runner.RunAsync(repository, ["ls-files", "--cached", "-z"], Timeout, CancellationToken.None, MaxGitCharacters).ConfigureAwait(false);
        if (!result.Success) throw new GitOperationException(L.T("projectFiles.readFailed"), result);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in result.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            paths.Add(path);
            for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1)) paths.Add(path[..slash]);
        }
        return paths;
    }

    public IAsyncEnumerable<ProjectFileSearchResult> SearchAsync(string root, string query, bool showIgnored,
        CancellationToken cancellationToken = default) =>
        SearchEntriesAsync(root, query, showIgnored, false, cancellationToken);

    internal async IAsyncEnumerable<ProjectFileSearchResult> SearchEntriesAsync(string root, string query, bool showIgnored, bool includeDirectories,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var pending = new Stack<string>();
        pending.Push("");
        while (pending.TryPop(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<ProjectFileEntry>? entries = null;
            string? error = null;
            try { entries = await GetChildrenAsync(root, directory, showIgnored, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or GitOperationException or InvalidOperationException)
            { error = $"{(directory.Length == 0 ? root : directory)}: {ex.Message}"; }
            if (error is not null) { yield return new(Error: error); continue; }
            foreach (var entry in entries!)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.IsDirectory && !entry.IsLink) pending.Push(entry.RelativePath);
                if ((!entry.IsDirectory || includeDirectories) && entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                    yield return new(entry);
            }
        }
    }

    public async Task<FileContent> ReadTextAsync(string root, string relativePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var stream = WorkingTreeFile.OpenRead(FullPath(root, relativePath));
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = new StringBuilder();
        var buffer = new char[8192];
        while (true)
        {
            var count = await reader.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, MaxTextCharacters + 1 - text.Length)), cancellationToken).ConfigureAwait(false);
            if (count == 0) break;
            if (buffer.AsSpan(0, count).Contains('\0')) return new(true, false, []);
            text.Append(buffer, 0, count);
            if (text.Length > MaxTextCharacters) return new(false, true, []);
        }
        return FileContent.FromText(text.ToString());
    }

    public async Task<ImageFileContent> ReadImageAsync(string root, string relativePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var stream = WorkingTreeFile.OpenRead(FullPath(root, relativePath));
        var revision = L.T("image.workingCopy");
        if (stream.Length > GitService.MaxImageBytes) return new(relativePath, revision, ImageContentState.TooLarge, SizeBytes: stream.Length);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (output.Length + count > GitService.MaxImageBytes) return new(relativePath, revision, ImageContentState.TooLarge);
            output.Write(buffer, 0, count);
        }
        return new(relativePath, revision, ImageContentState.Ready, output.ToArray(), output.Length);
    }
}
