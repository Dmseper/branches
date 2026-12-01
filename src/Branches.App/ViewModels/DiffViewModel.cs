using Branches.App.Highlight;
using Branches.App.Models;
using Branches.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Branches.App.Localization;

namespace Branches.App.ViewModels;

/// <summary>Whether a change block is included in the commit.</summary>
public sealed partial class HunkToggle(int index, bool included, Action changed) : ObservableObject
{
    public int Index { get; } = index;

    [ObservableProperty]
    private bool isIncluded = included;

    partial void OnIsIncludedChanged(bool value) => changed();
}

/// <summary>
/// File block selection for a partial commit: the diff is opened from the Commit window, with checkboxes on block headers.
/// <see cref="Selected"/> is empty if no blocks are selected; null in <see cref="Initial"/> means all are selected.
/// </summary>
public sealed class HunkSelection(IReadOnlyCollection<int>? initial, Action<HunkSelection> changed, string? initialFingerprint = null)
{
    private bool _updating;

    public IReadOnlyCollection<int>? Initial { get; private set; } = initial;
    public IReadOnlyList<HunkToggle> Toggles { get; private set; } = [];
    public int Count => Toggles.Count;
    public string? Fingerprint { get; private set; } = initialFingerprint;
    public IReadOnlyCollection<int> Selected => Toggles.Where(t => t.IsIncluded).Select(t => t.Index).ToList();

    internal void ExcludeAll()
    {
        Initial = [];
        _updating = true;
        try
        {
            foreach (var toggle in Toggles) toggle.IsIncluded = false;
        }
        finally { _updating = false; }
    }

    internal void Reset(int count, string? fingerprint)
    {
        if (Toggles.Count == count && Fingerprint == fingerprint) return;
        var outdated = Fingerprint is not null && Fingerprint != fingerprint;
        var previous = Toggles.Count > 0 ? Selected : Initial;
        Fingerprint = fingerprint;
        Toggles = Enumerable.Range(0, count).Select(i => new HunkToggle(i, !outdated && (previous?.Contains(i) ?? true), OnToggleChanged)).ToList();
        if (outdated) changed(this);
    }

    private void OnToggleChanged()
    {
        if (!_updating) changed(this);
    }
}

public sealed partial class DiffViewModel : ObservableObject
{
    private readonly IGitFilePreviewReader _git;
    private readonly string _repositoryPath;
    private readonly PreviewLoadRequest _loading = new();
    private IReadOnlyList<int> _changeStarts = [];
    private int _currentChange = -1;

    private readonly Action<ChangedFile, int>? _openInIde;
    private WorkingFileEdit? _workingFile;

    internal bool AllowWorkingFileEdit { get; init; }
    public bool CanEditWorkingFile => AllowWorkingFileEdit && !IsImage && Request.File.Kind != ChangeKind.Deleted
        && !IsLoading && !IsOpeningEditor && !IsEditing && !IsSaving && !IsGoingToProjectFile && Error is null
        && Document is { IsBinary: false, IsTooLarge: false };
    internal Func<int, Task<bool>>? GoToProjectFile { get; init; }
    public bool HasProjectFile => GoToProjectFile is not null && Request.File.Kind != ChangeKind.Deleted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditWorkingFile))]
    private bool isGoingToProjectFile;
    public bool HasUnsavedEdits => _workingFile is { } file && WorkingText != file.Text;
    public bool CanSaveWorkingFile => IsEditing && HasUnsavedEdits && !IsSaving;
    public bool ShowDiff => !IsEditing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditWorkingFile))]
    private bool isOpeningEditor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditWorkingFile))]
    [NotifyPropertyChangedFor(nameof(CanSaveWorkingFile))]
    [NotifyPropertyChangedFor(nameof(ShowDiff))]
    [NotifyPropertyChangedFor(nameof(ShowSplit))]
    [NotifyPropertyChangedFor(nameof(ShowUnified))]
    [NotifyPropertyChangedFor(nameof(Message))]
    private bool isEditing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveWorkingFile))]
    [NotifyPropertyChangedFor(nameof(CanEditWorkingFile))]
    private bool isSaving;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveWorkingFile))]
    private string workingText = "";

    [ObservableProperty]
    private string beforeText = "";

    public string WorkingNewLine { get; private set; } = "\n";
    internal int EditStartLine { get; private set; }

    internal async Task BeginWorkingEditAsync(CancellationToken token)
    {
        if (!CanEditWorkingFile) return;
        EditStartLine = TargetLine();
        IsOpeningEditor = true;
        ActionError = null;
        try
        {
            var working = await WorkingFileEdit.OpenAsync(_repositoryPath, Request.File.Path, token);
            var before = Request.Untracked || Request.File.Kind == ChangeKind.Added || Request.CommitHash == DiffRequest.EmptyTree
                ? null : await _git.GetFileContentAsync(_repositoryPath, Request.CommitHash, Request.File.OldPath ?? Request.File.Path,
                    cancellationToken: token);
            token.ThrowIfCancellationRequested();
            _workingFile = working;
            WorkingText = working.Text;
            var newline = working.Text.IndexOf('\n');
            WorkingNewLine = newline > 0 && working.Text[newline - 1] == '\r' ? "\r\n" : "\n";
            OnPropertyChanged(nameof(WorkingNewLine));
            BeforeText = before switch
            {
                null => L.T("image.absent"),
                { IsBinary: true } => L.T("fileView.binaryFileContentsCannot"),
                { IsTooLarge: true } => L.T("fileView.fileTooLargeView"),
                _ => string.Join('\n', before.Lines)
            };
            IsEditing = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or GitOperationException or ArgumentException)
        {
            ActionError = ex is GitOperationException git ? GitErrorFormatter.Describe(git).Title : ex.Message;
        }
        finally { IsOpeningEditor = false; }
    }

    internal async Task SaveWorkingEditAsync()
    {
        if (!CanSaveWorkingFile || _workingFile is not { } file) return;
        IsSaving = true;
        ActionError = null;
        try
        {
            await file.SaveAsync(WorkingText);
            EndWorkingEdit();
            await LoadAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ActionError = ex.Message;
        }
        finally { IsSaving = false; }
    }

    internal void EndWorkingEdit()
    {
        IsEditing = false;
        _workingFile = null;
        WorkingText = "";
        BeforeText = "";
        ActionError = null;
    }

    public DiffViewModel(IGitFilePreviewReader git, string repositoryPath, DiffRequest request, string commitTitle, Action<ChangedFile, int>? openInIde = null)
    {
        _git = git;
        _repositoryPath = repositoryPath;
        Request = request;
        Title = request.File.Path;
        CommitTitle = commitTitle;
        _openInIde = openInIde;
    }

    public bool CanOpenInIde => _openInIde is not null;
    internal string RepositoryPath => _repositoryPath;

    /// <summary>IDE launch failure (no working-copy file or missing editor): show it in the window without crashing the application.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActionError))]
    private string? actionError;

    public bool HasActionError => ActionError is not null;

    /// <summary>Opens the file in the IDE at the current change's line (or the first change if none is selected).</summary>
    public void OpenInIde()
    {
        if (_openInIde is null) return;
        ActionError = null;
        try { _openInIde(Request.File, TargetLine()); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException) { ActionError = ex.Message; }
    }

    internal async Task<bool> GoToProjectFileAsync()
    {
        if (!HasProjectFile || IsGoingToProjectFile || IsOpeningEditor || IsEditing || GoToProjectFile is not { } navigate) return false;
        IsGoingToProjectFile = true;
        ActionError = null;
        try
        {
            if (await navigate(TargetLine())) return true;
            ActionError = L.T("diff.projectFileUnavailable");
            return false;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or InvalidOperationException)
        {
            ActionError = ex.Message;
            return false;
        }
        finally { IsGoingToProjectFile = false; }
    }

    private int TargetLine()
    {
        var rows = SideBySide ? SplitRows : UnifiedRows;
        var row = CurrentRow ?? (_changeStarts.Count > 0 ? rows[_changeStarts[0]] : null);
        return row?.Line?.NewNumber ?? row?.Right?.Number ?? row?.Line?.OldNumber ?? row?.Left?.Number ?? 1;
    }

    public DiffRequest Request { get; private set; }

    /// <summary>A known diff (for example, a shelved file); null reads it from git using <see cref="Request"/>.</summary>
    public DiffDocument? Preloaded { get; init; }
    internal int? InitialLine { get; init; }

    /// <summary>Block selection for a partial commit; null means normal viewing.</summary>
    public HunkSelection? Selection { get; init; }

    /// <summary>
    /// Block checkboxes appear in the normal diff view: Whole file and Ignore whitespace produce different blocks from those in the commit.
    /// </summary>
    public bool CanSelectHunks => !IsImage && Selection is not null && !FullFile && !IgnoreWhitespace;
    public string Title { get; }
    public string CommitTitle { get; }

    public BulkObservableCollection<DiffRow> UnifiedRows { get; } = new();
    public BulkObservableCollection<DiffRow> SplitRows { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowUnified))]
    [NotifyPropertyChangedFor(nameof(ShowSplit))]
    private bool sideBySide = true;

    [ObservableProperty]
    private bool ignoreWhitespace;

    [ObservableProperty]
    private bool fullFile;

    /// <summary>Display spaces as "·" and tabs as "→" (independent of ignoring whitespace in the diff itself).</summary>
    [ObservableProperty]
    private bool showWhitespace;

    [ObservableProperty]
    private bool syntaxHighlighting = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowContent))]
    [NotifyPropertyChangedFor(nameof(ShowUnified))]
    [NotifyPropertyChangedFor(nameof(ShowSplit))]
    [NotifyPropertyChangedFor(nameof(Message))]
    [NotifyPropertyChangedFor(nameof(CanEditWorkingFile))]
    private bool isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(ShowContent))]
    [NotifyPropertyChangedFor(nameof(ShowUnified))]
    [NotifyPropertyChangedFor(nameof(ShowSplit))]
    [NotifyPropertyChangedFor(nameof(Message))]
    [NotifyPropertyChangedFor(nameof(CanEditWorkingFile))]
    private string? error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    [NotifyPropertyChangedFor(nameof(ShowContent))]
    [NotifyPropertyChangedFor(nameof(ShowUnified))]
    [NotifyPropertyChangedFor(nameof(ShowSplit))]
    [NotifyPropertyChangedFor(nameof(Message))]
    [NotifyPropertyChangedFor(nameof(CanEditWorkingFile))]
    private DiffDocument? document;

    [ObservableProperty]
    private DiffRow? currentRow;

    public bool IsImage => Preloaded is null && (ImagePreviewService.IsImagePath(Request.File.Path) || ImagePreviewService.IsImagePath(Request.File.OldPath));
    public ImagePreviewViewModel Images { get; } = new();
    public bool HasError => Error is not null;
    public bool ShowContent => !IsImage && Document is { IsBinary: false, IsTooLarge: false, IsEmpty: false } && Error is null;
    public bool ShowUnified => ShowDiff && ShowContent && !SideBySide;
    public bool ShowSplit => ShowDiff && ShowContent && SideBySide;
    public int ChangeCount => _changeStarts.Count;

    public string Summary => Document is { } d && !d.IsBinary && !d.IsTooLarge ? $"+{d.Added} −{d.Removed}" : "";

    /// <summary>Text replacing the diff: binary, too large, empty, or loading.</summary>
    public string? Message => IsEditing || IsImage || Error is not null ? null
        : IsLoading && Document is null ? L.T("common.loading")
        : Document is null ? null
        : Document.IsBinary ? L.T("diff.binaryFileContentsCannot")
        : Document.IsTooLarge ? L.T("diff.changesTooLargeView")
        : Document.IsEmpty ? (Request.File.Kind is ChangeKind.Renamed or ChangeKind.Copied
            ? L.T("diff.fileRenamedWithoutContent")
            : Request.IgnoreWhitespace ? L.T("diff.onlyWhitespaceChangesRemain")
            : L.T("diff.noContentChangesExample"))
        : null;

    partial void OnIgnoreWhitespaceChanged(bool value)
    {
        Request = Request with { IgnoreWhitespace = value };
        if (!_copyingDisplayOptions) _ = LoadAsync();
    }

    partial void OnFullFileChanged(bool value)
    {
        Request = Request with { FullFile = value };
        if (!_copyingDisplayOptions) _ = LoadAsync();
    }

    // Highlighting and whitespace display affect only row presentation; no new git query is needed.
    partial void OnShowWhitespaceChanged(bool value) => RebuildRows();

    partial void OnSyntaxHighlightingChanged(bool value) => RebuildRows();

    private bool _copyingDisplayOptions;

    internal void CopyDisplayOptionsFrom(DiffViewModel previous)
    {
        Images.ShareDecodeGate(previous.Images);
        _copyingDisplayOptions = true;
        try
        {
            SideBySide = previous.SideBySide;
            ShowWhitespace = previous.ShowWhitespace;
            SyntaxHighlighting = previous.SyntaxHighlighting;
            IgnoreWhitespace = Preloaded is null && previous.IgnoreWhitespace;
            FullFile = Preloaded is null && previous.FullFile;
            Request = Request with { IgnoreWhitespace = IgnoreWhitespace, FullFile = FullFile };
        }
        finally { _copyingDisplayOptions = false; }
    }

    public async Task LoadAsync()
    {
        using var request = _loading.Begin();
        IsLoading = true;
        Error = null;

        try
        {
            if (IsImage)
            {
                Document = null;
                UnifiedRows.ReplaceAll([]); SplitRows.ReplaceAll([]);
                var images = await _git.GetImageDiffContentAsync(_repositoryPath, Request, request.Token);
                if (!_loading.IsCurrent(request)) return;
                await Images.LoadAsync(images, request.Token);
                return;
            }
            // A supplied diff (shelved changes) is not read from git; Whole file and Ignore whitespace are unavailable for it.
            var result = Preloaded ?? await _git.GetDiffAsync(_repositoryPath, Request, request.Token);
            if (!_loading.IsCurrent(request)) return;
            Document = result;
            RebuildRows();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!_loading.IsCurrent(request)) return;
            Error = ex is GitOperationException git ? GitErrorFormatter.Describe(git).Title : ex.Message;
            Document = null;
            UnifiedRows.ReplaceAll([]);
            SplitRows.ReplaceAll([]);
        }
        finally
        {
            if (_loading.Complete(request)) IsLoading = false;
        }
    }

    /// <summary>The window has closed: the unfinished git read is no longer needed.</summary>
    public void CancelLoading()
    {
        _loading.Cancel();
        IsLoading = false;
        Images.Clear();
    }

    /// <summary>Assigns checkboxes to block header rows in order.</summary>
    private static IReadOnlyList<DiffRow> WithToggles(IReadOnlyList<DiffRow> rows, HunkSelection selection)
    {
        var index = 0;
        return rows.Select(r => r.IsHunk && index < selection.Count ? r with { Toggle = selection.Toggles[index++] } : r).ToList();
    }

    private void RebuildRows()
    {
        if (Document is not { } result) return;
        var options = new DiffRenderOptions(SyntaxHighlighting ? Languages.ForPath(Request.File.Path) : null, ShowWhitespace);
        var (unified, split) = DiffRowBuilder.Both(result, options);
        if (CanSelectHunks)
        {
            Selection!.Reset(result.Hunks.Count, result.PatchFingerprint);
            unified = WithToggles(unified, Selection);
            split = WithToggles(split, Selection);
        }
        OnPropertyChanged(nameof(CanSelectHunks));
        UnifiedRows.ReplaceAll(unified);
        SplitRows.ReplaceAll(split);
        ResetChangeNavigation(SideBySide ? split : unified);
    }

    partial void OnSideBySideChanged(bool value)
    {
        // The two modes have different row counts, so recalculate change blocks for the current mode.
        ResetChangeNavigation(value ? SplitRows : UnifiedRows);
    }

    private void ResetChangeNavigation(IReadOnlyList<DiffRow> rows)
    {
        _changeStarts = DiffRowBuilder.ChangeStarts(rows);
        _currentChange = -1;
        CurrentRow = null;
        if (InitialLine is { } line)
        {
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if ((row.Right?.Number ?? row.Line?.NewNumber) != line) continue;
                while (_currentChange + 1 < _changeStarts.Count && _changeStarts[_currentChange + 1] <= i) _currentChange++;
                CurrentRow = row;
                break;
            }
        }
        OnPropertyChanged(nameof(ChangeCount));
    }

    /// <summary>F7: next change block, wrapping around.</summary>
    public void NextChange() => MoveChange(+1);

    /// <summary>Shift+F7: previous change block, wrapping around.</summary>
    public void PreviousChange() => MoveChange(-1);

    private void MoveChange(int direction)
    {
        if (_changeStarts.Count == 0) return;
        _currentChange = _currentChange < 0
            ? (direction > 0 ? 0 : _changeStarts.Count - 1)
            : (_currentChange + direction + _changeStarts.Count) % _changeStarts.Count;
        var rows = SideBySide ? SplitRows : UnifiedRows;
        CurrentRow = rows[_changeStarts[_currentChange]];
    }
}
