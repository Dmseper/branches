using System.Text;
using System.Text.RegularExpressions;

namespace Branches.App.Git;

/// <summary>
/// Builds a patch from selected hunks of one file for a partial commit (like hunk checkboxes in IDEA's Commit window).
/// Slices the original <c>git diff</c> output instead of rebuilding it from parsed lines, preserving CRLF line endings
/// and "\ No newline at end of file" markers. Git recalculates retained hunk header line numbers (<c>apply --recount</c>).
/// Hunks use the same numbering as <see cref="UnifiedDiffParser"/>.
/// </summary>
public static partial class PatchBuilder
{
    public static string Fingerprint(string rawDiff) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(rawDiff)));

    [GeneratedRegex(@"^@@ -\d+(?:,\d+)? \+\d+(?:,\d+)? @@")]
    private static partial Regex HunkHeader();

    /// <summary>A patch containing only selected hunks; null if no hunks are selected.</summary>
    public static string? Build(string rawDiff, IReadOnlyCollection<int> selected)
    {
        if (selected.Count == 0) return null;
        var header = new StringBuilder();
        var hunks = new List<StringBuilder>();
        // Split while preserving line endings: "\r\n" remains part of the line.
        foreach (var line in SplitKeepingNewlines(rawDiff))
        {
            var bare = line.TrimEnd('\n', '\r');
            if (HunkHeader().IsMatch(bare))
            {
                hunks.Add(new StringBuilder(line));
                continue;
            }
            if (hunks.Count == 0) header.Append(line);
            else hunks[^1].Append(line);
        }

        var patch = new StringBuilder(header.ToString());
        var any = false;
        for (var i = 0; i < hunks.Count; i++)
        {
            if (!selected.Contains(i)) continue;
            patch.Append(hunks[i]);
            any = true;
        }
        return any ? patch.ToString() : null;
    }

    private static IEnumerable<string> SplitKeepingNewlines(string text)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n') continue;
            yield return text[start..(i + 1)];
            start = i + 1;
        }
        if (start < text.Length) yield return text[start..];
    }
}
