using Branches.App.Highlight;
using Branches.App.Models;

namespace Branches.App.ViewModels;

/// <summary>One side of a row in side-by-side mode.</summary>
public sealed record DiffCell(DiffLineKind Kind, int? Number, string Text, bool NoNewlineAtEnd)
{
    public string NumberText => Number?.ToString() ?? "";

    /// <summary>Highlighted text spans; if absent, display text in the normal color.</summary>
    public IReadOnlyList<TextRun>? Runs { get; init; }
}

/// <summary>
/// A diff list row. In unified mode, a hunk header or one file line (<see cref="Line"/>);
/// in side-by-side mode, a hunk header or a <see cref="Left"/>/<see cref="Right"/> cell pair (either may be absent).
/// </summary>
public sealed record DiffRow(string? HunkHeader, DiffLine? Line, DiffCell? Left, DiffCell? Right)
{
    public IReadOnlyList<TextRun>? Runs { get; init; }

    /// <summary>Block checkbox for a partial commit (on the block header row when the diff is opened from the Commit window).</summary>
    public HunkToggle? Toggle { get; init; }
    public bool HasToggle => Toggle is not null;
    internal bool ReserveToggleSlot { get; init; }
    public bool HasToggleSlot => HasToggle || ReserveToggleSlot;

    public bool IsHunk => HunkHeader is not null;
    public string HunkText => HunkHeader ?? "";

    // Unified
    public bool IsAdded => Line?.Kind == DiffLineKind.Added;
    public bool IsRemoved => Line?.Kind == DiffLineKind.Removed;
    public string OldNumberText => Line?.OldNumber?.ToString() ?? "";
    public string NewNumberText => Line?.NewNumber?.ToString() ?? "";
    public string LineText => Line?.Text ?? "";
    public bool HasNoNewlineMarker => Line?.NoNewlineAtEnd == true;
    public IReadOnlyList<TextRun> LineRuns => Runs ?? RunBuilder.Plain(LineText, false);

    // Side by side
    public bool LeftRemoved => Left?.Kind == DiffLineKind.Removed;
    public bool RightAdded => Right?.Kind == DiffLineKind.Added;
    public bool LeftEmpty => !IsHunk && Left is null;
    public bool RightEmpty => !IsHunk && Right is null;
    public string LeftNumberText => Left?.NumberText ?? "";
    public string RightNumberText => Right?.NumberText ?? "";
    public string LeftText => Left?.Text ?? "";
    public string RightText => Right?.Text ?? "";
    public bool HasNoNewlineMarkerLeft => Left?.NoNewlineAtEnd == true;
    public bool HasNoNewlineMarkerRight => Right?.NoNewlineAtEnd == true;
    public IReadOnlyList<TextRun> LeftRuns => Left?.Runs ?? RunBuilder.Plain(LeftText, false);
    public IReadOnlyList<TextRun> RightRuns => Right?.Runs ?? RunBuilder.Plain(RightText, false);

    /// <summary>The line changes the file rather than providing context.</summary>
    public bool IsChange => Line is { Kind: not DiffLineKind.Context } ||
                            Left is { Kind: DiffLineKind.Removed } || Right is { Kind: DiffLineKind.Added };
}

/// <param name="Language">Syntax highlighting language. Null disables highlighting.</param>
/// <param name="ShowWhitespace">Display spaces as "·" and tabs as "→".</param>
/// <param name="IntraLine">Highlight changed spans within each deleted/added line pair.</param>
public sealed record DiffRenderOptions(Language? Language, bool ShowWhitespace, bool IntraLine = true);

public static class DiffRowBuilder
{
    internal sealed record Projection(DiffRenderOptions? Options, IReadOnlyList<DiffRow> Unified, IReadOnlyList<DiffRow> Split,
        IReadOnlyList<ContextRow> Context);

    internal readonly record struct CommentState(bool Old, bool New);

    internal readonly record struct ContextRow(DiffRow Unified, DiffRow Split, CommentState Start, CommentState End)
    {
        public int OldNumber => Unified.Line!.OldNumber!.Value;
    }

    public static (IReadOnlyList<DiffRow> Unified, IReadOnlyList<DiffRow> Split) Both(DiffDocument document, DiffRenderOptions? options = null)
    {
        var result = Project(document, options, null, default, captureContext: false);
        return (result.Unified, result.Split);
    }

    public static IReadOnlyList<DiffRow> Unified(DiffDocument document, DiffRenderOptions? options = null) => Both(document, options).Unified;

    /// <summary>Side-by-side mode: pair deleted and added lines from the same block in order.</summary>
    public static IReadOnlyList<DiffRow> SideBySide(DiffDocument document, DiffRenderOptions? options = null) => Both(document, options).Split;

    internal static Projection Project(DiffDocument document, DiffRenderOptions options, Projection? previous = null,
        CancellationToken token = default) => Project(document, options, previous, token, captureContext: true);

    private static Projection Project(DiffDocument document, DiffRenderOptions? options, Projection? previous, CancellationToken token,
        bool captureContext)
    {
        if (document.Hunks.Count == 1)
        {
            var previousContext = previous?.Options == options ? previous?.Context : null;
            return ProjectHunk(document.Hunks[0], options, previousContext, captureContext, token);
        }

        var unified = new List<DiffRow>();
        var split = new List<DiffRow>();
        foreach (var hunk in document.Hunks)
        {
            var rows = ProjectHunk(hunk, options, null, captureContext: false, token);
            unified.AddRange(rows.Unified);
            split.AddRange(rows.Split);
        }
        return new Projection(options, unified, split, []);
    }

    private static Projection ProjectHunk(DiffHunk hunk, DiffRenderOptions? options, IReadOnlyList<ContextRow>? previous,
        bool captureContext, CancellationToken token)
    {
        var lines = hunk.Lines;
        var header = new DiffRow(hunk.Header, null, null, null);
        var unified = new DiffRow[lines.Count + 1];
        unified[0] = header;
        var split = new List<DiffRow>(lines.Count + 1) { header };
        var context = captureContext ? new List<ContextRow>(lines.Count) : null;
        var oldComment = false;
        var newComment = false;
        var previousIndex = 0;
        for (var index = 0; index < lines.Count;)
        {
            token.ThrowIfCancellationRequested();
            var line = lines[index];
            if (line.Kind is not (DiffLineKind.Removed or DiffLineKind.Added))
            {
                // Old line numbers stay stable if an edit moves the working side of the hunk.
                ContextRow? earlier = null;
                if (line.OldNumber is { } number && previous is not null)
                {
                    while (previousIndex < previous.Count && previous[previousIndex].OldNumber < number) previousIndex++;
                    if (previousIndex < previous.Count && previous[previousIndex].OldNumber == number)
                        earlier = previous[previousIndex++];
                }

                var row = ProjectContext(line, options, earlier, ref oldComment, ref newComment);
                unified[++index] = row.Unified;
                split.Add(row.Split);
                if (line.OldNumber.HasValue) context?.Add(row);
                continue;
            }

            var removed = index;
            while (index < lines.Count && lines[index].Kind == DiffLineKind.Removed) index++;
            var added = index;
            while (index < lines.Count && lines[index].Kind == DiffLineKind.Added) index++;
            var count = Math.Max(added - removed, index - added);
            for (var offset = 0; offset < count; offset++)
            {
                if ((offset & 255) == 0) token.ThrowIfCancellationRequested();
                var oldIndex = removed + offset;
                var newIndex = added + offset;
                var old = oldIndex < added ? lines[oldIndex] : null;
                var current = newIndex < index ? lines[newIndex] : null;
                IReadOnlyList<CharRange>? oldRanges = null;
                IReadOnlyList<CharRange>? newRanges = null;
                if (options?.IntraLine == true && old is not null && current is not null)
                    (oldRanges, newRanges) = IntraLineDiff.Compute(old.Text, current.Text);

                DiffCell? left = null;
                DiffCell? right = null;
                if (old is not null)
                {
                    var runs = BuildRuns(old.Text, old.OldContextText ?? old.Text, old.Kind, oldRanges, options, ref oldComment);
                    unified[oldIndex + 1] = new DiffRow(null, old, null, null) { Runs = runs };
                    left = Cell(old, rightSide: false, runs);
                }
                if (current is not null)
                {
                    var runs = BuildRuns(current.Text, current.Text, current.Kind, newRanges, options, ref newComment);
                    unified[newIndex + 1] = new DiffRow(null, current, null, null) { Runs = runs };
                    right = Cell(current, rightSide: true, runs);
                }
                split.Add(new DiffRow(null, null, left, right));
            }
        }
        return new Projection(options, unified, split, context ?? []);
    }

    private static ContextRow ProjectContext(DiffLine line, DiffRenderOptions? options, ContextRow? earlier,
        ref bool oldComment, ref bool newComment)
    {
        var start = new CommentState(oldComment, newComment);
        IReadOnlyList<TextRun>? runs;
        IReadOnlyList<TextRun>? oldRuns;
        DiffCell? oldCell = null;

        // Identical input and entry state produce identical runs and exit state. Reuse resumes as soon as
        // multiline comment state converges after a change.
        if (earlier is { } cached && cached.Start == start && cached.Unified.Line is { } previousLine
            && line.Kind == previousLine.Kind && line.Text == previousLine.Text && line.OldContextText == previousLine.OldContextText)
        {
            oldComment = cached.End.Old;
            newComment = cached.End.New;
            if (line == previousLine) return cached;
            runs = cached.Unified.Runs;
            oldRuns = cached.Split.Left?.Runs;
            if ((line.OldContextNoNewlineAtEnd ?? line.NoNewlineAtEnd) == cached.Split.HasNoNewlineMarkerLeft)
                oldCell = cached.Split.Left;
        }
        else
        {
            runs = BuildRuns(line.Text, line.Text, null, null, options, ref newComment);
            if (line.OldContextText is { } oldText)
                oldRuns = BuildRuns(oldText, oldText, null, null, options, ref oldComment);
            else
            {
                // Both cells use the same runs for identical context text. Still advance the old
                // lexer independently so subsequent removed lines have the correct syntax.
                oldRuns = runs;
                if (start.Old == start.New) oldComment = newComment;
                else SyntaxHighlighter.HighlightLine(line.Text, options?.Language, ref oldComment);
            }
        }

        var unified = new DiffRow(null, line, null, null) { Runs = runs };
        var split = new DiffRow(null, null, oldCell ?? Cell(line, rightSide: false, oldRuns), Cell(line, rightSide: true, runs));
        return new ContextRow(unified, split, start, new CommentState(oldComment, newComment));
    }

    private static IReadOnlyList<TextRun>? BuildRuns(string text, string syntaxText, DiffLineKind? change,
        IReadOnlyList<CharRange>? ranges, DiffRenderOptions? options, ref bool comment)
    {
        if (options is null) return null;
        var tokens = options.Language is { } language ? SyntaxHighlighter.HighlightLine(syntaxText, language, ref comment) : null;
        return RunBuilder.Build(text, tokens, ranges, change, options.ShowWhitespace);
    }

    /// <summary>First row index of each change block, used for F7 / Shift+F7 navigation.</summary>
    public static IReadOnlyList<int> ChangeStarts(IReadOnlyList<DiffRow> rows)
    {
        var starts = new List<int>();
        for (var i = 0; i < rows.Count; i++)
            if (rows[i].IsChange && (i == 0 || !rows[i - 1].IsChange)) starts.Add(i);
        return starts;
    }

    /// <summary>The left side shows old line numbers and the right shows new ones (different for context lines).</summary>
    private static DiffCell Cell(DiffLine line, bool rightSide, IReadOnlyList<TextRun>? runs) =>
        new(line.Kind, rightSide ? line.NewNumber : line.OldNumber, rightSide ? line.Text : line.OldContextText ?? line.Text,
            rightSide ? line.NoNewlineAtEnd : line.OldContextNoNewlineAtEnd ?? line.NoNewlineAtEnd) { Runs = runs };
}
