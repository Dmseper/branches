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
    private readonly ISettingsService _settingsService;
    private readonly Action<Exception>? _logger;
    private readonly IRepositoryWatcherFactory? _watchers;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private bool _windowActive = true;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, bool> _expansion = new();
    private readonly HashSet<BranchNodeViewModel> _liveGroups = new(ReferenceEqualityComparer.Instance);
    private AppSettings _settings = new();
    private RepositoryItemViewModel? _queuedRefresh;
    private Task _selectionTask = Task.CompletedTask;
    private int _pending;
    private bool _gitAvailable = true;
    private bool _trackExpansion = true;
    private bool _rebuildingTree;
    private CancellationTokenSource? _searchCts;

    public MainWindowViewModel(IGitService git, ISettingsService settingsService, Action<Exception>? logger = null,
        IRepositoryWatcherFactory? watchers = null, int logPageSize = 1000)
    {
        _git = git;
        _settingsService = settingsService;
        _logger = logger;
        _watchers = watchers;
        Editor = new Ide.EditorService(() => _settings.Editor, () => _ = SaveSettingsAsync());
        Log = new LogViewModel(git, logPageSize, logger: logger);
        Details = new CommitDetailsViewModel(git, logger: logger);
        Terminal = new TerminalPanelViewModel(() => PrimaryPath, terminal =>
        {
            _settings.Terminal = terminal;
            _ = SaveSettingsAsync();
        });
        Log.PropertyChanged += OnLogPropertyChanged;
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

    /// <summary>Opens the file selected in the panel in the IDE; errors appear in the banner.</summary>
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

    public ObservableCollection<RepositoryItemViewModel> Repositories { get; } = [];
    public ObservableCollection<BranchNodeViewModel> BranchTree { get; } = [];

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
    public bool ShowWelcome => _loaded && Repositories.Count == 0;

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

    partial void OnSelectedRepositoryChanged(RepositoryItemViewModel? value)
    {
        CancelPendingSearch();
        ClearWorkingFile();
        _projectFiles?.SetRoot(value?.Path);
        DisposeWatchers();
        _members = [];
        ++_pushAvailabilityGeneration;
        HasUnpushedCommits = false;
        OnMembersChanged();
        BranchTree.Clear();
        ClearOperationState();
        Log.SetRepository(value?.Path);
        HasCommits = false;
        if (value is null)
        {
            CurrentBranchLabel = L.T("common.noBranchSelected");
            return;
        }

        CurrentBranchLabel = L.T("common.loading");
        _settings.SelectedRepository = value.Path;
        _selectionTask = SaveAndRefreshAsync(value);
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
        Repositories.Clear();
        foreach (var path in _settings.Repositories.Select(SafeNormalize).Distinct(PathUtil.Comparer))
            Repositories.Add(new RepositoryItemViewModel(path));
        _loaded = true;
        OnPropertyChanged(nameof(ShowWelcome));

        _gitAvailable = await _git.IsGitAvailableAsync();
        if (!_gitAvailable)
            ShowError(L.T("main.gitNotFound"), Git.NativeGitRunner.NotFoundMessage());

        SelectedRepository = Repositories.FirstOrDefault(r => PathUtil.Same(r.Path, _settings.SelectedRepository))
            ?? Repositories.FirstOrDefault();
        // After selecting a repository, open the first tab in its directory if no saved tabs exist.
        Terminal.Load(_settings.Terminal);
        await _selectionTask;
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
            if ((await Task.Run(() => ProjectDetector.FindRepositories(path))).Count > 0)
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
        if (existing is null)
        {
            existing = new RepositoryItemViewModel(root);
            Repositories.Add(existing);
            _settings.Repositories.Add(root);
        }

        var alreadySelected = ReferenceEquals(SelectedRepository, existing);
        SelectedRepository = existing;
        if (alreadySelected)
        {
            await SaveSettingsAsync();
            await RefreshAsync();
        }
        else
        {
            await _selectionTask;
        }

        if (isProject && existing.Members is { } members && !HasError)
            StatusText = L.T("main.projectOpened", members.Count, L.Plural("plural.repository", members.Count));
        else if (!PathUtil.SameLocation(path, root)) StatusText = L.T("main.repositoryFolderSelected", root);
    }

    [RelayCommand(CanExecute = nameof(CanUseRepository))]
    public Task RefreshAsync() => QueueRefreshAsync(SelectedRepository, silent: false);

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
    public async Task CheckoutBranchesAsync(IReadOnlyList<BranchInfo> branches, string? localName = null)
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
        var previous = members.ToDictionary(t => t.Item1, t => t.Item1.CurrentBranch);
        await RunOnMembersAsync(L.T("common.checkingOut", (localName ?? targets[0].Name)), members, async (member, branch, ct) =>
        {
            // Check out a remote branch through its existing tracking branch, if one exists in this repository.
            if (branch.Kind == BranchKind.Remote && FindTrackingLocal(branch.Name, member.Path) is { } tracking)
            {
                if (tracking.IsCurrent) return null;
                branch = tracking;
            }
            var local = branch.Kind == BranchKind.Remote ? localName : null;
            if (!await CheckoutAllowingLocalChangesAsync(member.Path, branch, local, member.Name, ct)) return Skipped(L.T("common.checkoutCancelledLower"));
            return null;
        }, results =>
        {
            if (results.All(r => r.Skipped)) return L.T("common.checkoutCancelled");
            return SelectedRepository?.CurrentBranch is { } current ? L.T("main.currentBranch", current) : L.T("main.checkedOut", name);
        }, rollback: (member, ct) => previous.TryGetValue(member, out var before) && before is not null
            ? _git.CheckoutAsync(member.Path, new BranchInfo(before, BranchKind.Local), cancellationToken: ct)
            : Task.CompletedTask);
    }

    /// <summary>Local branch already tracking the remote branch (in the specified repository, or the first by default).</summary>
    public BranchInfo? FindTrackingLocal(string remoteName, string? repositoryPath = null) =>
        (repositoryPath is null ? LoadedMembers.FirstOrDefault() : MemberOf(repositoryPath))?.State?.Branches
        .FirstOrDefault(b => b.Kind == BranchKind.Local && string.Equals(b.Upstream, remoteName, StringComparison.Ordinal));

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
        var previous = members.ToDictionary(t => t.Item1, t => t.Item1.CurrentBranch);
        await RunOnMembersAsync(L.T("main.creatingBranch", name), members, async (member, start, ct) =>
        {
            await _git.CreateBranchAsync(member.Path, name, start, checkout, ct);
            return null;
        }, _ => checkout ? L.T("main.currentBranch", SelectedRepository?.CurrentBranch ?? name) : L.T("main.branchCreated", name),
        rollback: async (member, ct) =>
        {
            // Roll back creation: return to the previous branch and delete the created branch to restore repository consistency.
            if (checkout && previous.TryGetValue(member, out var before) && before is not null)
                await _git.CheckoutAsync(member.Path, new BranchInfo(before, BranchKind.Local), cancellationToken: ct);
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
        if (SelectedRepository is not { } repo || node is not { Branch.Kind: BranchKind.Local }) return;
        var branch = node.Branch!;
        var targetBranches = (branches ?? node.Branches).Where(b => !b.IsCurrent).ToList();
        if (targetBranches.Count == 0) return;
        var blocked = targetBranches.FirstOrDefault(b => b.WorktreePath is not null);
        if (blocked is not null)
        {
            ShowWorktreeError(blocked);
            return;
        }

        var members = targetBranches.Select(b => (Member: MemberOf(b.Repository), Branch: b)).Where(t => t.Member is not null).Select(t => (t.Member!, t.Branch)).ToList();
        await RunOnMembersAsync(L.T("main.deletingBranch", branch.Name), members, async (member, b, ct) =>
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
                if (!await UnmergedDeletePrompt(new UnmergedDeleteRequest(title, commits))) return Skipped(L.T("main.deletionCancelledLower"));
                await _git.ForceDeleteBranchAsync(member.Path, b.Name, ct);
            }
            return null;
        }, results =>
        {
            if (results.All(r => r.Skipped)) return L.T("main.deletionCancelled");
            if (results.Any(r => r.Success && !r.Skipped)) FavoriteSet(repo).Remove(FavoriteKey(branch));
            return L.T("main.branchDeleted", branch.Name);
        });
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
        var key = FavoriteKey(branch);
        if (!set.Add(key)) set.Remove(key);
        RebuildTree();
        await SaveSettingsAsync();
    }

    [RelayCommand(CanExecute = nameof(CanUseRepository))]
    private async Task RemoveRepositoryAsync()
    {
        if (SelectedRepository is not { } item) return;
        var index = Repositories.IndexOf(item);
        Repositories.Remove(item);
        _settings.Repositories.RemoveAll(p => PathUtil.Same(p, item.Path));
        _settings.Favorites.Remove(item.Path);
        SelectedRepository = Repositories.Count == 0 ? null : Repositories[Math.Min(index, Repositories.Count - 1)];
        _settings.SelectedRepository = SelectedRepository?.Path;
        await SaveSettingsAsync();
    }

    [RelayCommand]
    private void ClearError() { ErrorTitle = null; ErrorDetails = null; }

    public void ReportError(Exception ex) => HandleException(ex);

    private bool CanUseRepository() => SelectedRepository is not null && !IsBusy;
    private bool CanCheckout() => CanSelectBranch() && SelectedBranch is { Branch.Kind: not BranchKind.Tag, IsCurrentEverywhere: false };
    private bool CanSelectBranch() => SelectedBranch?.Branch is not null && !IsBusy;

    private async Task SaveAndRefreshAsync(RepositoryItemViewModel repo)
    {
        try
        {
            await SaveSettingsAsync();
            await QueueRefreshAsync(repo, silent: false);
        }
        catch (Exception ex)
        {
            HandleException(ex);
        }
    }

    private async Task QueueRefreshAsync(RepositoryItemViewModel? repo, bool silent)
    {
        if (repo is null || !_gitAvailable || ReferenceEquals(_queuedRefresh, repo)) return;
        _queuedRefresh = repo;
        await RunBusyAsync(L.T("common.updating"), async () =>
        {
            _queuedRefresh = null;
            // Explicit refresh rediscovers project repositories: they may have been added or removed on disk.
            await RefreshCoreAsync(repo, resolveMembers: !silent);
            if (!silent && ReferenceEquals(repo, SelectedRepository) && LoadedMembers.Any() && !HasError)
            {
                var branches = LoadedMembers.SelectMany(m => m.State!.Branches).Where(b => b.Kind != BranchKind.Tag)
                    .Select(b => (b.Kind, b.Name)).Distinct().Count();
                StatusText = IsMultiRepository
                    ? L.T("main.branchCountInRepositories", branches, _members.Count, L.Plural("plural.inRepositories", _members.Count))
                    : L.T("main.branchCount", branches);
            }
        }, silent);
    }

    private Task RunBusyAsync(string status, Func<Task> action, bool silent = false) =>
        RunBusyAsync(status, _ => action(), silent, cancellable: false);

    /// <summary>
    /// Operations execute strictly in order: a new operation waits for the previous one rather than being dropped.
    /// Long network operations (<paramref name="cancellable"/>) can be cancelled with the status bar button.
    /// </summary>
    private async Task RunBusyAsync(string status, Func<CancellationToken, Task> action, bool silent, bool cancellable)
    {
        _pending++;
        IsBusy = true;
        NotifyCommands();
        try
        {
            await _gate.WaitAsync();
            CancellationTokenSource? cancellation = null;
            try
            {
                if (!silent)
                {
                    ClearError();
                    StatusText = status;
                }
                if (cancellable)
                {
                    cancellation = new CancellationTokenSource();
                    _operationCts = cancellation;
                    CanCancelOperation = true;
                }
                await action(cancellation?.Token ?? CancellationToken.None);
            }
            catch (OperationCanceledException) when (cancellation?.IsCancellationRequested == true)
            {
                StatusText = L.T("main.operationCancelled");
            }
            catch (Exception ex)
            {
                HandleException(ex);
            }
            finally
            {
                if (cancellation is not null)
                {
                    _operationCts = null;
                    CanCancelOperation = false;
                    cancellation.Dispose();
                }
                _gate.Release();
            }
        }
        finally
        {
            _pending--;
            IsBusy = _pending > 0;
            NotifyCommands();
        }
    }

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

    private async Task SaveSettingsAsync()
    {
        try { await _settingsService.SaveAsync(_settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger?.Invoke(ex);
            ShowError(L.T("main.failedSaveSettings"), ex.Message);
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
        _windowActive = active;
        if (!active) _projectFiles?.Suspend();
        foreach (var member in _members)
            if (member.Watcher is not null) member.Watcher.Paused = !active;
    }

    private void EnsureWatcher(ProjectMember member)
    {
        var gitDir = member.State?.GitDir;
        if (_watchers is null || gitDir is null || string.Equals(gitDir, member.WatchedGitDir, PathUtil.Comparison)) return;
        DisposeWatcher(member);
        try
        {
            var watcher = _watchers.Create(gitDir);
            watcher.Paused = !_windowActive;
            watcher.Changed += OnRepositoryChanged;
            member.Watcher = watcher;
            member.WatchedGitDir = gitDir;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // The application remains usable without a watcher: F5 and returning to the window still refresh it.
            _logger?.Invoke(ex);
        }
    }

    private void DisposeWatcher(ProjectMember member)
    {
        if (member.Watcher is { } watcher)
        {
            watcher.Changed -= OnRepositoryChanged;
            watcher.Dispose();
        }
        member.Watcher = null;
        member.WatchedGitDir = null;
    }

    private void DisposeWatchers()
    {
        foreach (var member in _members) DisposeWatcher(member);
    }

    private void OnRepositoryChanged()
    {
        if (_context is not null) _context.Post(_ => _ = RefreshSilentAsync(), null);
        else _ = RefreshSilentAsync();
    }

    private void ShowWorktreeError(BranchInfo branch) =>
        ShowError(L.T("common.branchCheckedOutAnother"),
            L.T("main.branchAlreadyCheckedOut", branch.Name, branch.WorktreePath));

    private static bool SameState(RepositoryState a, RepositoryState b) =>
        a.CurrentBranch == b.CurrentBranch && a.IsDetached == b.IsDetached && a.HasCommits == b.HasCommits &&
        a.HeadCommit == b.HeadCommit && a.Operation == b.Operation && a.Branches.SequenceEqual(b.Branches);

    /// <summary>Reread the log when references or HEAD move; remove a branch filter if that branch no longer exists.</summary>
    private void SyncLog(bool preserve)
    {
        var branches = LoadedMembers.SelectMany(m => m.State!.Branches).ToList();
        if (Log.HasBranchFilter && !Log.BranchRefs.All(r => r == "HEAD" || branches.Any(b => b.FullRef == r)))
            Log.ClearBranchFilter();
        if (!LoadedMembers.Any(m => m.State!.HasCommits))
        {
            Log.SetSources(Log.Sources);
            return;
        }
        _ = Log.ReloadAsync(preserve);
    }

    private static string SafeNormalize(string path)
    {
        try { return PathUtil.Normalize(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return path; }
    }

    private static IEnumerable<BranchNodeViewModel> Flatten(IEnumerable<BranchNodeViewModel> nodes)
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

    private static string FavoriteKey(BranchInfo branch) => $"{branch.Kind}:{branch.Name}";

    public bool IsFavorite(BranchInfo branch) => SelectedRepository is { } repo && FavoriteSet(repo).Contains(FavoriteKey(branch));

    private void ReplaceFavorite(RepositoryItemViewModel repo, BranchInfo oldBranch, string newName)
    {
        var set = FavoriteSet(repo);
        if (set.Remove(FavoriteKey(oldBranch))) set.Add($"{oldBranch.Kind}:{newName}");
    }

    public void ShowError(string title, string? details)
    {
        ErrorTitle = title;
        ErrorDetails = string.IsNullOrWhiteSpace(details) ? L.T("common.noDetailsAvailable") : details;
        StatusText = L.T("main.error");
    }
}
