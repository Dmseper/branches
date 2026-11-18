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
    public static (IReadOnlyList<DiffRow> Unified, IReadOnlyList<DiffRow> Split) Both(DiffDocument document, DiffRenderOptions? options = null)
    {
        var annotations = document.Hunks.ToDictionary(h => h, h => Annotate(h, options));
        return (Unified(document, h => annotations[h]), SideBySide(document, h => annotations[h]));
    }

    public static IReadOnlyList<DiffRow> Unified(DiffDocument document, DiffRenderOptions? options = null) =>
        Unified(document, h => Annotate(h, options));

    private static IReadOnlyList<DiffRow> Unified(DiffDocument document, Func<DiffHunk, HunkAnnotation> getAnnotation)
    {
        var rows = new List<DiffRow>();
        foreach (var hunk in document.Hunks)
        {
            rows.Add(new DiffRow(hunk.Header, null, null, null));
            var annotation = getAnnotation(hunk);
            for (var i = 0; i < hunk.Lines.Count; i++)
                rows.Add(new DiffRow(null, hunk.Lines[i], null, null) { Runs = annotation.RunsOf(i) });
        }
        return rows;
    }

    /// <summary>Side-by-side mode: pair deleted and added lines from the same block in order.</summary>
    public static IReadOnlyList<DiffRow> SideBySide(DiffDocument document, DiffRenderOptions? options = null) =>
        SideBySide(document, h => Annotate(h, options));

    private static IReadOnlyList<DiffRow> SideBySide(DiffDocument document, Func<DiffHunk, HunkAnnotation> getAnnotation)
    {
        var rows = new List<DiffRow>();
        foreach (var hunk in document.Hunks)
        {
            rows.Add(new DiffRow(hunk.Header, null, null, null));
            var annotation = getAnnotation(hunk);
            var removed = new List<int>();
            var added = new List<int>();

            void FlushBlock()
            {
                var count = Math.Max(removed.Count, added.Count);
                for (var i = 0; i < count; i++)
                    rows.Add(new DiffRow(null, null,
                        i < removed.Count ? Cell(hunk.Lines[removed[i]], rightSide: false, annotation.RunsOf(removed[i])) : null,
                        i < added.Count ? Cell(hunk.Lines[added[i]], rightSide: true, annotation.RunsOf(added[i])) : null));
                removed.Clear();
                added.Clear();
            }

            for (var index = 0; index < hunk.Lines.Count; index++)
            {
                var line = hunk.Lines[index];
                switch (line.Kind)
                {
                    case DiffLineKind.Removed:
                        // A deletion after an addition starts a new block; otherwise lines would be paired incorrectly.
                        if (added.Count > 0) FlushBlock();
                        removed.Add(index);
                        break;
                    case DiffLineKind.Added:
                        added.Add(index);
                        break;
                    default:
                        FlushBlock();
                        var runs = annotation.RunsOf(index);
                        rows.Add(new DiffRow(null, null, Cell(line, rightSide: false, runs), Cell(line, rightSide: true, runs)));
                        break;
                }
            }
            FlushBlock();
        }
        return rows;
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
        new(line.Kind, rightSide ? line.NewNumber : line.OldNumber, line.Text, line.NoNewlineAtEnd) { Runs = runs };

    /// <summary>Highlighting for one hunk: syntax tokens and changed spans within lines.</summary>
    private sealed class HunkAnnotation(DiffHunk hunk, IReadOnlyList<Token>?[] tokens, IReadOnlyList<CharRange>?[] changed, DiffRenderOptions? options)
    {
        private readonly IReadOnlyList<TextRun>?[] _runs = new IReadOnlyList<TextRun>?[hunk.Lines.Count];
        public IReadOnlyList<TextRun>? RunsOf(int index)
        {
            if (options is null) return null;
            var line = hunk.Lines[index];
            DiffLineKind? change = line.Kind == DiffLineKind.Context ? null : line.Kind;
            return _runs[index] ??= RunBuilder.Build(line.Text, tokens[index], changed[index], change, options.ShowWhitespace);
        }
    }

    private static HunkAnnotation Annotate(DiffHunk hunk, DiffRenderOptions? options)
    {
        var lines = hunk.Lines;
        var tokens = new IReadOnlyList<Token>?[lines.Count];
        var changed = new IReadOnlyList<CharRange>?[lines.Count];
        if (options is null) return new HunkAnnotation(hunk, tokens, changed, options);

        if (options.Language is not null)
        {
            // Track multiline comment state separately for the old and new file versions.
            var oldIndexes = Enumerable.Range(0, lines.Count).Where(i => lines[i].Kind != DiffLineKind.Added).ToList();
            var newIndexes = Enumerable.Range(0, lines.Count).Where(i => lines[i].Kind != DiffLineKind.Removed).ToList();
            var oldTokens = SyntaxHighlighter.HighlightLines(oldIndexes.Select(i => lines[i].Text).ToList(), options.Language);
            var newTokens = SyntaxHighlighter.HighlightLines(newIndexes.Select(i => lines[i].Text).ToList(), options.Language);
            for (var k = 0; k < oldIndexes.Count; k++)
                if (lines[oldIndexes[k]].Kind == DiffLineKind.Removed) tokens[oldIndexes[k]] = oldTokens[k];
            for (var k = 0; k < newIndexes.Count; k++) tokens[newIndexes[k]] = newTokens[k];
        }

        if (options.IntraLine)
        {
            var i = 0;
            while (i < lines.Count)
            {
                if (lines[i].Kind != DiffLineKind.Removed)
                {
                    i++;
                    continue;
                }

                var removed = new List<int>();
                while (i < lines.Count && lines[i].Kind == DiffLineKind.Removed) removed.Add(i++);
                var added = new List<int>();
                while (i < lines.Count && lines[i].Kind == DiffLineKind.Added) added.Add(i++);

                for (var k = 0; k < Math.Min(removed.Count, added.Count); k++)
                {
                    var (oldRanges, newRanges) = IntraLineDiff.Compute(lines[removed[k]].Text, lines[added[k]].Text);
                    changed[removed[k]] = oldRanges;
                    changed[added[k]] = newRanges;
                }
            }
        }
        return new HunkAnnotation(hunk, tokens, changed, options);
    }
}

/// <summary>Diff of a single commit file: unified and side-by-side modes, ignore whitespace, whole file, and change navigation.</summary>
