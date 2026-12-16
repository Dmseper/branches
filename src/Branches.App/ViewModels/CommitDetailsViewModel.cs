using System.Collections.ObjectModel;
using Branches.App.Models;
using Branches.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Branches.App.Localization;

namespace Branches.App.ViewModels;

/// <summary>
/// Panel to the right of the log: the selected commit's changed files, message, author, labels, and containing branches.
/// Each new selection cancels the previous unfinished load; rapid arrow-key navigation does not flood git with requests.
/// </summary>
public sealed partial class CommitDetailsViewModel : ObservableObject
{
    private readonly IGitHistoryReader _git;
    private readonly TimeSpan _debounce;
    private readonly Action<Exception>? _logger;
    private CancellationTokenSource? _cts;
    private int _generation;
    private string? _repositoryPath;
    private IReadOnlyList<RefLabel> _labels = [];
    private bool _updatingParents;
    private IReadOnlyList<ChangedFile> _files = [];
    private string? _rangeBase;
    private string? _rangeKey;

    public CommitDetailsViewModel(IGitHistoryReader git, TimeSpan? debounce = null, Action<Exception>? logger = null)
    {
        _git = git;
        _debounce = debounce ?? TimeSpan.FromMilliseconds(120);
        _logger = logger;
    }

    public BulkObservableCollection<FileNodeViewModel> Files { get; } = [];
    public ObservableCollection<string> ParentOptions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCommit))]
    [NotifyPropertyChangedFor(nameof(HasFiles))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyHint))]
    [NotifyPropertyChangedFor(nameof(Subject))]
    [NotifyPropertyChangedFor(nameof(Body))]
    [NotifyPropertyChangedFor(nameof(HasBody))]
    [NotifyPropertyChangedFor(nameof(AuthorLine))]
    [NotifyPropertyChangedFor(nameof(AuthorInitials))]
    [NotifyPropertyChangedFor(nameof(AuthorBrush))]
    [NotifyPropertyChangedFor(nameof(CommitterLine))]
    [NotifyPropertyChangedFor(nameof(HasCommitterLine))]
    [NotifyPropertyChangedFor(nameof(ShortHash))]
    [NotifyPropertyChangedFor(nameof(IsMerge))]
    [NotifyPropertyChangedFor(nameof(FilesHeader))]
    [NotifyPropertyChangedFor(nameof(NoFiles))]
    private CommitDetails? commit;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyHint))]
    private bool isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyHint))]
    private string? error;

    [ObservableProperty]
    private bool flatFiles;

    [ObservableProperty]
    private FileNodeViewModel? selectedFile;

    partial void OnSelectedFileChanging(FileNodeViewModel? value) => ITreeRow.Reveal(value);

    [ObservableProperty]
    private int selectedParentIndex;

    /// <summary>"In 3 branches: HEAD, release_26_20, origin/release_26_20"; empty until loaded.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasContainingText))]
    private string containingText = "";

    /// <summary>Multiple commits are selected: the panel shows their combined changes rather than one commit.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyHint))]
    [NotifyPropertyChangedFor(nameof(HasFiles))]
    [NotifyPropertyChangedFor(nameof(FilesHeader))]
    [NotifyPropertyChangedFor(nameof(NoFiles))]
    [NotifyPropertyChangedFor(nameof(RangeSummary))]
    private bool isRange;

    /// <summary>Selected commits from newest to oldest (in log order).</summary>
    public IReadOnlyList<CommitInfo> RangeCommits { get; private set; } = [];

    public string RangeSummary
    {
        get
        {
            if (!IsRange) return "";
            var lines = RangeCommits.Take(30).Select(c => $"{c.ShortHash}  {c.Subject}").ToList();
            if (RangeCommits.Count > 30) lines.Add(L.T("common.andMoreItems", RangeCommits.Count - 30));
            return string.Join(Environment.NewLine, lines);
        }
    }

    public bool HasCommit => Commit is not null;

    /// <summary>The file tree has content to show: either one commit or a range.</summary>
    public bool HasFiles => Commit is not null || IsRange;
    public bool HasError => Error is not null;
    public bool ShowEmptyHint => Commit is null && !IsRange && Error is null && !IsLoading;
    public bool HasContainingText => ContainingText.Length > 0;
    public IReadOnlyList<RefLabel> Labels => _labels;
    public IReadOnlyList<RefLabel> LabelChips => _labels.Count <= RefLabels.ChipLimit ? _labels : [];
    public string? LabelText => _labels.Count > RefLabels.ChipLimit ? string.Join(" · ", _labels.Select(label => label.Text)) : null;
    public bool HasLabels => _labels.Count > 0;

    public string Subject => Commit?.Subject ?? "";
    public string Body => Commit?.Body ?? "";
    public bool HasBody => Body.Length > 0;
    public string ShortHash => Commit?.ShortHash ?? "";
    public bool IsMerge => Commit?.IsMerge == true;
    public bool NoFiles => (Commit is not null || IsRange) && _files.Count == 0;

    public string FilesHeader => IsRange
        ? $"{RangeCommits.Count} {L.Plural("plural.commit", RangeCommits.Count)} · {(_files.Count == 0 ? L.T("details.noChanges") : L.Files(_files.Count))}"
        : Commit is null ? ""
        : _files.Count == 0 ? L.T("details.noChangedFiles")
        : L.Files(_files.Count);

    public string AuthorInitials => Avatars.Initials(Commit?.Author);
    public Avalonia.Media.IBrush AuthorBrush => Avatars.Brush(string.IsNullOrEmpty(Commit?.Email) ? Commit?.Author : Commit.Email);
    public string AuthorLine => Commit is null ? "" : $"{Commit.Author} <{Commit.Email}> · {Commit.AuthorDate.ToLocalTime():dd.MM.yyyy HH:mm}";

    /// <summary>Show the committer row only when it differs from the author (for example, after rebase or cherry-pick).</summary>
    public bool HasCommitterLine => Commit is not null && (Commit.Committer != Commit.Author || Commit.CommitterEmail != Commit.Email);
    public string CommitterLine => Commit is null ? "" : L.T("details.committer", Commit.Committer, Commit.CommitterEmail, Commit.CommitDate.ToLocalTime());

    partial void OnFlatFilesChanged(bool value) => RebuildTree();

    partial void OnSelectedParentIndexChanged(int value)
    {
        if (_updatingParents || Commit is null || value < 0 || value == Commit.ParentIndex) return;
        _ = ShowAsync(_repositoryPath!, new CommitInfo(Commit.Hash, Commit.Parents, Commit.Author, Commit.Email, Commit.AuthorDate, [], Commit.Subject), _labels, value, force: true);
    }

    /// <summary>Repository of the displayed commit (commits in a project with multiple repositories belong to different repositories).</summary>
    public string? RepositoryPath => _repositoryPath;

    /// <summary>Shows an explanation instead of details (for example, why combined changes are unavailable).</summary>
    public void ShowMessage(string message)
    {
        Clear();
        Error = message;
    }

    /// <summary>Clears the panel: no commit selected.</summary>
    public void Clear()
    {
        CancelLoading();
        Commit = null;
        Error = null;
        ContainingText = "";
        _files = [];
        _rangeBase = null;
        _rangeKey = null;
        RangeCommits = [];
        IsRange = false;
        _labels = [];
        OnPropertyChanged(nameof(Labels));
        OnPropertyChanged(nameof(LabelChips));
        OnPropertyChanged(nameof(LabelText));
        OnPropertyChanged(nameof(HasLabels));
        Files.Clear();
        ParentOptions.Clear();
        SelectedFile = null;
        IsLoading = false;
    }

    public async Task ShowAsync(string repositoryPath, CommitInfo commit, IReadOnlyList<RefLabel>? labels = null, int parentIndex = 0, bool force = false)
    {
        // Refresh replaces log rows with new objects for the same commit; there is no need to reread it.
        if (!force && !IsLoading && !IsRange && Commit?.Hash == commit.Hash && Error is null && _repositoryPath == repositoryPath)
        {
            SetLabels(labels);
            return;
        }

        _repositoryPath = repositoryPath;
        _rangeKey = null;
        _rangeBase = null;
        RangeCommits = [];
        IsRange = false;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var generation = ++_generation;
        SetLabels(labels);
        IsLoading = true;
        Error = null;
        ContainingText = "";

        try
        {
            if (_debounce > TimeSpan.Zero) await Task.Delay(_debounce, cts.Token);
            var details = await _git.GetCommitDetailsAsync(repositoryPath, commit.Hash, parentIndex, cts.Token);
            if (generation != _generation) return;

            Commit = details;
            SetFiles(details.Files);
            UpdateParentOptions(details);
            RebuildTree();
            IsLoading = false;
            _ = LoadContainingRefsAsync(repositoryPath, details.Hash, generation, cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            _logger?.Invoke(ex);
            Commit = null;
            SetFiles([]);
            Files.Clear();
            Error = ex is GitOperationException git ? GitErrorFormatter.Describe(git).Title : ex.Message;
            IsLoading = false;
        }
    }

    /// <summary>
    /// Shows combined changes from several selected commits: from the oldest commit's parent to the newest commit.
    /// Commits arrive in log order (newest first).
    /// </summary>
    public async Task ShowRangeAsync(string repositoryPath, IReadOnlyList<CommitInfo> commits)
    {
        if (commits.Count == 0)
        {
            Clear();
            return;
        }

        var key = repositoryPath + "|" + string.Join(",", commits.Select(c => c.Hash));
        if (IsRange && _rangeKey == key && Error is null) return;

        _repositoryPath = repositoryPath;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var generation = ++_generation;
        Commit = null;
        Error = null;
        ContainingText = "";
        SetLabels([]);
        ParentOptions.Clear();
        RangeCommits = commits;
        _rangeKey = key;
        IsRange = true;
        IsLoading = true;

        var newest = commits[0];
        var oldest = commits[^1];
        try
        {
            if (_debounce > TimeSpan.Zero) await Task.Delay(_debounce, cts.Token);
            var (files, baseRevision) = await _git.GetRangeChangesAsync(repositoryPath, oldest.Hash, oldest.Parents.Count == 0, newest.Hash, cts.Token);
            if (generation != _generation) return;

            _rangeBase = baseRevision;
            SetFiles(files);
            RebuildTree();
            OnPropertyChanged(nameof(RangeSummary));
            IsLoading = false;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            _logger?.Invoke(ex);
            SetFiles([]);
            Files.Clear();
            _rangeKey = null;
            Error = ex is GitOperationException git ? GitErrorFormatter.Describe(git).Title : ex.Message;
            IsLoading = false;
        }
    }

    private void SetFiles(IReadOnlyList<ChangedFile> files)
    {
        _files = files;
        OnPropertyChanged(nameof(FilesHeader));
        OnPropertyChanged(nameof(NoFiles));
    }

    private void SetLabels(IReadOnlyList<RefLabel>? labels)
    {
        if (labels is null) return;
        _labels = labels;
        OnPropertyChanged(nameof(Labels));
        OnPropertyChanged(nameof(LabelChips));
        OnPropertyChanged(nameof(LabelText));
        OnPropertyChanged(nameof(HasLabels));
    }

    private async Task LoadContainingRefsAsync(string repositoryPath, string hash, int generation, CancellationToken token)
    {
        try
        {
            ContainingText = L.T("details.findingBranches");
            var refs = await _git.GetContainingRefsAsync(repositoryPath, hash, token);
            if (generation != _generation) return;
            ContainingText = refs.Count == 0
                ? L.T("details.notAnyBranch")
                : L.T("details.containedIn", refs.Count, L.Plural("plural.inBranches", refs.Count), string.Join(", ", refs.Take(8)), (refs.Count > 8 ? L.T("details.andMore", refs.Count - 8) : ""));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // The branch list supplements the panel; a failure must not hide the commit itself.
            _logger?.Invoke(ex);
            if (generation == _generation) ContainingText = "";
        }
    }

    private void UpdateParentOptions(CommitDetails details)
    {
        _updatingParents = true;
        try
        {
            ParentOptions.Clear();
            if (details.IsMerge)
                for (var i = 0; i < details.Parents.Count; i++)
                    ParentOptions.Add(L.T("details.comparedParent", i + 1, details.Parents[i][..Math.Min(8, details.Parents[i].Length)]));
            // Clearing the list clears ComboBox selection. If the property's value did not change, assigning it again
            // does not notify the binding and the field stays empty; reset and restore selection instead.
            SelectedParentIndex = -1;
            SelectedParentIndex = details.IsMerge ? details.ParentIndex : 0;
        }
        finally
        {
            _updatingParents = false;
        }
    }

    private void RebuildTree()
    {
        var keepPath = SelectedFile?.File?.Path;
        Files.Clear();
        if (Commit is null && !IsRange) return;
        var repoName = _repositoryPath is null ? "" : new DirectoryInfo(_repositoryPath).Name;
        Files.ReplaceAll(ChangedFilesTree.Build(_files, repoName, FlatFiles));
        SelectedFile = keepPath is null ? null : Flatten(Files).FirstOrDefault(n => n.File?.Path == keepPath);
    }

    private static IEnumerable<FileNodeViewModel> Flatten(IEnumerable<FileNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in Flatten(node.Children)) yield return child;
        }
    }

    /// <summary>Diff description for a file in the current commit; null if the commit is not loaded or the node is not a file.</summary>
    public (string RepositoryPath, DiffRequest Request, string Title)? CreateDiffRequest(FileNodeViewModel? node)
    {
        if (node?.File is not { } file || _repositoryPath is null) return null;
        if (IsRange && _rangeBase is not null)
        {
            var title = $"{RangeCommits.Count} {L.Plural("plural.commit", RangeCommits.Count)}: {RangeCommits[^1].ShortHash} … {RangeCommits[0].ShortHash}";
            return (_repositoryPath, new DiffRequest(RangeCommits[0].Hash, file, BaseRevision: _rangeBase), title);
        }
        if (Commit is null) return null;
        return (_repositoryPath, new DiffRequest(Commit.Hash, file, Commit.ParentIndex), $"{Commit.ShortHash} · {Commit.Subject}");
    }

    /// <summary>
    /// File view description at a revision. A deleted file is absent from the commit itself, so use its parent's version.
    /// </summary>
    public (string RepositoryPath, string Hash, ChangedFile File, bool FromParent, int ParentIndex, string Title)? CreateFileViewRequest(FileNodeViewModel? node)
    {
        if (node?.File is not { } file || _repositoryPath is null) return null;
        if (IsRange)
        {
            // In a range, read deleted files from the oldest commit's parent and other files from the newest commit.
            var oldest = RangeCommits[^1];
            var title = $"{RangeCommits.Count} {L.Plural("plural.commit", RangeCommits.Count)}: {oldest.ShortHash} … {RangeCommits[0].ShortHash}";
            if (file.Kind != ChangeKind.Deleted) return (_repositoryPath, RangeCommits[0].Hash, file, false, 0, title);
            return oldest.Parents.Count == 0 ? null : (_repositoryPath, oldest.Hash, file, true, 0, title);
        }
        if (Commit is null) return null;
        var fromParent = file.Kind == ChangeKind.Deleted;
        if (fromParent && Commit.Parents.Count == 0) return null;
        return (_repositoryPath, Commit.Hash, file, fromParent, Commit.ParentIndex, $"{Commit.ShortHash} · {Commit.Subject}");
    }

    private void CancelLoading()
    {
        _generation++;
        _cts?.Cancel();
        _cts = null;
    }
}
