using Avalonia.Media;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.Localization;

namespace Branches.App.ViewModels;

/// <summary>Result of an action in one project repository.</summary>
public sealed record MemberResult(ProjectMember Member, bool Success, OperationOutcome? Outcome, Exception? Error, bool Skipped, string? Note);

/// <summary>
/// Project: members (repositories), their states, a shared branch tree, and actions across multiple repositories.
/// A normal repository is a project with one member and retains its previous behavior.
/// </summary>
public partial class MainWindowViewModel
{
    private const string SkipMarker = "\u0001skip:";

    private IReadOnlyList<ProjectMember> _members = [];

    /// <summary>Repositories in the selected project (one in normal mode).</summary>
    public IReadOnlyList<ProjectMember> Members => _members;

    /// <summary>A project with multiple repositories: labels, colors, and synchronized operations are enabled only here.</summary>
    public bool IsMultiRepository => _members.Count > 1;

    /// <summary>Members whose state has been read.</summary>
    public IEnumerable<ProjectMember> LoadedMembers => _members.Where(m => m.State is not null);

    /// <summary>Primary repository for actions unrelated to a specific project repository.</summary>
    public string? PrimaryPath => LoadedMembers.FirstOrDefault()?.Path ?? _members.FirstOrDefault()?.Path ?? SelectedRepository?.Path;

    /// <summary>Ask whether to roll back successful actions when some repositories fail.</summary>
    public Func<string, Task<bool>>? RollbackPrompt { get; set; }

    public ProjectMember? MemberOf(string? repositoryPath) =>
        repositoryPath is null
            ? _members.FirstOrDefault()
            : _members.FirstOrDefault(m => PathUtil.Same(m.Path, repositoryPath));

    /// <summary>A project repository's current branch.</summary>
    public string? CurrentBranchFor(string? repositoryPath) => MemberOf(repositoryPath)?.CurrentBranch;

    private void OnMembersChanged()
    {
        OnPropertyChanged(nameof(Members));
        OnPropertyChanged(nameof(IsMultiRepository));
        OnPropertyChanged(nameof(AllBranches));
    }

    /// <summary>
    /// Project members. A repository directory is one member; otherwise discover contained repositories (plus deeper entries from <c>.idea/vcs.xml</c>).
    /// Reuse discovered membership until rediscovery is requested.
    /// </summary>
    private async Task<IReadOnlyList<ProjectMember>> EnsureMembersAsync(RepositoryItemViewModel repo, bool resolve)
    {
        if (repo.Members is { } cached && !resolve) return cached;

        List<string> paths;
        bool isProject;
        var root = await _git.GetRepositoryRootAsync(repo.Path);
        if (root is not null && PathUtil.SameLocation(root, repo.Path))
        {
            paths = [repo.Path];
            isProject = false;
        }
        else
        {
            var excluded = _settings.ProjectExclusions.TryGetValue(repo.Path, out var set) ? set : [];
            var found = (await Task.Run(() => ProjectDetector.FindRepositories(repo.Path))).Where(p => !excluded.Contains(p)).ToList();
            if (found.Count > 0)
            {
                paths = found;
                isProject = true;
            }
            else if (root is not null)
            {
                // The old list may contain a directory inside a repository; use its root.
                paths = [root];
                isProject = false;
            }
            else
            {
                throw new RepositoryUnavailableException(Directory.Exists(repo.Path)
                    ? L.T("project.folderContainsNoGit", repo.Path)
                    : L.T("common.repositoryFolderNotAccessible", repo.Path));
            }
        }

        var existing = repo.Members ?? [];
        if (repo.IsProject == isProject && existing.Select(m => m.Path).SequenceEqual(paths, PathUtil.Comparer)) return existing;

        var members = paths.Select((path, index) =>
            existing.FirstOrDefault(m => PathUtil.Same(m.Path, path))
            ?? new ProjectMember(path, isProject ? Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) : repo.DisplayName, index)).ToList();
        repo.Members = members;
        repo.IsProject = isProject;
        return members;
    }

    private async Task RefreshCoreAsync(RepositoryItemViewModel repo, bool resolveMembers = false)
    {
        IReadOnlyList<ProjectMember> members;
        try
        {
            members = await EnsureMembersAsync(repo, resolveMembers);
        }
        catch (RepositoryUnavailableException ex)
        {
            MarkUnavailable(repo, ex.Message);
            return;
        }

        // Read member states in parallel: a project needs N independent git calls (each with noticeable overhead in WSL).
        var states = await Task.WhenAll(members.Select(async member =>
        {
            try
            {
                var state = await _git.GetStateAsync(member.Path);
                return (Member: member, State: (RepositoryState?)Stamp(state, member.Path), Error: (string?)null);
            }
            catch (RepositoryUnavailableException ex)
            {
                return (Member: member, State: (RepositoryState?)null, Error: (string?)ex.Message);
            }
        }));

        if (states.All(s => s.State is null))
        {
            MarkUnavailable(repo, states[0].Error ?? L.T("common.repositoryFolderNotAccessible", repo.Path));
            return;
        }

        repo.IsAvailable = true;
        var currents = states.Where(s => s.State is { HasCommits: true }).Select(s => s.State!.CurrentBranch).OfType<string>().Distinct().ToList();
        repo.CurrentBranch = currents.Count == 0 ? null : string.Join(", ", currents);
        // The user may have switched repositories during the operation; do not display another repository's state.
        if (!ReferenceEquals(repo, SelectedRepository)) return;

        var membersChanged = !ReferenceEquals(_members, members);
        var firstLoad = membersChanged || _members.All(m => m.State is null);
        var changed = membersChanged || states.Any(s => s.Member.State is null != s.State is null
            || s.State is not null && !SameState(s.Member.State!, s.State));

        if (membersChanged)
        {
            DisposeWatchers();
            _members = members;
            // The log is already bound to the project directory; rebind if repositories differ (project or root instead of a subdirectory).
            if (members.Count > 1 || !PathUtil.Same(members[0].Path, Log.RepositoryPath ?? ""))
                Log.SetSources(members.Select(m => m.Source).ToList());
        }

        foreach (var (member, state, error) in states)
        {
            member.State = state;
            member.IsAvailable = state is not null;
            member.Error = error;
        }
        if (membersChanged) OnMembersChanged();
        else OnPropertyChanged(nameof(AllBranches));

        HasCommits = LoadedMembers.Any(m => m.State!.HasCommits);
        await LoadConflictsAsync();
        CurrentBranchLabel = BuildBranchLabel();
        OnPropertyChanged(nameof(CurrentBranchName));
        await RefreshCommitPushAvailabilityAsync();
        OnPropertyChanged(nameof(CanPushFromCommit));
        foreach (var member in LoadedMembers) EnsureWatcher(member);

        var unavailable = states.Where(s => s.State is null).ToList();
        if (unavailable.Count > 0 && changed)
            ShowError(L.T("project.someRepositoriesProjectNot"), string.Join("\n", unavailable.Select(s => $"{s.Member.Name}: {s.Error}")));

        if (changed) RebuildTree();
        if (changed) SyncLog(preserve: !firstLoad);
        // Commit and Stash windows display local state; reread them after every operation too.
        _ = RefreshLeftPanelAsync();
    }

    private static RepositoryState Stamp(RepositoryState state, string path) =>
        state with { Branches = state.Branches.Select(b => b with { Repository = path }).ToList() };

    private void MarkUnavailable(RepositoryItemViewModel repo, string message)
    {
        repo.IsAvailable = false;
        if (!ReferenceEquals(repo, SelectedRepository)) return;
        foreach (var member in _members) member.State = null;
        BranchTree.Clear();
        ClearOperationState();
        HasCommits = false;
        CurrentBranchLabel = L.T("common.folderNotAvailable");
        OnPropertyChanged(nameof(AllBranches));
        ShowError(L.T("project.repositoryNotAvailable"), message);
    }

    /// <summary>Current branch label in the top toolbar: a shared branch in a project, or a list of different branches.</summary>
    private string BuildBranchLabel()
    {
        var loaded = LoadedMembers.ToList();
        if (loaded.Count == 0) return L.T("common.noBranchSelected");

        string label;
        if (loaded.Count == 1)
        {
            var state = loaded[0].State!;
            label = !state.HasCommits ? L.T("project.repositoryWithoutCommits")
                : state.IsDetached ? "Detached HEAD"
                : state.CurrentBranch ?? L.T("project.branchUnknown");
        }
        else
        {
            var labels = loaded.Select(m => m.CurrentLabel).Distinct().ToList();
            label = labels.Count == 1 ? labels[0] : string.Join(", ", labels);
        }

        var busy = loaded.FirstOrDefault(m => m.State!.Operation != RepositoryOperation.None);
        if (busy is null) return label;
        return loaded.Count == 1
            ? $"{label} · {OperationText(busy.State!.Operation)}"
            : L.T("project.operationInRepository", label, OperationText(busy.State!.Operation), busy.Name);
    }

    /// <summary>Top toolbar branch tooltip: each project repository's current branch.</summary>
    public string CurrentBranchToolTip => IsMultiRepository
        ? string.Join(Environment.NewLine, _members.Select(m => $"{m.Name}: {m.CurrentLabel}"))
        : L.T("common.quickBranchList");

    // ---- Branch tree ----

    private void RebuildTree()
    {
        CancelPendingSearch();
        var selectedKey = SelectedBranch?.Key;
        var query = SearchText.Trim();
        var searching = query.Length > 0;

        _trackExpansion = false;
        _rebuildingTree = true;
        try
        {
            _liveGroups.Clear();
            BranchTree.Clear();
            if (SelectedRepository is not { } repo) return;
            var loaded = LoadedMembers.ToList();
            if (loaded.Count == 0) return;

            var favorites = FavoriteSet(repo);
            bool Matches(BranchInfo b) => !searching || b.Name.Contains(query, StringComparison.OrdinalIgnoreCase);

            if (!searching && loaded.Any(m => m.State!.HasCommits)) BranchTree.Add(NewHeadNode(loaded));

            if (IsMultiRepository && GroupByRepository)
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
                    if (memberRoot.Children.Count > 0 || !searching) BranchTree.Add(memberRoot);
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
                    BranchTree.Add(root);
                }

                AddBranchSection(BranchTree, "L", L.T("common.localBranches"), groups.Where(g => g[0].Kind == BranchKind.Local), favorites, searching, 0);
                AddBranchSection(BranchTree, "R", L.T("common.remoteBranches"), groups.Where(g => g[0].Kind == BranchKind.Remote), favorites, searching, 0);
                // There may be hundreds of tags, so collapse the section by default.
                AddBranchSection(BranchTree, "T", L.T("common.tags"), groups.Where(g => g[0].Kind == BranchKind.Tag), favorites, searching, 0, expandedByDefault: false);
            }

            if (selectedKey is not null)
                SelectedBranch = Flatten(BranchTree).FirstOrDefault(n => n.Key == selectedKey);
        }
        finally
        {
            _trackExpansion = true;
            _rebuildingTree = false;
        }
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
        var parts = GroupByDirectory ? name.Split('/') : [name];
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
            IsExpanded = searching || (_expansion.TryGetValue(key, out var saved) ? saved : (depth == 0 || section) && expandedByDefault || brush is not null)
        };
        _liveGroups.Add(node);
        node.PropertyChanged += (_, e) =>
        {
            // Stale nodes must not persist state (TreeView containers may reset their IsExpanded after the rebuild).
            if (e.PropertyName == nameof(BranchNodeViewModel.IsExpanded) && _trackExpansion
                && _liveGroups.Contains(node) && SearchText.Trim().Length == 0)
                _expansion[key] = node.IsExpanded;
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
            if (!GroupByRepository && names.Count < LoadedMembers.Count()) label = "(" + string.Join(", ", names) + ")";
            currentBrush = group.Where(b => b.IsCurrent).Select(b => MemberOf(b.Repository)?.Brush).FirstOrDefault(b => b is not null);
        }

        return new BranchNodeViewModel(title, primary, $"{rootKey}|{primary.Kind}|{primary.Name}", group)
        {
            IsFavorite = favorites.Contains(FavoriteKey(primary)),
            RepositoryLabel = label,
            CurrentBrush = currentBrush
        };
    }

    // ---- Action across multiple repositories ----

    private static OperationOutcome Skipped(string note) => new(false, SkipMarker + note);

    private static bool IsSkipped(OperationOutcome? outcome) => outcome?.Output.StartsWith(SkipMarker, StringComparison.Ordinal) == true;

    /// <summary>
    /// Runs the action sequentially in each listed repository, then rereads the project.
    /// For one repository, behaves like a normal operation (errors appear in the banner). For several, failure in one does not stop
    /// the others: show each repository's result and, if <paramref name="rollback"/> is supplied, offer to roll back successful actions.
    /// </summary>
    private Task RunOnMembersAsync<T>(string status, IReadOnlyList<(ProjectMember Member, T Item)> targets,
        Func<ProjectMember, T, CancellationToken, Task<OperationOutcome?>> action, Func<IReadOnlyList<MemberResult>, string> done,
        bool network = false, Func<ProjectMember, CancellationToken, Task>? rollback = null, bool parallel = false)
    {
        if (SelectedRepository is not { } repo || targets.Count == 0) return Task.CompletedTask;
        return RunBusyAsync(status, async ct =>
        {
            var results = new List<MemberResult>();
            var rolledBack = false;
            if (targets.Count == 1)
            {
                var (member, item) = targets[0];
                OperationOutcome? outcome;
                try
                {
                    outcome = await action(member, item, ct);
                }
                catch
                {
                    // The operation may have partially completed (or been cancelled); the UI must reflect the current state on disk.
                    await SafeRefreshAsync(repo);
                    throw;
                }
                results.Add(Result(member, outcome));
            }
            else
            {
                async Task<MemberResult> RunOne(ProjectMember member, T item)
                {
                    try
                    {
                        return Result(member, await action(member, item, ct));
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        return new MemberResult(member, false, null, ex, false, null);
                    }
                }

                try
                {
                    if (parallel)
                    {
                        // Network actions that require no user prompts (Update, Fetch) run in parallel, at most three at a time.
                        using var limit = new SemaphoreSlim(3);
                        var tasks = targets.Select(async t =>
                        {
                            await limit.WaitAsync(ct);
                            try { return await RunOne(t.Member, t.Item); }
                            finally { limit.Release(); }
                        }).ToList();
                        results.AddRange(await Task.WhenAll(tasks));
                    }
                    else
                    {
                        foreach (var (member, item) in targets) results.Add(await RunOne(member, item));
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    await SafeRefreshAsync(repo);
                    throw;
                }

                var succeeded = results.Where(r => r.Success && !r.Skipped).ToList();
                if (rollback is not null && succeeded.Count > 0 && results.Any(r => !r.Success) && RollbackPrompt is not null &&
                    await RollbackPrompt(
                        L.T("project.failedReturnPreviousState",
                            string.Join(", ", results.Where(r => !r.Success).Select(r => r.Member.Name)), string.Join(", ", succeeded.Select(r => r.Member.Name)))))
                {
                    foreach (var result in succeeded)
                    {
                        try { await rollback(result.Member, CancellationToken.None); }
                        catch (Exception ex) { _logger?.Invoke(ex); }
                    }
                    rolledBack = true;
                }
            }

            await RefreshCoreAsync(repo);
            var text = done(results);
            if (HasError) return;
            Report(results, text, rolledBack);
        }, silent: false, cancellable: network);
    }

    private static MemberResult Result(ProjectMember member, OperationOutcome? outcome) =>
        IsSkipped(outcome)
            ? new MemberResult(member, true, null, null, true, outcome!.Output[SkipMarker.Length..])
            : new MemberResult(member, true, outcome, null, false, null);

    private async Task SafeRefreshAsync(RepositoryItemViewModel repo)
    {
        try { await RefreshCoreAsync(repo); }
        catch (Exception refreshError) { _logger?.Invoke(refreshError); }
    }

    private void Report(IReadOnlyList<MemberResult> results, string doneText, bool rolledBack)
    {
        var failures = results.Where(r => !r.Success).ToList();
        if (failures.Count > 0)
        {
            var lines = results.Select(r =>
            {
                if (r.Success) return $"✓ {r.Member.Name}" + (rolledBack && !r.Skipped ? L.T("project.returnedPreviousState") : r.Skipped ? $" — {r.Note}" : "");
                var (title, details) = Describe(r.Error!);
                return $"✗ {r.Member.Name}: {title}" + (string.IsNullOrWhiteSpace(details) ? "" : "\n    " + details.Replace("\n", "\n    "));
            });
            ShowError(failures.Count == results.Count ? L.T("project.operationFailedEveryRepository") : L.T("project.operationDidNotSucceed"),
                string.Join("\n", lines));
            return;
        }

        var conflicts = results.Where(r => r.Outcome is { HasConflicts: true }).ToList();
        if (conflicts.Count > 0)
        {
            StatusText = results.Count == 1
                ? L.T("project.stoppedConflictsResolveThem")
                : L.T("project.stoppedConflictsResolveThemContinue", string.Join(", ", conflicts.Select(c => c.Member.Name)));
            return;
        }

        StatusText = doneText;
    }

    // ---- Project membership ----

    /// <summary>All repositories discovered in the project directory, indicating whether each was excluded by the user.</summary>
    public async Task<IReadOnlyList<(string Path, string Name, bool Excluded)>> ProjectRepositoriesAsync()
    {
        if (SelectedRepository is not { IsProject: true } repo) return [];
        var excluded = _settings.ProjectExclusions.TryGetValue(repo.Path, out var set) ? set : [];
        return (await Task.Run(() => ProjectDetector.FindRepositories(repo.Path)))
            .Select(p => (p, Path.GetFileName(p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), excluded.Contains(p)))
            .ToList();
    }

    /// <summary>Excludes a repository from the project or restores it, then rereads the project.</summary>
    public async Task SetRepositoryExcludedAsync(string path, bool excluded)
    {
        if (SelectedRepository is not { IsProject: true } repo) return;
        if (!_settings.ProjectExclusions.TryGetValue(repo.Path, out var set))
            _settings.ProjectExclusions[repo.Path] = set = new HashSet<string>(PathUtil.Comparer);
        if (excluded) set.Add(path);
        else set.Remove(path);
        await SaveSettingsAsync();
        await RescanProjectAsync();
    }

    /// <summary>Rediscovers project repositories (they may have been added, removed, or excluded).</summary>
    public Task RescanProjectAsync() => QueueRefreshAsync(SelectedRepository, silent: false);

    /// <summary>Recent repository branches from the reflog, limited to those that still exist locally.</summary>
    public async Task<IReadOnlyList<BranchInfo>> LoadRecentBranchesAsync(ProjectMember member, int count = 5)
    {
        if (member.State is not { } state) return [];
        try
        {
            var names = await _git.GetRecentBranchesAsync(member.Path, 20);
            return names.Select(n => state.Branches.FirstOrDefault(b => b.Kind == BranchKind.Local && b.Name == n)).OfType<BranchInfo>().Take(count).ToList();
        }
        catch (Exception ex)
        {
            _logger?.Invoke(ex);
            return [];
        }
    }
}
