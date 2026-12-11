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
    public static string Fingerprint(ReadOnlySpan<byte> rawDiff) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(rawDiff));

    [GeneratedRegex(@"^@@ -\d+(?:,\d+)? \+\d+(?:,\d+)? @@")]
    private static partial Regex HunkHeader();

    /// <summary>A patch containing only selected hunks; null if no hunks are selected.</summary>
    public static byte[]? Build(ReadOnlySpan<byte> rawDiff, IReadOnlyCollection<int> selected)
    {
        if (selected.Count == 0) return null;
        using var patch = new MemoryStream();
        var hunk = -1;
        var hunkStart = 0;
        var included = false;
        var lineStart = 0;
        while (lineStart < rawDiff.Length)
        {
            var remaining = rawDiff[lineStart..];
            var newline = remaining.IndexOf((byte)'\n');
            var line = newline < 0 ? remaining : remaining[..newline];
            if (line.StartsWith("@@ -"u8) && HunkHeader().IsMatch(Encoding.ASCII.GetString(line)))
            {
                if (hunk < 0 || selected.Contains(hunk))
                {
                    patch.Write(rawDiff[hunkStart..lineStart]);
                    included |= hunk >= 0;
                }
                hunkStart = lineStart;
                hunk++;
            }
            lineStart += newline < 0 ? remaining.Length : newline + 1;
        }
        if (hunk >= 0 && selected.Contains(hunk))
        {
            patch.Write(rawDiff[hunkStart..]);
            included = true;
        }
        return included ? patch.ToArray() : null;
    }
}
