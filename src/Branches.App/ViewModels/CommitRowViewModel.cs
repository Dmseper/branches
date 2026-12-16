using System.Globalization;
using Branches.App.Git.Graph;
using Branches.App.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using Branches.App.Localization;

namespace Branches.App.ViewModels;

/// <summary>A reference label on a log row. A local branch and its remote counterpart on the same commit are combined: "origin &amp; main".</summary>
public sealed record RefLabel(string Text, RefKind Kind, bool IsCurrent)
{
    public bool IsLocalBranch => Kind == RefKind.LocalBranch && !IsCurrent;
    public bool IsCurrentBranch => Kind == RefKind.LocalBranch && IsCurrent;
    public bool IsRemoteBranch => Kind == RefKind.RemoteBranch;
    public bool IsTag => Kind == RefKind.Tag;
    public bool IsHead => Kind == RefKind.Head;
}

public static class RefLabels
{
    // A single commit can carry hundreds of refs. Use one text run for unusually long lists.
    public const int ChipLimit = 20;

    public static IReadOnlyList<RefLabel> Build(IReadOnlyList<CommitRef> refs)
    {
        if (refs.Count == 0) return [];
        var locals = refs.Where(r => r.Kind == RefKind.LocalBranch).ToList();
        var remotes = refs.Where(r => r.Kind == RefKind.RemoteBranch).ToList();
        var byBranch = remotes.ToLookup(r => BranchPart(r.Name), StringComparer.Ordinal);
        var consumed = new HashSet<CommitRef>();
        var labels = new List<RefLabel>();

        foreach (var local in locals.OrderByDescending(l => l.IsCurrent).ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase))
        {
            var twins = byBranch[local.Name].ToList();
            foreach (var twin in twins) consumed.Add(twin);
            var text = twins.Count == 0 ? local.Name : string.Join(" & ", twins.Select(t => RemotePart(t.Name)).Append(local.Name));
            labels.Add(new RefLabel(text, RefKind.LocalBranch, local.IsCurrent));
        }

        // Show HEAD separately only when detached from a branch.
        if (refs.Any(r => r.Kind == RefKind.Head) && !locals.Any(l => l.IsCurrent))
            labels.Insert(0, new RefLabel("HEAD", RefKind.Head, true));

        labels.AddRange(remotes.Where(r => !consumed.Contains(r)).Select(r => new RefLabel(r.Name, RefKind.RemoteBranch, false)));
        labels.AddRange(refs.Where(r => r.Kind == RefKind.Tag).Select(r => new RefLabel(r.Name, RefKind.Tag, false)));
        return labels;
    }

    private static string BranchPart(string remoteName) => remoteName[(remoteName.IndexOf('/') + 1)..];
    private static string RemotePart(string remoteName) => remoteName.Contains('/') ? remoteName[..remoteName.IndexOf('/')] : remoteName;
}

public static class CommitDateFormatter
{
    /// <summary>"Today 12:33", "Yesterday 11:09", or otherwise "19.10.2026 18:39", in local time.</summary>
    public static string Format(DateTimeOffset date, DateTime now)
    {
        var local = date.ToLocalTime().DateTime;
        var days = (now.Date - local.Date).Days;
        var time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        return days switch
        {
            0 => L.T("log.today", time),
            1 => L.T("log.yesterday", time),
            _ => local.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) + " " + time
        };
    }
}

/// <summary>Shared graph dimensions: the column width matches the widest loaded row and is the same for all rows.</summary>
public sealed partial class GraphMetrics : ObservableObject
{
    public const double LaneWidth = 14;
    /// <summary>In projects with multiple repositories, lane blocks sit side by side, so the limit exceeds what a single graph needs.</summary>
    public const int MaxColumns = 32;

    [ObservableProperty]
    private int columns = 1;

    public double Width => Math.Clamp(Columns, 1, MaxColumns) * LaneWidth + 10;

    partial void OnColumnsChanged(int value) => OnPropertyChanged(nameof(Width));

    /// <summary>Author and Date column widths depend on the log panel width: on narrow panels they yield space to the message.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAuthor))]
    private double authorWidth = 170;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDate))]
    private double dateWidth = 120;

    /// <summary>
    /// Repository column to the left of the graph (projects with multiple repositories): a colored stripe when collapsed,
    /// repository names when expanded. Click the column to toggle.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RepositoryColumnWidth))]
    private bool repositoryColumnExpanded;

    public const double CollapsedRepositoryColumnWidth = 8;

    private double _repositoryNamesWidth = 120;

    public double RepositoryColumnWidth => RepositoryColumnExpanded ? _repositoryNamesWidth : CollapsedRepositoryColumnWidth;

    /// <summary>Expanded column width follows the longest name, within reasonable limits.</summary>
    public void FitRepositoryNames(IEnumerable<string> names)
    {
        var longest = names.Select(n => n.Length).DefaultIfEmpty(0).Max();
        _repositoryNamesWidth = Math.Clamp(longest * 7.2 + 16, 60, 220);
        OnPropertyChanged(nameof(RepositoryColumnWidth));
    }

    public bool ShowAuthor => AuthorWidth > 0;
    public bool ShowDate => DateWidth > 0;

    /// <summary>Fits columns to the log panel width.</summary>
    public void UpdateForWidth(double logWidth)
    {
        (AuthorWidth, DateWidth) = logWidth switch
        {
            >= 700 => (170, 120),
            >= 540 => (130, 120),
            >= 420 => (0, 120),
            _ => (0, 0)
        };
    }
}

/// <summary>Log row placeholder during the initial load: message width fraction and graph point offset.</summary>
public sealed record SkeletonRow(double MessageShare, int Lane, GraphMetrics Metrics)
{
    /// <summary>The message bar ends at varying positions: a right inset derived from the width fraction.</summary>
    public Avalonia.Thickness MessageMargin => new(0, 0, 24 + (1 - MessageShare) * 220, 0);
    public Avalonia.Thickness DotMargin => new(10 + Lane * 14, 0, 0, 0);
}

public sealed class CommitRowViewModel
{
    public CommitRowViewModel(CommitInfo commit, GraphRow graph, GraphMetrics metrics, DateTime now, LogSource? source = null, bool showRepository = false,
        bool startsRepositoryRun = false)
    {
        Commit = commit;
        Source = source;
        ShowRepository = showRepository && source is not null;
        RepositoryLabel = ShowRepository && startsRepositoryRun ? source!.Name : "";
        Graph = graph;
        Metrics = metrics;
        Labels = RefLabels.Build(commit.Refs);
        DateText = CommitDateFormatter.Format(commit.AuthorDate, now);
    }

    public CommitInfo Commit { get; }
    public GraphRow Graph { get; }
    public GraphMetrics Metrics { get; }
    public IReadOnlyList<RefLabel> Labels { get; }
    public IEnumerable<RefLabel> InlineLabels => Labels.Take(RefLabels.ChipLimit);
    public string DateText { get; }
    public string Subject => Commit.Subject;
    public string Author => Commit.Author;
    public string AuthorInitials => Avatars.Initials(Commit.Author);
    public Avalonia.Media.IBrush AuthorBrush => Avatars.Brush(string.IsNullOrEmpty(Commit.Email) ? Commit.Author : Commit.Email);
    public string ShortHash => Commit.ShortHash;
    public bool HasLabels => Labels.Count > 0;
    public string ToolTipText =>
        (ShowRepository ? $"{Source!.Name}{Environment.NewLine}" : "") +
        $"{Commit.ShortHash} · {Commit.Author} <{Commit.Email}>{Environment.NewLine}{Commit.AuthorDate.ToLocalTime():dd.MM.yyyy HH:mm:ss}" +
        (Commit.Publication switch
        {
            CommitPublication.Published => Environment.NewLine + L.T("log.commitPublished"),
            CommitPublication.LocalOnly => Environment.NewLine + L.T("log.commitUnpushed"),
            _ => ""
        });

    /// <summary>The commit's repository; in a project with multiple repositories, details, diffs, and actions target this repository.</summary>
    public LogSource? Source { get; }
    public string? RepositoryPath => Source?.Path;
    public string RepositoryName => Source?.Name ?? "";
    public Avalonia.Media.IBrush RepositoryBrush => RepositoryColors.Brush(Source?.ColorIndex ?? 0);

    /// <summary>Colored repository stripe to the left of the row, only in projects with multiple repositories.</summary>
    public bool ShowRepository { get; }

    /// <summary>Name in the expanded repository column: only on the first row in a run of commits from one repository, as in IDEA.</summary>
    public string RepositoryLabel { get; }

    /// <summary>Row key: the same hash may occur in two project repositories.</summary>
    public string Key => (Source?.Path ?? "") + "|" + Commit.Hash;

    /// <summary>The commit appeared during automatic log refresh (created externally): briefly highlight its row.</summary>
    public bool IsNew { get; set; }

    /// <summary>Whether rendering data matches, so refresh replaces only changed rows.</summary>
    public bool SameAs(CommitInfo other, GraphRow graph) =>
        Commit.Hash == other.Hash && Commit.Subject == other.Subject &&
        Commit.Publication == other.Publication &&
        Commit.Parents.SequenceEqual(other.Parents) && Commit.Refs.SequenceEqual(other.Refs) &&
        Graph.NodeColumn == graph.NodeColumn && Graph.Segments.SequenceEqual(graph.Segments);
}
