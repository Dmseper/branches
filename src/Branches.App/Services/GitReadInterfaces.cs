using Branches.App.Models;

namespace Branches.App.Services;

public interface IRepositoryStateReader
{
    /// <summary>The working-tree root for any nested directory, or null if it is not a repository.</summary>
    Task<string?> GetRepositoryRootAsync(string path, CancellationToken cancellationToken = default);
    Task<RepositoryState> GetStateAsync(string path, CancellationToken cancellationToken = default);
}

public interface IGitCommitDetailsReader
{
    /// <summary>Commit metadata and changed files relative to parent <paramref name="parentIndex"/>, or the empty tree for a root commit.</summary>
    Task<CommitDetails> GetCommitDetailsAsync(string path, string hash, int parentIndex = 0, CancellationToken cancellationToken = default);
}

public interface IGitHistoryReader : IGitCommitDetailsReader
{
    /// <summary>A log page of <paramref name="take"/> commits after skipping <paramref name="skip"/>, in <c>--date-order</c> order.</summary>
    Task<LogPage> GetLogAsync(string path, LogQuery query, int skip, int take, CancellationToken cancellationToken = default);
    /// <summary>Branches, remote branches, and tags containing a commit, using short names and excluding internal origin/HEAD references.</summary>
    Task<IReadOnlyList<string>> GetContainingRefsAsync(string path, string hash, CancellationToken cancellationToken = default);
    /// <summary>
    /// Combined changes from the oldest selected commit's parent to the newest commit (<c>git diff-tree base newest</c>).
    /// If the oldest commit is a root commit, compare against the empty tree. Returns files and the diff's base revision.
    /// </summary>
    Task<(IReadOnlyList<ChangedFile> Files, string BaseRevision)> GetRangeChangesAsync(string path, string oldestHash, bool oldestIsRoot, string newestHash, CancellationToken cancellationToken = default);
}

public interface IGitFilePreviewReader
{
    /// <summary>A single commit file's unified diff, parsed into hunks.</summary>
    Task<DiffDocument> GetDiffAsync(string path, DiffRequest request, CancellationToken cancellationToken = default);
    /// <summary>A context-free diff of a working file against HEAD, including staged changes.</summary>
    Task<DiffDocument> GetWorkingFilePreviewDiffAsync(string path, string filePath, CancellationToken cancellationToken = default);
    /// <summary>Attribution of each line in a working text file. Null means the file has no committed version.</summary>
    Task<IReadOnlyList<FileBlameLine>?> GetWorkingFileBlameAsync(string path, string filePath, CancellationToken cancellationToken = default);
    /// <summary>A file at a commit revision (<c>git show hash:path</c>); <paramref name="fromParent"/> selects its pre-commit version, for example for a deleted file.</summary>
    Task<FileContent> GetFileContentAsync(string path, string hash, string filePath, bool fromParent = false, int parentIndex = 0, CancellationToken cancellationToken = default);
    Task<ImageDiffContent> GetImageDiffContentAsync(string path, DiffRequest request, CancellationToken cancellationToken = default);
    Task<ImageFileContent> GetImageFileContentAsync(string path, string hash, string filePath, bool fromParent = false,
        int parentIndex = 0, CancellationToken cancellationToken = default);
}
