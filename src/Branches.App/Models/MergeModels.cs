namespace Branches.App.Models;

/// <summary>
/// A conflicted file for a three-way merge: base (common ancestor), ours (current branch), and theirs (incoming branch),
/// the <c>git merge-file --diff3</c> result with conflict markers, and the working file's line endings and BOM.
/// A missing version is null (the file was added on both sides or deleted on one side).
/// An oversized file (<see cref="IsTooLarge"/>) has no versions; only taking an entire side is supported.
/// </summary>
public sealed record MergeConflictData(
    string File,
    string? Base,
    string? Ours,
    string? Theirs,
    string Merged,
    bool IsBinary,
    string LineEnding,
    bool HasBom,
    bool IsTooLarge = false,
    bool IsSpecialFile = false)
{
    internal MergeConflictSnapshot? Snapshot { get; init; }

    /// <summary>A text merge is possible only when both sides exist and the file is neither binary nor too large.</summary>
    public bool CanMergeText => !IsBinary && !IsTooLarge && !IsSpecialFile && Ours is not null && Theirs is not null;
}

internal sealed record MergeConflictSnapshot(string Repository, string IndexVersion, MergeWorkingVersion WorkingVersion);

internal readonly record struct MergeWorkingVersion(string? ContentHash, string? SpecialPath = null,
    FileAttributes SpecialAttributes = default, string? LinkTarget = null, DateTime LastWriteTimeUtc = default,
    string? NativeIdentity = null);

/// <summary>How a conflict block was resolved.</summary>
public enum MergeResolution
{
    Unresolved,
    Ours,
    Theirs,
    OursThenTheirs,
    TheirsThenOurs,
    Custom
}

/// <summary>
/// A section of the merge result: either merged lines (<see cref="Lines"/>) or a conflict with versions from both sides.
/// </summary>
public sealed class MergeChunk
{
    public MergeChunk(IReadOnlyList<string> lines)
    {
        Lines = lines;
    }

    public MergeChunk(IReadOnlyList<string> ours, IReadOnlyList<string> baseLines, IReadOnlyList<string> theirs)
    {
        IsConflict = true;
        Ours = ours;
        Base = baseLines;
        Theirs = theirs;
    }

    public bool IsConflict { get; }
    public IReadOnlyList<string> Lines { get; } = [];
    public IReadOnlyList<string> Ours { get; } = [];
    public IReadOnlyList<string> Base { get; } = [];
    public IReadOnlyList<string> Theirs { get; } = [];

    public MergeResolution Resolution { get; set; }

    /// <summary>Manually entered text (for <see cref="MergeResolution.Custom"/>), with lines separated by "\n".</summary>
    public string? CustomText { get; set; }

    /// <summary>Result lines for this section; null for an unresolved conflict.</summary>
    public IReadOnlyList<string>? ResultLines => !IsConflict ? Lines : Resolution switch
    {
        MergeResolution.Ours => Ours,
        MergeResolution.Theirs => Theirs,
        MergeResolution.OursThenTheirs => [.. Ours, .. Theirs],
        MergeResolution.TheirsThenOurs => [.. Theirs, .. Ours],
        MergeResolution.Custom => (CustomText ?? "").Replace("\r\n", "\n").Split('\n'),
        _ => null
    };
}
