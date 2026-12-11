using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.App.ViewModels;

internal sealed record CommitPartialSelection(IReadOnlyCollection<int> Hunks, string? Fingerprint);

internal static class CommitSelectionBuilder
{
    internal static async Task<IReadOnlyList<(string RepositoryPath, CommitSelection Selection)>> BuildAsync(
        IGitCommitReader git, IEnumerable<ChangeNodeViewModel> files,
        IReadOnlyDictionary<string, CommitPartialSelection> partialSelections, CancellationToken cancellationToken)
    {
        var result = new List<(string, CommitSelection)>();
        foreach (var repository in files.Where(file => file.IsChecked != false).GroupBy(file => file.RepositoryPath))
        {
            var whole = new List<WorkingChange>();
            var partial = new List<(WorkingChange, byte[])>();
            foreach (var file in repository)
            {
                var change = file.Change!;
                if (file.IsChecked == true)
                {
                    whole.Add(change);
                    continue;
                }

                if (!partialSelections.TryGetValue(file.Key, out var selection) || selection.Fingerprint is null)
                    throw Outdated(change);
                var raw = await git.GetWorkingFilePatchAsync(repository.Key, change.Path, cancellationToken);
                if (BuildPartialPatch(change, raw, selection) is { } patch) partial.Add((change, patch));
            }
            result.Add((repository.Key, new CommitSelection(whole, partial)));
        }
        return result;
    }

    private static byte[]? BuildPartialPatch(WorkingChange change, byte[] raw, CommitPartialSelection selection)
    {
        if (PatchBuilder.Fingerprint(raw) != selection.Fingerprint) throw Outdated(change);
        return PatchBuilder.Build(raw, selection.Hunks);
    }

    private static InvalidOperationException Outdated(WorkingChange change) =>
        new(L.T("changes.partialOutdated", change.Path));
}
