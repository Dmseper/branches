namespace Branches.App.Git;

internal static class GitRecords
{
    /// <summary>Removes the one LF that Git appends to a path record.</summary>
    internal static string RemoveFinalLineFeed(string output) => output.EndsWith('\n') ? output[..^1] : output;

    /// <summary>Reads records with a fixed number of NUL-terminated fields, including empty fields.</summary>
    internal static IEnumerable<string[]> Read(string output, int fieldCount)
    {
        var fields = output.Split('\0');
        for (var start = 0; start + fieldCount < fields.Length; start += fieldCount)
            yield return fields[start..(start + fieldCount)];
    }
}
