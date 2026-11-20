using Branches.App.Services;

namespace Branches.App.ViewModels;

internal static class ProjectFileRows
{
    internal static List<ProjectFileNodeViewModel> Visible(ProjectFileNodeViewModel? root)
    {
        var rows = new List<ProjectFileNodeViewModel>();
        if (root is null) return rows;

        var pending = new Stack<ProjectFileNodeViewModel>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            rows.Add(node);
            if (!node.IsExpanded) continue;
            for (var i = node.Children.Count - 1; i >= 0; i--) pending.Push(node.Children[i]);
        }
        return rows;
    }

    internal static HashSet<ProjectFileNodeViewModel> ReloadableFolders(ProjectFileNodeViewModel root)
    {
        var loaded = new HashSet<ProjectFileNodeViewModel>();
        var pending = new Stack<ProjectFileNodeViewModel>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            if (node.IsLoaded || node.IsExpanded) loaded.Add(node);
            foreach (var child in node.Children)
                if (child.CanExpand) pending.Push(child);
        }
        return loaded;
    }

    internal static int CompareSearchRows(ProjectFileNodeViewModel left, ProjectFileNodeViewModel right)
    {
        var name = StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
        return name != 0 ? name : PathUtil.SortComparer.Compare(left.Entry.RelativePath, right.Entry.RelativePath);
    }

    internal static List<ProjectFileNodeViewModel> SortSearchRows(IEnumerable<ProjectFileNodeViewModel> rows)
    {
        var sorted = rows.ToList();
        sorted.Sort(CompareSearchRows);
        return sorted;
    }

    internal static List<ProjectFileNodeViewModel> MergeSortedSearchRows(
        IReadOnlyList<ProjectFileNodeViewModel> rows, IReadOnlyList<ProjectFileNodeViewModel> batch)
    {
        var merged = new List<ProjectFileNodeViewModel>(rows.Count + batch.Count);
        int existing = 0, added = 0;
        while (existing < rows.Count && added < batch.Count)
        {
            if (CompareSearchRows(rows[existing], batch[added]) <= 0) merged.Add(rows[existing++]);
            else merged.Add(batch[added++]);
        }
        while (existing < rows.Count) merged.Add(rows[existing++]);
        while (added < batch.Count) merged.Add(batch[added++]);
        return merged;
    }
}
