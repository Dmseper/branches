using Branches.App.Localization;
using Branches.App.Services;

namespace Branches.App.ViewModels;

public sealed record QuestionGroup(string? Path, string Label, bool Expanded);
public sealed record MoreQuestionLists(string? Path);

public sealed partial class QuestionHistoryViewModel
{
    private const int PreviewCount = 5;
    private readonly HashSet<string?> _collapsed = new(PathUtil.Comparer);
    private readonly HashSet<string?> _expanded = new(PathUtil.Comparer);

    public string? ProjectPath { get; private set; }
    public QuestionListViewModel? SelectedRow => Current is not null && NavigationRows.Contains(Current) ? Current : null;
    public IReadOnlyList<object> NavigationRows { get; private set; } = [];

    internal static string ProjectLabel(string? path)
    {
        if (path is null) return L.T("questions.noProject");
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return name.Length == 0 ? path : name;
    }

    internal void SelectProject(string? path)
    {
        ProjectPath = path;
        RefreshGroups(Current);
    }

    internal void AssignToProject(QuestionListViewModel list, string path)
    {
        if (!_lists.Contains(list)) return;
        list.AssignProject(path);
        RefreshGroups(list);
    }

    internal void ToggleGroup(QuestionGroup group)
    {
        if (!_collapsed.Remove(group.Path)) _collapsed.Add(group.Path);
        RefreshGroups();
    }

    internal void ShowMore(string? path)
    {
        _expanded.Add(path);
        RefreshGroups();
    }

    internal void RefreshGroups(QuestionListViewModel? reveal = null)
    {
        var groups = VisibleLists.GroupBy(list => list.ProjectPath, PathUtil.Comparer)
            .OrderBy(group => group.Key is null ? 2 : PathUtil.Comparer.Equals(group.Key, ProjectPath) ? 0 : 1)
            .ThenByDescending(group => group.Max(list => list.UpdatedAt)).ToList();
        var duplicateNames = groups.Select(group => group.First().ProjectName)
            .GroupBy(name => name).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
        var rows = new List<object>();
        foreach (var group in groups)
        {
            var path = group.Key;
            var lists = group.OrderByDescending(list => list.UpdatedAt).ToList();
            var name = lists[0].ProjectName;
            if (path is not null && duplicateNames.Contains(name)) name = path;
            if (reveal is not null && group.Contains(reveal))
            {
                _collapsed.Remove(path);
                if (lists.IndexOf(reveal) >= PreviewCount) _expanded.Add(path);
            }
            var open = !_collapsed.Contains(path);
            rows.Add(new QuestionGroup(path, name, open));
            if (!open) continue;
            var count = _expanded.Contains(path) ? lists.Count : Math.Min(PreviewCount, lists.Count);
            rows.AddRange(lists.Take(count));
            if (count < lists.Count) rows.Add(new MoreQuestionLists(path));
        }
        NavigationRows = rows;
        OnPropertyChanged(nameof(NavigationRows));
        OnPropertyChanged(nameof(SelectedRow));
    }
}
