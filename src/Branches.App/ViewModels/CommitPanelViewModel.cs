using System.Collections.ObjectModel;
using Avalonia.Media;
using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Branches.App.ViewModels;

/// <summary>
/// IDEA-style Commit window tree node: section (Changes, Untracked Files, Conflicts),
/// then repository in a project (color, file count, branch), then files.
/// A section checkbox aggregates its files; a file with only some blocks selected has an indeterminate checkbox.
/// </summary>
public sealed partial class ChangeNodeViewModel : ObservableObject
{
    private readonly ChangeNodeViewModel? _parent;
    private bool _updating;

    public ChangeNodeViewModel(string title, string? secondary, WorkingChange? change, string repositoryPath, ChangeNodeViewModel? parent, bool? isChecked,
        string? key = null)
    {
        _key = key;
        Title = title;
        SecondaryText = secondary;
        Change = change;
        RepositoryPath = repositoryPath;
        _parent = parent;
        this.isChecked = isChecked;
    }

    private readonly string? _key;

    public string Title { get; }
    public string? SecondaryText { get; }
    public WorkingChange? Change { get; }
    public string RepositoryPath { get; }
    public bool IsFile => Change is not null;
    public bool HasSecondary => !string.IsNullOrEmpty(SecondaryText);
    public ObservableCollection<ChangeNodeViewModel> Children { get; } = [];

    /// <summary>Section or repository file count ("2 files"), in muted text after the name.</summary>
    public string? CountText { get; init; }
    public bool HasCount => CountText is not null;

    /// <summary>Project repository color (a square instead of a file icon).</summary>
    public IBrush? RepositoryBrush { get; init; }
    public bool IsRepository => RepositoryBrush is not null;

    /// <summary>Files and repositories have icons; a section's name immediately follows its checkbox.</summary>
    public bool HasIcon => IsFile || IsRepository;

    /// <summary>The repository's current branch: a badge after the file count.</summary>
    public string? Branch { get; init; }
    public bool HasBranch => !string.IsNullOrEmpty(Branch);

    /// <summary>The Changes section is bold, like the default changelist in IDEA.</summary>
    public bool IsBold { get; init; }

    /// <summary>Key for preserving selection and expansion between refreshes: repository and file path.</summary>
    public string Key => _key ?? (Change is null ? RepositoryPath + "|" + Title : RepositoryPath + "|" + Change.Path);

    public ChangeKind Kind => Change?.Kind ?? ChangeKind.Other;
    public bool IsAdded => Change is { Kind: ChangeKind.Added, IsUntracked: false };
    public bool IsModified => Change is { Kind: ChangeKind.Modified };
    public bool IsDeleted => Change is { Kind: ChangeKind.Deleted };
    public bool IsRenamed => Change is { Kind: ChangeKind.Renamed };
    public bool IsConflicted => Change is { IsConflicted: true };
    public bool IsUntracked => Change is { IsUntracked: true };

    [ObservableProperty]
    private bool? isChecked;

    [ObservableProperty]
    private bool isExpanded = true;

    public event Action? CheckChanged;

    partial void OnIsCheckedChanged(bool? value)
    {
        if (_updating) return;
        if (value is { } all && Children.Count > 0)
        {
            foreach (var child in Children) child.SetChecked(all);
        }
        _parent?.RecomputeFromChildren();
        Root.CheckChanged?.Invoke();
    }

    private ChangeNodeViewModel Root => _parent?.Root ?? this;

    /// <summary>Sets the checkbox without recalculating the parent (the parent recalculates itself once).</summary>
    internal void SetChecked(bool? value)
    {
        _updating = true;
        IsChecked = value;
        _updating = false;
        if (value is { } all)
            foreach (var child in Children) child.SetChecked(all);
    }

    internal void RecomputeFromChildren()
    {
        if (Children.Count == 0) return;
        bool? state = Children.All(c => c.IsChecked == true) ? true : Children.All(c => c.IsChecked == false) ? false : null;
        _updating = true;
        IsChecked = state;
        _updating = false;
        _parent?.RecomputeFromChildren();
    }

    public IEnumerable<ChangeNodeViewModel> Files() => IsFile ? [this] : Children.SelectMany(c => c.Files());
}

/// <summary>
/// IDEA-style Commit window: local changes from all project repositories with checkboxes, a commit message, and Amend.
/// New (untracked) files are unchecked by default; changes are checked. File selections and partial block selections
/// persist while the file remains in the list.
/// </summary>
public sealed partial class CommitPanelViewModel(IGitCommitReader git, Func<IReadOnlyList<ProjectMember>> members) : ObservableObject
{
    private readonly Dictionary<string, bool?> _checked = new(StringComparer.Ordinal);
    private sealed record PartialSelection(IReadOnlyCollection<int> Hunks, string? Fingerprint);
    private readonly Dictionary<string, PartialSelection> _partial = new(StringComparer.Ordinal);
    private int _generation;

    public ObservableCollection<ChangeNodeViewModel> Nodes { get; } = [];

    /// <summary>Bracket replacement of the tree so the view can preserve row selection independently of checkboxes.</summary>
    public event EventHandler? TreeChanging;
    public event EventHandler? TreeChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCommit))]
    private string message = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCommit))]
    private bool amend;

    [ObservableProperty]
    private bool isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? error;

    public bool HasError => Error is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCommit), nameof(SelectionText))]
    private int selectedCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private int totalCount;

    public bool IsEmpty => TotalCount == 0 && !IsLoading;

    public bool CanCommit => !string.IsNullOrWhiteSpace(Message) && (SelectedCount > 0 || Amend);

    public string SelectionText => L.T("changes.selectedCount", SelectedCount, TotalCount);

    /// <summary>Recent commit messages (for the dropdown), newest first.</summary>
    public ObservableCollection<string> RecentMessages { get; } = [];

    public IEnumerable<ChangeNodeViewModel> AllFiles => Nodes.SelectMany(n => n.Files());

    /// <summary>Rereads changes in all repositories while preserving selection.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var generation = ++_generation;
        var list = members().Where(m => m.State is not null).ToList();
        IsLoading = Nodes.Count == 0;
        try
        {
            var results = await Task.WhenAll(list.Select(async m => (Member: m, Changes: await git.GetWorkingChangesAsync(m.Path, cancellationToken))));
            if (generation != _generation) return;
            Error = null;
            Rebuild(results, list.Count > 1);
        }
        catch (Exception ex) when (ex is GitOperationException or InvalidOperationException or IOException)
        {
            if (generation == _generation) Error = ex is GitOperationException git ? GitErrorFormatter.Describe(git).Title : ex.Message;
        }
        finally
        {
            if (generation == _generation)
            {
                IsLoading = false;
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    private void Rebuild(IReadOnlyList<(ProjectMember Member, IReadOnlyList<WorkingChange> Changes)> results, bool project)
    {
        // Remember the current selection to transfer it to the new list.
        foreach (var file in AllFiles) _checked[file.Key] = file.IsChecked;
        var expanded = Nodes.SelectMany(Flatten).Where(n => !n.IsFile).ToDictionary(n => n.Key, n => n.IsExpanded, StringComparer.Ordinal);

        // As in IDEA: sections at the top, repositories within each section in a project, and files inside repositories.
        var nodes = new List<ChangeNodeViewModel>();
        foreach (var group in new[] { WorkingChangeGroup.Conflicts, WorkingChangeGroup.Changes, WorkingChangeGroup.Unversioned })
        {
            var perRepository = results
                .Select(r => (r.Member, Files: r.Changes.Where(c => c.Group == group).ToList()))
                .Where(r => r.Files.Count > 0)
                .ToList();
            if (perRepository.Count == 0) continue;
            var title = group switch
            {
                WorkingChangeGroup.Conflicts => L.T("changes.groupConflicts"),
                WorkingChangeGroup.Unversioned => L.T("changes.groupUnversioned"),
                _ => L.T("changes.groupChanges")
            };
            var section = new ChangeNodeViewModel(title, null, null, "", null, false, "section|" + group)
            {
                CountText = L.Files(perRepository.Sum(r => r.Files.Count)),
                IsBold = group == WorkingChangeGroup.Changes
            };
            foreach (var (member, files) in perRepository)
            {
                var parent = section;
                if (project)
                {
                    parent = new ChangeNodeViewModel(member.Name, null, null, member.Path, section, false, member.Path + "|" + group)
                    {
                        CountText = L.Files(files.Count),
                        RepositoryBrush = member.Brush,
                        Branch = member.CurrentBranch
                    };
                    section.Children.Add(parent);
                }
                foreach (var change in files)
                {
                    var key = member.Path + "|" + change.Path;
                    // New files are excluded from commits by default, as are conflicted files (which must be resolved first).
                    var initial = _checked.TryGetValue(key, out var saved) ? saved : group == WorkingChangeGroup.Changes;
                    if (initial is null && !_partial.ContainsKey(key)) initial = true;
                    // File directory relative to the project root: include the repository name in a project, as in IDEA.
                    var directory = project ? (change.Directory.Length == 0 ? member.Name : member.Name + "/" + change.Directory) : change.Directory;
                    var secondary = change.OldPath is { } old ? $"← {old}" : directory;
                    parent.Children.Add(new ChangeNodeViewModel(change.FileName, secondary, change, member.Path, parent, initial));
                }
                if (!ReferenceEquals(parent, section))
                {
                    parent.RecomputeFromChildren();
                    if (expanded.TryGetValue(parent.Key, out var openRepository)) parent.IsExpanded = openRepository;
                }
            }
            section.RecomputeFromChildren();
            if (expanded.TryGetValue(section.Key, out var open)) section.IsExpanded = open;
            nodes.Add(section);
        }

        // Forget selections for files that no longer exist.
        var present = nodes.SelectMany(n => n.Files()).Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var stale in _checked.Keys.Where(k => !present.Contains(k)).ToList()) _checked.Remove(stale);
        foreach (var stale in _partial.Keys.Where(k => !present.Contains(k)).ToList()) _partial.Remove(stale);

        TreeChanging?.Invoke(this, EventArgs.Empty);
        try
        {
            Nodes.Clear();
            foreach (var node in nodes)
            {
                node.CheckChanged += UpdateCounts;
                Nodes.Add(node);
            }
        }
        finally { TreeChanged?.Invoke(this, EventArgs.Empty); }
        UpdateCounts();
    }

    private static IEnumerable<ChangeNodeViewModel> Flatten(ChangeNodeViewModel node) => new[] { node }.Concat(node.Children.SelectMany(Flatten));

    private void UpdateCounts()
    {
        var files = AllFiles.ToList();
        TotalCount = files.Count;
        SelectedCount = files.Count(f => f.IsChecked != false);
        foreach (var file in files)
        {
            _checked[file.Key] = file.IsChecked;
            if (file.IsChecked is not null) _partial.Remove(file.Key);
        }
    }

    /// <summary>Selected file blocks (from the diff window): all means the whole file, some means indeterminate, none means unchecked.</summary>
    public void SetPartial(ChangeNodeViewModel file, IReadOnlyCollection<int> selected, int total, string? fingerprint = null)
    {
        // An open diff may outlive a tree rebuild during automatic refresh.
        if (AllFiles.FirstOrDefault(f => f.Key == file.Key) is not { } current) return;
        file = current;
        if (selected.Count == total || total == 0)
        {
            _partial.Remove(file.Key);
            file.IsChecked = total == 0 ? file.IsChecked : true;
        }
        else if (selected.Count == 0)
        {
            _partial.Remove(file.Key);
            file.IsChecked = false;
        }
        else
        {
            _partial[file.Key] = new PartialSelection(selected.ToList(), fingerprint);
            file.IsChecked = null;
        }
    }

    /// <summary>Selected file blocks, or null if the whole file is selected (or unselected).</summary>
    public IReadOnlyCollection<int>? PartialOf(ChangeNodeViewModel file) => _partial.GetValueOrDefault(file.Key)?.Hunks;

    public string? PartialFingerprintOf(ChangeNodeViewModel file) => _partial.GetValueOrDefault(file.Key)?.Fingerprint;

    /// <summary>
    /// What to commit in each repository. Build the selected-block patch only from the diff version
    /// shown to the user; if the file changes, blocks must be selected again.
    /// </summary>
    public async Task<IReadOnlyList<(string RepositoryPath, CommitSelection Selection)>> BuildSelectionAsync(CancellationToken cancellationToken = default)
    {
        var result = new List<(string, CommitSelection)>();
        foreach (var repository in AllFiles.Where(f => f.IsChecked != false).GroupBy(f => f.RepositoryPath))
        {
            var whole = new List<WorkingChange>();
            var partial = new List<(WorkingChange, string)>();
            foreach (var file in repository)
            {
                if (file.IsChecked == true)
                {
                    whole.Add(file.Change!);
                    continue;
                }
                if (!_partial.TryGetValue(file.Key, out var selection) || selection.Fingerprint is null)
                    throw new InvalidOperationException(L.T("changes.partialOutdated", file.Change!.Path));
                var raw = await git.GetWorkingFileDiffAsync(repository.Key, file.Change!.Path, cancellationToken);
                if (PatchBuilder.Fingerprint(raw) != selection.Fingerprint)
                    throw new InvalidOperationException(L.T("changes.partialOutdated", file.Change.Path));
                if (PatchBuilder.Build(raw, selection.Hunks) is { } patch) partial.Add((file.Change, patch));
            }
            result.Add((repository.Key, new CommitSelection(whole, partial)));
        }
        return result;
    }

    /// <summary>Amend fills in the latest commit message if no custom message has been entered yet.</summary>
    partial void OnAmendChanged(bool value)
    {
        if (!value || !string.IsNullOrWhiteSpace(Message) || members().FirstOrDefault(m => m.State is not null) is not { } member) return;
        _ = LoadHeadMessageAsync(member.Path);
    }

    private async Task LoadHeadMessageAsync(string path)
    {
        try
        {
            if (await git.GetHeadMessageAsync(path) is { } head && Amend && string.IsNullOrWhiteSpace(Message)) Message = head;
        }
        catch (Exception ex) when (ex is GitOperationException or InvalidOperationException) { }
    }

    /// <summary>After committing: add the message to history, clear the field, and uncheck Amend.</summary>
    public void Committed()
    {
        var text = Message.Trim();
        if (text.Length > 0)
        {
            RecentMessages.Remove(text);
            RecentMessages.Insert(0, text);
            while (RecentMessages.Count > 20) RecentMessages.RemoveAt(RecentMessages.Count - 1);
        }
        Message = "";
        Amend = false;
        _partial.Clear();
    }

    public IReadOnlyList<ChangeNodeViewModel> CheckedFiles() => AllFiles.Where(f => f.IsChecked != false).ToList();
}
