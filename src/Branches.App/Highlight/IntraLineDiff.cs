using Branches.App.Models;

namespace Branches.App.Highlight;

public readonly record struct CharRange(int Start, int Length);

/// <summary>
/// Character-level (more precisely, word-level) differences between two versions of a line: the changed portions of a removed/added pair.
/// Splits the line into words, whitespace, and punctuation, then finds their longest common subsequence.
/// </summary>
public static class IntraLineDiff
{
    /// <summary>Above this product of token counts, exact analysis is too expensive; use the common prefix and suffix.</summary>
    private const int MaxMatrixCells = 250_000;

    /// <summary>If more than this fraction changes, treat the line as rewritten; highlighting individual portions is unhelpful.</summary>
    private const double RewriteThreshold = 0.8;

    public static (IReadOnlyList<CharRange> Old, IReadOnlyList<CharRange> New) Compute(string oldText, string newText)
    {
        if (oldText.Length == 0 || newText.Length == 0 || oldText == newText) return ([], []);

        if ((long)oldText.Length * newText.Length > MaxMatrixCells)
        {
            var oldCount = CountPieces(oldText, MaxMatrixCells);
            var newLimit = MaxMatrixCells / oldCount;
            if (newLimit == 0 || CountPieces(newText, newLimit) > newLimit)
                return PrefixSuffix(oldText, newText);
        }

        var a = Tokenize(oldText);
        var b = Tokenize(newText);
        var (oldChanged, newChanged) = Lcs(oldText, newText, a, b);
        var oldRanges = ToRanges(oldText, a, oldChanged);
        var newRanges = ToRanges(newText, b, newChanged);
        if (Share(oldRanges, oldText.Length) > RewriteThreshold && Share(newRanges, newText.Length) > RewriteThreshold) return ([], []);
        return (oldRanges, newRanges);
    }

    private static double Share(List<CharRange> ranges, int length) => ranges.Sum(r => r.Length) / (double)Math.Max(1, length);

    private readonly record struct Piece(int Start, int Length);

    private enum PieceKind { Word, Whitespace, Punctuation }

    private static PieceKind Kind(char c) => char.IsLetterOrDigit(c) || c == '_' ? PieceKind.Word
        : char.IsWhiteSpace(c) ? PieceKind.Whitespace : PieceKind.Punctuation;

    private static int PieceEnd(string text, int start)
    {
        var kind = Kind(text[start]);
        var end = start + 1;
        if (kind != PieceKind.Punctuation)
            while (end < text.Length && Kind(text[end]) == kind) end++;
        return end;
    }

    private static int PieceStart(string text, int end, int lowerBound)
    {
        var start = end - 1;
        var kind = Kind(text[start]);
        if (kind != PieceKind.Punctuation)
            while (start > lowerBound && Kind(text[start - 1]) == kind) start--;
        return start;
    }

    private static int CountPieces(string text, int limit)
    {
        var count = 0;
        for (var start = 0; start < text.Length && count <= limit; count++) start = PieceEnd(text, start);
        return count;
    }

    private static List<Piece> Tokenize(string text)
    {
        var pieces = new List<Piece>();
        for (var start = 0; start < text.Length;)
        {
            var end = PieceEnd(text, start);
            pieces.Add(new Piece(start, end - start));
            start = end;
        }
        return pieces;
    }

    private static (bool[] Old, bool[] New) Lcs(string oldText, string newText, List<Piece> a, List<Piece> b)
    {
        var lengths = new int[a.Count + 1, b.Count + 1];
        for (var i = a.Count - 1; i >= 0; i--)
            for (var j = b.Count - 1; j >= 0; j--)
                lengths[i, j] = Matches(a[i], b[j]) ? lengths[i + 1, j + 1] + 1 : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);

        var oldChanged = Enumerable.Repeat(true, a.Count).ToArray();
        var newChanged = Enumerable.Repeat(true, b.Count).ToArray();
        for (int i = 0, j = 0; i < a.Count && j < b.Count;)
        {
            if (Matches(a[i], b[j]))
            {
                oldChanged[i] = false;
                newChanged[j] = false;
                i++;
                j++;
            }
            else if (lengths[i + 1, j] >= lengths[i, j + 1]) i++;
            else j++;
        }
        return (oldChanged, newChanged);

        bool Matches(Piece left, Piece right) => left.Length == right.Length &&
            oldText.AsSpan(left.Start, left.Length).SequenceEqual(newText.AsSpan(right.Start, right.Length));
    }

    private static (IReadOnlyList<CharRange> Old, IReadOnlyList<CharRange> New) PrefixSuffix(string oldText, string newText)
    {
        var oldStart = 0;
        var newStart = 0;
        var oldEnd = oldText.Length;
        var newEnd = newText.Length;
        while (oldStart < oldEnd && newStart < newEnd)
        {
            var nextOld = PieceEnd(oldText, oldStart);
            var nextNew = PieceEnd(newText, newStart);
            if (!oldText.AsSpan(oldStart, nextOld - oldStart).SequenceEqual(newText.AsSpan(newStart, nextNew - newStart))) break;
            oldStart = nextOld;
            newStart = nextNew;
        }
        while (oldEnd > oldStart && newEnd > newStart)
        {
            var previousOld = PieceStart(oldText, oldEnd, oldStart);
            var previousNew = PieceStart(newText, newEnd, newStart);
            if (!oldText.AsSpan(previousOld, oldEnd - previousOld).SequenceEqual(newText.AsSpan(previousNew, newEnd - previousNew))) break;
            oldEnd = previousOld;
            newEnd = previousNew;
        }
        var oldLength = oldEnd - oldStart;
        var newLength = newEnd - newStart;
        if (oldLength / (double)oldText.Length > RewriteThreshold && newLength / (double)newText.Length > RewriteThreshold) return ([], []);
        return (oldLength == 0 ? [] : [new CharRange(oldStart, oldLength)], newLength == 0 ? [] : [new CharRange(newStart, newLength)]);
    }

    /// <summary>Merges consecutive changed tokens; whitespace between two changed portions is also considered changed.</summary>
    private static List<CharRange> ToRanges(string text, List<Piece> pieces, bool[] changed)
    {
        var ranges = new List<CharRange>();
        var runStart = -1;
        var runEnd = -1;
        for (var i = 0; i < pieces.Count; i++)
        {
            if (changed[i])
            {
                if (runStart < 0) runStart = pieces[i].Start;
                runEnd = pieces[i].Start + pieces[i].Length;
                continue;
            }

            var isGapWhitespace = char.IsWhiteSpace(text[pieces[i].Start]);
            var nextChanged = i + 1 < pieces.Count && changed[i + 1];
            if (runStart >= 0 && isGapWhitespace && nextChanged) continue;

            if (runStart >= 0)
            {
                ranges.Add(new CharRange(runStart, runEnd - runStart));
                runStart = -1;
            }
        }
        if (runStart >= 0) ranges.Add(new CharRange(runStart, runEnd - runStart));
        return ranges;
    }
}

/// <summary>A line segment with one highlight style; <see cref="Change"/> is set when the segment is within a changed range.</summary>
public sealed record TextRun(string Text, SpanKind Kind, DiffLineKind? Change = null);

public static class RunBuilder
{
    internal const int TabWidth = 4;

    /// <summary>Builds line segments using syntax token and changed-range boundaries. Merges adjacent identical segments.</summary>
    public static IReadOnlyList<TextRun> Build(string text, IReadOnlyList<Token>? tokens, IReadOnlyList<CharRange>? changed, DiffLineKind? changeKind, bool showWhitespace)
    {
        if (text.Length == 0) return [];

        var syntax = tokens ?? [];
        var changes = changeKind is null ? [] : changed ?? [];
        var runs = new List<TextRun>();
        var tokenIndex = 0;
        var rangeIndex = 0;
        var runStart = 0;
        var runKind = SpanKind.Plain;
        DiffLineKind? runChange = null;
        for (var start = 0; start < text.Length;)
        {
            // Only the next boundary of each stream can change the current style.
            var end = text.Length;
            var kind = SpanKind.Plain;
            while (tokenIndex < syntax.Count && syntax[tokenIndex].Start + syntax[tokenIndex].Length <= start) tokenIndex++;
            if (tokenIndex < syntax.Count)
            {
                var token = syntax[tokenIndex];
                var inside = token.Start <= start;
                if (inside) kind = token.Kind;
                var last = token.Start + token.Length;
                end = Math.Min(end, inside ? last : Math.Min(token.Start, last));
            }

            DiffLineKind? change = null;
            while (rangeIndex < changes.Count && changes[rangeIndex].Start + changes[rangeIndex].Length <= start) rangeIndex++;
            if (rangeIndex < changes.Count)
            {
                var range = changes[rangeIndex];
                var inside = range.Start <= start;
                if (inside) change = changeKind;
                var last = range.Start + range.Length;
                end = Math.Min(end, inside ? last : Math.Min(range.Start, last));
            }

            if (kind != runKind || change != runChange)
            {
                if (start > runStart) runs.Add(new TextRun(Visible(text[runStart..start], showWhitespace), runKind, runChange));
                runStart = start;
                runKind = kind;
                runChange = change;
            }
            start = end;
        }
        // Copy adjacent fragments with the same style directly into the result, avoiding repeated concatenation.
        runs.Add(new TextRun(Visible(text[runStart..], showWhitespace), runKind, runChange));
        return runs;
    }

    public static IReadOnlyList<TextRun> Plain(string text, bool showWhitespace) =>
        text.Length == 0 ? [] : [new TextRun(Visible(text, showWhitespace), SpanKind.Plain)];

    /// <summary>Always expands tabs to spaces to keep columns aligned; when whitespace display is enabled, spaces and tabs appear as "·" and "→".</summary>
    private static string Visible(string piece, bool showWhitespace)
    {
        if (!piece.Contains('\t') && !(showWhitespace && piece.Contains(' '))) return piece;
        var builder = new System.Text.StringBuilder(piece.Length + 8);
        foreach (var c in piece)
        {
            if (c == '\t')
            {
                if (showWhitespace) builder.Append('→');
                builder.Append(' ', showWhitespace ? TabWidth - 1 : TabWidth);
            }
            else if (c == ' ' && showWhitespace) builder.Append('·');
            else builder.Append(c);
        }
        return builder.ToString();
    }
}
