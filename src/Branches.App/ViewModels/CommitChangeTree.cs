using Branches.App.Models;

namespace Branches.App.ViewModels;

/// <summary>Builds disconnected rows from repository changes and saved check states.</summary>
internal static class CommitChangeTree
{
    internal static List<ChangeNodeViewModel> Build(
        IReadOnlyList<(ProjectMember Member, IReadOnlyList<WorkingChange> Changes)> results, bool project,
        IReadOnlyDictionary<string, bool?> savedChecks, IReadOnlySet<string> partialKeys,
        Func<WorkingChangeGroup, string> groupTitle, Func<long, string> formatCount)
    {
        // As in IDEA: sections at the top, repositories within each section in a project, and files inside repositories.
        var nodes = new List<ChangeNodeViewModel>();
        foreach (var group in new[] { WorkingChangeGroup.Conflicts, WorkingChangeGroup.Changes, WorkingChangeGroup.Unversioned })
        {
            var perRepository = results
                .Select(r => (r.Member, Files: r.Changes.Where(c => c.Group == group).ToList()))
                .Where(r => r.Files.Count > 0)
                .ToList();
            if (perRepository.Count == 0) continue;
            var section = new ChangeNodeViewModel(groupTitle(group), null, null, "", null, false, "section|" + group)
            {
                CountText = formatCount(perRepository.Sum(r => r.Files.Count)),
                IsBold = group == WorkingChangeGroup.Changes
            };
            foreach (var (member, files) in perRepository)
            {
                var parent = section;
                if (project)
                {
                    parent = new ChangeNodeViewModel(member.Name, null, null, member.Path, section, false, member.Path + "|" + group)
                    {
                        CountText = formatCount(files.Count),
                        RepositoryBrush = member.Brush,
                        Branch = member.CurrentBranch
                    };
                    section.Children.Add(parent);
                }
                foreach (var change in files)
                {
                    var key = member.Path + "|" + change.Path;
                    // New files are excluded from commits by default, as are conflicted files (which must be resolved first).
                    var initial = savedChecks.TryGetValue(key, out var saved) ? saved : group == WorkingChangeGroup.Changes;
                    if (initial is null && !partialKeys.Contains(key)) initial = true;
                    // File directory relative to the project root: include the repository name in a project, as in IDEA.
                    var directory = project ? (change.Directory.Length == 0 ? member.Name : member.Name + "/" + change.Directory) : change.Directory;
                    var secondary = change.OldPath is { } old ? $"← {old}" : directory;
                    parent.Children.Add(new ChangeNodeViewModel(change.FileName, secondary, change, member.Path, parent, initial));
                }
                if (!ReferenceEquals(parent, section))
                    parent.RecomputeFromChildren();
            }
            section.RecomputeFromChildren();
            nodes.Add(section);
        }

        return nodes;
    }
}
