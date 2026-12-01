using Branches.App.Models;

namespace Branches.App.ViewModels;

internal sealed record FileLineChange(DiffHunk? Text = null, DiffHunk? Before = null, DiffHunk? After = null, bool IsModified = false);

internal static class FileLineChanges
{
    internal static Dictionary<int, FileLineChange> FromDiff(DiffDocument diff, IReadOnlyList<string> lines)
    {
        if (diff.IsBinary || diff.IsTooLarge) return [];
        var markers = new Dictionary<int, FileLineChange>();
        foreach (var hunk in diff.Hunks)
        {
            var hasDeletion = hunk.Lines.Any(line => line.Kind == DiffLineKind.Removed);
            var hasAddition = false;
            foreach (var line in hunk.Lines)
            {
                if (line.NewNumber is not { } number) continue;
                // The file may have changed between reading it and running Git. Verify the hunk against the preview.
                var text = number == 1 && line.Text.StartsWith('\uFEFF') ? line.Text[1..] : line.Text;
                if (number < 1 || number > lines.Count || lines[number - 1] != text) return [];
                if (line.Kind != DiffLineKind.Added) continue;
                markers[number] = At(number) with { Text = hunk, IsModified = hasDeletion };
                hasAddition = true;
            }

            if (!hasDeletion || hasAddition) continue;
            // In a context-free deletion hunk, +N,0 points to the last surviving line before the gap.
            if (hunk.NewStart < 0 || hunk.NewStart > lines.Count) return [];
            if (hunk.NewStart == lines.Count) markers[hunk.NewStart] = At(hunk.NewStart) with { After = hunk };
            else markers[hunk.NewStart + 1] = At(hunk.NewStart + 1) with { Before = hunk };
        }
        return markers;

        FileLineChange At(int number) => markers.GetValueOrDefault(number) ?? new();
    }
}
