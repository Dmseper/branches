using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

internal sealed class MemorySettingsService(AppSettings value) : ISettingsService
{
    public AppSettings Value { get; } = value;
    public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Value);
    public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

internal sealed class CountingSettingsService(AppSettings value) : ISettingsService
{
    public int Saves { get; private set; }
    public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(value);
    public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        Saves++;
        return Task.CompletedTask;
    }
}

/// <summary>
/// Fake call log. Background loads (log, details) write from the thread pool while the test reads it,
/// so writing and enumeration are protected: enumeration uses a snapshot rather than the live list.
/// </summary>
internal sealed class CallLog : IReadOnlyList<string>
{
    private readonly List<string> _items = [];
    private readonly object _gate = new();

    public void Add(string item)
    {
        lock (_gate) _items.Add(item);
    }

    public int Count
    {
        get { lock (_gate) return _items.Count; }
    }

    public string this[int index]
    {
        get { lock (_gate) return _items[index]; }
    }

    public IEnumerator<string> GetEnumerator()
    {
        string[] snapshot;
        lock (_gate) snapshot = [.. _items];
        return ((IEnumerable<string>)snapshot).GetEnumerator();
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

internal sealed class FakeGitService : IGitService
{
    public Func<DiffRequest, CancellationToken, Task<ImageDiffContent>>? ImageDiffFor { get; set; }
    public Func<string, CancellationToken, Task<ImageFileContent>>? ImageFileFor { get; set; }
    public Task<ImageDiffContent> GetImageDiffContentAsync(string path, DiffRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add($"imageDiff:{request.File.Path}");
        return ImageDiffFor?.Invoke(request, cancellationToken) ?? Task.FromResult(new ImageDiffContent(
            new(request.File.Path, "before", ImageContentState.Missing), new(request.File.Path, "after", ImageContentState.Missing)));
    }
    public Task<ImageFileContent> GetImageFileContentAsync(string path, string hash, string filePath, bool fromParent = false,
        int parentIndex = 0, CancellationToken cancellationToken = default)
    {
        Calls.Add($"imageFile:{filePath}");
        return ImageFileFor?.Invoke(filePath, cancellationToken) ?? Task.FromResult(new ImageFileContent(filePath, hash, ImageContentState.Missing));
    }

    public static readonly string RepoPath = TestPaths.P(@"C:\code\repo");

    public static RepositoryState DefaultState(string path, params BranchInfo[] extra) => new(
        path, "repo", "main", false, true,
        [
            new BranchInfo("main", BranchKind.Local, true, "origin/main"),
            new BranchInfo("feature/one", BranchKind.Local, false, "origin/feature/one"),
            new BranchInfo("origin/main", BranchKind.Remote),
            new BranchInfo("origin/feature/one", BranchKind.Remote),
            ..extra
        ], path + @"\.git");

    /// <summary>Linear history of <paramref name="count"/> commits: c0 is newest, and each has one parent.</summary>
    public static List<CommitInfo> LinearCommits(int count, params (int Index, CommitRef Ref)[] refs) =>
        Enumerable.Range(0, count).Select(i => new CommitInfo(
            $"c{i}", i + 1 < count ? [$"c{i + 1}"] : [], i % 2 == 0 ? "Dmitry" : "Борис", "x@example.invalid",
            new DateTimeOffset(2026, 10, 19, 12, 0, 0, TimeSpan.Zero).AddMinutes(-i),
            refs.Where(r => r.Index == i).Select(r => r.Ref).ToList(), $"commit {i}")).ToList();

    public List<CommitInfo> LogCommits { get; set; } = LinearCommits(5);
    public Func<LogQuery, IEnumerable<CommitInfo>>? LogFilter { get; set; }
    /// <summary>Per-repository log (for multi-repository projects).</summary>
    public Func<string, LogQuery, IEnumerable<CommitInfo>>? LogFor { get; set; }
    public Exception? LogException { get; set; }
    public TaskCompletionSource? LogGate { get; set; }

    public CallLog Calls { get; } = new();
    public Func<string, RepositoryState> StateFor { get; set; } = path => DefaultState(path);
    public Func<string, string?> RootFor { get; set; } = path => path;
    public Exception? StateException { get; set; }
    public Exception? CheckoutException { get; set; }
    public TaskCompletionSource? FetchGate { get; set; }
    /// <summary>Errors returned by successive checkout attempts (then <see cref="CheckoutException"/> applies).</summary>
    public Queue<Exception> CheckoutFailures { get; } = new();
    public Exception? DeleteException { get; set; }

    public bool NativeGitAvailable { get; set; } = true;
    public Task<bool> IsGitAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(NativeGitAvailable);
    public Task<bool> IsRepositoryAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(true);
    public Task<string?> GetRepositoryRootAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(RootFor(path));

    public Task<RepositoryState> GetStateAsync(string path, CancellationToken cancellationToken = default)
    {
        Calls.Add($"state:{path}");
        return StateException is not null ? Task.FromException<RepositoryState>(StateException) : Task.FromResult(StateFor(path));
    }

    public async Task<LogPage> GetLogAsync(string path, LogQuery query, int skip, int take, CancellationToken cancellationToken = default)
    {
        Calls.Add($"log:{path}:{skip}:{take}:{string.Join(',', query.Refs)}|{query.Text}|{query.Author}");
        if (LogGate is not null) await LogGate.Task.WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (LogException is not null) throw LogException;
        var source = (LogFor?.Invoke(path, query) ?? LogFilter?.Invoke(query) ?? LogCommits).ToList();
        var page = source.Skip(skip).Take(take).ToList();
        return new LogPage(page, skip + take < source.Count);
    }

    public Func<string, int, CommitDetails>? DetailsFor { get; set; }
    public Exception? DetailsException { get; set; }
    public TaskCompletionSource? DetailsGate { get; set; }
    public IReadOnlyList<string> ContainingRefs { get; set; } = ["main", "origin/main"];
    public Exception? ContainingRefsException { get; set; }
    public Func<DiffRequest, DiffDocument>? DiffFor { get; set; }
    public Exception? DiffException { get; set; }
    public TaskCompletionSource? DiffGate { get; set; }

    public async Task<CommitDetails> GetCommitDetailsAsync(string path, string hash, int parentIndex = 0, CancellationToken cancellationToken = default)
    {
        Calls.Add($"details:{hash}:{parentIndex}");
        if (DetailsGate is not null) await DetailsGate.Task.WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (DetailsException is not null) throw DetailsException;
        if (DetailsFor is not null) return DetailsFor(hash, parentIndex);
        var commit = LogCommits.FirstOrDefault(c => c.Hash == hash) ?? LogCommits[0];
        return new CommitDetails(commit.Hash, commit.Parents, commit.Subject, "", commit.Author, commit.Email, commit.AuthorDate,
            commit.Author, commit.Email, commit.AuthorDate, [new ChangedFile(ChangeKind.Modified, "src/a.cs")], parentIndex);
    }

    public Task<IReadOnlyList<string>> GetContainingRefsAsync(string path, string hash, CancellationToken cancellationToken = default)
    {
        Calls.Add($"contains:{hash}");
        return ContainingRefsException is not null
            ? Task.FromException<IReadOnlyList<string>>(ContainingRefsException)
            : Task.FromResult(ContainingRefs);
    }

    public async Task<DiffDocument> GetDiffAsync(string path, DiffRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add($"diff:{request.CommitHash}:{request.File.Path}:{request.ParentIndex}:{request.IgnoreWhitespace}:{request.FullFile}");
        if (DiffGate is not null) await DiffGate.Task.WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (DiffException is not null) throw DiffException;
        return DiffFor?.Invoke(request) ?? new DiffDocument(false,
        [
            new DiffHunk("@@ -1,3 +1,3 @@", 1, 1,
            [
                new DiffLine(DiffLineKind.Context, 1, 1, "same"),
                new DiffLine(DiffLineKind.Removed, 2, null, "old"),
                new DiffLine(DiffLineKind.Added, null, 2, "new"),
                new DiffLine(DiffLineKind.Context, 3, 3, "tail")
            ])
        ]);
    }

    public Func<string, string, IReadOnlyList<ChangedFile>>? RangeFilesFor { get; set; }

    public Task<(IReadOnlyList<ChangedFile> Files, string BaseRevision)> GetRangeChangesAsync(string path, string oldestHash, bool oldestIsRoot, string newestHash, CancellationToken cancellationToken = default)
    {
        Calls.Add($"range:{oldestHash}:{oldestIsRoot}:{newestHash}");
        IReadOnlyList<ChangedFile> files = RangeFilesFor?.Invoke(oldestHash, newestHash) ?? [new ChangedFile(ChangeKind.Modified, "src/range.cs")];
        return Task.FromResult((files, oldestIsRoot ? "4b825dc642cb6eb9a060e54bf8d69288fbee4904" : oldestHash + "^"));
    }

    public Func<string, bool, FileContent>? FileContentFor { get; set; }

    public Task<FileContent> GetFileContentAsync(string path, string hash, string filePath, bool fromParent = false, int parentIndex = 0, CancellationToken cancellationToken = default)
    {
        Calls.Add($"file:{hash}:{filePath}:{fromParent}");
        return Task.FromResult(FileContentFor?.Invoke(filePath, fromParent) ?? new FileContent(false, false, ["line one", "line two"]));
    }

    public Task<string?> ValidateBranchNameAsync(string path, string name, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(name.Contains("bad") ? "bad name" : null);

    public Task CreateBranchAsync(string path, string name, string startPoint, bool checkout, CancellationToken cancellationToken = default)
    {
        Calls.Add($"create:{path}:{name}:{startPoint}:{checkout}");
        return Task.CompletedTask;
    }

    public Task CheckoutAsync(string path, BranchInfo branch, string? localName = null, CancellationToken cancellationToken = default)
    {
        Calls.Add($"checkout:{path}:{branch.Name}:{localName}");
        if (CheckoutFailures.TryDequeue(out var once)) return Task.FromException(once);
        return CheckoutException is not null ? Task.FromException(CheckoutException) : Task.CompletedTask;
    }

    public async Task<TrackingCheckoutState> ReadTrackingCheckoutStateAsync(string path, string localName,
        CancellationToken cancellationToken = default) => new(await GetStateAsync(path, cancellationToken), []);

    public Task RemoveCreatedTrackingBranchAsync(string path, string name, string expectedTip, TrackingCheckoutState before,
        TrackingCheckoutState after, CancellationToken cancellationToken = default) => DeleteBranchAsync(path, name, cancellationToken);

    public Task RenameBranchAsync(string path, string oldName, string newName, CancellationToken cancellationToken = default)
    {
        Calls.Add($"rename:{path}:{oldName}:{newName}");
        return Task.CompletedTask;
    }

    public Task DeleteBranchAsync(string path, string name, CancellationToken cancellationToken = default)
    {
        Calls.Add($"delete:{path}:{name}");
        return DeleteException is not null ? Task.FromException(DeleteException) : Task.CompletedTask;
    }

    public async Task FetchAsync(string path, CancellationToken cancellationToken = default)
    {
        Calls.Add($"fetch:{path}");
        if (FetchGate is not null) await FetchGate.Task.WaitAsync(cancellationToken);
    }

    // ---- M5: branch operations (stubs that record calls) ----

    public IReadOnlyList<string> Remotes { get; set; } = ["origin"];
    public Func<string, OperationOutcome> OutcomeFor { get; set; } = _ => OperationOutcome.Done();
    public Exception? OperationException { get; set; }
    public IReadOnlyList<string> ConflictedFiles { get; set; } = [];
    public Func<string, Task<IReadOnlyList<string>>>? ConflictedFilesFor { get; set; }
    public PushPreview PushPreviewResult { get; set; } = new(["origin"], null, null, [], false);
    public CompareResult? CompareResultFor { get; set; }
    public Func<string, (IReadOnlyList<ChangedFile>, string)>? WorkingTreeFor { get; set; }
    public IReadOnlyList<CommitSummary> UnmergedCommits { get; set; } = [];
    public bool StashCreated { get; set; } = true;

    private Task<OperationOutcome> Operation(string call)
    {
        Calls.Add(call);
        return OperationException is not null ? Task.FromException<OperationOutcome>(OperationException) : Task.FromResult(OutcomeFor(call));
    }

    public Task<IReadOnlyList<string>> GetRemotesAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(Remotes);

    public Task<OperationOutcome> PullAsync(string path, PullMode mode, bool autoStash, string? remote = null, string? branch = null, CancellationToken cancellationToken = default) =>
        Operation($"pull:{path}:{mode}:{autoStash}:{remote}:{branch}");

    public Task FastForwardBranchAsync(string path, string name, CancellationToken cancellationToken = default) =>
        Operation($"fastforward:{path}:{name}");

    public Task PushAsync(string path, PushRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add($"push:{path}:{request.Remote}:{request.LocalBranch}:{request.RemoteBranch}:{request.SetUpstream}:{request.ForceWithLease}");
        return OperationException is not null ? Task.FromException(OperationException) : Task.CompletedTask;
    }

    public Task<PushPreview> GetPushPreviewAsync(string path, BranchInfo branch, CancellationToken cancellationToken = default)
    {
        Calls.Add($"pushpreview:{path}:{branch.Name}");
        return Task.FromResult(PushPreviewResult);
    }

    public Task<OperationOutcome> MergeAsync(string path, string reference, MergeMode mode, CancellationToken cancellationToken = default) =>
        Operation($"merge:{path}:{reference}:{mode}");

    public Task<OperationOutcome> RebaseAsync(string path, string onto, CancellationToken cancellationToken = default) =>
        Operation($"rebase:{path}:{onto}");

    public Task<OperationOutcome> ContinueOperationAsync(string path, RepositoryOperation operation, CancellationToken cancellationToken = default) =>
        Operation($"continue:{path}:{operation}");

    public Task<OperationOutcome> SkipOperationAsync(string path, RepositoryOperation operation, CancellationToken cancellationToken = default) =>
        Operation($"skip:{path}:{operation}");

    public Task AbortOperationAsync(string path, RepositoryOperation operation, CancellationToken cancellationToken = default)
    {
        Calls.Add($"abort:{path}:{operation}");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<string>> GetConflictedFilesAsync(string path, CancellationToken cancellationToken = default) =>
        ConflictedFilesFor?.Invoke(path) ?? Task.FromResult(ConflictedFiles);

    public Task StageFileAsync(string path, string filePath, CancellationToken cancellationToken = default)
    {
        Calls.Add($"stage:{path}:{filePath}");
        return Task.CompletedTask;
    }

    public Task<bool> StashPushAsync(string path, string message, CancellationToken cancellationToken = default)
    {
        Calls.Add($"stashpush:{path}");
        return Task.FromResult(StashCreated);
    }

    public Task<OperationOutcome> StashPopAsync(string path, CancellationToken cancellationToken = default) => Operation($"stashpop:{path}");

    public Task<ShelfEntry?> CreateCheckoutShelfAsync(string path, string name, CancellationToken token = default)
    {
        Calls.Add($"createcheckoutshelf:{path}");
        return Task.FromResult<ShelfEntry?>(StashCreated ? new ShelfEntry("checkout", name, DateTimeOffset.Now, [], null) : null);
    }

    public Task<OperationOutcome> RestoreCheckoutShelfAsync(string path, ShelfEntry entry, bool forceIndexRestore, CancellationToken token = default) =>
        Operation($"restorecheckoutshelf:{path}:{entry.Id}:{forceIndexRestore}");

    public Task ForceCheckoutAsync(string path, BranchInfo branch, string? localName = null, CancellationToken cancellationToken = default)
    {
        Calls.Add($"forcecheckout:{path}:{branch.Name}:{localName}");
        return Task.CompletedTask;
    }

    public Task ForceDeleteBranchAsync(string path, string name, CancellationToken cancellationToken = default)
    {
        Calls.Add($"forcedelete:{path}:{name}");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<CommitSummary>> GetUnmergedCommitsAsync(string path, string name, CancellationToken cancellationToken = default) =>
        Task.FromResult(UnmergedCommits);

    public Task DeleteRemoteBranchAsync(string path, string remoteBranch, CancellationToken cancellationToken = default)
    {
        Calls.Add($"deleteremote:{path}:{remoteBranch}");
        return Task.CompletedTask;
    }

    public Task<CompareResult> CompareAsync(string path, string leftRef, string rightRef, CancellationToken cancellationToken = default)
    {
        Calls.Add($"compare:{path}:{leftRef}:{rightRef}");
        return Task.FromResult(CompareResultFor ?? new CompareResult(leftRef, rightRef, "aaaa1111", "bbbb2222", "cccc3333", [], [], [], false));
    }

    public Task<(IReadOnlyList<ChangedFile> Files, string Hash)> GetWorkingTreeChangesAsync(string path, string reference, CancellationToken cancellationToken = default)
    {
        Calls.Add($"worktree:{path}:{reference}");
        var result = WorkingTreeFor?.Invoke(reference) ?? ((IReadOnlyList<ChangedFile>)[], "aaaa1111");
        return Task.FromResult(result);
    }

    // ---- M6: commit actions (stubs that record calls) ----

    public ResetPreview ResetPreviewResult { get; set; } = new([], [], false);
    public string PatchText { get; set; } = "From abc Mon Sep 17 00:00:00 2001\nSubject: [PATCH] fake\n";
    public IReadOnlyList<string> RevisionFiles { get; set; } = ["README.md", "src/App.cs"];
    public string? TagNameError { get; set; }

    public Task CheckoutRevisionAsync(string path, string hash, bool force, CancellationToken cancellationToken = default)
    {
        Calls.Add($"checkoutrevision:{path}:{hash}:{force}");
        if (CheckoutFailures.TryDequeue(out var once)) return Task.FromException(once);
        return CheckoutException is not null ? Task.FromException(CheckoutException) : Task.CompletedTask;
    }

    public Task<OperationOutcome> CherryPickAsync(string path, IReadOnlyList<string> hashes, bool mainlineParent, CancellationToken cancellationToken = default) =>
        Operation($"cherrypick:{path}:{string.Join(',', hashes)}:{mainlineParent}");

    public Task<OperationOutcome> RevertAsync(string path, IReadOnlyList<string> hashes, bool mainlineParent, CancellationToken cancellationToken = default) =>
        Operation($"revert:{path}:{string.Join(',', hashes)}:{mainlineParent}");

    public Task ResetAsync(string path, string hash, ResetMode mode, CancellationToken cancellationToken = default, ResetPreview? preview = null)
    {
        Calls.Add($"reset:{path}:{hash}:{mode}");
        return Task.CompletedTask;
    }

    public Task<ResetPreview> GetResetPreviewAsync(string path, string hash, CancellationToken cancellationToken = default) => Task.FromResult(ResetPreviewResult);

    public Task<string?> ValidateTagNameAsync(string path, string name, CancellationToken cancellationToken = default) => Task.FromResult(TagNameError);

    public Task CreateTagAsync(string path, string name, string hash, string? message, CancellationToken cancellationToken = default)
    {
        Calls.Add($"tag:{path}:{name}:{hash}:{message}");
        return Task.CompletedTask;
    }

    public Task<string> CreatePatchAsync(string path, IReadOnlyList<string> hashes, CancellationToken cancellationToken = default)
    {
        Calls.Add($"patch:{path}:{string.Join(',', hashes)}");
        return Task.FromResult(PatchText);
    }

    public Task<IReadOnlyList<string>> GetRevisionFilesAsync(string path, string hash, CancellationToken cancellationToken = default) => Task.FromResult(RevisionFiles);

    // ---- M9 ----

    public Func<string, IReadOnlyList<string>> RecentFor { get; set; } = _ => [];
    public Func<string, string, string?> ResolveFor { get; set; } = (_, revision) => revision.StartsWith("bad") ? null : "abcdef1234567890";

    public Task<IReadOnlyList<string>> GetRecentBranchesAsync(string path, int count = 10, CancellationToken cancellationToken = default) =>
        Task.FromResult(RecentFor(path));

    public Task<string?> ResolveRevisionAsync(string path, string revision, CancellationToken cancellationToken = default)
    {
        Calls.Add($"resolve:{path}:{revision}");
        return Task.FromResult(ResolveFor(path, revision));
    }

    // History rewriting: the fake only records calls; behavior is tested with real git.
    public Func<string, HistoryContext> HistoryContextFor { get; set; } = _ => new HistoryContext(true, true, false, false, false, null, false);
    public IReadOnlyList<HistoryCommit> History { get; set; } = [];
    public string? BrowseRemoteUrl { get; set; }

    public Task<HistoryContext> GetHistoryContextAsync(string path, string hash, CancellationToken cancellationToken = default) =>
        Task.FromResult(HistoryContextFor(hash));

    public Task<IReadOnlyList<HistoryCommit>> GetHistorySinceAsync(string path, string hash, CancellationToken cancellationToken = default) =>
        Task.FromResult(History);

    public Task UndoLastCommitAsync(string path, string expectedHead, CancellationToken cancellationToken = default)
    {
        Calls.Add($"undo:{path}");
        return Task.CompletedTask;
    }

    public Task RewordHeadAsync(string path, string expectedHead, string message, CancellationToken cancellationToken = default,
        string? expectedReference = null)
    {
        Calls.Add($"reword-head:{message}");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<string>> GetTrackedChangesAsync(string path, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<string> CommitTrackedChangesAsync(string path, string message, CancellationToken cancellationToken = default) =>
        Task.FromResult("f1f1f1f1");

    public Task<OperationOutcome> RewriteHistoryAsync(string path, string oldest, IReadOnlyList<RewriteStep> steps, CancellationToken cancellationToken = default)
    {
        Calls.Add($"rewrite:{oldest}:" + string.Join(',', steps.Select(s => $"{s.Action}:{s.Hash}")));
        return Task.FromResult(OperationOutcome.Done());
    }

    public Task PushUpToAsync(string path, string hash, CancellationToken cancellationToken = default)
    {
        Calls.Add($"push-up-to:{hash}");
        return Task.CompletedTask;
    }

    public Task<string?> GetBrowseRemoteUrlAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(BrowseRemoteUrl);

    // Local changes and commits: the fake keeps per-repository changes and records calls.
    public Func<string, IReadOnlyList<WorkingChange>> WorkingChangesFor { get; set; } = _ => [];
    public string HeadMessage { get; set; } = "last commit";

    public Task<IReadOnlyList<WorkingChange>> GetWorkingChangesAsync(string path, CancellationToken cancellationToken = default) =>
        Task.FromResult(WorkingChangesFor(path));

    public Task<byte[]> GetWorkingFilePatchAsync(string path, string file, CancellationToken cancellationToken = default) => Task.FromResult(Array.Empty<byte>());
    public Task<DiffDocument> GetWorkingFilePreviewDiffAsync(string path, string filePath, CancellationToken cancellationToken = default) =>
        Task.FromResult(DiffDocument.Empty);
    public Task<IReadOnlyList<FileBlameLine>?> GetWorkingFileBlameAsync(string path, string filePath, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<FileBlameLine>?>(null);

    public Task<DiffDocument> GetUntrackedFileDiffAsync(string path, string file, CancellationToken cancellationToken = default) => Task.FromResult(DiffDocument.Empty);

    public Task CommitAsync(string path, CommitSelection selection, string message, bool amend, CancellationToken cancellationToken = default)
    {
        Calls.Add($"commit:{path}:{(amend ? "amend:" : "")}{message}:" + string.Join(',', selection.WholeFiles.Select(f => f.Path).Concat(selection.PartialFiles.Select(p => p.File.Path + "~"))));
        return Task.CompletedTask;
    }

    public Task RollbackAsync(string path, IReadOnlyList<WorkingChange> changes, CancellationToken cancellationToken = default)
    {
        Calls.Add($"rollback:{path}:" + string.Join(',', changes.Select(c => c.Path)));
        return Task.CompletedTask;
    }

    public Task DeleteUntrackedFilesAsync(string path, IReadOnlyList<string> files, CancellationToken cancellationToken = default)
    {
        Calls.Add($"delete-untracked:{path}:" + string.Join(',', files));
        return Task.CompletedTask;
    }

    public Task AddToVcsAsync(string path, IReadOnlyList<string> files, CancellationToken cancellationToken = default)
    {
        Calls.Add($"add:{path}:" + string.Join(',', files));
        return Task.CompletedTask;
    }

    public Task IgnoreAsync(string path, IReadOnlyList<string> files, CancellationToken cancellationToken = default)
    {
        Calls.Add($"ignore:{path}:" + string.Join(',', files));
        return Task.CompletedTask;
    }

    public Task<string?> GetHeadMessageAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult<string?>(HeadMessage);

    // Stash and shelf: lists are supplied by the test; actions are recorded.
    public List<StashEntry> Stashes { get; set; } = [];
    public List<ShelfEntry> Shelves { get; set; } = [];

    public Task<IReadOnlyList<StashEntry>> GetStashesAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<StashEntry>>(Stashes);

    public Task<bool> StashAsync(string path, StashRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add($"stash:{path}:{request.Message}:{request.IncludeUntracked}:{request.KeepIndex}:" + string.Join(',', request.Paths ?? []));
        return Task.FromResult(true);
    }

    public Task<OperationOutcome> ApplyStashAsync(string path, string hash, bool pop, bool restoreIndex, CancellationToken cancellationToken = default)
    {
        Calls.Add($"{(pop ? "pop" : "apply")}:{hash}:{restoreIndex}");
        return Task.FromResult(OperationOutcome.Done());
    }

    public Task DropStashAsync(string path, string hash, CancellationToken cancellationToken = default)
    {
        Calls.Add($"drop:{hash}");
        return Task.CompletedTask;
    }

    public Task ClearStashesAsync(string path, CancellationToken cancellationToken = default)
    {
        Calls.Add("clear");
        return Task.CompletedTask;
    }

    public Task StashToBranchAsync(string path, string hash, string branch, CancellationToken cancellationToken = default)
    {
        Calls.Add($"stash-branch:{hash}:{branch}");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ShelfEntry>> GetShelvesAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ShelfEntry>>(Shelves);

    public Task<ShelfEntry> ShelveAsync(string path, string name, IReadOnlyList<WorkingChange> changes, CancellationToken cancellationToken = default)
    {
        Calls.Add($"shelve:{name}:" + string.Join(',', changes.Select(c => c.Path)));
        return Task.FromResult(new ShelfEntry("s1", name, DateTimeOffset.Now, changes.Select(c => c.Path).ToList(), null));
    }

    public Task<OperationOutcome> UnshelveAsync(string path, string id, bool remove, CancellationToken cancellationToken = default)
    {
        Calls.Add($"unshelve:{id}:{remove}");
        return Task.FromResult(OperationOutcome.Done());
    }

    public Task DeleteShelfAsync(string path, string id, CancellationToken cancellationToken = default)
    {
        Calls.Add($"delete-shelf:{id}");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<(ChangedFile File, DiffDocument Diff)>> GetShelfChangesAsync(string path, string id, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<(ChangedFile, DiffDocument)>>([]);

    public Func<string, MergeConflictData>? MergeFor { get; set; }

    public Task<MergeConflictData> GetMergeConflictAsync(string path, string file, CancellationToken cancellationToken = default) =>
        Task.FromResult(MergeFor?.Invoke(file) ?? new MergeConflictData(file, "", "", "", "", false, "\n", false));

    public Task SaveMergeResultAsync(string path, string file, string text, bool withBom, CancellationToken cancellationToken = default,
        MergeConflictData? expected = null)
    {
        Calls.Add($"merge-save:{file}:{text}");
        return Task.CompletedTask;
    }

    public Task ResolveWithSideAsync(string path, string file, bool ours, CancellationToken cancellationToken = default,
        MergeConflictData? expected = null)
    {
        Calls.Add($"merge-side:{file}:{(ours ? "ours" : "theirs")}");
        return Task.CompletedTask;
    }
}

internal sealed class FakeWatcher(string gitDir) : IRepositoryWatcher
{
    public string GitDir { get; } = gitDir;
    public bool Disposed { get; private set; }
    public bool Paused { get; set; }
    public event Action? Changed;
    public Action? CaptureNotification() => Changed;
    public void Raise() => Changed?.Invoke();
    public void Dispose() => Disposed = true;
}

internal sealed class FakeWatcherFactory : IRepositoryWatcherFactory
{
    public List<FakeWatcher> Created { get; } = [];

    public IRepositoryWatcher Create(string gitDir)
    {
        var watcher = new FakeWatcher(gitDir);
        Created.Add(watcher);
        return watcher;
    }
}
