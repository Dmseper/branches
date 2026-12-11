using System.Text;

namespace Branches.App.Git;

internal readonly record struct CommitIndexEntry(string Mode, string ObjectId)
{
    public bool IsDeleted => Mode == "000000";
}

internal readonly record struct CommitIndexChange(string Path, CommitIndexEntry Before, CommitIndexEntry After);

internal readonly record struct CommitIndexStatus(CommitIndexEntry Entry, char Flag);

internal static class CommitIndexEntries
{
    internal static IEnumerable<CommitIndexChange> ReadChanges(string output)
    {
        var fields = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + 1 < fields.Length; i += 2)
        {
            var header = fields[i].Split(' ');
            if (header.Length != 5 || !header[0].StartsWith(':') || header[4] == "U") continue;
            yield return new CommitIndexChange(fields[i + 1], new(header[0][1..], header[2]), new(header[1], header[3]));
        }
    }

    internal static Dictionary<string, CommitIndexStatus> ReadStageIndex(string output)
    {
        var entries = new Dictionary<string, CommitIndexStatus>(StringComparer.Ordinal);
        foreach (var record in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = record.IndexOf('\t');
            if (tab < 0) continue;
            var path = record[(tab + 1)..];
            var header = record[..tab].Split(' ');
            if (header.Length == 4 && header[0].Length == 1)
                entries[path] = header[3] == "0" ? new(new(header[1], header[2]), header[0][0]) : default;
        }
        return entries;
    }

    internal static Dictionary<string, CommitIndexStatus> ReadCheckoutIndex(string output)
    {
        var entries = ReadStageIndex(output);
        // ls-files emits each conflict in stage order. Git uses the first stage's mode when it
        // forcibly removes the path, including gitlinks present only in the index.
        foreach (var record in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = record.IndexOf('\t');
            if (separator < 0) continue;
            var path = record[(separator + 1)..];
            if (!entries.TryGetValue(path, out var existing) || existing.Entry.Mode is not null) continue;
            var header = record[..separator].Split(' ');
            if (header.Length == 4 && header[0].Length == 1 && header[3] is "1" or "2" or "3")
                entries[path] = new(new(header[1], header[2]), 'M');
        }
        return entries;
    }

    internal static string WriteUpdates(IEnumerable<(string Path, CommitIndexEntry Entry)> updates)
    {
        var commands = new StringBuilder();
        // File/directory transitions require removals to precede additions.
        foreach (var (path, entry) in updates.OrderByDescending(update => update.Entry.IsDeleted))
            commands.Append(entry.Mode).Append(' ').Append(entry.ObjectId).Append('\t').Append(path).Append('\0');
        return commands.ToString();
    }
}
