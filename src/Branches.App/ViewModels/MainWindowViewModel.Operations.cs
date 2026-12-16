using Branches.App.Models;
using Branches.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Branches.App.Localization;

namespace Branches.App.ViewModels;

/// <summary>What to do with local changes blocking a branch checkout.</summary>
public enum LocalChangesChoice { Cancel, Smart, Force }

/// <param name="Repository">Project repository name when there are several repositories.</param>
public sealed record LocalChangesRequest(string BranchName, IReadOnlyList<string> Files, string? Repository = null);

public sealed record UnmergedDeleteRequest(string BranchName, IReadOnlyList<CommitSummary> Commits);

/// <summary>A conflicted file in the unfinished-operation banner, with available actions.</summary>
public sealed class ConflictFileItem(string path, Action open, Action markResolved, string repository = "", Action? merge = null)
{
    public string Path { get; } = path;

    /// <summary>The file's repository in a project with multiple repositories.</summary>
    public string Repository { get; } = repository;
    public bool HasRepository => Repository.Length > 0;
    public IRelayCommand OpenCommand { get; } = new RelayCommand(open);
    public IRelayCommand MarkResolvedCommand { get; } = new RelayCommand(markResolved);
    public IRelayCommand MergeCommand { get; } = new RelayCommand(merge ?? (() => { }), () => merge is not null);
}

/// <summary>Branch operations: update, pull, push, merge, rebase, Smart Checkout, comparison, and continuing unfinished operations.</summary>
public partial class MainWindowViewModel
{
    private ProjectMember? _operationMember;

    /// <summary>The window asks what to do with local changes; without a window, checkout simply reports an error.</summary>
    public Func<LocalChangesRequest, Task<LocalChangesChoice>>? LocalChangesPrompt { get; set; }

    /// <summary>The window displays commits that force deletion would lose and asks for confirmation.</summary>
    public Func<UnmergedDeleteRequest, Task<bool>>? UnmergedDeletePrompt { get; set; }

    public BulkObservableCollection<ConflictFileItem> ConflictedFiles { get; } = [];

    /// <summary>The window displays a three-way merge of a conflicted file.</summary>
    public Func<MergeViewModel, Task>? MergeEditor { get; set; }

    /// <summary>All project branches and tags (each with its repository) for the quick list.</summary>
    public IReadOnlyList<BranchInfo> AllBranches => LoadedMembers.SelectMany(m => m.State!.Branches).ToList();

    public OperationSettings OperationSettings => _settings.Operations;

    public void SaveOperationSettings() => _ = SaveSettingsAsync();

    public string Language => _settings.Language;

    /// <summary>Appearance: the settings window changes settings and ThemeService applies them immediately.</summary>
    public AppearanceSettings Appearance => _settings.Appearance;

    public void SaveAppearance() => _ = SaveSettingsAsync();

    /// <summary>Closing the window hides the application in the tray.</summary>
    public bool CloseToTray
    {
        get => _settings.CloseToTray;
        set
        {
            if (_settings.CloseToTray == value) return;
            _settings.CloseToTray = value;
            _ = SaveSettingsAsync();
        }
    }

    /// <summary>Persists the next launch's language and returns an error message if the save fails.</summary>
    public Task<string?> SaveLanguageAsync(string code)
    {
        _settings.Language = code;
        return SaveSettingsAsync();
    }

    /// <summary>Synchronized branch control: a branch action runs in every project repository containing the branch.</summary>
    public bool SyncBranches
    {
        get => _settings.Operations.SyncBranches;
        set
        {
            if (_settings.Operations.SyncBranches == value) return;
            _settings.Operations.SyncBranches = value;
            OnPropertyChanged();
            _ = SaveSettingsAsync();
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOperation))]
    [NotifyPropertyChangedFor(nameof(OperationTitle))]
    [NotifyPropertyChangedFor(nameof(OperationHint))]
    [NotifyPropertyChangedFor(nameof(CanSkipOperation))]
    [NotifyPropertyChangedFor(nameof(CanPushFromCommit))]
    private RepositoryOperation activeOperation;

    [ObservableProperty]
    private bool canCancelOperation;

    public bool HasOperation => ActiveOperation != RepositoryOperation.None;
    public bool CanSkipOperation => ActiveOperation is RepositoryOperation.Rebase or RepositoryOperation.CherryPick or RepositoryOperation.Revert;

    public string OperationTitle
    {
        get
        {
            var title = ActiveOperation switch
            {
                RepositoryOperation.Merge => L.T("operations.mergeProgress"),
                RepositoryOperation.Rebase => L.T("operations.rebaseProgress"),
                RepositoryOperation.CherryPick => L.T("operations.cherryPickProgress"),
                RepositoryOperation.Revert => L.T("operations.revertProgress"),
                _ => ""
            };
            return title.Length > 0 && IsMultiRepository && _operationMember is { } member ? L.T("operations.titleInRepository", title, member.Name) : title;
        }
    }

    public string OperationHint
    {
        get
        {
            var text = ConflictedFiles.Count > 0
                ? L.T("operations.conflictsResolveThemEditor", ConflictedFiles.Count)
                : L.T("operations.noConflictsLeftContinue");
            var others = LoadedMembers.Where(m => m != _operationMember && m.State!.Operation != RepositoryOperation.None).Select(m => m.Name).ToList();
            return others.Count == 0 ? text : L.T("operations.operationsAlsoProgress", text, string.Join(", ", others));
        }
    }

    [RelayCommand]
    private void CancelOperation() => _operations.CancelCurrent();

    private bool CanUpdate() => CanUseRepository() && HasCommits;

    /// <summary>A repository's current local branch (null for detached HEAD or an empty repository); defaults to the primary repository if no path is supplied.</summary>
    public BranchInfo? CurrentBranchInfo(string? repositoryPath = null) => MemberOf(repositoryPath)?.CurrentBranchInfo;

    /// <summary>Current branches in all project repositories.</summary>
    public IReadOnlyList<BranchInfo> CurrentBranches() => LoadedMembers.Select(m => m.CurrentBranchInfo).OfType<BranchInfo>().ToList();

    private List<(ProjectMember Member, BranchInfo Branch)> Targets(IEnumerable<BranchInfo> branches) =>
        branches.Select(b => (Member: MemberOf(b.Repository), Branch: b)).Where(t => t.Member is not null).Select(t => (t.Member!, t.Branch)).ToList();

    private List<(ProjectMember Member, BranchInfo Branch)> MergeOrRebaseTargets(IEnumerable<BranchInfo> branches) =>
        Targets(branches.Where(b => !b.IsCurrent)).Where(t => t.Member.State is { HasCommits: true }).ToList();

    private void ClearOperationState()
    {
        _operationMember = null;
        ActiveOperation = RepositoryOperation.None;
        ConflictedFiles.Clear();
    }

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private Task UpdateAsync()
    {
        var settings = _settings.Operations;
        var targets = LoadedMembers.Select(m => (m, true)).ToList();
        return RunOnMembersAsync(L.T("common.updating"), targets, async (member, _, ct) =>
        {
            await _git.FetchAsync(member.Path, ct);
            var current = member.CurrentBranchInfo;
            if (current is null) return ProjectOperationExecutor.Skip(L.T("common.fetchFinished"));
            if (current.Upstream is null || current.IsGone) return ProjectOperationExecutor.Skip(L.T("operations.fetchFinishedBranchNo"));
            return await _git.PullAsync(member.Path, settings.UpdateMode, settings.AutoStash, cancellationToken: ct);
        }, results =>
        {
            if (results.Count == 1) return results[0].Skipped ? results[0].Note! : L.T("operations.updateFinished");
            var skipped = results.Where(r => r.Skipped).Select(r => r.Member.Name).ToList();
            return skipped.Count == 0 ? L.T("operations.updateFinished") : L.T("operations.updateFinishedFetchOnly", string.Join(", ", skipped));
        }, network: true, parallel: true, notifyWhenSkipped: true);
    }

    /// <summary>Updates only the selected local branches; inactive branches are fast-forwarded without checkout.</summary>
    public Task UpdateBranchesAsync(IReadOnlyList<BranchInfo> branches)
    {
        if (IsBusy || HasOperation) return Task.CompletedTask;
        var targets = Targets(branches.Where(b => b is { Kind: BranchKind.Local, Upstream: not null, IsGone: false }));
        return RunOnMembersAsync(L.T("common.updating"), targets, async (member, selected, ct) =>
        {
            await _git.FetchAsync(member.Path, ct);
            // Re-read after fetch: the upstream may have disappeared or checkout may have changed outside the app.
            var state = await _git.GetStateAsync(member.Path, ct);
            var branch = state.Branches.FirstOrDefault(b => b.Kind == BranchKind.Local && b.Name == selected.Name);
            if (branch is null || branch.Upstream is null || branch.IsGone)
                return ProjectOperationExecutor.Skip(L.T("operations.fetchFinishedBranchNo"));
            if (branch.IsCurrent)
                return await _git.PullAsync(member.Path, _settings.Operations.UpdateMode, _settings.Operations.AutoStash, cancellationToken: ct);
            await _git.FastForwardBranchAsync(member.Path, branch.Name, ct);
            return OperationOutcome.Done();
        }, results => results.Count == 1 && results[0].Skipped ? results[0].Note! : L.T("operations.updateFinished"),
            network: true, notifyWhenSkipped: true);
    }

    /// <summary>Pulls into the current branch from its upstream or, if <paramref name="source"/> is set, from the selected remote branch.</summary>
    public Task PullIntoCurrentAsync(PullMode mode, BranchInfo? source = null) =>
        source is null ? PullIntoCurrentAsync(mode, (IReadOnlyList<BranchInfo>?)null) : PullIntoCurrentAsync(mode, [source]);

    /// <summary>Pulls into current repository branches from remote branches in <paramref name="sources"/> or from upstream.</summary>
    public Task PullIntoCurrentAsync(PullMode mode, IReadOnlyList<BranchInfo>? sources)
    {
        List<(ProjectMember, BranchInfo?)> targets = sources is not null
            ? Targets(sources).Select(t => (t.Member, (BranchInfo?)t.Branch)).ToList()
            : IsMultiRepository
                ? LoadedMembers.Where(m => m.CurrentBranchInfo is { Upstream: not null, IsGone: false }).Select(m => (m, (BranchInfo?)null)).ToList()
                : LoadedMembers.Take(1).Select(m => (m, (BranchInfo?)null)).ToList();
        return RunOnMembersAsync("Pull…", targets, async (member, source, ct) =>
        {
            string? remote = null, branch = null;
            if (source is not null)
            {
                var remotes = await _git.GetRemotesAsync(member.Path, ct);
                var split = RemoteNames.Split(source.Name, remotes) ?? throw new ArgumentException(L.T("common.failedDetermineRemote", source.Name));
                (remote, branch) = split;
            }
            return await _git.PullAsync(member.Path, mode, _settings.Operations.AutoStash, remote, branch, ct);
        }, _ => L.T("operations.pullFinished"), network: true);
    }

    public async Task<PushPreview?> LoadPushPreviewAsync(BranchInfo branch)
    {
        if ((MemberOf(branch.Repository)?.Path ?? PrimaryPath) is not { } path) return null;
        try { return await _git.GetPushPreviewAsync(path, branch); }
        catch (Exception ex) { HandleException(ex); return null; }
    }

    public Task PushAsync(PushRequest request) => PushManyAsync([request]);

    /// <summary>Push in several repositories (each request identifies its repository).</summary>
    public Task PushManyAsync(IReadOnlyList<PushRequest> requests)
    {
        var targets = requests.Select(r => (Member: MemberOf(r.Repository), Request: r)).Where(t => t.Member is not null).Select(t => (t.Member!, t.Request)).ToList();
        var first = requests.FirstOrDefault();
        return RunOnMembersAsync(requests.Count == 1 ? L.T("operations.pushingBranch", first!.LocalBranch) : L.T("operations.pushing"), targets, async (member, request, ct) =>
        {
            await _git.PushAsync(member.Path, request, ct);
            return null;
        }, results => results.Count == 1
            ? L.T("operations.branchPushed", first!.LocalBranch, first.Remote, first.RemoteBranch)
            : L.T("operations.pushed", string.Join(", ", results.Select(r => r.Member.Name))), network: true);
    }

    public Task MergeAsync(BranchInfo branch, MergeMode mode) => MergeAsync([branch], mode);

    /// <summary>Merges a branch into the current branch in every repository containing it, unless it is already current.</summary>
    public Task MergeAsync(IReadOnlyList<BranchInfo> branches, MergeMode mode)
    {
        var targets = MergeOrRebaseTargets(branches);
        if (targets.Count == 0) return Task.CompletedTask;
        var name = targets[0].Branch.Name;
        return RunOnMembersAsync(L.T("operations.merging", name), targets, async (member, branch, ct) =>
            (OperationOutcome?)await _git.MergeAsync(member.Path, branch.FullRef, mode, ct), results =>
        {
            if (mode == MergeMode.Squash) return L.T("operations.changesStagedSquashReview", name);
            return results.Count == 1
                ? L.T("operations.mergedInto", name, results[0].Member.CurrentBranch ?? "HEAD")
                : L.T("operations.mergedIntoCurrentBranches", name, string.Join(", ", results.Select(r => $"{r.Member.Name} ({r.Member.CurrentBranch ?? "HEAD"})")));
        });
    }

    public Task RebaseOntoAsync(BranchInfo branch) => RebaseOntoAsync([branch]);

    public Task RebaseOntoAsync(IReadOnlyList<BranchInfo> branches)
    {
        var targets = MergeOrRebaseTargets(branches);
        if (targets.Count == 0) return Task.CompletedTask;
        var name = targets[0].Branch.Name;
        return RunOnMembersAsync(L.T("operations.rebasingOnto", name), targets, async (member, branch, ct) =>
            (OperationOutcome?)await _git.RebaseAsync(member.Path, branch.FullRef, ct), _ => L.T("operations.branchRebasedOnto", name));
    }

    /// <summary>Checkout and Rebase onto Current: checks out a branch and rebases it onto the previously current branch.</summary>
    public Task CheckoutAndRebaseAsync(BranchInfo branch) => CheckoutAndRebaseAsync([branch]);

    public Task CheckoutAndRebaseAsync(IReadOnlyList<BranchInfo> branches)
    {
        var targets = Targets(branches.Where(b => b is { Kind: BranchKind.Local, IsCurrent: false }))
            .Where(t => t.Member.CurrentBranch is not null).ToList();
        if (targets.Count == 0) return Task.CompletedTask;
        if (targets.FirstOrDefault(t => t.Branch.WorktreePath is not null).Branch is { } blocked)
        {
            ShowWorktreeError(blocked);
            return Task.CompletedTask;
        }

        var name = targets[0].Branch.Name;
        var previous = targets.ToDictionary(t => t.Member, t => t.Member.CurrentBranch!);
        return RunOnMembersAsync(L.T("operations.checkingOutRebasing", name), targets, async (member, branch, ct) =>
        {
            var checkout = await CheckoutAllowingLocalChangesAsync(member.Path, branch, null, member.Name, ct);
            return checkout ?? await _git.RebaseAsync(member.Path, "refs/heads/" + previous[member], ct);
        }, results => results.All(r => r.Skipped) ? L.T("common.checkoutCancelled")
            : results.Count == 1 ? L.T("operations.rebasedOnto", name, previous[results[0].Member])
            : L.T("operations.rebasedOntoPreviousCurrent", name));
    }

    /// <summary>
    /// Branch checkout. If local changes block it and the window supports prompts, offer Smart Checkout
    /// (archive, check out, restore) or Force Checkout. Returns an outcome when checkout was interrupted.
    /// </summary>
    private Task<OperationOutcome?> CheckoutAllowingLocalChangesAsync(string path, BranchInfo branch, string? localName, string? repositoryName, CancellationToken ct) =>
        SwitchAllowingLocalChangesAsync(path, branch.Name, repositoryName, force => force
            ? _git.ForceCheckoutAsync(path, branch, localName, ct)
            : _git.CheckoutAsync(path, branch, localName, ct), ct);

    /// <summary>The same Smart or Force Checkout choice for checking out a revision with detached HEAD.</summary>
    private Task<OperationOutcome?> CheckoutRevisionAllowingLocalChangesAsync(string path, string hash, string? repositoryName, CancellationToken ct) =>
        SwitchAllowingLocalChangesAsync(path, hash[..Math.Min(8, hash.Length)], repositoryName, force => _git.CheckoutRevisionAsync(path, hash, force, ct), ct);

    private async Task<OperationOutcome?> SwitchAllowingLocalChangesAsync(string path, string targetName, string? repositoryName, Func<bool, Task> switchTo, CancellationToken ct)
    {
        try
        {
            await switchTo(false);
            return null;
        }
        catch (GitOperationException ex) when (LocalChangesPrompt is not null && GitErrorFormatter.IsLocalChangesBlock(ex))
        {
            var repository = IsMultiRepository ? repositoryName : null;
            var choice = await LocalChangesPrompt(new LocalChangesRequest(targetName, GitErrorFormatter.LocalChangeFiles(ex), repository));
            switch (choice)
            {
                case LocalChangesChoice.Force:
                    await switchTo(true);
                    return null;
                case LocalChangesChoice.Smart:
                    return await SmartSwitchAsync(path, targetName, switchTo, ct);
                default:
                    return ProjectOperationExecutor.Skip(L.T("common.checkoutCancelledLower"));
            }
        }
    }

    private async Task<OperationOutcome?> SmartSwitchAsync(string path, string targetName, Func<bool, Task> switchTo, CancellationToken ct)
    {
        var shelf = await _git.CreateCheckoutShelfAsync(path, L.T("operations.smartCheckoutShelfName", targetName), ct);
        try
        {
            await switchTo(false);
        }
        catch (Exception checkoutError) when (shelf is not null)
        {
            // Complete restoration even if the caller canceled during checkout.
            string? incomplete = null;
            try
            {
                var rollback = await _git.RestoreCheckoutShelfAsync(path, shelf, forceIndexRestore: true, CancellationToken.None);
                if (rollback.HasConflicts) incomplete = rollback.Output;
            }
            catch (Exception restoreError)
            {
                _logger?.Invoke(restoreError);
                incomplete = RestoreErrorDetails(restoreError);
            }
            if (incomplete is not null)
                throw new SmartCheckoutRecoveryException(checkoutError,
                    RecoveryDetails(L.T("operations.smartCheckoutShelfRecovery", shelf.Name), incomplete));
            throw;
        }

        if (shelf is null) return null;
        var summary = L.T("operations.smartCheckoutIncomplete", targetName, shelf.Name);
        OperationOutcome restored;
        try { restored = await _git.RestoreCheckoutShelfAsync(path, shelf, forceIndexRestore: false, CancellationToken.None); }
        catch (Exception ex)
        {
            throw new InvalidOperationException(RecoveryDetails(summary, RestoreErrorDetails(ex)), ex);
        }
        if (!restored.HasConflicts) return null;
        var details = RecoveryDetails(summary, restored.Output);
        if (!IsMultiRepository) ShowError(L.T("operations.smartCheckoutConflictsWhile"), details);
        return new OperationOutcome(true, details);

        string RecoveryDetails(string message, string output) => message +
            (IsMultiRepository && MemberOf(path) is { } member ? L.T("operations.repositoryLine", member.Name) : "") +
            (string.IsNullOrWhiteSpace(output) ? "" : L.T("common.gitOutputHeader") + output);

        static string RestoreErrorDetails(Exception error) =>
            error is GitOperationException git ? GitErrorFormatter.Describe(git).Details : error.Message;
    }

    private sealed class SmartCheckoutRecoveryException(Exception checkoutError, string recovery)
        : Exception(recovery, checkoutError);

    /// <summary>Compares a branch with its repository's current branch.</summary>
    public async Task<CompareResult?> LoadCompareAsync(BranchInfo branch)
    {
        if ((MemberOf(branch.Repository)?.Path ?? PrimaryPath) is not { } path) return null;
        try
        {
            var result = await _git.CompareAsync(path, "HEAD", branch.FullRef);
            return result with { LeftName = CurrentBranchFor(path) ?? "HEAD", RightName = branch.Name };
        }
        catch (Exception ex)
        {
            HandleException(ex);
            return null;
        }
    }

    public Task<(IReadOnlyList<ChangedFile> Files, string Hash)?> LoadWorkingTreeChangesAsync(BranchInfo branch) =>
        LoadWorkingTreeChangesAsync(branch.FullRef, branch.Repository);

    /// <summary>Files differing between the working copy and a reference (branch, tag, or commit hash).</summary>
    public async Task<(IReadOnlyList<ChangedFile> Files, string Hash)?> LoadWorkingTreeChangesAsync(string reference, string? repositoryPath = null)
    {
        if ((MemberOf(repositoryPath)?.Path ?? PrimaryPath) is not { } path) return null;
        try { return await _git.GetWorkingTreeChangesAsync(path, reference); }
        catch (Exception ex)
        {
            HandleException(ex);
            return null;
        }
    }

    /// <summary>Branch comparison window: commits on each side and files changed by the second branch since the common ancestor.</summary>
    public CompareViewModel? CreateCompareView(CompareResult result, string? repositoryPath = null)
    {
        if ((MemberOf(repositoryPath)?.Path ?? PrimaryPath) is not { } path) return null;
        var suffix = IsMultiRepository && MemberOf(path) is { } member ? $" ({member.Name})" : "";
        return new CompareViewModel(
            $"{result.LeftName} ⇄ {result.RightName}{suffix}",
            L.T("operations.commitsOnlyOneBranches", result.RightName, result.LeftName),
            result.OnlyLeft, L.T("operations.onlyIn", result.LeftName), result.OnlyRight, L.T("operations.onlyIn", result.RightName),
            result.Files, L.T("operations.changedFiles"), result.IsTruncated,
            file => new DiffViewModel(_git, path, new DiffRequest(result.RightHash, file, BaseRevision: result.BaseHash),
                $"{result.LeftName} ⇄ {result.RightName} · {file.Path}", (f, line) => OpenFileInIde(path, f.Path, line)));
    }

    /// <summary>Show Diff with Working Tree window: files differing from the selected branch.</summary>
    public CompareViewModel? CreateWorkingTreeView(BranchInfo branch, IReadOnlyList<ChangedFile> files, string hash,
        Func<string, string, int, Task<bool>>? goToProjectFile = null) =>
        CreateWorkingTreeView(branch.Name, files, hash, branch.Repository, goToProjectFile);

    public CompareViewModel? CreateWorkingTreeView(string name, IReadOnlyList<ChangedFile> files, string hash, string? repositoryPath = null,
        Func<string, string, int, Task<bool>>? goToProjectFile = null)
    {
        if ((MemberOf(repositoryPath)?.Path ?? PrimaryPath) is not { } path) return null;
        var title = IsMultiRepository && MemberOf(path) is { } member ? L.T("operations.workingTreeVsBranchIn", member.Name, name) : L.T("operations.workingTreeVsBranch", name);
        return new CompareViewModel(
            title,
            L.T("operations.filesWorkingTreeDiffer", name),
            [], "", [], "", files, L.T("operations.changedFiles"), false,
            file => new DiffViewModel(_git, path, new DiffRequest(hash, file, WorkingTree: true),
                $"{title} · {file.Path}", (f, line) => OpenFileInIde(path, f.Path, line))
            {
                AllowWorkingFileEdit = true,
                WorkingFileSaved = () => RefreshAfterWorkingFileSaveAsync(file.Path),
                GoToProjectFile = goToProjectFile is null ? null : line => goToProjectFile(path, file.Path, line)
            },
            showCommits: false);
    }

    public Task DeleteRemoteBranchAsync(BranchInfo branch) => DeleteRemoteBranchAsync([branch]);

    public Task DeleteRemoteBranchAsync(IReadOnlyList<BranchInfo> branches)
    {
        var targets = Targets(branches.Where(b => b.Kind == BranchKind.Remote));
        if (targets.Count == 0 || SelectedRepository is not { } repo) return Task.CompletedTask;
        var name = targets[0].Branch.Name;
        return RunOnMembersAsync(L.T("operations.deletingServer", name), targets, async (member, branch, ct) =>
        {
            await _git.DeleteRemoteBranchAsync(member.Path, branch.Name, ct);
            return null;
        }, results =>
        {
            if (results.Any(r => r.Success)) FavoriteSet(repo).Remove(BranchTreeBuilder.FavoriteKey(targets[0].Branch));
            _ = SaveSettingsAsync();
            return L.T("operations.branchDeletedServer", name);
        }, network: true);
    }

    // ---- Unfinished-operation banner ----

    private List<(ProjectMember, RepositoryOperation)> OperationTarget()
    {
        var operation = ActiveOperation;
        return _operationMember is { } member && operation != RepositoryOperation.None ? [(member, operation)] : [];
    }

    public Task ContinueOperationAsync() =>
        RunOnMembersAsync(L.T("operations.continuing"), OperationTarget(), async (member, operation, ct) =>
            (OperationOutcome?)await _git.ContinueOperationAsync(member.Path, operation, ct), _ => L.T("operations.operationFinished"));

    public Task SkipOperationAsync()
    {
        if (!CanSkipOperation) return Task.CompletedTask;
        return RunOnMembersAsync(L.T("operations.skippingCommit"), OperationTarget(), async (member, operation, ct) =>
            (OperationOutcome?)await _git.SkipOperationAsync(member.Path, operation, ct), _ => L.T("operations.commitSkipped"));
    }

    public Task AbortOperationAsync() =>
        RunOnMembersAsync(L.T("operations.abortingOperation"), OperationTarget(), async (member, operation, ct) =>
        {
            await _git.AbortOperationAsync(member.Path, operation, ct);
            return null;
        }, _ => L.T("operations.operationAbortedRepositoryBack"));

    private void MarkConflictResolved(ProjectMember member, string file)
    {
        if (SelectedRepository is not { } repo) return;
        _ = RunBusyAsync(L.T("operations.markingFileResolved"), async () =>
        {
            await _git.StageFileAsync(member.Path, file);
            await RefreshCoreAsync(repo);
            if (!HasError) ShowSuccess(L.T("operations.conflictMarkedResolved", file));
        });
    }

    /// <summary>Opens a three-way merge; saving marks the file resolved and refreshes the banner.</summary>
    private void OpenMergeEditor(ProjectMember member, string file)
    {
        if (MergeEditor is null || SelectedRepository is not { } repo) return;
        var viewModel = new MergeViewModel(_git, member.Path, file, async () =>
        {
            await RefreshCoreAsync(repo);
            if (!HasError) ShowSuccess(L.T("operations.conflictMarkedResolved", file));
        });
        _ = MergeEditor(viewModel);
    }

    private void OpenConflictInIde(ProjectMember member, string file)
    {
        try { OpenFileInIde(member.Path, file); }
        catch (Exception ex) { HandleException(ex); }
    }

    /// <summary>
    /// During an operation, reread conflicted files on every refresh: external tools (IDE, git add) can change them.
    /// In a project, the banner shows the first repository with an unfinished operation; the tooltip lists the others.
    /// </summary>
    private async Task LoadConflictsAsync(RepositoryItemViewModel repo, long selection)
    {
        var member = LoadedMembers.FirstOrDefault(m => m.State!.Operation != RepositoryOperation.None);
        var memberChanged = !ReferenceEquals(member, _operationMember);
        _operationMember = member;
        ActiveOperation = member?.State!.Operation ?? RepositoryOperation.None;
        if (member is null)
        {
            if (ConflictedFiles.Count > 0) ConflictedFiles.Clear();
            OnPropertyChanged(nameof(OperationHint));
            OnPropertyChanged(nameof(OperationTitle));
            return;
        }

        IReadOnlyList<string> files;
        try { files = await _git.GetConflictedFilesAsync(member.Path); }
        catch (GitOperationException ex)
        {
            _logger?.Invoke(ex);
            return;
        }

        if (!IsCurrentSelection(repo, selection)) return;
        if (memberChanged || !files.SequenceEqual(ConflictedFiles.Select(f => f.Path)))
        {
            var label = IsMultiRepository ? member.Name : "";
            var previous = memberChanged ? null : ConflictedFiles.ToDictionary(item => item.Path, StringComparer.Ordinal);
            ConflictedFiles.SyncRange(files.Select(file =>
                previous?.GetValueOrDefault(file) is { } row && row.Repository == label ? row :
                    new ConflictFileItem(file, () => OpenConflictInIde(member, file), () => MarkConflictResolved(member, file), label,
                        () => OpenMergeEditor(member, file))).ToList());
        }
        OnPropertyChanged(nameof(OperationHint));
        OnPropertyChanged(nameof(OperationTitle));
    }
}
