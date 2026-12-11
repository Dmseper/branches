using Branches.App.Models;

namespace Branches.App.Services;

/// <summary>Compares an in-memory working buffer against the revision already loaded for its diff.</summary>
internal static class LiveWorkingDiff
{
    private const int Context = 3;
    private const int MaxSearchDistance = 512;

    private readonly record struct Match(int OldStart, int NewStart, int Count);
    private readonly record struct Change(int OldStart, int NewStart, int OldEnd, int NewEnd);

    public static DiffDocument Build(IReadOnlyList<string> before, bool beforeEndsWithNewline, string draft, DiffRequest request,
        CancellationToken token)
    {
        string[] after = draft.Length == 0 ? [] : WorkingTextLines.NormalizeSeparators(draft).Split('\n');
        var afterEndsWithNewline = after.Length > 0 && after[^1].Length == 0;
        var afterCount = after.Length - (afterEndsWithNewline ? 1 : 0);
        var oldKeys = request.IgnoreWhitespace ? before.Select(WithoutWhitespace).ToArray() : before;
        var newKeys = request.IgnoreWhitespace ? after.Select(WithoutWhitespace).ToArray() : after;
        var beforeCount = before.Count;

        bool Same(int oldLine, int newLine) =>
            string.Equals(oldKeys[oldLine], newKeys[newLine], StringComparison.Ordinal)
            && (oldLine != beforeCount - 1 || beforeEndsWithNewline) == (newLine != afterCount - 1 || afterEndsWithNewline);

        var matches = FindMatches(beforeCount, afterCount, Same, token);
        var changes = new List<Change>();
        var oldEnd = 0;
        var newEnd = 0;
        foreach (var match in matches.Append(new Match(beforeCount, afterCount, 0)))
        {
            if (match.OldStart > oldEnd || match.NewStart > newEnd)
                changes.Add(new Change(oldEnd, newEnd, match.OldStart, match.NewStart));
            oldEnd = match.OldStart + match.Count;
            newEnd = match.NewStart + match.Count;
        }

        var hunks = new List<DiffHunk>();
        // Keep the working text available when an edit or undo removes the last change.
        if (request.FullFile || changes.Count == 0)
        {
            AddHunk(0, changes.Count, 0, 0, beforeCount, afterCount);
        }
        else
        {
            for (var start = 0; start < changes.Count;)
            {
                var end = start + 1;
                while (end < changes.Count && changes[end].OldStart - changes[end - 1].OldEnd <= Context * 2) end++;
                var first = changes[start];
                var last = changes[end - 1];
                var leading = Math.Min(Context, Math.Min(first.OldStart, first.NewStart));
                var trailing = Math.Min(Context, Math.Min(beforeCount - last.OldEnd, afterCount - last.NewEnd));
                AddHunk(start, end, first.OldStart - leading, first.NewStart - leading, last.OldEnd + trailing, last.NewEnd + trailing);
                start = end;
            }
        }
        return new DiffDocument(false, hunks);

        void AddHunk(int start, int end, int oldStart, int newStart, int oldStop, int newStop)
        {
            token.ThrowIfCancellationRequested();
            var lines = new List<DiffLine>();
            var oldLine = oldStart;
            var newLine = newStart;
            for (var i = start; i < end; i++)
            {
                var change = changes[i];
                AddContext(change.OldStart);
                while (oldLine < change.OldEnd)
                {
                    lines.Add(new(DiffLineKind.Removed, oldLine + 1, null, before[oldLine],
                        oldLine == beforeCount - 1 && !beforeEndsWithNewline));
                    oldLine++;
                }
                while (newLine < change.NewEnd)
                {
                    lines.Add(new(DiffLineKind.Added, null, newLine + 1, after[newLine],
                        newLine == afterCount - 1 && !afterEndsWithNewline));
                    newLine++;
                }
            }
            AddContext(oldStop);
            if (newStop == afterCount && (afterEndsWithNewline || afterCount == 0))
                lines.Add(new(DiffLineKind.Context, null, newStop + 1, ""));

            var oldLength = oldStop - oldStart;
            var newLength = newStop - newStart;
            var oldNumber = oldStart + (oldLength > 0 ? 1 : 0);
            var newNumber = newStart + (newLength > 0 ? 1 : 0);
            hunks.Add(new($"@@ -{oldNumber},{oldLength} +{newNumber},{newLength} @@", oldNumber, newNumber, lines));

            void AddContext(int stop)
            {
                while (oldLine < stop)
                {
                    var oldText = before[oldLine];
                    var newText = after[newLine];
                    lines.Add(new(DiffLineKind.Context, oldLine + 1, newLine + 1, newText,
                        newLine == afterCount - 1 && !afterEndsWithNewline)
                    {
                        OldContextText = oldText != newText ? oldText : null
                    });
                    oldLine++;
                    newLine++;
                }
            }
        }
    }

    private static string WithoutWhitespace(string line) => string.Concat(line.Where(c => !char.IsWhiteSpace(c)));

    private static IReadOnlyList<Match> FindMatches(int oldCount, int newCount, Func<int, int, bool> same, CancellationToken token)
    {
        var prefix = 0;
        while (prefix < Math.Min(oldCount, newCount) && same(prefix, prefix)) prefix++;
        var suffix = 0;
        while (suffix < Math.Min(oldCount, newCount) - prefix && same(oldCount - suffix - 1, newCount - suffix - 1)) suffix++;

        var result = new List<Match>();
        if (prefix > 0) result.Add(new(0, 0, prefix));
        var oldMiddle = oldCount - prefix - suffix;
        var newMiddle = newCount - prefix - suffix;
        if (oldMiddle > 0 && newMiddle > 0)
            result.AddRange(FindMiddleMatches(oldMiddle, newMiddle, prefix, same, token));
        if (suffix > 0) result.Add(new(oldCount - suffix, newCount - suffix, suffix));
        return result;
    }

    // Myers' edit graph uses a bounded trace. When the middle is very different, display it as a single changed block.
    private static IReadOnlyList<Match> FindMiddleMatches(int oldCount, int newCount, int start,
        Func<int, int, bool> same, CancellationToken token)
    {
        var trace = new List<int[]>();
        var limit = Math.Min(MaxSearchDistance, oldCount + newCount);
        if (Math.Abs(oldCount - newCount) > limit) return [];
        for (var depth = 0; depth <= limit; depth++)
        {
            token.ThrowIfCancellationRequested();
            var frontier = new int[depth + 1];
            for (var diagonal = -depth; diagonal <= depth; diagonal += 2)
            {
                var oldLine = depth == 0 ? 0 : FromInsertion(depth, diagonal)
                    ? Reach(depth - 1, diagonal + 1) : Reach(depth - 1, diagonal - 1) + 1;
                var newLine = oldLine - diagonal;
                while (oldLine < oldCount && newLine < newCount && same(start + oldLine, start + newLine))
                {
                    oldLine++;
                    newLine++;
                }
                frontier[(diagonal + depth) / 2] = oldLine;
                if (oldLine >= oldCount && newLine >= newCount) return Backtrack(depth);
            }
            trace.Add(frontier);
        }
        return [];

        int Reach(int depth, int diagonal) => trace[depth][(diagonal + depth) / 2];

        bool FromInsertion(int depth, int diagonal) => diagonal == -depth ||
            (diagonal != depth && Reach(depth - 1, diagonal - 1) < Reach(depth - 1, diagonal + 1));

        IReadOnlyList<Match> Backtrack(int depth)
        {
            var runs = new List<Match>();
            var oldLine = oldCount;
            var newLine = newCount;
            while (depth > 0)
            {
                var diagonal = oldLine - newLine;
                var insertion = FromInsertion(depth, diagonal);
                var previousDiagonal = diagonal + (insertion ? 1 : -1);
                var previousOld = Reach(depth - 1, previousDiagonal);
                var previousNew = previousOld - previousDiagonal;
                var length = oldLine - previousOld - (insertion ? 0 : 1);
                if (length > 0) runs.Add(new(start + oldLine - length, start + newLine - length, length));
                oldLine = previousOld;
                newLine = previousNew;
                depth--;
            }
            if (oldLine > 0) runs.Add(new(start, start, oldLine));
            runs.Reverse();
            return runs;
        }
    }
}
