using Branches.App.Models;

namespace Branches.App.Git;

internal static class CommitCommands
{
    internal static List<string> UnselectedStagedPaths(IEnumerable<WorkingChange> changes, CommitSelection selection)
    {
        var chosen = selection.WholeFiles.Select(file => file.Path)
            .Concat(selection.PartialFiles.Select(partial => partial.File.Path))
            .ToHashSet(StringComparer.Ordinal);
        return PathsIncludingRenameSources(changes.Where(change => change.IsStaged && !chosen.Contains(change.Path))).ToList();
    }

    internal static List<string> UntrackedPaths(CommitSelection selection) =>
        selection.WholeFiles.Where(file => file.IsUntracked).Select(file => file.Path).ToList();

    internal static IReadOnlyList<string> BuildCommitArguments(CommitSelection selection, string messageFile, bool amend)
    {
        var args = new List<string> { "--literal-pathspecs", "commit", "--cleanup=whitespace", "-F", messageFile };
        if (amend) args.Add("--amend");

        var whole = PathsIncludingRenameSources(selection.WholeFiles.Where(file => !file.IsUntracked)).ToList();
        if (whole.Count > 0)
        {
            args.Add("--include");
            args.Add("--");
            args.AddRange(whole);
        }
        return args;
    }

    internal static IEnumerable<string> PathsIncludingRenameSources(IEnumerable<WorkingChange> files) =>
        files.SelectMany(file => file.OldPath is { } old ? new[] { file.Path, old } : [file.Path]);
}
