using Branches.App.Models;
using Branches.App.Services;
using Branches.App.Localization;

namespace Branches.App.ViewModels;

/// <summary>
/// Project: members (repositories), their states, a shared branch tree, and actions across multiple repositories.
/// A normal repository is a project with one member and retains its previous behavior.
/// </summary>
public partial class MainWindowViewModel
{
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
    /// Reuse cached membership until rediscovery is requested and preserve existing members when their paths match.
    /// </summary>
    private async Task<IReadOnlyList<ProjectMember>?> EnsureMembersAsync(RepositoryItemViewModel repo, bool resolve, long selection)
    {
        if (repo.Members is { } cached && !resolve) return cached;

        var (paths, isProject) = await _repositoryLoader.ResolveMembersAsync(repo.Path, _settings.ProjectExclusions);
        if (ReferenceEquals(repo, SelectedRepository) && !IsCurrentSelection(repo, selection)) return null;
        var existing = repo.Members ?? [];
        if (repo.IsProject == isProject && existing.Select(m => m.Path).SequenceEqual(paths, PathUtil.Comparer)) return existing;

        var members = paths.Select((path, index) =>
            existing.FirstOrDefault(m => PathUtil.Same(m.Path, path))
            ?? new ProjectMember(path, isProject ? Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) : repo.DisplayName, index)).ToList();
        repo.Members = members;
        repo.IsProject = isProject;
        return members;
    }

    private async Task RefreshCoreAsync(RepositoryItemViewModel repo, bool resolveMembers = false, bool waitForLog = false)
    {
        var selection = _repositorySelection;
        try
        {
            await RefreshRepositoryAsync(repo, resolveMembers, selection, waitForLog);
        }
        catch (Exception ex) when (selection != _repositorySelection)
        {
            _logger?.Invoke(ex);
        }
    }

    private async Task RefreshRepositoryAsync(RepositoryItemViewModel repo, bool resolveMembers, long selection, bool waitForLog)
    {
        IReadOnlyList<ProjectMember>? members;
        try
        {
            members = await EnsureMembersAsync(repo, resolveMembers, selection);
        }
        catch (RepositoryUnavailableException ex)
        {
            MarkUnavailable(repo, selection, ex.Message);
            return;
        }
        if (members is null) return;

        var loadedStates = await _repositoryLoader.ReadStatesAsync(members.Select(member => member.Path));
        if (ReferenceEquals(repo, SelectedRepository) && !IsCurrentSelection(repo, selection)) return;
        var states = members.Zip(loadedStates, (member, result) => (Member: member, result.State, result.Error)).ToArray();

        if (states.All(s => s.State is null))
        {
            MarkUnavailable(repo, selection, states[0].Error ?? L.T("common.repositoryFolderNotAccessible", repo.Path));
            return;
        }

        repo.IsAvailable = true;
        var currents = states.Where(s => s.State is { HasCommits: true }).Select(s => s.State!.CurrentBranch).OfType<string>().Distinct().ToList();
        repo.CurrentBranch = currents.Count == 0 ? null : string.Join(", ", currents);
        // The user may have switched repositories during the operation; do not display another repository's state.
        if (!IsCurrentSelection(repo, selection)) return;

        var membersChanged = !ReferenceEquals(_members, members);
        var firstLoad = membersChanged || _members.All(m => m.State is null);
        var changed = membersChanged || states.Any(s => s.Member.State is null != s.State is null
            || s.State is not null && !SameState(s.Member.State!, s.State));

        if (membersChanged)
        {
            _repositoryWatchers.Clear();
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
        IncomingCommitCount = CurrentBranches().Where(b => b.HasRemoteUpstream && !b.IsGone).Sum(b => b.Behind);
        await LoadConflictsAsync(repo, selection);
        if (!IsCurrentSelection(repo, selection)) return;
        CurrentBranchLabel = BuildBranchLabel();
        OnPropertyChanged(nameof(CurrentBranchName));
        await RefreshCommitPushAvailabilityAsync();
        if (!IsCurrentSelection(repo, selection)) return;
        OnPropertyChanged(nameof(CanPushFromCommit));
        foreach (var member in LoadedMembers) _repositoryWatchers.Ensure(member);

        var unavailable = states.Where(s => s.State is null).ToList();
        if (unavailable.Count > 0 && changed)
            ShowError(L.T("project.someRepositoriesProjectNot"), string.Join("\n", unavailable.Select(s => $"{s.Member.Name}: {s.Error}")));

        if (changed) RebuildTree();
        var logRefresh = changed ? SyncLogAsync(preserve: !firstLoad) : Task.CompletedTask;
        // Commit and Stash windows display local state; reread them after every operation too.
        _ = RefreshLeftPanelAsync();
        if (waitForLog) await logRefresh;
    }

    private void MarkUnavailable(RepositoryItemViewModel repo, long selection, string message)
    {
        if (ReferenceEquals(repo, SelectedRepository) && !IsCurrentSelection(repo, selection)) return;
        repo.IsAvailable = false;
        if (!IsCurrentSelection(repo, selection)) return;
        foreach (var member in _members) member.State = null;
        BranchTree.Clear();
        ClearOperationState();
        HasCommits = false;
        IncomingCommitCount = 0;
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

    private void RebuildTree()
    {
        CancelPendingSearch();
        var selectedKey = SelectedBranch?.Key;
        var query = SearchText.Trim();
        _trackExpansion = false;
        _rebuildingTree = true;
        try
        {
            BranchTreeChanging?.Invoke(this, EventArgs.Empty);
            _liveGroups.Clear();
            BranchTree.Clear();
            if (SelectedRepository is not { } repo || !LoadedMembers.Any()) return;

            var roots = new BranchTreeBuilder(_members, GroupByDirectory, GroupByRepository).Build(FavoriteSet(repo), query);
            foreach (var node in Flatten(roots).Where(node => node.IsGroup && !node.IsHead))
            {
                if (query.Length == 0 && _expansion.TryGetValue(node.Key, out var saved)) node.IsExpanded = saved;
                _liveGroups.Add(node);
                node.PropertyChanged += (_, e) =>
                {
                    // TreeView containers may reset the expansion of detached nodes after a rebuild.
                    if (e.PropertyName == nameof(BranchNodeViewModel.IsExpanded) && _trackExpansion
                        && _liveGroups.Contains(node) && SearchText.Trim().Length == 0)
                        _expansion[node.Key] = node.IsExpanded;
                };
            }

            foreach (var root in roots) BranchTree.Add(root);
            if (selectedKey is not null)
                SelectedBranch = Flatten(BranchTree).FirstOrDefault(n => n.Key == selectedKey);
        }
        finally
        {
            BranchTreeChanged?.Invoke(this, EventArgs.Empty);
            _trackExpansion = true;
            _rebuildingTree = false;
        }
    }

    // ---- Action across multiple repositories ----

    /// <summary>
    /// Runs the action sequentially in each listed repository, then rereads the project.
    /// For one repository, behaves like a normal operation. For several, failure in one does not stop
    /// the others: show each repository's result and, if <paramref name="rollback"/> is supplied, offer to roll back successful actions.
    /// </summary>
    private Task RunOnMembersAsync<T>(string status, IReadOnlyList<(ProjectMember Member, T Item)> targets,
        Func<ProjectMember, T, CancellationToken, Task<OperationOutcome?>> action, Func<IReadOnlyList<MemberResult>, string> done,
        bool network = false, Func<ProjectMember, CancellationToken, Task>? rollback = null, bool parallel = false,
        Func<T, string>? itemLabel = null, bool waitForLog = false, bool notifyWhenSkipped = false)
    {
        if (SelectedRepository is not { } repo || targets.Count == 0) return Task.CompletedTask;
        return RunBusyAsync(status, async ct =>
        {
            IReadOnlyList<MemberResult> results;
            try
            {
                results = await ProjectOperationExecutor.ExecuteAsync(targets, action, parallel, ct);
            }
            catch (Exception ex) when (targets.Count == 1 || ex is OperationCanceledException && ct.IsCancellationRequested)
            {
                // Refresh after a partial action or cancellation so the UI reflects the current state on disk.
                await SafeRefreshAsync(repo);
                throw;
            }

            var rollbacks = new Dictionary<ProjectMember, Exception?>();
            if (targets.Count > 1)
            {
                var succeeded = results.Where(r => r.Success && !r.Skipped && r.Outcome is not { HasConflicts: true }).ToList();
                if (rollback is not null && succeeded.Count > 0 && results.Any(r => !r.Success) && RollbackPrompt is not null &&
                    await RollbackPrompt(
                        L.T("project.failedReturnPreviousState",
                            string.Join(", ", results.Where(r => !r.Success).Select(r => r.Member.Name)), string.Join(", ", succeeded.Select(r => r.Member.Name)))))
                {
                    foreach (var result in succeeded)
                    {
                        try
                        {
                            await rollback(result.Member, CancellationToken.None);
                            rollbacks.Add(result.Member, null);
                        }
                        catch (Exception ex)
                        {
                            rollbacks.Add(result.Member, ex);
                            _logger?.Invoke(ex);
                        }
                    }
                }
            }

            await RefreshCoreAsync(repo, waitForLog: waitForLog);
            var text = done(results);
            Report(results, text, rollbacks, itemLabel is null ? null : index => itemLabel(targets[index].Item), notifyWhenSkipped);
        }, silent: false, cancellable: network);
    }

    private async Task SafeRefreshAsync(RepositoryItemViewModel repo)
    {
        try { await RefreshCoreAsync(repo); }
        catch (Exception refreshError) { _logger?.Invoke(refreshError); }
    }

    private Task RestoreCheckoutAsync(ProjectMember member, RepositoryState? before, CancellationToken token) => before switch
    {
        { IsDetached: true, HeadCommit: { } commit } => _git.CheckoutRevisionAsync(member.Path, commit, force: false, token),
        { CurrentBranch: { } branch } => _git.CheckoutAsync(member.Path, new BranchInfo(branch, BranchKind.Local), cancellationToken: token),
        _ => throw new InvalidOperationException(L.T("project.previousHeadUnavailable"))
    };

    private void Report(IReadOnlyList<MemberResult> results, string doneText, IReadOnlyDictionary<ProjectMember, Exception?> rollbacks,
        Func<int, string>? itemLabel, bool notifyWhenSkipped)
    {
        var failures = results.Where(r => !r.Success).ToList();
        if (failures.Count > 0)
        {
            var lines = results.Select((r, index) =>
            {
                var label = itemLabel is null ? r.Member.Name : $"{itemLabel(index)} ({r.Member.Name})";
                if (rollbacks.TryGetValue(r.Member, out var rollbackError))
                    return rollbackError is null ? $"✓ {label}" + L.T("project.returnedPreviousState") : Failure(rollbackError, rollback: true);
                if (r.Outcome is { HasConflicts: true } conflict)
                    return $"! {label}: {L.T("project.stoppedConflictsResolveThem")}\n    " + conflict.Output.Replace("\n", "\n    ");
                if (r.Success) return $"✓ {label}" + (r.Skipped ? $" — {r.Note}" : "");
                return Failure(r.Error!, rollback: false);

                string Failure(Exception error, bool rollback)
                {
                    var (title, details) = Describe(error);
                    var message = rollback && error is not TrackingCheckoutRollbackException ? L.T("project.rollbackFailed", title) : title;
                    return $"✗ {label}: {message}" + (string.IsNullOrWhiteSpace(details) ? "" : "\n    " + details.Replace("\n", "\n    "));
                }
            });
            var title = failures.Count == results.Count ? L.T("project.operationFailedEveryRepository") : L.T("project.operationDidNotSucceed");
            ShowError(itemLabel is null ? title : L.T("branchActions.batchDeleteFailed"), string.Join("\n", lines));
            return;
        }

        if (HasError) return;
        var conflicts = results.Where(r => r.Outcome is { HasConflicts: true }).ToList();
        if (conflicts.Count > 0)
        {
            StatusText = results.Count == 1
                ? L.T("project.stoppedConflictsResolveThem")
                : L.T("project.stoppedConflictsResolveThemContinue", string.Join(", ", conflicts.Select(c => c.Member.Name)));
            var details = string.Join("\n\n", conflicts.Where(c => !string.IsNullOrWhiteSpace(c.Outcome!.Output))
                .Select(c => $"{c.Member.Name}\n{c.Outcome!.Output}"));
            Notifications.ShowError(StatusText, details);
            return;
        }

        if (notifyWhenSkipped || results.Any(r => !r.Skipped)) ShowSuccess(doneText);
        else StatusText = doneText;
    }

    // ---- Project membership ----

    /// <summary>All repositories discovered in the project directory, indicating whether each was excluded by the user.</summary>
    public async Task<IReadOnlyList<(string Path, string Name, bool Excluded)>> ProjectRepositoriesAsync()
    {
        if (SelectedRepository is not { IsProject: true } repo) return [];
        var excluded = _settings.ProjectExclusions.TryGetValue(repo.Path, out var set) ? set : [];
        return (await ProjectRepositoryLoader.FindRepositoriesAsync(repo.Path))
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
