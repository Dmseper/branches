using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

/// <summary>Discovers a project's repositories and reads their Git state.</summary>
internal sealed class ProjectRepositoryLoader(IRepositoryStateReader git)
{
    public static Task<IReadOnlyList<string>> FindRepositoriesAsync(string path) =>
        Task.Run(() => ProjectDetector.FindRepositories(path));

    public async Task<(IReadOnlyList<string> Paths, bool IsProject)> ResolveMembersAsync(
        string path, IReadOnlyDictionary<string, HashSet<string>> projectExclusions)
    {
        var root = await git.GetRepositoryRootAsync(path);
        if (root is not null && PathUtil.SameLocation(root, path)) return ([path], false);

        var excluded = projectExclusions.GetValueOrDefault(path);
        var repositories = await FindRepositoriesAsync(path);
        var members = repositories.Where(repository => excluded?.Contains(repository) != true).ToList();
        if (members.Count > 0) return (members, true);

        // Older settings can point to a directory inside a repository.
        if (root is not null) return ([root], false);

        throw new RepositoryUnavailableException(Directory.Exists(path)
            ? L.T("project.folderContainsNoGit", path)
            : L.T("common.repositoryFolderNotAccessible", path));
    }

    // Read independently in parallel to avoid paying the Git process overhead in sequence, especially in WSL.
    public Task<(RepositoryState? State, string? Error)[]> ReadStatesAsync(IEnumerable<string> paths) =>
        Task.WhenAll(paths.Select(ReadStateAsync));

    private async Task<(RepositoryState? State, string? Error)> ReadStateAsync(string path)
    {
        try
        {
            var state = await git.GetStateAsync(path);
            var branches = state.Branches.Select(branch => branch with { Repository = path }).ToList();
            return (state with { Branches = branches }, null);
        }
        catch (RepositoryUnavailableException ex)
        {
            return (null, ex.Message);
        }
    }
}
