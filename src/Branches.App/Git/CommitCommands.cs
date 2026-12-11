using Branches.App.Models;

namespace Branches.App.Git;

internal static class CommitCommands
{
    internal static IReadOnlyList<string> WholePathsToStage(CommitSelection selection) =>
        selection.WholeFiles.Where(file => file.Kind != ChangeKind.Deleted)
            .Select(file => file.Path).Distinct(StringComparer.Ordinal).ToList();

    internal static IReadOnlyList<string> WholePathsToDelete(CommitSelection selection) =>
        selection.WholeFiles.Where(file => file.Kind == ChangeKind.Deleted)
            .Select(file => file.Path).Distinct(StringComparer.Ordinal).ToList();

    internal static IReadOnlyList<string> BuildCommitArguments(string messageFile, bool amend)
    {
        var args = new List<string> { "commit", "--cleanup=whitespace", "-F", messageFile };
        if (amend) args.Add("--amend");
        return args;
    }

    internal static IEnumerable<string> PathsIncludingRenameSources(IEnumerable<WorkingChange> files) =>
        files.SelectMany(file => file.OldPath is { } old ? new[] { file.Path, old } : [file.Path]);
}
