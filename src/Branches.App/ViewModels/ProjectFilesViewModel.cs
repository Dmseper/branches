using System.Threading.Channels;
using Avalonia.Media;
using Branches.App.Localization;
using Branches.App.Services;
using Branches.App.Styles;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Branches.App.ViewModels;

/// <summary>A real directory entry. Children exist only after the directory has been opened.</summary>
public sealed partial class ProjectFileNodeViewModel(ProjectFileEntry entry, ProjectFileNodeViewModel? parent = null,
    string? title = null, bool showPath = false) : ObservableObject
{
    public ProjectFileEntry Entry { get; } = entry;
    internal ProjectFileIcon? FileIcon { get; } = ProjectFileIcon.ForEntry(entry);
    internal bool ShowGenericFolderIcon => Entry.IsDirectory && FileIcon is null;
    internal bool ShowGenericFileIcon => !Entry.IsDirectory && FileIcon is null;
    public string Name => title ?? Entry.Name;
    public ProjectFileNodeViewModel? Parent { get; } = parent;
    public int Depth => Parent is null ? 0 : Parent.Depth + 1;
    public bool ShowPath { get; } = showPath;
    public bool CanExpand => Entry.IsDirectory && !Entry.IsLink;
    public List<ProjectFileNodeViewModel> Children { get; } = [];
    public bool IsLoaded { get; internal set; }
    internal int LoadEpoch { get; set; }
    internal int LoadVersion { get; set; }

    private ProjectFileStatus _gitStatus;
    internal ProjectFileStatus GitStatus
    {
        get => _gitStatus;
        set
        {
            if (!SetProperty(ref _gitStatus, value)) return;
            OnPropertyChanged(nameof(GitStatusBrush));
        }
    }
    internal IBrush? GitStatusBrush => GitStatus switch
    {
        ProjectFileStatus.Modified or ProjectFileStatus.Renamed => DesignResources.Get<IBrush>("FileModifiedBrush"),
        ProjectFileStatus.Added => DesignResources.Get<IBrush>("FileAddedBrush"),
        ProjectFileStatus.Untracked or ProjectFileStatus.Deleted or ProjectFileStatus.Conflicted =>
            DesignResources.Get<IBrush>("FileDeletedBrush"),
        _ => null
    };

    [ObservableProperty]
    private bool isExpanded;
    [ObservableProperty]
    private bool isLoading;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? error;
    public bool HasError => Error is not null;
}

/// <summary>Lazy tree and transient streaming filename search; never builds a tree for search results.</summary>
public sealed partial class ProjectFilesViewModel : ObservableObject, IDisposable
{
    private readonly IProjectFilesService _service;
    private readonly Action<bool>? _saveShowIgnored;
    private CancellationTokenSource _work = new();
    private CancellationTokenSource? _search;
    private ProjectFileNodeViewModel? _root;
    private ProjectFileNodeViewModel? _treeSelection;
    private int _epoch;
    private int _searchVersion;
    private Task? _refresh;
    private bool _reloadRequested;
    private ProjectFileChanges? _changes;
    private bool _disposed;

    internal Func<string, CancellationToken, Task<ProjectFileChanges>>? ReadGitChangesAsync { get; init; }

    public ProjectFilesViewModel(IProjectFilesService service, bool showIgnored = false, Action<bool>? saveShowIgnored = null)
    {
        _service = service;
        this.showIgnored = showIgnored;
        _saveShowIgnored = saveShowIgnored;
        Rows.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ShowEmpty));
    }

    public string? RootPath { get; private set; }
    public BulkObservableCollection<ProjectFileNodeViewModel> Rows { get; } = new();
    public Task SearchTask { get; private set; } = Task.CompletedTask;
    public bool IsSearch => SearchText.Trim().Length > 0;
    public bool ShowEmpty => RootPath is not null && Rows.Count == 0 && !IsLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenSelectedFile))]
    private ProjectFileNodeViewModel? selectedRow;
    public bool CanOpenSelectedFile => SelectedRow is { Entry.IsDirectory: false };
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearch))]
    private string searchText = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty), nameof(IsLoading))]
    private bool isSearching;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty), nameof(IsLoading))]
    private bool isRefreshing;
    public bool IsLoading => IsRefreshing || IsSearching;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? error;
    public bool HasError => Error is not null;
    [ObservableProperty] private bool showIgnored;

    partial void OnSearchTextChanging(string value)
    {
        if (!IsSearch && value.Trim().Length > 0) _treeSelection = SelectedRow;
    }
    partial void OnSearchTextChanged(string value)
    {
        CancelSearch();
        Error = null;
        if (!IsSearch)
        {
            RebuildRows();
            var selection = _treeSelection;
            while (selection is not null && !Rows.Contains(selection)) selection = selection.Parent;
            SelectedRow = selection ?? Rows.FirstOrDefault();
        }
        else SearchTask = SearchCoreAsync();
    }
    partial void OnShowIgnoredChanged(bool value)
    {
        _saveShowIgnored?.Invoke(value);
        CancelWork();
        _ = RefreshAsync();
    }

    public void SetRoot(string? root)
    {
        if (root == RootPath) return;
        CancelWork();
        RootPath = root;
        OnPropertyChanged(nameof(RootPath));
        _service.Invalidate();
        _changes = null;
        _root = root is null ? null : new(new("", true), title: Path.GetFileName(PathUtil.TrimSeparators(root))) { IsExpanded = true };
        _treeSelection = null;
        SelectedRow = null;
        SearchText = "";
        Rows.ReplaceAll([]);
        Error = null;
        OnPropertyChanged(nameof(ShowEmpty));
    }

    public Task RefreshAsync() => RefreshAsync(reloadTree: true);

    internal Task RefreshGitStatusAsync() => RefreshAsync(reloadTree: false);

    private Task RefreshAsync(bool reloadTree)
    {
        if (_disposed || RootPath is not { } path || _root is not { } root) return Task.CompletedTask;
        _reloadRequested |= reloadTree;
        if (_refresh is { IsCompleted: false }) return _refresh;
        return _refresh = RefreshCoreAsync(path, root, _epoch, _work.Token);
    }

    private async Task RefreshCoreAsync(string path, ProjectFileNodeViewModel root, int epoch, CancellationToken token)
    {
        try
        {
            do
            {
                var reloadTree = _reloadRequested;
                _reloadRequested = false;
                var statusRead = ReadGitChangesAsync?.Invoke(path, token);
                // The initial listing can appear while Git is still reading status. If Git saw new paths,
                // reconcile the listing again after that snapshot so a concurrent edit cannot be missed.
                var loadInitialTree = reloadTree && !root.IsLoaded && statusRead is { IsCompleted: false };
                if (loadInitialTree) await ReloadTreeAsync(root, epoch);

                var pathsChanged = false;
                if (statusRead is not null)
                {
                    var changes = await statusRead;
                    if (epoch != _epoch) return;
                    pathsChanged = changes.PathsDifferFrom(_changes);
                    var colorsChanged = _changes is null || !changes.SameColorsAs(_changes);
                    _changes = changes;
                    if (colorsChanged)
                        foreach (var row in Rows) ApplyGitStatus(row);
                }
                if ((reloadTree && !loadInitialTree) || (pathsChanged && !_reloadRequested))
                    await ReloadTreeAsync(root, epoch);
            }
            while (epoch == _epoch && _reloadRequested);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task ReloadTreeAsync(ProjectFileNodeViewModel root, int epoch)
    {
        if (epoch != _epoch) return;
        IsRefreshing = true;
        CancelSearch();
        var searchVersion = _searchVersion;
        _service.Invalidate();
        Error = null;
        var loaded = new HashSet<ProjectFileNodeViewModel>();
        var pending = new Queue<ProjectFileNodeViewModel>();
        pending.Enqueue(root);
        // Only nodes whose children have already been read are eligible for refresh.
        var scan = new Stack<ProjectFileNodeViewModel>();
        scan.Push(root);
        while (scan.TryPop(out var node))
        {
            if (node.IsLoaded || node.IsExpanded) loaded.Add(node);
            foreach (var child in node.Children) if (child.CanExpand) scan.Push(child);
        }
        try
        {
            while (pending.TryDequeue(out var node))
            {
                if (epoch != _epoch) return;
                await LoadAsync(node, epoch, refresh: true);
                foreach (var child in node.Children) if (loaded.Contains(child)) pending.Enqueue(child);
            }
            if (epoch == _epoch && searchVersion == _searchVersion && IsSearch)
                SearchTask = SearchCoreAsync(refresh: true);
        }
        finally { if (epoch == _epoch) IsRefreshing = false; }
    }

    public async Task ToggleAsync(ProjectFileNodeViewModel node)
    {
        if (!node.CanExpand || _disposed) return;
        if (node.Error is not null) node.IsExpanded = true;
        else node.IsExpanded = !node.IsExpanded;
        if (node.IsExpanded && (!node.IsLoaded || node.Error is not null)) await LoadAsync(node, _epoch);
        RebuildRows();
    }

    private async Task LoadAsync(ProjectFileNodeViewModel node, int epoch, bool refresh = false)
    {
        if (RootPath is not { } root || (!refresh && node.IsLoading && node.LoadEpoch == epoch)) return;
        var version = ++node.LoadVersion;
        node.LoadEpoch = epoch;
        node.IsLoading = true;
        node.Error = null;
        try
        {
            var entries = await _service.GetChildrenAsync(root, node.Entry.RelativePath, ShowIgnored, _work.Token);
            if (epoch != _epoch || version != node.LoadVersion) return;
            var previous = node.Children.ToDictionary(n => n.Entry.RelativePath, StringComparer.Ordinal);
            node.Children.Clear();
            foreach (var entry in entries)
                node.Children.Add(previous.TryGetValue(entry.RelativePath, out var existing) && existing.Entry == entry
                    ? existing : new(entry, node));
            node.IsLoaded = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (epoch == _epoch && version == node.LoadVersion) node.Error = Describe(ex); }
        finally
        {
            if (version == node.LoadVersion)
            {
                node.IsLoading = false;
                if (epoch == _epoch) RebuildRows();
            }
        }
    }

    public void CollapseAll()
    {
        if (_root is null) return;
        var pending = new Stack<ProjectFileNodeViewModel>(_root.Children);
        while (pending.TryPop(out var node))
        {
            node.IsExpanded = false;
            foreach (var child in node.Children) pending.Push(child);
        }
        RebuildRows();
        SelectedRow = _root;
    }

    private void RebuildRows()
    {
        if (IsSearch) return;
        var visible = new List<ProjectFileNodeViewModel>();
        if (_root is not null)
        {
            var pending = new Stack<ProjectFileNodeViewModel>();
            pending.Push(_root);
            while (pending.TryPop(out var node))
            {
                ApplyGitStatus(node);
                visible.Add(node);
                if (node.IsExpanded)
                    for (var i = node.Children.Count - 1; i >= 0; i--) pending.Push(node.Children[i]);
            }
        }
        var selection = SelectedRow;
        Rows.ReplaceAll(visible);
        SelectedRow = selection is not null && visible.Contains(selection) ? selection : visible.FirstOrDefault();
    }

    private void ApplyGitStatus(ProjectFileNodeViewModel node) =>
        node.GitStatus = _changes?.StatusOf(node.Entry) ?? ProjectFileStatus.None;

    private async Task SearchCoreAsync(bool refresh = false)
    {
        if (RootPath is not { } root) return;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_work.Token);
        _search = cts;
        var token = cts.Token;
        var version = ++_searchVersion;
        var epoch = _epoch;
        var query = SearchText.Trim();
        var ignored = ShowIgnored;
        var previous = refresh ? Rows.ToDictionary(row => row.Entry.RelativePath, StringComparer.Ordinal) : null;
        var refreshed = refresh ? new List<ProjectFileNodeViewModel>() : null;
        if (!refresh) Rows.ReplaceAll([]);
        IsSearching = true;
        try
        {
            if (!refresh) await Task.Delay(250, token);
            var channel = Channel.CreateBounded<ProjectFileSearchResult>(256);
            var producer = Task.Run(async () =>
            {
                try
                {
                    await foreach (var result in _service.SearchAsync(root, query, ignored, token).ConfigureAwait(false))
                        await channel.Writer.WriteAsync(result, token).ConfigureAwait(false);
                    channel.Writer.TryComplete();
                }
                catch (Exception ex) { channel.Writer.TryComplete(ex); }
            }, CancellationToken.None);
            try
            {
                while (await channel.Reader.WaitToReadAsync(token))
                {
                    if (epoch != _epoch || version != _searchVersion) return;
                    var batch = new List<ProjectFileNodeViewModel>();
                    while (batch.Count < 128 && channel.Reader.TryRead(out var result))
                    {
                        if (result.Entry is { } entry)
                        {
                            var row = previous?.GetValueOrDefault(entry.RelativePath);
                            if (row is null || row.Entry != entry) row = new(entry, showPath: true);
                            batch.Add(row);
                        }
                        else if (result.Error is { } error && (Error?.Length ?? 0) < 2000)
                            Error = Error is null ? error : Error + "\n" + error;
                    }
                    if (refreshed is null)
                    {
                        foreach (var row in batch) ApplyGitStatus(row);
                        MergeSearchRows(batch);
                    }
                    else refreshed.AddRange(batch);
                }
                if (refreshed is not null && epoch == _epoch && version == _searchVersion)
                {
                    foreach (var row in refreshed) ApplyGitStatus(row);
                    refreshed.Sort(CompareSearchRows);
                    var selection = SelectedRow;
                    Rows.ReplaceAll(refreshed);
                    SelectedRow = selection is not null && refreshed.Contains(selection) ? selection : null;
                }
            }
            finally { cts.Cancel(); await producer; }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (epoch == _epoch && version == _searchVersion) Error = Describe(ex); }
        finally
        {
            if (epoch == _epoch && version == _searchVersion) IsSearching = false;
            if (ReferenceEquals(_search, cts)) _search = null;
            cts.Dispose();
        }
    }

    private static int CompareSearchRows(ProjectFileNodeViewModel left, ProjectFileNodeViewModel right)
    {
        var name = StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
        return name != 0 ? name : PathUtil.SortComparer.Compare(left.Entry.RelativePath, right.Entry.RelativePath);
    }

    private void MergeSearchRows(List<ProjectFileNodeViewModel> batch)
    {
        if (batch.Count == 0) return;
        batch.Sort(CompareSearchRows);
        if (Rows.Count == 0 || CompareSearchRows(Rows[^1], batch[0]) <= 0)
        {
            Rows.AddRange(batch);
            return;
        }
        var merged = new List<ProjectFileNodeViewModel>(Rows.Count + batch.Count);
        int existing = 0, added = 0;
        while (existing < Rows.Count && added < batch.Count)
            merged.Add(CompareSearchRows(Rows[existing], batch[added]) <= 0 ? Rows[existing++] : batch[added++]);
        while (existing < Rows.Count) merged.Add(Rows[existing++]);
        while (added < batch.Count) merged.Add(batch[added++]);
        var selected = SelectedRow;
        Rows.ReplaceAll(merged);
        SelectedRow = selected;
    }

    private static string Describe(Exception ex) => ex is Branches.App.Models.GitOperationException git
        ? GitErrorFormatter.Describe(git).Title : ex.Message;

    private void CancelSearch()
    {
        ++_searchVersion;
        _search?.Cancel();
        IsSearching = false;
    }

    private void CancelWork()
    {
        ++_epoch;
        CancelSearch();
        _work.Cancel();
        _work.Dispose();
        _work = new();
        _refresh = null;
        _reloadRequested = false;
        IsRefreshing = false;
    }

    public void Suspend() => CancelWork();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelWork();
        _work.Dispose();
    }
}
