using System.Text;
using Branches.App.Models;

namespace Branches.App.Git;

/// <summary>
/// The result of <c>git merge-file -p --diff3</c>, parsed into merged sections and conflicts
/// (<c>&lt;&lt;&lt;&lt;&lt;&lt;&lt; ours … ||||||| base … ======= … &gt;&gt;&gt;&gt;&gt;&gt;&gt; theirs</c>).
/// Assembles the final text once all conflicts are resolved.
/// </summary>
public sealed class MergeDocument
{
    private MergeDocument(IReadOnlyList<MergeChunk> chunks, bool endsWithNewline)
    {
        Chunks = chunks;
        EndsWithNewline = endsWithNewline;
    }

    public IReadOnlyList<MergeChunk> Chunks { get; }

    /// <summary>Whether the file ended with a newline; preserve its original state.</summary>
    public bool EndsWithNewline { get; }

    public IEnumerable<MergeChunk> Conflicts => Chunks.Where(c => c.IsConflict);
    public int UnresolvedCount => Conflicts.Count(c => c.Resolution == MergeResolution.Unresolved);

    public static MergeDocument Parse(string merged)
    {
        var text = merged.Replace("\r\n", "\n");
        var endsWithNewline = text.EndsWith('\n');
        if (endsWithNewline) text = text[..^1];
        var lines = text.Length == 0 ? [] : text.Split('\n');

        var chunks = new List<MergeChunk>();
        var stable = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("<<<<<<< ", StringComparison.Ordinal) && lines[i] != "<<<<<<<")
            {
                stable.Add(lines[i]);
                continue;
            }

            // Conflict: ours ends at "|||||||" (or "=======" without diff3), base at "=======", and theirs at ">>>>>>>".
            var ours = new List<string>();
            var baseLines = new List<string>();
            var theirs = new List<string>();
            var section = ours;
            var closed = false;
            var j = i + 1;
            for (; j < lines.Length; j++)
            {
                var line = lines[j];
                if (section == ours && (line.StartsWith("||||||| ", StringComparison.Ordinal) || line == "|||||||")) section = baseLines;
                else if (section != theirs && line == "=======") section = theirs;
                else if (section == theirs && (line.StartsWith(">>>>>>> ", StringComparison.Ordinal) || line == ">>>>>>>"))
                {
                    closed = true;
                    break;
                }
                else section.Add(line);
            }
            if (!closed)
            {
                // An unclosed marker is ordinary file content rather than a conflict.
                stable.Add(lines[i]);
                continue;
            }
            if (stable.Count > 0)
            {
                chunks.Add(new MergeChunk(stable.ToList()));
                stable.Clear();
            }
            chunks.Add(new MergeChunk(ours, baseLines, theirs));
            i = j;
        }
        if (stable.Count > 0) chunks.Add(new MergeChunk(stable.ToList()));
        return new MergeDocument(chunks, endsWithNewline);
    }

    /// <summary>The final text with the required line endings; null while conflicts remain unresolved.</summary>
    public string? Result(string lineEnding)
    {
        if (UnresolvedCount > 0) return null;
        var lines = Chunks.SelectMany(c => c.ResultLines!).ToList();
        var text = new StringBuilder(string.Join(lineEnding, lines));
        if (EndsWithNewline && lines.Count > 0) text.Append(lineEnding);
        return text.ToString();
    }
}
