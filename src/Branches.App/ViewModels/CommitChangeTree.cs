using System.Collections.ObjectModel;
using Branches.App.Models;

namespace Branches.App.ViewModels;

/// <summary>Builds and reconciles rows from repository changes and saved check states.</summary>
internal static class CommitChangeTree
{
    internal static bool HasSameRows(IReadOnlyList<ChangeNodeViewModel> current, IReadOnlyList<ChangeNodeViewModel> incoming)
    {
        if (current.Count != incoming.Count) return false;
        for (var i = 0; i < current.Count; i++)
        {
            var row = current[i];
            var next = incoming[i];
            if (row.Key != next.Key || row.Change != next.Change || row.Title != next.Title || row.SecondaryText != next.SecondaryText ||
                row.CountText != next.CountText || row.Branch != next.Branch || row.RepositoryBrush != next.RepositoryBrush ||
                row.IsBold != next.IsBold || row.IsChecked != next.IsChecked || !HasSameRows(row.Children, next.Children)) return false;
        }
        return true;
    }

    internal static List<ChangeNodeViewModel> Build(
        IReadOnlyList<(ProjectMember Member, IReadOnlyList<WorkingChange> Changes)> results, bool project,
        IReadOnlyDictionary<string, ChangeNodeViewModel> existing, IReadOnlySet<string> partialKeys,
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
                    var key = ChangeNodeViewModel.FileKey(member.Path, change);
                    // New files are excluded from commits by default, as are conflicted files (which must be resolved first).
                    var initial = existing.TryGetValue(key, out var file) ? file.IsChecked : group == WorkingChangeGroup.Changes;
                    if (initial is null && !partialKeys.Contains(key)) initial = true;
                    // File directory relative to the project root: include the repository name in a project, as in IDEA.
                    var directory = project ? (change.Directory.Length == 0 ? member.Name : member.Name + "/" + change.Directory) : change.Directory;
                    var secondary = change.OldPath is { } old ? $"← {old}" : directory;
                    parent.Children.Add(file is not null && file.Change == change &&
                        file.SecondaryText == secondary && file.IsChecked == initial
                        ? file : new ChangeNodeViewModel(change.FileName, secondary, change, member.Path, parent, initial, key));
                }
                if (!ReferenceEquals(parent, section))
                    parent.RecomputeFromChildren();
            }
            section.RecomputeFromChildren();
            nodes.Add(section);
        }

        return nodes;
    }

    // Keep group identity, expansion and bindings. Attach reused files only after the comparison.
    internal static void Merge(ObservableCollection<ChangeNodeViewModel> current, IList<ChangeNodeViewModel> incoming,
        ChangeNodeViewModel? parent = null)
    {
        var groups = current.Where(n => !n.IsFile).ToDictionary(n => n.Key);
        for (int i = 0; i < incoming.Count; i++)
        {
            var next = incoming[i];
            if (!next.IsFile && groups.TryGetValue(next.Key, out var group))
            {
                next.IsExpanded = group.IsExpanded;
                if (group.Title == next.Title && group.RepositoryBrush == next.RepositoryBrush && group.Branch == next.Branch)
                {
                    group.CountText = next.CountText;
                    Merge(group.Children, next.Children, group);
                    group.RecomputeFromChildren();
                    incoming[i] = group;
                    continue;
                }
            }
            Attach(next, parent);
        }
        Sync(current, incoming);
    }

    private static void Attach(ChangeNodeViewModel node, ChangeNodeViewModel? parent)
    {
        node.Parent = parent;
        foreach (var child in node.Children) Attach(child, node);
    }

    internal static void Sync(ObservableCollection<ChangeNodeViewModel> current, IList<ChangeNodeViewModel> incoming)
    {
        if (current.Count == 0 && current is BulkObservableCollection<ChangeNodeViewModel> rows)
        {
            rows.AddRange(incoming.ToList());
            return;
        }
        var retained = incoming.ToHashSet();
        for (var i = current.Count - 1; i >= 0; i--)
            if (!retained.Contains(current[i])) current.RemoveAt(i);
        var present = current.ToHashSet();
        for (var i = 0; i < incoming.Count; i++)
        {
            var row = incoming[i];
            if (i < current.Count && current[i] == row) continue;
            if (present.Contains(row)) current.Move(current.IndexOf(row), i);
            else current.Insert(i, row);
        }
    }
}
