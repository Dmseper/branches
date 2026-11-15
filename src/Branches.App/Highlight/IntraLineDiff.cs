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

        var a = Tokenize(oldText);
        var b = Tokenize(newText);
        var (oldChanged, newChanged) = (long)a.Count * b.Count <= MaxMatrixCells
            ? Lcs(a, b)
            : PrefixSuffix(oldText, newText, a, b);

        var oldRanges = ToRanges(a, oldChanged);
        var newRanges = ToRanges(b, newChanged);
        if (Share(oldRanges, oldText.Length) > RewriteThreshold && Share(newRanges, newText.Length) > RewriteThreshold) return ([], []);
        return (oldRanges, newRanges);
    }

    private static double Share(List<CharRange> ranges, int length) => ranges.Sum(r => r.Length) / (double)Math.Max(1, length);

    private readonly record struct Piece(int Start, int Length, string Text);

    private static List<Piece> Tokenize(string text)
    {
        var pieces = new List<Piece>();
        var i = 0;
        while (i < text.Length)
        {
            var start = i;
            if (char.IsLetterOrDigit(text[i]) || text[i] == '_')
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
            else if (char.IsWhiteSpace(text[i]))
                while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            else
                i++;
            pieces.Add(new Piece(start, i - start, text[start..i]));
        }
        return pieces;
    }

    private static (bool[] Old, bool[] New) Lcs(List<Piece> a, List<Piece> b)
    {
        var lengths = new int[a.Count + 1, b.Count + 1];
        for (var i = a.Count - 1; i >= 0; i--)
            for (var j = b.Count - 1; j >= 0; j--)
                lengths[i, j] = a[i].Text == b[j].Text ? lengths[i + 1, j + 1] + 1 : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);

        var oldChanged = Enumerable.Repeat(true, a.Count).ToArray();
        var newChanged = Enumerable.Repeat(true, b.Count).ToArray();
        for (int i = 0, j = 0; i < a.Count && j < b.Count;)
        {
            if (a[i].Text == b[j].Text)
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
    }

    private static (bool[] Old, bool[] New) PrefixSuffix(string oldText, string newText, List<Piece> a, List<Piece> b)
    {
        var prefix = 0;
        while (prefix < a.Count && prefix < b.Count && a[prefix].Text == b[prefix].Text) prefix++;
        var suffix = 0;
        while (suffix < a.Count - prefix && suffix < b.Count - prefix && a[^(suffix + 1)].Text == b[^(suffix + 1)].Text) suffix++;

        var oldChanged = new bool[a.Count];
        var newChanged = new bool[b.Count];
        for (var i = prefix; i < a.Count - suffix; i++) oldChanged[i] = true;
        for (var j = prefix; j < b.Count - suffix; j++) newChanged[j] = true;
        return (oldChanged, newChanged);
    }

    /// <summary>Merges consecutive changed tokens; whitespace between two changed portions is also considered changed.</summary>
    private static List<CharRange> ToRanges(List<Piece> pieces, bool[] changed)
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

            var isGapWhitespace = string.IsNullOrWhiteSpace(pieces[i].Text);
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
    private const int TabWidth = 4;

    /// <summary>Builds line segments using syntax token and changed-range boundaries. Merges adjacent identical segments.</summary>
    public static IReadOnlyList<TextRun> Build(string text, IReadOnlyList<Token>? tokens, IReadOnlyList<CharRange>? changed, DiffLineKind? changeKind, bool showWhitespace)
    {
        if (text.Length == 0) return [];

        var cuts = new SortedSet<int> { 0, text.Length };
        foreach (var token in tokens ?? []) { cuts.Add(Math.Clamp(token.Start, 0, text.Length)); cuts.Add(Math.Clamp(token.Start + token.Length, 0, text.Length)); }
        foreach (var range in changed ?? []) { cuts.Add(Math.Clamp(range.Start, 0, text.Length)); cuts.Add(Math.Clamp(range.Start + range.Length, 0, text.Length)); }

        var runs = new List<TextRun>();
        var edges = cuts.ToArray();
        var tokenIndex = 0;
        var rangeIndex = 0;
        var runStart = 0;
        var runKind = SpanKind.Plain;
        DiffLineKind? runChange = null;
        for (var k = 0; k + 1 < edges.Length; k++)
        {
            var start = edges[k];
            // Tokens and ranges run from left to right; visit each only once.
            while (tokens is not null && tokenIndex < tokens.Count && tokens[tokenIndex].Start + tokens[tokenIndex].Length <= start) tokenIndex++;
            var kind = tokens is not null && tokenIndex < tokens.Count && tokens[tokenIndex].Start <= start
                ? tokens[tokenIndex].Kind : SpanKind.Plain;
            while (changed is not null && rangeIndex < changed.Count && changed[rangeIndex].Start + changed[rangeIndex].Length <= start) rangeIndex++;
            var change = changed is not null && rangeIndex < changed.Count && changed[rangeIndex].Start <= start ? changeKind : null;
            if (k == 0) { runKind = kind; runChange = change; }
            if (kind == runKind && change == runChange) continue;
            runs.Add(new TextRun(Visible(text[runStart..start], showWhitespace), runKind, runChange));
            runStart = start;
            runKind = kind;
            runChange = change;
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
            if (c == '\t') builder.Append(showWhitespace ? "→" + new string(' ', TabWidth - 1) : new string(' ', TabWidth));
            else if (c == ' ' && showWhitespace) builder.Append('·');
            else builder.Append(c);
        }
        return builder.ToString();
    }
}
