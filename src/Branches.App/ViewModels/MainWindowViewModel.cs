using System.Collections.ObjectModel;
using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Branches.App.Localization;

namespace Branches.App.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private readonly IGitService _git;
    private readonly ProjectRepositoryLoader _repositoryLoader;
    private readonly ISettingsService _settingsService;
    private readonly Action<Exception>? _logger;
    private readonly RepositoryWatchSubscriptions _repositoryWatchers;
    private readonly GitOperationQueue _operations = new();
    private readonly Dictionary<string, bool> _expansion = new();
    private readonly HashSet<BranchNodeViewModel> _liveGroups = new(ReferenceEqualityComparer.Instance);
    private AppSettings _settings = new();
    private readonly ProjectRefreshQueue _projectRefreshes;
    private long _repositorySelection;
    private Task _selectionTask = Task.CompletedTask;
    private CancellationTokenSource? _selectionFetch;
    private bool _nativeGitAvailable = true;
    private bool _trackExpansion = true;
    private bool _rebuildingTree;
    private CancellationTokenSource? _searchCts;

    public MainWindowViewModel(IGitService git, ISettingsService settingsService, Action<Exception>? logger = null,
        IRepositoryWatcherFactory? watchers = null, int logPageSize = 1000)
    {
        _git = git;
        _repositoryLoader = new ProjectRepositoryLoader(git);
        _settingsService = settingsService;
        _logger = logger;
        _repositoryWatchers = new RepositoryWatchSubscriptions(watchers, SynchronizationContext.Current,
            () => _ = RefreshSilentAsync(), logger);
        _projectRefreshes = new ProjectRefreshQueue(action => RunBusyAsync("", action, silent: true), RefreshSelectedProjectAsync);
        _operations.StateChanged += () =>
        {
            IsBusy = _operations.IsBusy;
            CanCancelOperation = _operations.CanCancel;
            NotifyCommands();
        };
        Editor = new Ide.EditorService(() => _settings.Editor, () => _ = SaveSettingsAsync());
        Log = new LogViewModel(git, logPageSize, logger: logger);
        Details = new CommitDetailsViewModel(git, logger: logger);
        Terminal = new TerminalPanelViewModel(() => SelectedRepository?.Path, terminal =>
        {
            _settings.Terminal = terminal;
            _ = SaveSettingsAsync();
        });
        Log.PropertyChanged += OnLogPropertyChanged;
        Log.LoadFailed += Notifications.ShowError;
        Repositories.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ShowWelcome));
        Details.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CommitDetailsViewModel.FlatFiles)) SaveLayout(l => l.FlatChangedFiles = Details.FlatFiles);
        };
    }

    /// <summary>Keyboard shortcuts from settings (defaults until settings are loaded).</summary>
    public KeyBindingMap Keys { get; private set; } = new();

    /// <summary>Changed files and message of the commit selected in the log.</summary>
    public CommitDetailsViewModel Details { get; }

    /// <summary>Embedded terminal in the bottom panel.</summary>
    public TerminalPanelViewModel Terminal { get; }

    /// <summary>Editor selection and opening files and repositories in it.</summary>
    public Ide.EditorService Editor { get; private set; } = null!;

    /// <summary>Editor settings edited by the settings window.</summary>
    public EditorSettings EditorSettings => _settings.Editor;
    public FileViewingSettings FileViewing => _settings.FileViewing;
    private void OnFileViewingChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FileViewingSettings.OpenFilesInNewWindow)) _ = SaveSettingsAsync();
    }

    /// <summary>Opens a working-copy file in the selected IDE. Files absent from the working copy (for example, deleted files) cannot be opened.</summary>
    public void OpenFileInIde(string repositoryPath, string relativePath, int line = 1)
    {
        var full = Path.Combine(repositoryPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(full)) throw new InvalidOperationException(L.T("main.fileNotWorkingTree", relativePath));
        Editor.OpenFile(repositoryPath, relativePath, line);
    }

    /// <summary>Repository of the commit displayed in the details panel (in a project, the repository containing that commit).</summary>
    private string? DetailsRepositoryPath => Details.RepositoryPath ?? Log.RepositoryPath;

    public bool CanOpenFileInIde(FileNodeViewModel? node) =>
        node?.File is { } file && DetailsRepositoryPath is { } path && File.Exists(Path.Combine(path, file.Path.Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>Opens the file selected in the panel in the IDE.</summary>
    public void OpenSelectedFileInIde(FileNodeViewModel? node)
    {
        if (node?.File is not { } file || DetailsRepositoryPath is not { } path) return;
        try { OpenFileInIde(path, file.Path); }
        catch (Exception ex) { HandleException(ex); }
    }

    /// <summary>Opens the repository or project root in the IDE (IDEA loads its <c>.idea</c> settings too).</summary>
    public void OpenRepositoryInIde()
    {
        if (SelectedRepository is not { } repo) return;
        try { Editor.OpenRepository(repo.Path); }
        catch (Exception ex) { HandleException(ex); }
    }

    private void OnLogPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(LogViewModel.SelectedRow) or nameof(LogViewModel.SelectedRows))) return;
        if (Log.RepositoryPath is not { } fallback)
        {
            Details.Clear();
            return;
        }

        // Multiple selected commits show combined changes; a single commit shows normal details. Both properties change sequentially,
        // so read the current state; repeated calls for the same selection do not reload anything.
        if (Log.SelectedRows.Count > 1)
        {
            var repositories = Log.SelectedRows.Select(r => r.RepositoryPath ?? fallback).Distinct(PathUtil.Comparer).ToList();
            if (repositories.Count > 1) Details.ShowMessage(L.T("main.combinedChangesOnlyShown"));
            else _ = Details.ShowRangeAsync(repositories[0], Log.SelectedRows.Select(r => r.Commit).ToList());
        }
        else if (Log.SelectedRow is { } row) _ = Details.ShowAsync(row.RepositoryPath ?? fallback, row.Commit, row.Labels);
        else Details.Clear();
    }

    /// <summary>Diff description for the viewer window; null if the selection is not a file.</summary>
    public DiffViewModel? CreateDiff(FileNodeViewModel? node) =>
        Details.CreateDiffRequest(node) is { } d
            ? new DiffViewModel(_git, d.RepositoryPath, d.Request, d.Title, (file, line) => OpenFileInIde(d.RepositoryPath, file.Path, line))
            : null;

    /// <summary>File view at the selected commit's revision; null if the selection is not a file.</summary>
    public FileViewViewModel? CreateFileView(FileNodeViewModel? node) =>
        Details.CreateFileViewRequest(node) is { } r
            ? new FileViewViewModel(_git, r.RepositoryPath, r.Hash, r.File, r.FromParent, r.ParentIndex, r.Title,
                (file, line) => OpenFileInIde(r.RepositoryPath, file.Path, line))
            : null;

    /// <summary>File History: restricts the log to commits changing this path (in a project, in this file's repository).</summary>
    public void ShowFileHistory(FileNodeViewModel? node)
    {
        if (node?.File is not { } file) return;
        if (Log.IsMultiRepository && DetailsRepositoryPath is { } path)
            Log.RepositoryFilter = Log.RepositoryChoices.FirstOrDefault(c => PathUtil.Same(c.Path ?? "", path)) ?? Log.RepositoryFilter;
        Log.PathFilter = file.Path;
    }

    /// <summary>Commit log with a graph for the selected repository.</summary>
    public LogViewModel Log { get; }
    public OperationNotificationsViewModel Notifications { get; } = new();

    public ObservableCollection<RepositoryItemViewModel> Repositories { get; } = [];
    public BulkObservableCollection<BranchNodeViewModel> BranchTree { get; } = [];
    internal event EventHandler? BranchTreeChanging;
    internal event EventHandler? BranchTreeChanged;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    [NotifyCanExecuteChangedFor(nameof(FetchCommand))]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveRepositoryCommand))]
    private RepositoryItemViewModel? selectedRepository;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckoutCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleFavoriteCommand))]
    private BranchNodeViewModel? selectedBranch;

    partial void OnSelectedBranchChanging(BranchNodeViewModel? value) => ITreeRow.Reveal(value);

    [ObservableProperty]
    private string searchText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPushFromCommit))]
    private bool isBusy;

    [ObservableProperty]
    private string statusText = L.T("common.ready");

    [ObservableProperty]
    private string? errorTitle;

    [ObservableProperty]
    private string? errorDetails;

    [ObservableProperty]
    private string currentBranchLabel = L.T("common.noBranchSelected");

    [ObservableProperty]
    private int incomingCommitCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPushFromCommit))]
    private bool hasCommits;

    [ObservableProperty]
    private bool branchesPanelVisible = true;

    [ObservableProperty]
    private double branchesPanelWidth = 300;

    [ObservableProperty]
    private bool groupByDirectory = true;

    [ObservableProperty]
    private bool groupByRepository;

    [ObservableProperty]
    private bool showRecentBranches = true;

    /// <summary>Whether the log's repository column is expanded (names instead of colored stripes).</summary>
    [ObservableProperty]
    private bool logRepositoryColumnExpanded;

    [ObservableProperty]
    private bool detailsPanelVisible = true;

    [ObservableProperty]
    private double detailsPanelWidth = 360;

    private bool _loaded;

    /// <summary>While the repository list is empty, show an invitation to add a repository instead of empty panels (after settings first load).</summary>
    public bool ShowWelcome => _loaded && Repositories.Count == 0 && !IsQuestionsMode;

    public bool HasError => ErrorTitle is not null;
    public bool HasSelectedBranch => SelectedBranch?.Branch is not null;
    public bool CanRenameOrDelete => SelectedBranch?.Branch is { Kind: BranchKind.Local } && SelectedBranch?.IsCurrent == false;

    /// <summary>
    /// Current branch. In a project, the branch shared by all repositories if identical; otherwise null (see <see cref="CurrentBranchFor"/>).
    /// </summary>
    public string? CurrentBranchName
    {
        get
        {
            var currents = LoadedMembers.Where(m => m.State!.HasCommits).Select(m => m.State!.CurrentBranch).Distinct().ToList();
            return currents.Count == 1 ? currents[0] : null;
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        CancelPendingSearch();
        if (string.IsNullOrWhiteSpace(value)) RebuildTree();
        else
        {
            _searchCts = new CancellationTokenSource();
            _ = RebuildAfterTypingAsync(_searchCts.Token);
        }
    }

    private void CancelPendingSearch()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
    }

    /// <summary>Applies the current query before moving from the search field to the tree.</summary>
    public void FlushBranchSearch()
    {
        if (_searchCts is not null) RebuildTree();
    }

    private async Task RebuildAfterTypingAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(250, token);
            token.ThrowIfCancellationRequested();
            RebuildTree();
        }
        catch (OperationCanceledException) { }
    }

    partial void OnSelectedRepositoryChanged(RepositoryItemViewModel? oldValue, RepositoryItemViewModel? newValue)
    {
        var selection = ++_repositorySelection;
        _selectionFetch?.Cancel();
        CancelPendingSearch();
        ClearWorkingFile();
        _projectFiles?.SetRoot(newValue?.Path);
        _repositoryWatchers.Clear();
        _members = [];
        ++_pushAvailabilityGeneration;
        HasUnpushedCommits = false;
        IncomingCommitCount = 0;
        OnMembersChanged();
        BranchTree.Clear();
        ClearOperationState();
        Log.SetRepository(newValue?.Path);
        HasCommits = false;
        if (newValue is null)
        {
            CurrentBranchLabel = L.T("common.noBranchSelected");
            return;
        }

        CurrentBranchLabel = L.T("common.loading");
        _settings.Repositories = [newValue.Path, .. _settings.Repositories.Where(path => !PathUtil.Comparer.Equals(path, newValue.Path))];
        if (!newValue.IsPinned) MoveRepositoryToSavedPosition(newValue);
        _settings.SelectedRepository = newValue.Path;
        var switching = oldValue is not null && !PathUtil.Same(oldValue.Path, newValue.Path);
        _selectionTask = SaveAndRefreshAsync(newValue, selection, switching);
    }

    partial void OnSelectedBranchChanged(BranchNodeViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelectedBranch));
        OnPropertyChanged(nameof(CanRenameOrDelete));
        if (!_rebuildingTree) ApplyBranchFilter(value);
    }

    /// <summary>Selecting a branch filters the log, as in IDEA; selecting a folder or section shows all. Clearing selection (null) leaves the filter unchanged.</summary>
    private void ApplyBranchFilter(BranchNodeViewModel? node)
    {
        if (node is null) return;
        if (node.Branch is { } branch)
        {
            // A same-named branch may be absent from some project repositories; the log reads only repositories containing it.
            var sources = IsMultiRepository
                ? node.Branches.Select(b => b.Repository).OfType<string>().Distinct(PathUtil.Comparer).ToList()
                : null;
            Log.SetBranchFilter([branch.FullRef], branch.Name, sources);
        }
        else if (node.IsHead) Log.SetBranchFilter(["HEAD"], "HEAD");
        else Log.ClearBranchFilter();
    }

    partial void OnErrorTitleChanged(string? value) => OnPropertyChanged(nameof(HasError));

    partial void OnBranchesPanelVisibleChanged(bool value)
    {
        SaveLayout(l => l.BranchesPanelVisible = value);
        if (!value) _projectFiles?.Suspend();
        NotifyLeftPanelButtons();
    }

    partial void OnBranchesPanelWidthChanged(double value) =>
        SaveLayout(l => l.BranchesPanelWidth = Math.Clamp(value, LayoutSettings.MinPanelWidth, LayoutSettings.MaxPanelWidth));

    partial void OnDetailsPanelVisibleChanged(bool value) => SaveLayout(l => l.DetailsPanelVisible = value);

    partial void OnDetailsPanelWidthChanged(double value) =>
        SaveLayout(l => l.DetailsPanelWidth = Math.Clamp(value, LayoutSettings.MinPanelWidth, LayoutSettings.MaxPanelWidth));

    partial void OnGroupByDirectoryChanged(bool value)
    {
        SaveLayout(l => l.GroupByDirectory = value);
        RebuildTree();
    }

    partial void OnGroupByRepositoryChanged(bool value)
    {
        SaveLayout(l => l.GroupByRepository = value);
        RebuildTree();
    }

    partial void OnShowRecentBranchesChanged(bool value) => SaveLayout(l => l.ShowRecentBranches = value);

    partial void OnLogRepositoryColumnExpandedChanged(bool value)
    {
        Log.Metrics.RepositoryColumnExpanded = value;
        SaveLayout(l => l.LogRepositoryColumnExpanded = value);
    }

    private bool _applyingLayout;

    private void SaveLayout(Action<LayoutSettings> update)
    {
        if (_applyingLayout) return;
        update(_settings.Layout);
        _ = SaveSettingsAsync();
    }

    private void ApplyLayout(LayoutSettings layout)
    {
        _applyingLayout = true;
        try
        {
            BranchesPanelVisible = layout.BranchesPanelVisible;
            BranchesPanelWidth = layout.BranchesPanelWidth;
            GroupByDirectory = layout.GroupByDirectory;
            GroupByRepository = layout.GroupByRepository;
            ShowRecentBranches = layout.ShowRecentBranches;
            LogRepositoryColumnExpanded = layout.LogRepositoryColumnExpanded;
            DetailsPanelVisible = layout.DetailsPanelVisible;
            DetailsPanelWidth = layout.DetailsPanelWidth;
            Details.FlatFiles = layout.FlatChangedFiles;
            if (_projectFiles is not null) _projectFiles.ShowIgnored = layout.ShowIgnoredProjectFiles;
        }
        finally
        {
            _applyingLayout = false;
        }
    }

    public async Task InitializeAsync()
    {
        _settings.FileViewing.PropertyChanged -= OnFileViewingChanged;
        _settings = await _settingsService.LoadAsync();
        _settings.FileViewing.PropertyChanged += OnFileViewingChanged;
        OnPropertyChanged(nameof(FileViewing));
        Keys = new KeyBindingMap(_settings.KeyBindings);
        ApplyLayout(_settings.Layout);
        _settings.Repositories = _settings.Repositories.Select(SafeNormalize).Distinct(PathUtil.Comparer).ToList();
        var known = _settings.Repositories.ToHashSet(PathUtil.Comparer);
        _settings.PinnedRepositories = _settings.PinnedRepositories.Select(SafeNormalize)
            .Where(known.Contains).Distinct(PathUtil.Comparer).ToList();
        var pinned = _settings.PinnedRepositories.ToHashSet(PathUtil.Comparer);
        Repositories.Clear();
        foreach (var path in RepositoryPathsInDisplayOrder())
            Repositories.Add(new RepositoryItemViewModel(path) { IsPinned = pinned.Contains(path) });
        _loaded = true;
        OnPropertyChanged(nameof(ShowWelcome));

        _nativeGitAvailable = await _git.IsGitAvailableAsync();
        SelectedRepository = Repositories.FirstOrDefault(r => PathUtil.Same(r.Path, _settings.SelectedRepository))
            ?? Repositories.FirstOrDefault();
        if (!_nativeGitAvailable && SelectedRepository is null) ShowNativeGitNotFound();
        // After selecting a repository, open the first tab in its directory if no saved tabs exist.
        Terminal.Load(_settings.Terminal);
        await _selectionTask;
    }

    // Keep recency independently of pin order so an unpinned project returns to its previous place.
    private IEnumerable<string> RepositoryPathsInDisplayOrder() =>
        _settings.PinnedRepositories.Union(_settings.Repositories, PathUtil.Comparer);

    private void MoveRepositoryToSavedPosition(RepositoryItemViewModel repository)
    {
        var from = Repositories.IndexOf(repository);
        var to = RepositoryPathsInDisplayOrder().ToList().FindIndex(path => PathUtil.Comparer.Equals(path, repository.Path));
        if (from >= 0 && to >= 0 && from != to) Repositories.Move(from, to);
    }

    public async Task ToggleRepositoryPinAsync(RepositoryItemViewModel repository)
    {
        if (!Repositories.Contains(repository)) return;
        _settings.PinnedRepositories = repository.IsPinned
            ? _settings.PinnedRepositories.Where(path => !PathUtil.Comparer.Equals(path, repository.Path)).ToList()
            : [.. _settings.PinnedRepositories, repository.Path];
        repository.IsPinned = !repository.IsPinned;
        MoveRepositoryToSavedPosition(repository);
        await SaveSettingsAsync();
    }

    /// <summary>
    /// Adds a repository. A directory inside a repository is replaced with its root; a directory that is not itself a repository
    /// but contains repositories is added as a project.
    /// </summary>
    public async Task AddRepositoryAsync(string path)
    {
        ClearError();
        string? root;
        try { root = await _git.GetRepositoryRootAsync(path); }
        catch (Exception ex) { HandleException(ex); return; }

        var isProject = false;
        if (root is null || !PathUtil.SameLocation(root, path))
        {
            // A project takes precedence over a directory inside another repository: open its own nested repositories if present.
            if ((await ProjectRepositoryLoader.FindRepositoriesAsync(path)).Count > 0)
            {
                root = path;
                isProject = true;
            }
        }

        if (root is null)
        {
            ShowError(L.T("main.notGitRepository"),
                L.T("main.nNnoGitRepositories", path, ProjectDetector.DefaultDepth));
            return;
        }

        root = PathUtil.Normalize(root);
        var existing = Repositories.FirstOrDefault(r => PathUtil.SameLocation(r.Path, root));
        if (!ReferenceEquals(SelectedRepository, existing) && !await TryLeaveProjectAsync()) return;
        if (existing is null)
        {
            existing = new RepositoryItemViewModel(root);
            Repositories.Add(existing);
        }

        var alreadySelected = ReferenceEquals(SelectedRepository, existing);
        SelectedRepository = existing;
        if (alreadySelected)
        {
            await SaveSettingsAsync();
            await QueueRefreshAsync(existing, silent: false);
        }
        else
        {
            await _selectionTask;
        }

        if (!ReferenceEquals(SelectedRepository, existing) || !existing.IsAvailable || HasError) return;
        if (isProject && existing.Members is { } members)
            ShowSuccess(L.T("main.projectOpened", members.Count, L.Plural("plural.repository", members.Count)));
        else if (!PathUtil.SameLocation(path, root)) ShowSuccess(L.T("main.repositoryFolderSelected", root));
        else Notifications.ShowSuccess(L.T("notifications.repositoryOpened", existing.DisplayName));
    }

    [RelayCommand(CanExecute = nameof(CanUseRepository))]
    public Task RefreshAsync() => QueueRefreshAsync(SelectedRepository, silent: false, notify: true);

    /// <summary>Background refresh (for example, on returning to the window): leaves status and error messages unchanged.</summary>
    public Task RefreshSilentAsync() => QueueRefreshAsync(SelectedRepository, silent: true);

    [RelayCommand(CanExecute = nameof(CanUseRepository))]
    private async Task FetchAsync()
    {
        if (SelectedRepository is not { } repo) return;
        var targets = LoadedMembers.Select(m => (m, true)).ToList();
        if (targets.Count == 0) targets = _members.Select(m => (m, true)).ToList();
        await RunOnMembersAsync(L.T("main.fetchingChanges"), targets, async (member, _, ct) =>
        {
            await _git.FetchAsync(member.Path, ct);
            return null;
        }, _ => L.T("common.fetchFinished"), network: true, parallel: true);
    }

    [RelayCommand(CanExecute = nameof(CanCheckout))]
    private async Task CheckoutAsync()
    {
        if (SelectedBranch is not { Branch: { } branch } node || node.IsCurrentEverywhere) return;
        await CheckoutBranchesAsync(node.Branches);
    }

    public Task CheckoutBranchAsync(BranchInfo branch) => CheckoutBranchesAsync([branch]);

    /// <summary>
    /// Checks out a branch in all listed repositories (one in normal mode). Repositories where it is already current are skipped.
    /// If checkout fails in some repositories, offer to restore the others to their previous branches.
    /// </summary>
    public async Task CheckoutBranchesAsync(IReadOnlyList<BranchInfo> branches, string? localName = null, bool useExistingTracking = false)
    {
        if (SelectedRepository is null) return;
        var targets = branches.Where(b => !b.IsCurrent && b.Kind != BranchKind.Tag).ToList();
        if (targets.Count == 0) return;
        var blocked = targets.FirstOrDefault(b => b.Kind == BranchKind.Local && b.WorktreePath is not null);
        if (blocked is not null)
        {
            ShowWorktreeError(blocked);
            return;
        }

        var name = localName ?? targets[0].Name;
        var members = targets.Select(b => (Member: MemberOf(b.Repository), Branch: b)).Where(t => t.Member is not null).Select(t => (t.Member!, t.Branch)).ToList();
        var previous = members.ToDictionary(t => t.Item1, t => t.Item1.State);
        var created = new Dictionary<ProjectMember, (string Name, string? Tip, TrackingCheckoutState Before, TrackingCheckoutState? After)>();
        await RunOnMembersAsync(L.T("common.checkingOut", (localName ?? targets[0].Name)), members, async (member, branch, ct) =>
        {
            var matchingName = useExistingTracking ? null : localName?.Trim();
            if (branch.Kind == BranchKind.Remote && FindTrackingLocal(branch.Name, member.Path, matchingName) is { } tracking)
            {
                if (tracking.IsCurrent) return null;
                branch = tracking;
            }
            var local = branch.Kind == BranchKind.Remote ? localName : null;
            var createdName = members.Count > 1 && branch.Kind == BranchKind.Remote
                ? GitService.TrackingCheckoutName(branch.Name, local)
                : null;
            TrackingCheckoutState? original = null;
            string? expectedTip = null;
            if (createdName is not null)
            {
                expectedTip = await _git.ResolveRevisionAsync(member.Path, branch.FullRef, ct);
                original = await _git.ReadTrackingCheckoutStateAsync(member.Path, createdName, ct);
                previous[member] = original.Repository;
            }

            var checkoutOutcome = await CheckoutAllowingLocalChangesAsync(member.Path, branch, local, member.Name, ct);
            if (checkoutOutcome is not null) return checkoutOutcome;

            if (createdName is not null && original is not null)
            {
                TrackingCheckoutState? current = null;
                try { current = await _git.ReadTrackingCheckoutStateAsync(member.Path, createdName, CancellationToken.None); }
                catch (Exception ex) when (ex is GitOperationException or RepositoryUnavailableException or IOException or UnauthorizedAccessException)
                {
                    _logger?.Invoke(ex);
                }
                if (current?.LocalBranch(createdName)?.UpstreamReference != branch.FullRef) current = null;
                created[member] = (createdName, expectedTip, original, current);
            }
            return null;
        }, results =>
        {
            if (results.All(r => r.Skipped)) return L.T("common.checkoutCancelled");
            return SelectedRepository?.CurrentBranch is { } current ? L.T("main.currentBranch", current) : L.T("main.checkedOut", name);
        }, rollback: async (member, ct) =>
        {
            if (created.TryGetValue(member, out var checkout))
            {
                var actual = await _git.ReadTrackingCheckoutStateAsync(member.Path, checkout.Name, ct);
                if (checkout.Tip is not { } tip || checkout.After is not { } after || checkout.Before.LocalBranch(checkout.Name) is not null ||
                    after.Repository.CurrentBranch != checkout.Name || after.Repository.HeadCommit != tip ||
                    actual.Repository.CurrentBranch != checkout.Name || actual.Repository.HeadCommit != tip ||
                    actual.Repository.Operation != after.Repository.Operation ||
                    actual.LocalReflog != after.LocalReflog ||
                    !actual.Configuration.SequenceEqual(after.Configuration))
                    throw new InvalidOperationException(L.T("project.trackingCheckoutChanged", checkout.Name));

                await RestoreCheckoutAsync(member, previous[member], ct);
                try
                {
                    await _git.RemoveCreatedTrackingBranchAsync(member.Path, checkout.Name, tip, checkout.Before, after, ct);
                }
                catch (Exception error) when (error is GitOperationException or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    throw new TrackingCheckoutRollbackException(checkout.Name, error);
                }
            }
            else await RestoreCheckoutAsync(member, previous[member], ct);
        });
    }

    private sealed class TrackingCheckoutRollbackException(string branch, Exception error)
        : IOException(L.T("project.trackingCheckoutPartiallyRolledBack", branch), error);

    /// <summary>Local branch already tracking the remote branch (in the specified repository, or the first by default).</summary>
    public BranchInfo? FindTrackingLocal(string remoteName, string? repositoryPath = null, string? localName = null) =>
        (repositoryPath is null ? LoadedMembers.FirstOrDefault() : MemberOf(repositoryPath))?.State?.Branches
        .FirstOrDefault(b => b.Kind == BranchKind.Local && b.HasRemoteUpstream && b.Upstream == remoteName &&
            (localName is null || b.Name == localName));

    public Task CheckoutRemoteAsync(string localName)
    {
        if (SelectedBranch is not { Branch.Kind: BranchKind.Remote } node) return Task.CompletedTask;
        return CheckoutBranchesAsync(node.Branches, localName);
    }

    /// <summary>New branch from the current branch (or <paramref name="startPoint"/>) in the primary repository; in a project, in every repository where possible.</summary>
    public Task CreateBranchAsync(string name, bool checkout, string? startPoint = null)
    {
        var targets = startPoint is null
            ? LoadedMembers.Where(m => m.State!.HasCommits).Select(m => (m.Path, m.State!.CurrentBranch ?? "HEAD")).ToList()
            : LoadedMembers.Take(IsMultiRepository ? int.MaxValue : 1).Select(m => (m.Path, startPoint)).ToList();
        return CreateBranchInAsync(name, checkout, targets);
    }

    /// <summary>New branch in selected repositories: repository path and branch start point.</summary>
    public async Task CreateBranchInAsync(string name, bool checkout, IReadOnlyList<(string RepositoryPath, string StartPoint)> targets)
    {
        if (SelectedRepository is null || targets.Count == 0) return;
        var members = targets.Select(t => (Member: MemberOf(t.RepositoryPath), t.StartPoint)).Where(t => t.Member is not null).Select(t => (t.Member!, t.StartPoint)).ToList();
        var previous = members.ToDictionary(t => t.Item1, t => t.Item1.State);
        await RunOnMembersAsync(L.T("main.creatingBranch", name), members, async (member, start, ct) =>
        {
            await _git.CreateBranchAsync(member.Path, name, start, checkout, ct);
            return null;
        }, _ => checkout ? L.T("main.currentBranch", SelectedRepository?.CurrentBranch ?? name) : L.T("main.branchCreated", name),
        rollback: async (member, ct) =>
        {
            // Roll back creation: return to the previous branch and delete the created branch to restore repository consistency.
            if (checkout) await RestoreCheckoutAsync(member, previous[member], ct);
            await _git.DeleteBranchAsync(member.Path, name, ct);
        });
    }

    public Task RenameSelectedAsync(string newName) =>
        SelectedBranch is { } node ? RenameAsync(node, newName) : Task.CompletedTask;

    /// <summary>Renames the node's branch in all repositories in <paramref name="branches"/> (all containing repositories by default).</summary>
    public async Task RenameAsync(BranchNodeViewModel node, string newName, IReadOnlyList<BranchInfo>? branches = null)
    {
        if (SelectedRepository is not { } repo || node is not { Branch.Kind: BranchKind.Local }) return;
        var branch = node.Branch!;
        var members = (branches ?? node.Branches).Select(b => (Member: MemberOf(b.Repository), Branch: b)).Where(t => t.Member is not null).Select(t => (t.Member!, t.Branch)).ToList();
        await RunOnMembersAsync(L.T("main.renamingBranch", branch.Name), members, async (member, b, ct) =>
        {
            await _git.RenameBranchAsync(member.Path, b.Name, newName, ct);
            return null;
        }, results =>
        {
            ReplaceFavorite(repo, branch, newName);
            return L.T("main.branchRenamed", newName);
        });
        await SaveSettingsAsync();
    }

    public Task DeleteSelectedAsync() =>
        SelectedBranch is { } node ? DeleteAsync(node) : Task.CompletedTask;

    /// <summary>Deletes the node's local branch in all repositories in <paramref name="branches"/> (all containing repositories by default).</summary>
    public async Task DeleteAsync(BranchNodeViewModel node, IReadOnlyList<BranchInfo>? branches = null)
    {
        if (node is not { Branch: { Kind: BranchKind.Local } branch }) return;
        var targetBranches = (branches ?? node.Branches).Where(b => !b.IsCurrent).ToList();
        if (targetBranches.Count == 0) return;
        var blocked = targetBranches.FirstOrDefault(b => b.WorktreePath is not null);
        if (blocked is not null)
        {
            ShowWorktreeError(blocked);
            return;
        }

        await DeleteBranchesAsync(targetBranches, branch);
    }

    internal async Task DeleteBranchesAsync(IReadOnlyList<BranchInfo> branches, BranchInfo? singleBranch = null)
    {
        // Dismissing the confirmation can start a refresh on activation. RunOnMembersAsync queues the deletion behind it.
        if (SelectedRepository is not { } repo) return;
        var members = branches.Where(b => b is { Kind: BranchKind.Local, IsCurrent: false, WorktreePath: null })
            .Select(b => (Member: MemberOf(b.Repository), Branch: b))
            .Where(t => t.Member is not null)
            .DistinctBy(t => (t.Member!.Path, t.Branch.Name))
            .Select(t => (t.Member!, t.Branch)).ToList();
        if (members.Count == 0) return;
        var status = singleBranch is null ? L.T("branchActions.deletingSelected") : L.T("main.deletingBranch", singleBranch.Name);
        await RunOnMembersAsync(status, members, async (member, b, ct) =>
        {
            try
            {
                await _git.DeleteBranchAsync(member.Path, b.Name, ct);
            }
            catch (GitOperationException ex) when (UnmergedDeletePrompt is not null && GitErrorFormatter.IsNotFullyMerged(ex))
            {
                // Force deletion loses commits reachable nowhere else, so show those commits first.
                var commits = await _git.GetUnmergedCommitsAsync(member.Path, b.Name, ct);
                var title = IsMultiRepository ? $"{b.Name} ({member.Name})" : b.Name;
                if (!await UnmergedDeletePrompt(new UnmergedDeleteRequest(title, commits))) return ProjectOperationExecutor.Skip(L.T("main.deletionCancelledLower"));
                await _git.ForceDeleteBranchAsync(member.Path, b.Name, ct);
            }
            return null;
        }, results =>
        {
            if (results.All(r => r.Skipped)) return L.T("main.deletionCancelled");
            var deleted = members.Where((_, i) => results[i].Success && !results[i].Skipped).Select(t => t.Branch).ToList();
            foreach (var branch in deleted)
                FavoriteSet(repo).Remove(BranchTreeBuilder.FavoriteKey(branch));
            return singleBranch is null ? L.T("branchActions.deletedSelected", deleted.Count) : L.T("main.branchDeleted", singleBranch.Name);
        }, itemLabel: singleBranch is null ? b => b.Name : null);
        await SaveSettingsAsync();
    }

    public async Task<string?> ValidateBranchNameAsync(string name)
    {
        var path = PrimaryPath;
        if (path is null) return null;
        try { return await _git.ValidateBranchNameAsync(path, name); }
        catch (Exception ex) { return ex.Message; }
    }

    [RelayCommand(CanExecute = nameof(CanSelectBranch))]
    private Task ToggleFavoriteAsync() => SelectedBranch is { } node ? ToggleFavoriteAsync(node) : Task.CompletedTask;

    /// <summary>Adds or removes a branch favorite (shared by same-named branches in a project).</summary>
    public async Task ToggleFavoriteAsync(BranchNodeViewModel node)
    {
        if (SelectedRepository is not { } repo || node.Branch is not { } branch) return;
        var set = FavoriteSet(repo);
        var key = BranchTreeBuilder.FavoriteKey(branch);
        if (!set.Add(key)) set.Remove(key);
        RebuildTree();
        await SaveSettingsAsync();
    }

    [RelayCommand(CanExecute = nameof(CanUseRepository))]
    private async Task RemoveRepositoryAsync()
    {
        if (SelectedRepository is not { } item || !await TryLeaveProjectAsync() || !ReferenceEquals(SelectedRepository, item)) return;
        var index = Repositories.IndexOf(item);
        Repositories.Remove(item);
        _settings.Repositories = _settings.Repositories.Where(path => !PathUtil.Comparer.Equals(path, item.Path)).ToList();
        _settings.PinnedRepositories = _settings.PinnedRepositories.Where(path => !PathUtil.Comparer.Equals(path, item.Path)).ToList();
        _settings.Favorites.Remove(item.Path);
        SelectedRepository = Repositories.Count == 0 ? null : Repositories[Math.Min(index, Repositories.Count - 1)];
        _settings.SelectedRepository = SelectedRepository?.Path;
        await SaveSettingsAsync();
    }

    internal async Task SelectRepositoryAsync(RepositoryItemViewModel repository)
    {
        if (ReferenceEquals(SelectedRepository, repository) || !Repositories.Contains(repository)
            || !await TryLeaveProjectAsync() || !Repositories.Contains(repository)) return;
        SelectedRepository = repository;
    }

    private void ClearError() { ErrorTitle = null; ErrorDetails = null; }

    public void ReportError(Exception ex) => HandleException(ex);

    private bool CanUseRepository() => SelectedRepository is not null && !IsBusy;
    private bool CanCheckout() => CanSelectBranch() && SelectedBranch is { Branch.Kind: not BranchKind.Tag, IsCurrentEverywhere: false };
    private bool CanSelectBranch() => SelectedBranch?.Branch is not null && !IsBusy;

    private bool IsCurrentSelection(RepositoryItemViewModel repo, long selection) =>
        selection == _repositorySelection && ReferenceEquals(repo, SelectedRepository);

    private async Task SaveAndRefreshAsync(RepositoryItemViewModel repo, long selection, bool switching)
    {
        using var fetch = switching ? new CancellationTokenSource() : null;
        _selectionFetch = fetch;
        try
        {
            await SaveSettingsAsync();
            if (IsCurrentSelection(repo, selection)) await QueueRefreshAsync(repo, silent: false);
            if (fetch is not null && !fetch.IsCancellationRequested && LoadedMembers.Any())
                await FetchOnSwitchAsync(repo, selection, fetch.Token);
        }
        catch (Exception ex)
        {
            if (IsCurrentSelection(repo, selection)) HandleException(ex);
            else _logger?.Invoke(ex);
        }
        finally
        {
            if (ReferenceEquals(_selectionFetch, fetch)) _selectionFetch = null;
        }
    }

    // Show local state first. Serialize fetch with other Git operations, including a manual Update.
    private Task FetchOnSwitchAsync(RepositoryItemViewModel repo, long selection, CancellationToken switched) =>
        RunBusyAsync("", async cancel =>
        {
            if (switched.IsCancellationRequested || !IsCurrentSelection(repo, selection)) return;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(switched, cancel);
            var targets = LoadedMembers.Select(m => (m, true)).ToList();
            var previousStatus = StatusText;
            StatusText = L.T("main.fetchingChanges");
            try
            {
                var results = await ProjectOperationExecutor.ExecuteAsync(targets, async (member, _, ct) =>
                {
                    if ((await _git.GetRemotesAsync(member.Path, ct)).Count == 0)
                        return ProjectOperationExecutor.Skip("");
                    await _git.FetchAsync(member.Path, ct);
                    return null;
                }, parallel: true, stop.Token);
                if (switched.IsCancellationRequested || !IsCurrentSelection(repo, selection)) return;
                foreach (var result in results)
                    if (result.Error is { } error) ReportFetchFailure(result.Member.Name, error);
                if (results.All(r => r.Skipped)) return;
            }
            catch (OperationCanceledException) when (switched.IsCancellationRequested) { }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (!switched.IsCancellationRequested && IsCurrentSelection(repo, selection))
                    ReportFetchFailure(repo.DisplayName, ex);
            }
            finally
            {
                if (IsCurrentSelection(repo, selection) && StatusText == L.T("main.fetchingChanges")) StatusText = previousStatus;
            }
            // A failed fetch can still have updated some remote references.
            if (!switched.IsCancellationRequested && IsCurrentSelection(repo, selection)) await RefreshCoreAsync(repo);
        }, silent: true, cancellable: true);

    private void ReportFetchFailure(string repository, Exception error)
    {
        var (title, details) = Describe(error);
        if (title is not null) Notifications.ShowError($"{repository} · {title}", details);
    }

    private Task QueueRefreshAsync(RepositoryItemViewModel? repo, bool silent, bool notify = false)
    {
        if (repo is null) return Task.CompletedTask;
        if (_nativeGitAvailable || RepositoryLocation.Parse(repo.Path).IsWsl)
            return _projectRefreshes.EnqueueAsync(repo, _repositorySelection, silent, notify);

        if (!silent) ShowNativeGitNotFound();
        return Task.CompletedTask;
    }

    private void ShowNativeGitNotFound() => ShowError(L.T("main.gitNotFound"), NativeGitRunner.NotFoundMessage());

    private async Task RefreshSelectedProjectAsync(RepositoryItemViewModel repo, long selection, bool silent, bool notify)
    {
        if (!IsCurrentSelection(repo, selection)) return;
        if (!silent)
        {
            ClearError();
            StatusText = L.T("common.updating");
        }

        // Explicit refresh rediscovers project repositories: they may have been added or removed on disk.
        await RefreshCoreAsync(repo, resolveMembers: !silent);
        if (silent || !IsCurrentSelection(repo, selection) || !LoadedMembers.Any() || HasError) return;
        var branches = LoadedMembers.SelectMany(m => m.State!.Branches).Where(b => b.Kind != BranchKind.Tag)
            .Select(b => (b.Kind, b.Name)).Distinct().Count();
        StatusText = IsMultiRepository
            ? L.T("main.branchCountInRepositories", branches, _members.Count, L.Plural("plural.inRepositories", _members.Count))
            : L.T("main.branchCount", branches);
        if (notify) Notifications.ShowSuccess(L.T("notifications.refreshed"));
    }

    private Task RunBusyAsync(string status, Func<Task> action, bool silent = false) =>
        RunBusyAsync(status, _ => action(), silent, cancellable: false);

    private Task RunBusyAsync(string status, Func<CancellationToken, Task> action, bool silent, bool cancellable) =>
        _operations.EnqueueAsync(async token =>
        {
            try
            {
                if (!silent)
                {
                    ClearError();
                    StatusText = status;
                }
                await action(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                StatusText = L.T("main.operationCancelled");
            }
            catch (Exception ex)
            {
                HandleException(ex);
            }
        }, cancellable);

    private void HandleException(Exception ex)
    {
        var (title, details) = Describe(ex);
        if (title is not null) ShowError(title, details);
    }

    /// <summary>User-facing error title and details; null means no error should be displayed (cancellation).</summary>
    private (string? Title, string? Details) Describe(Exception ex)
    {
        switch (ex)
        {
            case TrackingCheckoutRollbackException partial:
                var cleanup = Describe(partial.InnerException!);
                return (partial.Message, cleanup.Details ?? cleanup.Title);
            case SmartCheckoutRecoveryException recovery:
                var checkout = Describe(recovery.InnerException!);
                return (checkout.Title ?? L.T("main.operationCancelled"),
                    string.IsNullOrWhiteSpace(checkout.Details) ? recovery.Message : checkout.Details + "\n\n" + recovery.Message);
            case OperationCanceledException:
                return (null, null);
            case GitOperationException git:
                var description = GitErrorFormatter.Describe(git);
                return (description.Title, description.Details);
            case ArgumentException arg:
                return (L.T("main.invalidInput"), arg.Message);
            case Git.WslUnavailableException wsl:
                // This is WSL state rather than an application error: do not log it; explain how to start WSL.
                return (L.T("main.wslNotResponding"), wsl.Message);
            case InvalidOperationException or IOException or UnauthorizedAccessException:
                _logger?.Invoke(ex);
                return (L.T("main.operationFailed"), ex.Message);
            default:
                _logger?.Invoke(ex);
                return (L.T("main.unexpectedError"), ex.Message);
        }
    }

    private async Task<string?> SaveSettingsAsync()
    {
        try
        {
            await _settingsService.SaveAsync(_settings);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger?.Invoke(ex);
            ShowError(L.T("main.failedSaveSettings"), ex.Message);
            return ex.Message;
        }
    }

    private void NotifyCommands()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        FetchCommand.NotifyCanExecuteChanged();
        UpdateCommand.NotifyCanExecuteChanged();
        CheckoutCommand.NotifyCanExecuteChanged();
        ToggleFavoriteCommand.NotifyCanExecuteChanged();
        RemoveRepositoryCommand.NotifyCanExecuteChanged();
    }

    private static string OperationText(RepositoryOperation operation) => operation switch
    {
        RepositoryOperation.Merge => L.T("main.mergeProgress"),
        RepositoryOperation.Rebase => L.T("main.rebaseProgress"),
        RepositoryOperation.CherryPick => L.T("main.cherryPickProgress"),
        RepositoryOperation.Revert => L.T("main.revertProgress"),
        _ => ""
    };

    /// <summary>While the window is inactive, stop watching repository changes; returning to it triggers a refresh anyway.</summary>
    public void SetWindowActive(bool active)
    {
        if (!active) _projectFiles?.Suspend();
        _repositoryWatchers.SetActive(active);
    }

    internal void CloseRepositoryWatchers()
    {
        _selectionFetch?.Cancel();
        _repositoryWatchers.Dispose();
    }

    private void ShowWorktreeError(BranchInfo branch) =>
        ShowError(L.T("common.branchCheckedOutAnother"),
            L.T("main.branchAlreadyCheckedOut", branch.Name, branch.WorktreePath));

    private static bool SameState(RepositoryState a, RepositoryState b) =>
        a.CurrentBranch == b.CurrentBranch && a.IsDetached == b.IsDetached && a.HasCommits == b.HasCommits &&
        a.HeadCommit == b.HeadCommit && a.Operation == b.Operation && a.Branches.SequenceEqual(b.Branches);

    /// <summary>Reread the log when references or HEAD move; remove a branch filter if that branch no longer exists.</summary>
    private Task SyncLogAsync(bool preserve)
    {
        var branches = LoadedMembers.SelectMany(m => m.State!.Branches).ToList();
        if (Log.HasBranchFilter && !Log.BranchRefs.All(r => r == "HEAD" || branches.Any(b => b.FullRef == r)))
            Log.ClearBranchFilter();
        if (!LoadedMembers.Any(m => m.State!.HasCommits))
        {
            Log.SetSources(Log.Sources);
            return Task.CompletedTask;
        }
        return Log.ReloadAsync(preserve);
    }

    private static string SafeNormalize(string path)
    {
        try { return PathUtil.Normalize(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return path; }
    }

    internal static IEnumerable<BranchNodeViewModel> Flatten(IEnumerable<BranchNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in Flatten(node.Children)) yield return child;
        }
    }

    private HashSet<string> FavoriteSet(RepositoryItemViewModel repo)
    {
        if (!_settings.Favorites.TryGetValue(repo.Path, out var set))
            _settings.Favorites[repo.Path] = set = new HashSet<string>(StringComparer.Ordinal);
        return set;
    }

    public bool IsFavorite(BranchInfo branch) => SelectedRepository is { } repo && FavoriteSet(repo).Contains(BranchTreeBuilder.FavoriteKey(branch));

    private void ReplaceFavorite(RepositoryItemViewModel repo, BranchInfo oldBranch, string newName)
    {
        var set = FavoriteSet(repo);
        if (set.Remove(BranchTreeBuilder.FavoriteKey(oldBranch))) set.Add($"{oldBranch.Kind}:{newName}");
    }

    public void ShowError(string title, string? details)
    {
        ErrorTitle = title;
        ErrorDetails = string.IsNullOrWhiteSpace(details) ? L.T("common.noDetailsAvailable") : details;
        StatusText = "";
        Notifications.ShowError(title, ErrorDetails);
    }

    private void ShowSuccess(string title)
    {
        StatusText = title;
        Notifications.ShowSuccess(title);
    }
}
