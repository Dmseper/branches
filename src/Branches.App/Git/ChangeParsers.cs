using System.Text.RegularExpressions;
using Branches.App.Models;

namespace Branches.App.Git;

/// <summary>Parses <c>git diff-tree --name-status -z -M</c> output: status followed by one path, or two for R and C.</summary>
public static class NameStatusParser
{
    public static IReadOnlyList<ChangedFile> Parse(string output)
    {
        var tokens = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var files = new List<ChangedFile>();
        for (var i = 0; i < tokens.Length;)
        {
            var status = tokens[i++].Trim();
            if (status.Length == 0) continue;

            var kind = status[0] switch
            {
                'A' => ChangeKind.Added,
                'M' => ChangeKind.Modified,
                'D' => ChangeKind.Deleted,
                'R' => ChangeKind.Renamed,
                'C' => ChangeKind.Copied,
                'T' => ChangeKind.TypeChanged,
                'U' => ChangeKind.Unmerged,
                _ => ChangeKind.Other
            };
            var twoPaths = kind is ChangeKind.Renamed or ChangeKind.Copied;
            if (i >= tokens.Length || (twoPaths && i + 1 >= tokens.Length)) break;

            var similarity = status.Length > 1 && int.TryParse(status[1..], out var s) ? s : 0;
            files.Add(twoPaths
                ? new ChangedFile(kind, tokens[i + 1], tokens[i], similarity)
                : new ChangedFile(kind, tokens[i]));
            i += twoPaths ? 2 : 1;
        }
        return files;
    }
}

internal static class WorkingStatusParser
{
    /// <summary>
    /// Parses <c>status --porcelain=v2 -z</c>: "1 XY …" is a change; "2 XY … path\0oldpath" is a rename;
    /// "u XY …" is a conflict; "? path" is an untracked file. Ignored entries ("!") are hidden.
    /// </summary>
    public static IReadOnlyList<WorkingChange> Parse(string output)
    {
        var changes = new List<WorkingChange>();
        var entries = output.Split('\0');
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (entry.Length < 2) continue;
            switch (entry[0])
            {
                case '1':
                {
                    var fields = entry.Split(' ', 9);
                    if (fields.Length == 9) changes.Add(new WorkingChange(fields[8], fields[1][0], fields[1][1]));
                    break;
                }
                case '2':
                {
                    var fields = entry.Split(' ', 10);
                    var old = i + 1 < entries.Length ? entries[++i] : null;
                    if (fields.Length == 10) changes.Add(new WorkingChange(fields[9], fields[1][0], fields[1][1], old));
                    break;
                }
                case 'u':
                {
                    var fields = entry.Split(' ', 11);
                    if (fields.Length == 11) changes.Add(new WorkingChange(fields[10], fields[1][0], fields[1][1]));
                    break;
                }
                case '?':
                    changes.Add(new WorkingChange(entry[2..], '?', '?'));
                    break;
            }
        }
        return changes.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }
}

public static class CommitDetailsParser
{
    private const char FieldSeparator = '\u001f';

    /// <summary>Format for <c>git show -s</c>: hash, parents, author, email, author time, committer, email, time, subject, body.</summary>
    public const string Format = "%H%x1f%P%x1f%an%x1f%ae%x1f%at%x1f%cn%x1f%ce%x1f%ct%x1f%s%x1f%b";

    public static CommitDetails? Parse(string output, IReadOnlyList<ChangedFile> files, int parentIndex)
    {
        var fields = output.Split(FieldSeparator, 10);
        if (fields.Length < 10 || fields[0].Trim().Length == 0) return null;

        long.TryParse(fields[4], out var authored);
        long.TryParse(fields[7], out var committed);
        var parents = fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return new CommitDetails(fields[0].Trim(), parents, fields[8].Trim(), fields[9].Trim(),
            fields[2], fields[3], DateTimeOffset.FromUnixTimeSeconds(authored),
            fields[5], fields[6], DateTimeOffset.FromUnixTimeSeconds(committed), files, parentIndex);
    }
}

/// <summary>Parses a single file's unified diff into hunks with lines and their old and new line numbers.</summary>
public static partial class UnifiedDiffParser
{
    [GeneratedRegex(@"^@@ -(?<os>\d+)(?:,\d+)? \+(?<ns>\d+)(?:,\d+)? @@")]
    private static partial Regex HunkHeader();

    public static DiffDocument Parse(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return DiffDocument.Empty;

        var hunks = new List<DiffHunk>();
        var isBinary = false;
        string? header = null;
        var oldStart = 0;
        var newStart = 0;
        var oldNumber = 0;
        var newNumber = 0;
        List<DiffLine>? lines = null;

        void Flush()
        {
            if (header is not null && lines is not null) hunks.Add(new DiffHunk(header, oldStart, newStart, lines));
            header = null;
            lines = null;
        }

        void Start(string line, Match match)
        {
            header = line;
            oldStart = oldNumber = int.Parse(match.Groups["os"].Value);
            newStart = newNumber = int.Parse(match.Groups["ns"].Value);
            lines = [];
        }

        var parts = output.Split('\n');
        for (var i = 0; i < parts.Length; i++)
        {
            var line = parts[i].EndsWith('\r') ? parts[i][..^1] : parts[i];
            var isLast = i == parts.Length - 1;

            if (lines is null)
            {
                // Metadata precedes the first hunk: diff --git, index, ---, +++, rename, Binary files …
                if (line.StartsWith("Binary files ", StringComparison.Ordinal) || line.StartsWith("GIT binary patch", StringComparison.Ordinal))
                    isBinary = true;
                else if (HunkHeader().Match(line) is { Success: true } first)
                    Start(line, first);
                continue;
            }

            if (HunkHeader().Match(line) is { Success: true } next)
            {
                Flush();
                Start(line, next);
                continue;
            }

            // The next file starts here; only the first is needed.
            if (line.StartsWith("diff --git ", StringComparison.Ordinal)) break;

            // "\ No newline at end of file" applies to the preceding line.
            if (line.StartsWith('\\'))
            {
                if (lines.Count > 0) lines[^1] = lines[^1] with { NoNewlineAtEnd = true };
                continue;
            }

            // The empty segment after the final newline is not a file line.
            if (line.Length == 0 && isLast) continue;

            switch (line.Length == 0 ? ' ' : line[0])
            {
                case '+':
                    lines.Add(new DiffLine(DiffLineKind.Added, null, newNumber++, line[1..]));
                    break;
                case '-':
                    lines.Add(new DiffLine(DiffLineKind.Removed, oldNumber++, null, line[1..]));
                    break;
                default:
                    lines.Add(new DiffLine(DiffLineKind.Context, oldNumber++, newNumber++, line.Length == 0 ? "" : line[1..]));
                    break;
            }
        }
        Flush();
        return new DiffDocument(isBinary, hunks);
    }
}
