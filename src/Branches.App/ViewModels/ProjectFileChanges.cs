using Branches.App.Models;
using Branches.App.Services;

namespace Branches.App.ViewModels;

internal enum ProjectFileStatus
{
    None,
    Modified,
    Added,
    Renamed,
    Deleted,
    Untracked,
    Conflicted
}

/// <summary>Git status indexed in project-relative paths, including ancestors of entries absent from disk.</summary>
internal sealed class ProjectFileChanges(string root)
{
    private readonly Dictionary<string, ProjectFileStatus> _files = new(StringComparer.Ordinal);
    private readonly HashSet<string> _folders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _paths = new(StringComparer.Ordinal);

    internal void AddRepository(string repository, IReadOnlyList<WorkingChange> changes)
    {
        foreach (var change in changes)
        {
            if (ProjectPath(repository, change.Path) is { } path)
            {
                var status = change switch
                {
                    { IsConflicted: true } => ProjectFileStatus.Conflicted,
                    { IsUntracked: true } => ProjectFileStatus.Untracked,
                    { Kind: ChangeKind.Added } => ProjectFileStatus.Added,
                    { Kind: ChangeKind.Renamed } => ProjectFileStatus.Renamed,
                    { Kind: ChangeKind.Deleted } => ProjectFileStatus.Deleted,
                    _ => ProjectFileStatus.Modified
                };
                // Later enum values win. A recreated, untracked file can share its path with a staged deletion.
                if (status > _files.GetValueOrDefault(path)) _files[path] = status;
                MarkPath(path, change is not { Index: 'D' } and not { WorkTree: 'D' });
            }
            if (change.OldPath is { } old && (change.Index == 'R' || change.WorkTree == 'R')
                && ProjectPath(repository, old) is { } oldPath)
                MarkPath(oldPath, present: false);
        }
    }

    private string? ProjectPath(string repository, string path)
    {
        var relative = Path.GetRelativePath(root, Path.Combine(repository, path.TrimEnd('/')))
            .Replace(Path.DirectorySeparatorChar, '/');
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith("../", StringComparison.Ordinal))
            return null;
        return relative == "." ? "" : relative;
    }

    private void MarkPath(string path, bool present)
    {
        _paths[path] = present || _paths.GetValueOrDefault(path);
        for (var slash = path.LastIndexOf('/'); slash >= 0; slash = path.LastIndexOf('/', slash - 1))
            _folders.Add(path[..slash]);
        _folders.Add("");
    }

    internal ProjectFileStatus StatusOf(ProjectFileEntry entry)
    {
        if (!entry.IsDirectory) return _files.GetValueOrDefault(entry.RelativePath);
        return _folders.Contains(entry.RelativePath) || _paths.ContainsKey(entry.RelativePath)
            ? ProjectFileStatus.Modified : ProjectFileStatus.None;
    }

    internal bool PathsDifferFrom(ProjectFileChanges? previous) =>
        previous is null ? _paths.Count > 0 : !SameEntries(_paths, previous._paths);

    internal bool SameColorsAs(ProjectFileChanges previous) =>
        _folders.SetEquals(previous._folders) && SameEntries(_files, previous._files)
        && _paths.Keys.All(previous._paths.ContainsKey) && _paths.Count == previous._paths.Count;

    private static bool SameEntries<T>(Dictionary<string, T> left, Dictionary<string, T> right) =>
        left.Count == right.Count && left.All(item => right.TryGetValue(item.Key, out var value)
            && EqualityComparer<T>.Default.Equals(item.Value, value));
}
