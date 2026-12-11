namespace Branches.App.Services;

/// <summary>Reads CR, LF, and CRLF in editable file buffers without changing the saved text.</summary>
internal static class WorkingTextLines
{
    public static string PreferredSeparator(string text)
    {
        var index = text.AsSpan().IndexOfAny('\r', '\n');
        if (index < 0 || text[index] == '\n') return "\n";
        return SeparatorLength(text.AsSpan(index)) == 2 ? "\r\n" : "\r";
    }

    public static int SeparatorLength(ReadOnlySpan<char> fromSeparator) =>
        fromSeparator.StartsWith("\r\n", StringComparison.Ordinal) ? 2 : 1;

    public static string NormalizeSeparators(string text, string separator = "\n")
    {
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return separator == "\n" ? normalized : normalized.Replace("\n", separator, StringComparison.Ordinal);
    }

    public static string[] Split(string text, bool includeTrailingLine, IReadOnlyList<string> previous)
    {
        var ranges = new List<(int Start, int Length)>(previous.Count);
        var offset = 0;
        while (true)
        {
            var end = text.AsSpan(offset).IndexOfAny('\r', '\n');
            if (end < 0)
            {
                if (offset < text.Length || includeTrailingLine) ranges.Add((offset, text.Length - offset));
                break;
            }
            ranges.Add((offset, end));
            offset += end;
            offset += SeparatorLength(text.AsSpan(offset));
        }

        // Compare the edges as spans before allocating any new line strings, including when a paste moves the suffix.
        var shared = Math.Min(ranges.Count, previous.Count);
        var prefix = 0;
        while (prefix < shared && Matches(ranges[prefix], previous[prefix])) prefix++;
        var suffix = 0;
        while (suffix < shared - prefix && Matches(ranges[^(suffix + 1)], previous[^(suffix + 1)])) suffix++;

        var lines = new string[ranges.Count];
        for (var i = 0; i < prefix; i++) lines[i] = previous[i];
        for (var i = prefix; i < lines.Length - suffix; i++) lines[i] = text.Substring(ranges[i].Start, ranges[i].Length);
        for (var i = 1; i <= suffix; i++) lines[^i] = previous[^i];
        return lines;

        bool Matches((int Start, int Length) range, string line) => text.AsSpan(range.Start, range.Length).SequenceEqual(line);
    }

    public static int OffsetAt(string text, int line, int column)
    {
        var start = 0;
        for (var number = 1; number < line; number++)
        {
            var next = text.AsSpan(start).IndexOfAny('\r', '\n');
            if (next < 0) return text.Length;
            start += next;
            start += SeparatorLength(text.AsSpan(start));
        }
        var end = text.AsSpan(start).IndexOfAny('\r', '\n');
        return start + Math.Clamp(column, 0, end < 0 ? text.Length - start : end);
    }

    public static (int Line, int Column) Locate(string text, int index)
    {
        index = Math.Clamp(index, 0, text.Length);
        var line = 1;
        var start = 0;
        while (start < index)
        {
            var column = text.AsSpan(start, index - start).IndexOfAny('\r', '\n');
            if (column < 0) break;
            var separator = start + column;
            var next = separator + SeparatorLength(text.AsSpan(separator));
            if (next > index) return (line, column);
            start = next;
            line++;
        }
        return (line, index - start);
    }
}
