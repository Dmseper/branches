using Branches.App.Models;

namespace Branches.App.Services;

public sealed record ProjectFileEntry(string RelativePath, bool IsDirectory, bool IsLink = false)
{
    public string Name => Path.GetFileName(RelativePath);
}

public sealed record ProjectFileSearchResult(ProjectFileEntry? Entry = null, string? Error = null);

public interface IProjectFilesService
{
    void Invalidate();
    Task<IReadOnlyList<ProjectFileEntry>> GetChildrenAsync(string root, string relativeDirectory, bool showIgnored,
        CancellationToken cancellationToken = default);
    IAsyncEnumerable<ProjectFileSearchResult> SearchAsync(string root, string query, bool showIgnored,
        CancellationToken cancellationToken = default);
    Task<FileContent> ReadTextAsync(string root, string relativePath, CancellationToken cancellationToken = default);
    Task<ImageFileContent> ReadImageAsync(string root, string relativePath, CancellationToken cancellationToken = default);
}
