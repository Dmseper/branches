namespace Branches.App.Models;

/// <summary>Local changes section, as in IDEA's Commit window.</summary>
public enum WorkingChangeGroup
{
    Changes,
    Unversioned,
    Conflicts
}

/// <summary>
/// A local file change (git status). <paramref name="Index"/> and <paramref name="WorkTree"/> are porcelain v2 status
/// letters ("." for unchanged, M, A, D, R, C, T, U); untracked files use "?".
/// </summary>
/// <param name="Path">Repository-relative path using "/".</param>
/// <param name="OldPath">Previous path for a rename.</param>
public sealed record WorkingChange(string Path, char Index, char WorkTree, string? OldPath = null)
{
    public bool IsUntracked => Index == '?';
    public bool IsConflicted => Index == 'U' || WorkTree == 'U' || (Index, WorkTree) is ('A', 'A') or ('D', 'D');
    public bool IsStaged => !IsUntracked && Index != '.';

    public WorkingChangeGroup Group => IsUntracked ? WorkingChangeGroup.Unversioned : IsConflicted ? WorkingChangeGroup.Conflicts : WorkingChangeGroup.Changes;

    /// <summary>Overall change type relative to HEAD (for the icon and color).</summary>
    public ChangeKind Kind =>
        IsUntracked ? ChangeKind.Added
        : IsConflicted ? ChangeKind.Unmerged
        : OldPath is not null ? ChangeKind.Renamed
        : Index == 'A' ? ChangeKind.Added
        : Index == 'D' || WorkTree == 'D' ? ChangeKind.Deleted
        : ChangeKind.Modified;

    public string FileName => Path[(Path.LastIndexOf('/') + 1)..];
    public string Directory => Path.Contains('/') ? Path[..Path.LastIndexOf('/')] : "";

    public ChangedFile AsChangedFile() => new(Kind, Path, OldPath);
}

/// <summary>
/// What to commit in one repository: whole files and files with only selected change blocks
/// (a patch relative to HEAD).
/// </summary>
public sealed record CommitSelection(IReadOnlyList<WorkingChange> WholeFiles, IReadOnlyList<(WorkingChange File, string Patch)> PartialFiles)
{
    public bool IsEmpty => WholeFiles.Count == 0 && PartialFiles.Count == 0;
}
