using Avalonia.Media;
using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Localization;

namespace Branches.App.ViewModels;

/// <summary>A repository within a project. In normal mode, the project has one such member.</summary>
public sealed class ProjectMember(string path, string name, int colorIndex)
{
    public string Path { get; } = path;
    public string Name { get; } = name;
    public int ColorIndex { get; } = colorIndex;
    public IBrush Brush => RepositoryColors.Brush(ColorIndex);

    /// <summary>Last read state; null means not yet read or the repository is unavailable.</summary>
    public RepositoryState? State { get; set; }

    public bool IsAvailable { get; set; } = true;

    /// <summary>Why the repository is unavailable (directory removed or no longer a repository).</summary>
    public string? Error { get; set; }

    public IRepositoryWatcher? Watcher { get; set; }
    public string? WatchedGitDir { get; set; }

    public string? CurrentBranch => State?.CurrentBranch;
    public BranchInfo? CurrentBranchInfo => State?.Branches.FirstOrDefault(b => b is { Kind: BranchKind.Local, IsCurrent: true });
    public LogSource Source => new(Path, Name, ColorIndex);

    /// <summary>Label text: current branch, detached state, or empty repository.</summary>
    public string CurrentLabel => State switch
    {
        null => IsAvailable ? "…" : L.T("repository.unavailable"),
        { HasCommits: false } => L.T("repository.noCommits"),
        { IsDetached: true } => "detached",
        { CurrentBranch: { } branch } => branch,
        _ => "?"
    };
}
