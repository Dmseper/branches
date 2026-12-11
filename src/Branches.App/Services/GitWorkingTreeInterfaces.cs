using Branches.App.Models;

namespace Branches.App.Services;

public interface IGitWorkingChangesReader
{
    /// <summary>Local changes from git status: modified, new, and conflicted files.</summary>
    Task<IReadOnlyList<WorkingChange>> GetWorkingChangesAsync(string path, CancellationToken cancellationToken = default);
}

public interface IGitCommitReader : IGitWorkingChangesReader
{
    /// <summary>The raw working-tree file diff against HEAD, used to extract hunks for partial commits.</summary>
    Task<byte[]> GetWorkingFilePatchAsync(string path, string file, CancellationToken cancellationToken = default);
    Task<DiffDocument> GetUntrackedFileDiffAsync(string path, string file, CancellationToken cancellationToken = default);
    Task<string?> GetHeadMessageAsync(string path, CancellationToken cancellationToken = default);
}

public interface IGitCommitService : IGitCommitReader
{
    Task CommitAsync(string path, CommitSelection selection, string message, bool amend, CancellationToken cancellationToken = default);
    Task RollbackAsync(string path, IReadOnlyList<WorkingChange> changes, CancellationToken cancellationToken = default);
    Task DeleteUntrackedFilesAsync(string path, IReadOnlyList<string> files, CancellationToken cancellationToken = default);
    Task AddToVcsAsync(string path, IReadOnlyList<string> files, CancellationToken cancellationToken = default);
    Task IgnoreAsync(string path, IReadOnlyList<string> files, CancellationToken cancellationToken = default);
}

public interface IGitStashReader : IGitCommitDetailsReader, IGitFilePreviewReader
{
    Task<IReadOnlyList<StashEntry>> GetStashesAsync(string path, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ShelfEntry>> GetShelvesAsync(string path, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<(ChangedFile File, DiffDocument Diff)>> GetShelfChangesAsync(string path, string id, CancellationToken cancellationToken = default);
}

public interface IGitStashService : IGitStashReader
{
    Task<bool> StashAsync(string path, StashRequest request, CancellationToken cancellationToken = default);
    Task<OperationOutcome> ApplyStashAsync(string path, string hash, bool pop, bool restoreIndex, CancellationToken cancellationToken = default);
    Task DropStashAsync(string path, string hash, CancellationToken cancellationToken = default);
    Task ClearStashesAsync(string path, CancellationToken cancellationToken = default);
    Task StashToBranchAsync(string path, string hash, string branch, CancellationToken cancellationToken = default);
    Task<ShelfEntry> ShelveAsync(string path, string name, IReadOnlyList<WorkingChange> changes, CancellationToken cancellationToken = default);
    Task<OperationOutcome> UnshelveAsync(string path, string id, bool remove, CancellationToken cancellationToken = default);
    Task DeleteShelfAsync(string path, string id, CancellationToken cancellationToken = default);
}

public interface IGitMergeService
{
    /// <summary>Conflicted file versions and git merge-file --diff3 output for three-way merging.</summary>
    Task<MergeConflictData> GetMergeConflictAsync(string path, string file, CancellationToken cancellationToken = default);
    Task SaveMergeResultAsync(string path, string file, string text, bool withBom, CancellationToken cancellationToken = default,
        MergeConflictData? expected = null);
    Task ResolveWithSideAsync(string path, string file, bool ours, CancellationToken cancellationToken = default,
        MergeConflictData? expected = null);
}
