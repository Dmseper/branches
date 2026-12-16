using System.Collections.ObjectModel;
using Avalonia.Media;
using Branches.App.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using Branches.App.Localization;

namespace Branches.App.ViewModels;

public partial class BranchNodeViewModel : ObservableObject, ITreeRow
{
    public BranchNodeViewModel(string title, BranchInfo? branch = null, string key = "", IReadOnlyList<BranchInfo>? branches = null)
    {
        Title = title;
        Branches = branches ?? (branch is null ? [] : [branch]);
        // The node's primary branch is the one current in at least one repository, or the first branch otherwise.
        Branch = branch is null ? null : Branches.FirstOrDefault(b => b.IsCurrent) ?? branch;
        Key = key;
    }

    /// <summary>Stable node ID used to restore selection and expansion after rebuilding the tree.</summary>
    public string Key { get; }
    public string Title { get; }
    public BranchInfo? Branch { get; }

    /// <summary>Same-named branches from all project repositories combined in this node; one branch in normal mode.</summary>
    public IReadOnlyList<BranchInfo> Branches { get; }

    IReadOnlyList<ITreeRow> ITreeRow.Children => Children;
    public ITreeRow? Parent { get; set; }
    public int Depth => Parent is null ? 0 : Parent.Depth + 1;
    public bool CanExpand => Children.Count > 0;

    public ObservableCollection<BranchNodeViewModel> Children { get; } = [];
    /// <summary>Root section (Favorites, Local Branches, Remote Branches).</summary>
    public bool IsRoot { get; init; }
    /// <summary>Special HEAD (current branch) node: selecting it shows the repository's current checkout in the log.</summary>
    public bool IsHead { get; init; }

    /// <summary>Repository node in Group by repositories mode.</summary>
    public bool IsRepositoryGroup => RepositoryBrush is not null && Branch is null;

    /// <summary>Colored repository square for a repository node.</summary>
    public IBrush? RepositoryBrush { get; init; }

    /// <summary>Label "(svk-digital-backend, vue)": project repositories containing the branch, if it is not in all of them.</summary>
    public string RepositoryLabel { get; init; } = "";
    public bool HasRepositoryLabel => RepositoryLabel.Length > 0;

    /// <summary>Current branch icon color: the repository where it is current (standard green in normal mode).</summary>
    public IBrush? CurrentBrush { get; init; }
    public bool HasCurrentBrush => CurrentBrush is not null && IsCurrent;

    /// <summary>HEAD node tooltip in a project: current branches of all repositories.</summary>
    public string? HeadToolTip { get; init; }

    public bool IsPlainRoot => IsRoot && !IsRepositoryGroup;
    public bool IsSubGroup => IsGroup && !IsRoot && !IsHead && !IsRepositoryGroup;
    public bool IsRegularLocal => IsLocal && !IsCurrent;
    public bool IsTag => Branch?.Kind == BranchKind.Tag;
    public bool IsBranch => Branch is not null;
    public bool IsGroup => Branch is null;

    /// <summary>Current in at least one repository.</summary>
    public bool IsCurrent => Branches.Any(b => b.IsCurrent);

    /// <summary>Current in every repository where it exists: there is nowhere to check out.</summary>
    public bool IsCurrentEverywhere => Branches.Count > 0 && Branches.All(b => b.IsCurrent);

    public bool IsLocal => Branch?.Kind == BranchKind.Local;
    public bool IsRemote => Branch?.Kind == BranchKind.Remote;
    public bool ShowDefaultCurrentIcon => IsCurrent && CurrentBrush is null;
    public string? Upstream => Branch?.Upstream;

    public string SyncLabel
    {
        get
        {
            if (Branch is null) return "";
            if (Branches.Any(b => b.IsGone)) return L.T("branchTree.upstreamDeleted");
            var ahead = Branches.Sum(b => b.Ahead);
            var behind = Branches.Sum(b => b.Behind);
            return (ahead, behind) switch
            {
                ( > 0, > 0) => $"↑{ahead} ↓{behind}",
                ( > 0, _) => $"↑{ahead}",
                (_, > 0) => $"↓{behind}",
                _ => ""
            };
        }
    }

    public bool HasSync => SyncLabel.Length > 0;

    public bool IsInOtherWorktree => Branch is { IsCurrent: false, WorktreePath: not null };

    public string WorktreeLabel => Branch?.WorktreePath is { } path && !Branch.IsCurrent
        ? "⧉ " + System.IO.Path.GetFileName(path.TrimEnd('/', '\\'))
        : "";

    public string? ToolTipText
    {
        get
        {
            if (HeadToolTip is not null) return HeadToolTip;
            if (Branch is null) return null;
            var lines = new List<string>();
            foreach (var branch in Branches)
            {
                var prefix = Branches.Count > 1 || HasRepositoryLabel ? RepositoryName(branch) + ": " : "";
                if (Branches.Count > 1 || HasRepositoryLabel) lines.Add(prefix + (branch.IsCurrent ? L.T("branchTree.current") : branch.Kind == BranchKind.Local ? L.T("branchTree.local") : L.T("branchTree.present")));
                if (branch.Upstream is not null)
                    lines.Add(prefix + (branch.IsGone ? L.T("branchTree.upstreamDeletedServer", branch.Upstream) : $"Upstream: {branch.Upstream}"));
                if (branch.Ahead > 0) lines.Add(prefix + L.T("branchTree.aheadUpstream", branch.Ahead));
                if (branch.Behind > 0) lines.Add(prefix + L.T("branchTree.behindUpstream", branch.Behind));
                if (branch.WorktreePath is { } path && !branch.IsCurrent) lines.Add(prefix + L.T("branchTree.checkedOutAnotherWorktree", path));
            }
            return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines.Distinct());
        }
    }

    private static string RepositoryName(BranchInfo branch) =>
        branch.Repository is { } path ? System.IO.Path.GetFileName(path.TrimEnd('/', '\\')) : "";

    [ObservableProperty]
    private bool isFavorite;

    [ObservableProperty]
    private bool isExpanded;
}
