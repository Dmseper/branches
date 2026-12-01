using Avalonia;
using Avalonia.Media;
using Branches.App.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using Branches.App.Localization;

namespace Branches.App.ViewModels;

public enum WidgetItemKind { Separator, Section, Folder, Action, Repository, Branch }

/// <summary>A branch widget row: separator, section, remote-branch folder, action, repository, or branch.</summary>
public sealed partial class WidgetItem : ObservableObject
{
    public WidgetItemKind Kind { get; init; }
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Gesture { get; init; } = "";
    public int Level { get; init; }
    public Thickness Indent => new(Level * 16, 0, 0, 0);

    /// <summary>Action ID ("update", "push", "newBranch", "checkoutRevision", or a branch action such as "branch:Merge").</summary>
    public string? ActionId { get; init; }

    /// <summary>Section or folder key used for collapsing.</summary>
    public string? SectionKey { get; init; }

    public BranchNodeViewModel? Node { get; init; }
    public ProjectMember? Member { get; init; }

    public Geometry? Icon { get; init; }
    public IBrush? IconBrush { get; init; }
    public IBrush? IconFill { get; init; }

    /// <summary>Repository square color.</summary>
    public IBrush? RepositoryBrush { get; init; }

    public bool IsEnabled { get; init; } = true;
    public bool IsCurrent { get; init; }

    [ObservableProperty]
    private bool isExpanded = true;

    public bool IsSeparator => Kind == WidgetItemKind.Separator;
    public bool IsSection => Kind == WidgetItemKind.Section;
    public bool IsFolder => Kind == WidgetItemKind.Folder;
    public bool IsCollapsible => Kind is WidgetItemKind.Section or WidgetItemKind.Folder;
    public bool IsRow => Kind is WidgetItemKind.Action or WidgetItemKind.Repository or WidgetItemKind.Branch or WidgetItemKind.Folder;
    public bool IsRepository => Kind == WidgetItemKind.Repository;
    public bool IsBranch => Kind == WidgetItemKind.Branch;
    public bool HasIcon => Icon is not null;
    public bool HasDetail => Detail.Length > 0;
    public bool HasGesture => Gesture.Length > 0;

    /// <summary>Has a submenu (→): a repository's branches or actions for a branch.</summary>
    public bool HasSubmenu => Kind is WidgetItemKind.Repository or WidgetItemKind.Branch;

    /// <summary>Can be selected and activated (separators and unavailable actions cannot).</summary>
    public bool IsSelectable => Kind != WidgetItemKind.Separator && IsEnabled;

    public override string ToString() => Title;
}

/// <summary>Widget builder inputs: repositories, favorites, recent branches, collapsed sections, and keyboard shortcuts.</summary>
public sealed class BranchWidgetContext
{
    public required IReadOnlyList<ProjectMember> Members { get; init; }
    public required Func<BranchInfo, bool> IsFavorite { get; init; }
    public IReadOnlyDictionary<ProjectMember, IReadOnlyList<BranchInfo>> Recent { get; init; } = new Dictionary<ProjectMember, IReadOnlyList<BranchInfo>>();

    /// <summary>Sections toggled by the user: key → collapsed state.</summary>
    public Dictionary<string, bool> Collapsed { get; init; } = [];
    public bool ShowRecent { get; init; } = true;
    public Func<string, string> Gesture { get; init; } = _ => "";
    public bool IsMulti => Members.Count > 1;
}

/// <summary>
/// IDEA-style branch widget contents. Top level: project actions, new branch and tag checkout, then (in a project)
/// repositories with submenus, followed by branches shared by all repositories and each repository's own branches. For a normal repository:
/// recent, local, and remote branches, and tags.
/// </summary>
public static class BranchWidgetBuilder
{
    private static Geometry? Resource(string key) =>
        Application.Current?.TryGetResource(key, null, out var value) == true ? value as Geometry : null;

    private static IBrush? Brush(string key) =>
        Application.Current?.TryGetResource(key, Application.Current.ActualThemeVariant, out var value) == true ? value as IBrush : null;

    public static IReadOnlyList<WidgetItem> Root(BranchWidgetContext context, string query)
    {
        query = query.Trim();
        var items = new List<WidgetItem>
        {
            Action("update", "Update Project…", "IconArrowDown", context.Gesture("update")),
            Action("push", "Push…", "IconArrowUp", context.Gesture("push")),
            Separator(),
            Action("newBranch", L.T("widget.newBranch"), "IconPlus", context.Gesture("newBranch")),
            Action("checkoutRevision", L.T("widget.checkoutTagRevision"), null, ""),
            Separator()
        };
        items = items.Where(i => i.IsSeparator || Matches(i.Title, query)).ToList();

        if (context.IsMulti)
        {
            foreach (var member in context.Members.Where(m => Matches(m.Name, query) || query.Length == 0))
                items.Add(new WidgetItem
                {
                    Kind = WidgetItemKind.Repository,
                    Title = member.Name,
                    Detail = member.CurrentLabel,
                    Member = member,
                    RepositoryBrush = member.Brush
                });
            items.Add(Separator());

            AddCommonAndPerRepository(items, context, query, BranchKind.Local, L.T("widget.commonLocalBranches"), L.T("widget.localBranchesIn"));
            AddCommonAndPerRepository(items, context, query, BranchKind.Remote, L.T("widget.commonRemoteBranches"), L.T("widget.remoteBranchesIn"));
        }
        else if (context.Members.Count == 1)
        {
            AddRepositoryBranches(items, context, context.Members[0], query, inRepository: false);
        }

        return Tidy(items);
    }

    /// <summary>Project repository submenu: its actions and branches.</summary>
    public static IReadOnlyList<WidgetItem> Repository(BranchWidgetContext context, ProjectMember member)
    {
        var items = new List<WidgetItem>
        {
            Action("newBranch", L.T("widget.newBranch"), "IconPlus", context.Gesture("newBranch"), member),
            Action("checkoutRevision", L.T("widget.checkoutTagRevision"), null, "", member),
            Separator()
        };
        AddRepositoryBranches(items, context, member, "", inRepository: true);
        return Tidy(items);
    }

    private static void AddRepositoryBranches(List<WidgetItem> items, BranchWidgetContext context, ProjectMember member, string query, bool inRepository)
    {
        var branches = member.State?.Branches ?? [];
        var key = member.Path + "|";
        // Section labels in a repository submenu include its name: "Local Branches in vue".
        string Title(string plain, string named) => inRepository ? named : plain;
        if (context.ShowRecent && context.Recent.TryGetValue(member, out var recent) && recent.Count > 0)
            AddSection(items, context, key + "recent", Title(L.T("widget.recentBranches"), L.T("widget.recentBranchesIn", member.Name)), recent.Select(b => (IReadOnlyList<BranchInfo>)[b]), query, false, false);
        AddSection(items, context, key + "local", Title(L.T("common.localBranches"), L.T("widget.localBranchesIn", member.Name)),
            branches.Where(b => b.Kind == BranchKind.Local).Select(b => (IReadOnlyList<BranchInfo>)[b]), query, false, false);
        AddSection(items, context, key + "remote", Title(L.T("common.remoteBranches"), L.T("widget.remoteBranchesIn", member.Name)),
            branches.Where(b => b.Kind == BranchKind.Remote).Select(b => (IReadOnlyList<BranchInfo>)[b]), query, false, true);
        AddSection(items, context, key + "tags", Title(L.T("common.tags"), L.T("widget.tagsIn", member.Name)),
            branches.Where(b => b.Kind == BranchKind.Tag).Select(b => (IReadOnlyList<BranchInfo>)[b]), query, true, false);
    }

    private static void AddCommonAndPerRepository(List<WidgetItem> items, BranchWidgetContext context, string query, BranchKind kind, string commonTitle, string perTitle)
    {
        var groups = context.Members.SelectMany(m => m.State?.Branches ?? []).Where(b => b.Kind == kind)
            .GroupBy(b => b.Name).Select(g => (IReadOnlyList<BranchInfo>)g.ToList()).ToList();
        var count = context.Members.Count;
        AddSection(items, context, $"common|{kind}", commonTitle, groups.Where(g => g.Count == count), query, false, kind == BranchKind.Remote);
        foreach (var member in context.Members)
        {
            var own = groups.Where(g => g.Count < count).SelectMany(g => g).Where(b => b.Repository == member.Path).Select(b => (IReadOnlyList<BranchInfo>)[b]);
            AddSection(items, context, $"{member.Path}|{kind}", string.Format(System.Globalization.CultureInfo.InvariantCulture, perTitle, member.Name), own, query, false, kind == BranchKind.Remote);
        }
    }

    private static void AddSection(List<WidgetItem> items, BranchWidgetContext context, string key, string title,
        IEnumerable<IReadOnlyList<BranchInfo>> groups, string query, bool collapsedByDefault, bool groupByRemote)
    {
        var list = groups.Where(g => Matches(g[0].Name, query))
            .OrderByDescending(g => g.Any(b => b.IsCurrent))
            .ThenByDescending(g => context.IsFavorite(g[0]))
            .ThenBy(g => g[0].Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (list.Count == 0) return;

        var searching = query.Length > 0;
        var collapsed = !searching && (context.Collapsed.TryGetValue(key, out var saved) ? saved : collapsedByDefault);
        items.Add(new WidgetItem { Kind = WidgetItemKind.Section, Title = title, SectionKey = key, IsExpanded = !collapsed });
        if (collapsed) return;

        if (!groupByRemote)
        {
            foreach (var group in list) items.Add(BranchItem(context, group, group[0].Name, 1));
            return;
        }

        // Group remote branches by remote folders, as in IDEA: origin → master, dev …
        foreach (var remote in list.GroupBy(g => g[0].Name.Split('/')[0]))
        {
            var folderKey = key + "/" + remote.Key;
            var folderCollapsed = !searching && context.Collapsed.TryGetValue(folderKey, out var folderSaved) && folderSaved;
            items.Add(new WidgetItem
            {
                Kind = WidgetItemKind.Folder, Title = remote.Key, SectionKey = folderKey, Level = 1, IsExpanded = !folderCollapsed,
                Icon = Resource("IconFolder"), IconBrush = Brush("SecondaryTextBrush")
            });
            if (folderCollapsed) continue;
            foreach (var group in remote)
            {
                var name = group[0].Name;
                items.Add(BranchItem(context, group, name.Length > remote.Key.Length + 1 ? name[(remote.Key.Length + 1)..] : name, 2));
            }
        }
    }

    private static WidgetItem BranchItem(BranchWidgetContext context, IReadOnlyList<BranchInfo> group, string title, int level)
    {
        var primary = group.FirstOrDefault(b => b.IsCurrent) ?? group[0];
        var current = group.Any(b => b.IsCurrent);
        var favorite = context.IsFavorite(primary);
        var currentMember = context.Members.FirstOrDefault(m => group.Any(b => b.IsCurrent && b.Repository == m.Path));

        (string Icon, IBrush? Stroke, IBrush? Fill) icon = primary.Kind switch
        {
            _ when current => ("IconTag", context.IsMulti ? currentMember?.Brush : Brush("SuccessBrush"), null),
            BranchKind.Tag => ("IconTag", Brush("StarBrush"), null),
            _ when favorite => ("IconStar", Brush("StarBrush"), Brush("StarBrush")),
            BranchKind.Remote => ("IconBranch", Brush("RemoteBrush"), null),
            _ => ("IconBranch", Brush("AccentBrush"), null)
        };

        var detail = primary.Kind == BranchKind.Local ? primary.Upstream ?? "" : "";
        var ahead = group.Sum(b => b.Ahead);
        var behind = group.Sum(b => b.Behind);
        if (ahead > 0) detail += $" ↑{ahead}";
        if (behind > 0) detail += $" ↓{behind}";

        var node = new BranchNodeViewModel(title, primary, $"widget|{primary.Kind}|{primary.Name}", group) { IsFavorite = favorite };
        return new WidgetItem
        {
            Kind = WidgetItemKind.Branch,
            Title = title,
            Detail = detail.Trim(),
            Level = level,
            Node = node,
            IsCurrent = current,
            Icon = Resource(icon.Icon),
            IconBrush = icon.Stroke,
            IconFill = icon.Fill
        };
    }

    private static WidgetItem Action(string id, string title, string? icon, string gesture, ProjectMember? member = null) => new()
    {
        Kind = WidgetItemKind.Action,
        ActionId = id,
        Title = title,
        Gesture = gesture,
        Member = member,
        Icon = icon is null ? null : Resource(icon),
        IconBrush = Brush("AccentBrush")
    };

    private static WidgetItem Separator() => new() { Kind = WidgetItemKind.Separator };

    private static bool Matches(string text, string query) => query.Length == 0 || text.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>Removes leading, trailing, and consecutive separators.</summary>
    private static IReadOnlyList<WidgetItem> Tidy(List<WidgetItem> items)
    {
        var result = new List<WidgetItem>();
        foreach (var item in items)
        {
            if (item.IsSeparator && (result.Count == 0 || result[^1].IsSeparator)) continue;
            result.Add(item);
        }
        while (result.Count > 0 && result[^1].IsSeparator) result.RemoveAt(result.Count - 1);
        return result;
    }
}
