using System.Globalization;
using System.Text;
using Branches.App.Models;

namespace Branches.App.Git;

internal static class BlameParser
{
    internal static IReadOnlyList<FileBlameLine> Parse(string output)
    {
        var result = new List<FileBlameLine>();
        var offset = 0;
        while (ReadLine() is { } header)
        {
            var fields = header.Split(' ');
            if (fields.Length is < 3 or > 4 || fields[0].Length is not (40 or 64) ||
                !fields[0].All(Uri.IsHexDigit) || !int.TryParse(fields[1], out var originalNumber) ||
                originalNumber < 1 || !int.TryParse(fields[2], out var number) || number != result.Count + 1)
                throw new FormatException("Invalid git blame header.");

            string? author = null, path = null;
            var subject = "";
            DateTimeOffset date = default;
            string? line;
            while ((line = ReadLine()) is not null && !line.StartsWith('\t'))
            {
                if (line.StartsWith("author ", StringComparison.Ordinal)) author = line[7..];
                else if (line.StartsWith("author-time ", StringComparison.Ordinal) &&
                    long.TryParse(line.AsSpan(12), CultureInfo.InvariantCulture, out var seconds) &&
                    seconds is >= -62135596800 and <= 253402300799)
                    date = DateTimeOffset.FromUnixTimeSeconds(seconds);
                else if (line.StartsWith("summary ", StringComparison.Ordinal)) subject = line[8..];
                else if (line.StartsWith("filename ", StringComparison.Ordinal)) path = UnquotePath(line[9..]);
            }

            if (author is null || path is null || line is null) throw new FormatException("Incomplete git blame entry.");
            var hash = fields[0].All(c => c == '0') ? null : fields[0];
            var text = line.EndsWith('\r') ? line[1..^1] : line[1..];
            result.Add(new FileBlameLine(number, originalNumber, text, hash, path, author, date, subject));
        }
        return result;

        string? ReadLine()
        {
            if (offset == output.Length) return null;
            var end = output.IndexOf('\n', offset);
            if (end < 0) end = output.Length;
            var line = output[offset..end];
            offset = Math.Min(end + 1, output.Length);
            return line;
        }
    }

    // core.quotePath=false leaves UTF-8 intact. Git still quotes ASCII control characters and escapes quotes and backslashes.
    private static string UnquotePath(string path)
    {
        if (!path.StartsWith('"')) return path;
        var result = new StringBuilder(path.Length);
        for (var i = 1; i < path.Length - 1; i++)
        {
            var c = path[i];
            if (c == '\\')
            {
                c = path[++i];
                if (c is >= '0' and <= '3' && i + 2 < path.Length - 1)
                {
                    c = (char)((c - '0') * 64 + (path[i + 1] - '0') * 8 + (path[i + 2] - '0'));
                    i += 2;
                }
                else c = c switch { 'a' => '\a', 'b' => '\b', 't' => '\t', 'n' => '\n', 'v' => '\v', 'f' => '\f', 'r' => '\r', _ => c };
            }
            result.Append(c);
        }
        return result.ToString();
    }
}
