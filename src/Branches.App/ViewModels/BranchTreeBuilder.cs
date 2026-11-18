using Avalonia.Media;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.App.ViewModels;

internal sealed class BranchTreeBuilder(IReadOnlyList<ProjectMember> members, bool groupByDirectory, bool groupByRepository)
{
    private readonly List<ProjectMember> _loaded = members.Where(member => member.State is not null).ToList();
    private bool IsMultiRepository => members.Count > 1;

    public static string FavoriteKey(BranchInfo branch) => $"{branch.Kind}:{branch.Name}";

    public IReadOnlyList<BranchNodeViewModel> Build(HashSet<string> favorites, string query)
    {
        if (_loaded.Count == 0) return [];
        var loaded = _loaded;
        var searching = query.Length > 0;
        var roots = new List<BranchNodeViewModel>();
        bool Matches(BranchInfo b) => !searching || b.Name.Contains(query, StringComparison.OrdinalIgnoreCase);

        if (!searching && loaded.Any(m => m.State!.HasCommits)) roots.Add(NewHeadNode(loaded));

        if (IsMultiRepository && groupByRepository)
        {
            // Group by repositories: each repository has its own tree; branches are not combined.
            foreach (var member in loaded)
            {
                var key = "M:" + member.Name;
                var memberRoot = NewGroup(key, $"{member.Name}  ·  {member.CurrentLabel}", 0, searching, brush: member.Brush);
                var groups = member.State!.Branches.Where(Matches).Select(b => (IReadOnlyList<BranchInfo>)[b]).ToList();
                AddBranchSection(memberRoot.Children, key + "/L", L.T("common.localBranches"), groups.Where(g => g[0].Kind == BranchKind.Local), favorites, searching, 1);
                AddBranchSection(memberRoot.Children, key + "/R", L.T("common.remoteBranches"), groups.Where(g => g[0].Kind == BranchKind.Remote), favorites, searching, 1);
                AddBranchSection(memberRoot.Children, key + "/T", L.T("common.tags"), groups.Where(g => g[0].Kind == BranchKind.Tag), favorites, searching, 1, expandedByDefault: false);
                if (memberRoot.Children.Count > 0 || !searching) roots.Add(memberRoot);
            }
        }
        else
        {
            // Same-named branches in different repositories share a node (as in IDEA: "SVK-362 (backend, vue)").
            var groups = loaded.SelectMany(m => m.State!.Branches).Where(Matches)
                .GroupBy(b => (b.Kind, b.Name))
                .Select(g => (IReadOnlyList<BranchInfo>)g.ToList())
                .ToList();

            var favoriteGroups = groups.Where(g => favorites.Contains(FavoriteKey(g[0]))).OrderBy(g => g[0].Name).ToList();
            if (favoriteGroups.Count > 0)
            {
                var root = NewGroup("F", L.T("project.favorites"), 0, searching);
                foreach (var group in favoriteGroups) root.Children.Add(NewBranchNode("F", group, group[0].Name, favorites));
                roots.Add(root);
            }

            AddBranchSection(roots, "L", L.T("common.localBranches"), groups.Where(g => g[0].Kind == BranchKind.Local), favorites, searching, 0);
            AddBranchSection(roots, "R", L.T("common.remoteBranches"), groups.Where(g => g[0].Kind == BranchKind.Remote), favorites, searching, 0);
            // There may be hundreds of tags, so collapse the section by default.
            AddBranchSection(roots, "T", L.T("common.tags"), groups.Where(g => g[0].Kind == BranchKind.Tag), favorites, searching, 0, expandedByDefault: false);
        }
        return roots;
    }

    private BranchNodeViewModel NewHeadNode(List<ProjectMember> loaded)
    {
        if (loaded.Count == 1) return new BranchNodeViewModel(L.T("project.headCurrentBranch"), key: "HEAD") { IsHead = true };
        return new BranchNodeViewModel(L.T("project.headCurrentBranches"), key: "HEAD")
        {
            IsHead = true,
            HeadToolTip = string.Join(Environment.NewLine, loaded.Select(m => $"{m.Name}: {m.CurrentLabel}"))
        };
    }

    private void AddBranchSection(ICollection<BranchNodeViewModel> target, string rootKey, string title, IEnumerable<IReadOnlyList<BranchInfo>> groups,
        HashSet<string> favorites, bool searching, int depth, bool expandedByDefault = true)
    {
        var list = groups.OrderByDescending(g => g.Any(b => b.IsCurrent)).ThenBy(g => g[0].Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) return;
        var root = NewGroup(rootKey, title, depth, searching, expandedByDefault, section: true);
        foreach (var group in list) InsertHierarchical(root, rootKey, group, favorites, searching, depth);
        target.Add(root);
    }

    private void InsertHierarchical(BranchNodeViewModel root, string rootKey, IReadOnlyList<BranchInfo> group, HashSet<string> favorites, bool searching, int depth)
    {
        var name = group[0].Name;
        var parts = groupByDirectory ? name.Split('/') : [name];
        var current = root;
        var key = rootKey;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            key += "/" + parts[i];
            var part = parts[i];
            var child = current.Children.FirstOrDefault(c => c.IsGroup && c.Title == part);
            if (child is null)
            {
                child = NewGroup(key, part, depth + i + 1, searching);
                current.Children.Add(child);
            }
            current = child;
        }
        current.Children.Add(NewBranchNode(rootKey, group, parts[^1], favorites));
    }

    private BranchNodeViewModel NewGroup(string key, string title, int depth, bool searching, bool expandedByDefault = true, IBrush? brush = null, bool section = false)
    {
        var node = new BranchNodeViewModel(title, key: key)
        {
            IsRoot = depth == 0,
            RepositoryBrush = brush,
            // Expand everything during search so matching branches are not hidden in collapsed groups.
            // Expand sections (including those within repositories); collapse nested branch folders.
            IsExpanded = searching || (depth == 0 || section) && expandedByDefault || brush is not null
        };
        return node;
    }

    private BranchNodeViewModel NewBranchNode(string rootKey, IReadOnlyList<BranchInfo> group, string title, HashSet<string> favorites)
    {
        var primary = group[0];
        var label = "";
        IBrush? currentBrush = null;
        if (IsMultiRepository)
        {
            var names = group.Select(b => MemberOf(b.Repository)?.Name).OfType<string>().ToList();
            // If a branch exists in every repository, listing them is unnecessary, as in IDEA.
            // When grouped by repository, the branch already appears below its repository.
            if (!groupByRepository && names.Count < _loaded.Count) label = "(" + string.Join(", ", names) + ")";
            currentBrush = group.Where(b => b.IsCurrent).Select(b => MemberOf(b.Repository)?.Brush).FirstOrDefault(b => b is not null);
        }

        return new BranchNodeViewModel(title, primary, $"{rootKey}|{primary.Kind}|{primary.Name}", group)
        {
            IsFavorite = favorites.Contains(FavoriteKey(primary)),
            RepositoryLabel = label,
            CurrentBrush = currentBrush
        };
    }

    private ProjectMember? MemberOf(string? path) => path is null
        ? members.FirstOrDefault()
        : members.FirstOrDefault(member => PathUtil.Same(member.Path, path));
}
