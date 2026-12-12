namespace Branches.App.Models;

public enum ChangeKind { Added, Modified, Deleted, Renamed, Copied, TypeChanged, Unmerged, Other }

/// <param name="Path">Path with forward slashes as returned by git (in the new state).</param>
/// <param name="OldPath">Previous path for a rename or copy.</param>
public sealed record ChangedFile(ChangeKind Kind, string Path, string? OldPath = null, int Similarity = 0)
{
    public string FileName => Path[(Path.LastIndexOf('/') + 1)..];
    public string Directory => Path.Contains('/') ? Path[..Path.LastIndexOf('/')] : "";
}

public sealed record CommitDetails(
    string Hash,
    IReadOnlyList<string> Parents,
    string Subject,
    string Body,
    string Author,
    string Email,
    DateTimeOffset AuthorDate,
    string Committer,
    string CommitterEmail,
    DateTimeOffset CommitDate,
    IReadOnlyList<ChangedFile> Files,
    int ParentIndex)
{
    public string ShortHash => Hash.Length > 8 ? Hash[..8] : Hash;
    public bool IsMerge => Parents.Count > 1;
}

public enum DiffLineKind { Context, Added, Removed }

/// <param name="OldNumber">Line number in the old version; null for added lines.</param>
/// <param name="NewNumber">Line number in the new version; null for deleted lines.</param>
/// <param name="NoNewlineAtEnd">The file has no final newline (the "\ No newline at end of file" marker).</param>
public sealed record DiffLine(DiffLineKind Kind, int? OldNumber, int? NewNumber, string Text, bool NoNewlineAtEnd = false)
{
    /// <summary>The original left side of a context line when it differs from the text shown on the right.</summary>
    public string? OldContextText { get; init; }
    /// <summary>The old file's line ending when it differs from the one described by the unified patch.</summary>
    public bool? OldContextNoNewlineAtEnd { get; init; }
}

public sealed record DiffHunk(string Header, int OldStart, int NewStart, IReadOnlyList<DiffLine> Lines);

/// <param name="IsTooLarge">Git output was too large to display; a placeholder replaces the diff.</param>
public sealed record DiffDocument(bool IsBinary, IReadOnlyList<DiffHunk> Hunks, bool IsTooLarge = false)
{
    /// <summary>Source patch version: a partial selection is valid only for this version.</summary>
    public string? PatchFingerprint { get; init; }
    public static DiffDocument Empty { get; } = new(false, []);
    public int Added => Hunks.Sum(h => h.Lines.Count(l => l.Kind == DiffLineKind.Added));
    public int Removed => Hunks.Sum(h => h.Lines.Count(l => l.Kind == DiffLineKind.Removed));
    public bool IsEmpty => !IsBinary && !IsTooLarge && Hunks.Count == 0;
}

/// <summary>Which diff to show: a commit's file relative to the selected parent (a root commit has no parent).</summary>
/// <param name="BaseRevision">
/// If set, build the diff between this revision and <see cref="CommitHash"/> (combined changes from several commits),
/// ignoring <see cref="ParentIndex"/>. A hash or a hash with the <c>^</c> suffix is accepted.
/// </param>
/// <param name="WorkingTree">Working tree compared with <paramref name="CommitHash"/>.</param>
/// <param name="Untracked">A new file unknown to git: show its entire contents as added.</param>
public sealed record DiffRequest(string CommitHash, ChangedFile File, int ParentIndex = 0, bool IgnoreWhitespace = false, bool FullFile = false,
    string? BaseRevision = null, bool WorkingTree = false, bool Untracked = false)
{
    /// <summary>Git's empty tree: used to compare the working tree of a repository with no commits yet.</summary>
    public const string EmptyTree = "4b825dc642cb6eb9a060e54bf8d69288fbee4904";
}

/// <summary>File contents at a revision: text lines or a flag indicating nothing can be displayed (binary or too large).</summary>
public sealed record FileContent(bool IsBinary, bool IsTooLarge, IReadOnlyList<string> Lines)
{
    internal static FileContent FromText(string text)
    {
        var lines = text.Split('\n').Select(line => line.EndsWith('\r') ? line[..^1] : line).ToList();
        // A final newline does not create an extra preview row.
        if (lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return new(false, false, lines);
    }
}
