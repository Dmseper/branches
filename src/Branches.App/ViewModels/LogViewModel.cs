using System.Collections.Specialized;
using Branches.App.Git.Graph;
using Branches.App.Models;
using Branches.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Branches.App.Localization;

namespace Branches.App.ViewModels;

/// <summary>A repository whose commits appear in the log: path, short name, and project color.</summary>
public sealed record LogSource(string Path, string Name, int ColorIndex);

/// <summary>A Repository filter option: null means all project repositories.</summary>
public sealed record RepositoryFilterChoice(string? Path, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// Commit log with a graph: paginated loading, filters, and parent/child navigation.
/// Reads run outside the operation queue and are cancelled on every new load: a stale response never replaces a newer one.
/// In a project with multiple repositories, member logs are merged by date, with a separate graph lane block for each repository.
/// </summary>
public sealed partial class LogViewModel : ObservableObject
{
    private const int MaxPagesWhenSearching = 40;

    private readonly IGitHistoryReader _git;
    private readonly int _pageSize;
    private readonly TimeSpan _debounce;
    private readonly Func<DateTime> _clock;
    private readonly Action<Exception>? _logger;
    private readonly Dictionary<string, int> _indexByKey = new(StringComparer.Ordinal);
    private readonly Lock _selectionGate = new();
    private GraphLayoutBuilder _layout = new();
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _debounceCts;
    private LogQuery _loadedQuery = LogQuery.All;
    private string? _loadedSignature;
    private int _generation;
    private IReadOnlyCollection<string>? _branchSources;
    private MergedLog? _merged;

    public LogViewModel(IGitHistoryReader git, int pageSize = 1000, TimeSpan? debounce = null, Func<DateTime>? clock = null, Action<Exception>? logger = null)
    {
        _git = git;
        _pageSize = pageSize;
        _debounce = debounce ?? TimeSpan.FromMilliseconds(300);
        _clock = clock ?? (() => DateTime.Now);
        _logger = logger;
        Rows.CollectionChanged += OnRowsChanged;
    }

    public BulkObservableCollection<CommitRowViewModel> Rows { get; } = new();
    public GraphMetrics Metrics { get; } = new();

    /// <summary>Log repositories; one in normal mode.</summary>
    public IReadOnlyList<LogSource> Sources { get; private set; } = [];

    /// <summary>Primary repository: the only one in normal mode, or the first in a project.</summary>
    public string? RepositoryPath => Sources.Count > 0 ? Sources[0].Path : null;

    public bool IsMultiRepository => Sources.Count > 1;

    public IReadOnlyList<RepositoryFilterChoice> RepositoryChoices { get; private set; } = [];

    [ObservableProperty]
    private RepositoryFilterChoice? repositoryFilter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(ShowSkeleton))]
    private bool isLoading;

    [ObservableProperty]
    private bool hasMore;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private string? error;

    [ObservableProperty]
    private string? searchMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedSummary))]
    private CommitRowViewModel? selectedRow;

    /// <summary>All selected commits in log order (newest first). A single selected commit is included too.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedSummary))]
    private IReadOnlyList<CommitRowViewModel> selectedRows = [];

    [ObservableProperty]
    private string textFilter = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExtraFilterCount), nameof(HasExtraFilters), nameof(ExtraFiltersText))]
    private string authorFilter = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExtraFilterCount), nameof(HasExtraFilters), nameof(ExtraFiltersText))]
    private string pathFilter = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDateFilter))]
    [NotifyPropertyChangedFor(nameof(DateFilterText))]
    [NotifyPropertyChangedFor(nameof(ExtraFilterCount), nameof(HasExtraFilters), nameof(ExtraFiltersText))]
    private DateTime? sinceFilter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDateFilter))]
    [NotifyPropertyChangedFor(nameof(DateFilterText))]
    [NotifyPropertyChangedFor(nameof(ExtraFilterCount), nameof(HasExtraFilters), nameof(ExtraFiltersText))]
    private DateTime? untilFilter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBranchFilter))]
    private string? branchFilterLabel;

    public IReadOnlyList<string> BranchRefs { get; private set; } = [];

    /// <summary>Repositories containing the filtered branch (null means all).</summary>
    public IReadOnlyCollection<string>? BranchSources => _branchSources;

    public bool HasError => Error is not null;
    public bool HasBranchFilter => BranchFilterLabel is not null;
    public bool HasDateFilter => SinceFilter is not null || UntilFilter is not null;
    public bool IsEmpty => Rows.Count == 0 && !IsLoading && Error is null && RepositoryPath is not null;
    public bool HasAnyFilter => BuildQuery().IsFiltered || IsHashLike(TextFilter) || RepositoryFilter?.Path is not null;

    /// <summary>Number of filters set in the Filters flyout (author, dates, paths).</summary>
    public int ExtraFilterCount =>
        (string.IsNullOrWhiteSpace(AuthorFilter) ? 0 : 1) + (HasDateFilter ? 1 : 0) + (string.IsNullOrWhiteSpace(PathFilter) ? 0 : 1);

    public bool HasExtraFilters => ExtraFilterCount > 0;

    public string ExtraFiltersText => HasExtraFilters ? L.T("log.filtersCount", ExtraFilterCount) : L.T("log.filters");

    public string EmptyMessage => HasAnyFilter ? L.T("log.noCommitsMatchFilters") : L.T("log.repositoryNoCommitsYet");

    public string DateFilterText => (SinceFilter, UntilFilter) switch
    {
        (null, null) => L.T("common.date"),
        ({ } s, null) => L.T("log.from", s),
        (null, { } u) => L.T("log.to", u),
        ({ } s, { } u) => $"{s:dd.MM.yyyy} – {u:dd.MM.yyyy}"
    };

    public string SelectedSummary => SelectedRows.Count > 1
        ? L.T("log.commitsSelected", SelectedRows.Count)
        : SelectedRow is { } row ? (row.ShowRepository ? row.RepositoryName + " · " : "") + $"{row.ShortHash} · {row.Author} · {row.DateText}" : "";

    /// <summary>
    /// Accepts selection from the list: normalizes to log order and avoids redundant notifications when the set is unchanged.
    /// </summary>
    public void SetSelection(IEnumerable<CommitRowViewModel> rows)
    {
        using var selectionUpdate = _selectionGate.EnterScope();
        var ordered = rows
            .Distinct()
            .OrderBy(r => _indexByKey.TryGetValue(r.Key, out var index) ? index : int.MaxValue)
            .ToList();
        if (ordered.SequenceEqual(SelectedRows)) return;
        SelectedRows = ordered;
    }

    private bool _resettingFilters;

    /// <summary>Resets filter fields without reloading for each one; the caller decides when to load.</summary>
    private void ResetFilterFields()
    {
        _resettingFilters = true;
        try
        {
            TextFilter = "";
            AuthorFilter = "";
            PathFilter = "";
            SinceFilter = null;
            UntilFilter = null;
            RepositoryFilter = RepositoryChoices.FirstOrDefault();
        }
        finally
        {
            _resettingFilters = false;
        }
    }

    partial void OnTextFilterChanged(string value)
    {
        if (_resettingFilters) return;
        SearchMessage = null;
        if (IsHashLike(value)) _ = GoToHashAsync(value.Trim());
        ScheduleReload();
    }

    partial void OnAuthorFilterChanged(string value) => ScheduleReloadUnlessResetting();
    partial void OnPathFilterChanged(string value) => ScheduleReloadUnlessResetting();
    partial void OnSinceFilterChanged(DateTime? value) => ScheduleReloadUnlessResetting();
    partial void OnUntilFilterChanged(DateTime? value) => ScheduleReloadUnlessResetting();

    partial void OnRepositoryFilterChanged(RepositoryFilterChoice? value)
    {
        if (!_resettingFilters) ScheduleReload(immediate: true);
    }

    private void ScheduleReloadUnlessResetting()
    {
        if (!_resettingFilters) ScheduleReload();
    }

    /// <summary>Binds the log to one repository and clears the previous repository's state. Loading is handled by <see cref="ReloadAsync"/>.</summary>
    public void SetRepository(string? path) =>
        SetSources(path is null ? [] : [new LogSource(path, Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), 0)]);

    /// <summary>Binds the log to project repositories (one repository in normal mode).</summary>
    public void SetSources(IReadOnlyList<LogSource> sources)
    {
        CancelLoading();
        Sources = sources;
        RepositoryChoices = sources.Count > 1
            ? [new RepositoryFilterChoice(null, L.T("log.allRepositories")), .. sources.Select(s => new RepositoryFilterChoice(s.Path, s.Name))]
            : [];
        OnPropertyChanged(nameof(RepositoryChoices));
        OnPropertyChanged(nameof(IsMultiRepository));
        OnPropertyChanged(nameof(RepositoryPath));
        Metrics.FitRepositoryNames(sources.Select(s => s.Name));
        Rows.ReplaceAll([]);
        _indexByKey.Clear();
        _layout = new GraphLayoutBuilder();
        _merged = null;
        _loadedSignature = null;
        _loadedQuery = LogQuery.All;
        Metrics.Columns = 1;
        SelectedRow = null;
        SelectedRows = [];
        HasMore = false;
        Error = null;
        SearchMessage = null;
        BranchRefs = [];
        _branchSources = null;
        BranchFilterLabel = null;
        ResetFilterFields();
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>
    /// Branch filter. <paramref name="sources"/> lists repositories containing the branch (in a project, a same-named branch may be absent
    /// from some repositories, causing git log to fail on an unknown reference); null means all.
    /// </summary>
    public void SetBranchFilter(IReadOnlyList<string> refs, string? label, IReadOnlyCollection<string>? sources = null)
    {
        if (BranchRefs.SequenceEqual(refs) && BranchFilterLabel == label && SameSources(_branchSources, sources)) return;
        BranchRefs = refs;
        _branchSources = sources;
        BranchFilterLabel = label;
        ScheduleReload(immediate: true);
    }

    private static bool SameSources(IReadOnlyCollection<string>? a, IReadOnlyCollection<string>? b) =>
        a is null ? b is null : b is not null && a.Count == b.Count && a.All(x => b.Contains(x, PathUtil.Comparer));

    [RelayCommand]
    public void ClearBranchFilter() => SetBranchFilter([], null);

    [RelayCommand]
    private void ClearDates()
    {
        SinceFilter = null;
        UntilFilter = null;
    }

    [RelayCommand]
    private void ClearFilters()
    {
        ResetFilterFields();
        SearchMessage = null;
        BranchRefs = [];
        _branchSources = null;
        BranchFilterLabel = null;
        ScheduleReload(immediate: true);
    }

    /// <summary>Loads the first page. With <paramref name="preserve"/>, matching rows stay untouched so the list does not jump.</summary>
    public async Task ReloadAsync(bool preserve = false)
    {
        if (RepositoryPath is not { } path) return;

        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var generation = ++_generation;
        var query = BuildQuery();
        _loadedQuery = query;
        _loadedSignature = Signature(query);
        IsLoading = true;
        if (!preserve) Error = null;

        try
        {
            if (IsMultiRepository)
            {
                var merged = new MergedLog(_git, ActiveSources(), query, _pageSize);
                // The new cursor must pass every preserved row; otherwise the next page will repeat old commits.
                var count = preserve ? Math.Max(_pageSize, Rows.Count) : _pageSize;
                var rows = await merged.TakeAsync(count, cts.Token);
                if (generation != _generation) return;
                Error = null;
                _merged = merged;
                ApplyRows(ComposeMergedRows(merged.Compose(rows), _clock()), merged.HasMore, preserve && rows.Count >= Rows.Count, merged.TotalColumns);
            }
            else
            {
                // A push can change publication status on rows beyond the first page.
                var count = preserve ? Math.Max(_pageSize, Rows.Count) : _pageSize;
                var page = await _git.GetLogAsync(path, query, 0, count, cts.Token);
                if (generation != _generation) return;
                Error = null;
                ApplyFirstPage(page, preserve);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            ReportFailure(ex);
            if (!preserve) ClearRows();
        }
        finally
        {
            if (generation == _generation) IsLoading = false;
        }
    }

    public async Task LoadMoreAsync()
    {
        if (RepositoryPath is not { } path || IsLoading || !HasMore) return;

        var generation = _generation;
        var token = (_loadCts ??= new CancellationTokenSource()).Token;
        IsLoading = true;
        try
        {
            if (IsMultiRepository && _merged is { } merged)
            {
                var widths = merged.Widths();
                var taken = await merged.TakeAsync(_pageSize, token);
                if (generation != _generation) return;
                var now = _clock();
                if (!merged.Widths().SequenceEqual(widths))
                {
                    // One repository's lane block grew wider, shifting neighboring blocks' offsets; rebuild all rows.
                    ApplyRows(ComposeMergedRows(merged.ComposeAll(), now), merged.HasMore, preserve: false, merged.TotalColumns, keepSelection: true);
                }
                else
                {
                    var rows = ComposeMergedRows(merged.Compose(taken), now);
                    var start = Rows.Count;
                    Rows.AddRange(rows);
                    for (var i = 0; i < rows.Count; i++) _indexByKey.TryAdd(rows[i].Key, start + i);
                    Metrics.Columns = Math.Max(Metrics.Columns, merged.TotalColumns);
                    HasMore = merged.HasMore;
                }
                return;
            }

            var page = await _git.GetLogAsync(path, _loadedQuery, Rows.Count, _pageSize, token);
            if (generation != _generation) return;
            var stamp = _clock();
            var graph = _layout.Add(page.Commits.Select(c => new GraphCommit(c.Hash, c.Parents, c.Publication == CommitPublication.LocalOnly)));
            var source = Sources[0];
            var appended = page.Commits.Select((c, i) => new CommitRowViewModel(c, graph[i], Metrics, stamp, source)).ToList();
            var first = Rows.Count;
            Rows.AddRange(appended);
            for (var i = 0; i < appended.Count; i++) _indexByKey[appended[i].Key] = first + i;
            if (graph.Count > 0) Metrics.Columns = Math.Max(Metrics.Columns, graph.Max(r => r.ColumnCount));
            HasMore = page.HasMore;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (generation == _generation) ReportFailure(ex);
        }
        finally
        {
            if (generation == _generation) IsLoading = false;
        }
    }

    /// <summary>Selects a commit by hash prefix, loading pages until it is found or the log ends.</summary>
    public async Task<bool> GoToHashAsync(string prefix)
    {
        prefix = prefix.Trim().ToLowerInvariant();
        for (var page = 0; page < MaxPagesWhenSearching; page++)
        {
            if (TrySelectHash(prefix)) return true;
            if (IsLoading) await WaitForLoadingAsync();
            else if (HasMore) await LoadMoreAsync();
            else break;
        }
        var found = TrySelectHash(prefix);
        if (!found && IsHashLike(TextFilter) && TextFilter.Trim().ToLowerInvariant() == prefix) SearchMessage = L.T("log.commitNotFound", prefix);
        return found;
    }

    public bool TrySelectHash(string hashOrPrefix) => TrySelectHash(hashOrPrefix, null);

    /// <summary>Selects a commit by hash; <paramref name="repositoryPath"/> restricts the search to a repository (parent navigation in a project).</summary>
    private bool TrySelectHash(string hashOrPrefix, string? repositoryPath)
    {
        CommitRowViewModel? row = null;
        foreach (var candidate in Rows)
        {
            if (repositoryPath is not null && !string.Equals(candidate.RepositoryPath, repositoryPath, PathUtil.Comparison)) continue;
            if (candidate.Commit.Hash == hashOrPrefix)
            {
                row = candidate;
                break;
            }
            if (row is null && candidate.Commit.Hash.StartsWith(hashOrPrefix, StringComparison.OrdinalIgnoreCase)) row = candidate;
        }
        if (row is null) return false;
        SelectedRow = row;
        return true;
    }

    /// <summary>Navigates to the selected commit's first parent (←/→ as in IDEA), loading pages if necessary.</summary>
    public async Task SelectParentAsync()
    {
        if (SelectedRow is not { } row || row.Commit.Parents.FirstOrDefault() is not { } parent) return;
        var repository = row.RepositoryPath;
        for (var page = 0; page < MaxPagesWhenSearching; page++)
        {
            if (TrySelectHash(parent, repository)) return;
            if (IsLoading) await WaitForLoadingAsync();
            else if (HasMore) await LoadMoreAsync();
            else break;
        }
        TrySelectHash(parent, repository);
    }

    /// <summary>Navigates to the selected commit's nearest child above it in the list.</summary>
    public void SelectChild()
    {
        if (SelectedRow is not { } row || !_indexByKey.TryGetValue(row.Key, out var index)) return;
        for (var i = index - 1; i >= 0; i--)
        {
            if (Rows[i].RepositoryPath == row.RepositoryPath && Rows[i].Commit.Parents.Contains(row.Commit.Hash))
            {
                SelectedRow = Rows[i];
                return;
            }
        }
    }

    private async Task WaitForLoadingAsync()
    {
        for (var i = 0; i < 500 && IsLoading; i++) await Task.Delay(10);
    }

    private void ApplyFirstPage(LogPage page, bool preserve)
    {
        var layout = new GraphLayoutBuilder();
        var graph = layout.Add(page.Commits.Select(c => new GraphCommit(c.Hash, c.Parents, c.Publication == CommitPublication.LocalOnly)));
        var now = _clock();
        var source = Sources[0];
        var fresh = page.Commits.Select((c, i) => new CommitRowViewModel(c, graph[i], Metrics, now, source)).ToList();
        var replaced = ApplyRows(fresh, page.HasMore, preserve, graph.Count == 0 ? 1 : graph.Max(r => r.ColumnCount));
        if (replaced || fresh.Count == Rows.Count) _layout = layout;
    }

    /// <summary>Returns true if rows were replaced entirely rather than updated in place.</summary>
    private bool ApplyRows(List<CommitRowViewModel> fresh, bool hasMore, bool preserve, int columns, bool keepSelection = true)
    {
        // Keep the snapshot and restoration together so a new selection cannot be overwritten by a background reload.
        using var selectionUpdate = _selectionGate.EnterScope();
        var selectedKey = SelectedRow?.Key;
        var selectedKeys = SelectedRows.Select(r => r.Key).ToList();
        bool replaced;

        if (preserve && fresh.Count > 0 && Rows.Count >= fresh.Count && SameTopology(Rows, fresh))
        {
            // Same commits in the same order: replace only rows whose labels or graph have changed.
            for (var i = 0; i < fresh.Count; i++)
                if (!Rows[i].SameAs(fresh[i].Commit, fresh[i].Graph)) Rows[i] = fresh[i];
            HasMore = Rows.Count > fresh.Count || hasMore;
            replaced = false;
        }
        else
        {
            // Automatic refresh (preserve): briefly highlight commits that were not previously in the log.
            if (preserve && Rows.Count > 0)
            {
                var known = Rows.Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
                foreach (var row in fresh) row.IsNew = !known.Contains(row.Key);
            }
            Rows.ReplaceAll(fresh);
            Metrics.Columns = Math.Max(1, columns);
            HasMore = hasMore;
            RebuildIndex();
            replaced = true;
        }

        if (!keepSelection) return replaced;
        if (selectedKey is not null) SelectedRow = _indexByKey.TryGetValue(selectedKey, out var index) ? Rows[index] : null;

        // Rows may have been replaced with new objects for the same commits, so rebuild the entire selection by key.
        if (selectedKeys.Count > 0)
            SetSelection(selectedKeys.Where(_indexByKey.ContainsKey).Select(k => Rows[_indexByKey[k]]));
        return replaced;
    }

    private static bool SameTopology(IReadOnlyList<CommitRowViewModel> current, IReadOnlyList<CommitRowViewModel> fresh)
    {
        for (var i = 0; i < fresh.Count; i++)
            if (current[i].Key != fresh[i].Key || !current[i].Commit.Parents.SequenceEqual(fresh[i].Commit.Parents)) return false;
        return true;
    }

    private void RebuildIndex()
    {
        _indexByKey.Clear();
        for (var i = 0; i < Rows.Count; i++) _indexByKey.TryAdd(Rows[i].Key, i);
    }

    private void ClearRows()
    {
        Rows.ReplaceAll([]);
        _indexByKey.Clear();
        _layout = new GraphLayoutBuilder();
        _merged = null;
        Metrics.Columns = 1;
        HasMore = false;
        SelectedRow = null;
        SelectedRows = [];
    }

    internal event Action<string, string?>? LoadFailed;

    private void ReportFailure(Exception ex)
    {
        string title, details;
        if (ex is GitOperationException git)
        {
            var description = GitErrorFormatter.Describe(git);
            title = description.Title;
            details = description.Details;
        }
        else
        {
            _logger?.Invoke(ex);
            title = ex.Message;
            details = ex.Message;
        }

        var repeated = Error == title;
        Error = title;
        if (!repeated) LoadFailed?.Invoke(title, details);
    }

    private void ScheduleReload(bool immediate = false)
    {
        if (RepositoryPath is null) return;
        _debounceCts?.Cancel();
        var cts = _debounceCts = new CancellationTokenSource();
        _ = DebouncedReloadAsync(immediate, cts.Token);
    }

    private async Task DebouncedReloadAsync(bool immediate, CancellationToken token)
    {
        try
        {
            if (!immediate && _debounce > TimeSpan.Zero) await Task.Delay(_debounce, token);
            else await Task.Yield();
            token.ThrowIfCancellationRequested();
            if (Signature(BuildQuery()) == _loadedSignature) return;
            await ReloadAsync(preserve: false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void CancelLoading()
    {
        _generation++;
        _loadCts?.Cancel();
        _loadCts = null;
        _debounceCts?.Cancel();
        _debounceCts = null;
        IsLoading = false;
    }

    public LogQuery BuildQuery() =>
        LogQueryBuilder.Build(BranchRefs, TextFilter, AuthorFilter, PathFilter, SinceFilter, UntilFilter);

    /// <summary>Repositories included in loading, accounting for Repository and Branch filters.</summary>
    private List<LogSource> ActiveSources() =>
        Sources.Where(s => RepositoryFilter?.Path is not { } only || string.Equals(s.Path, only, PathUtil.Comparison))
            .Where(s => _branchSources is null || BranchRefs.Count == 0 || _branchSources.Contains(s.Path, PathUtil.Comparer))
            .ToList();

    private string Signature(LogQuery query) => LogQueryBuilder.Signature(query, RepositoryFilter?.Path, _branchSources);

    public static bool IsHashLike(string text) => LogQueryBuilder.IsHashLike(text);

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ShowSkeleton));
    }

    /// <summary>Initial log load: placeholder rows replace empty space.</summary>
    public bool ShowSkeleton => IsLoading && Rows.Count == 0;

    /// <summary>
    /// Placeholder rows: vary message widths to resemble a real list; author and date columns match real rows
    /// (and are hidden in the same way when the log is narrow).
    /// </summary>
    public IReadOnlyList<SkeletonRow> SkeletonRows => _skeletonRows ??=
        [.. new[] { 0.72, 0.55, 0.64, 0.48, 0.80, 0.60, 0.52, 0.70, 0.44, 0.66, 0.58, 0.76, 0.50, 0.62, 0.68, 0.46 }
            .Select((share, i) => new SkeletonRow(share, i % 3 == 1 ? 1 : 0, Metrics))];

    private IReadOnlyList<SkeletonRow>? _skeletonRows;

    private List<CommitRowViewModel> ComposeMergedRows(IEnumerable<MergedLog.Row> rows, DateTime now) =>
        rows.Select(row => new CommitRowViewModel(row.Commit, row.Graph, Metrics, now, row.Source, showRepository: true, row.StartsRun)).ToList();
}
