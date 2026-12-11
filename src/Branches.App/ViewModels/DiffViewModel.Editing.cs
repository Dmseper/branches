using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Branches.App.ViewModels;

public sealed partial class DiffViewModel
{
    private readonly PreviewLoadRequest _draftDiffs = new();
    private WorkingFileEdit? _workingFile;
    private IReadOnlyList<string> _baseLines = [];
    private bool _baseEndsWithNewline;
    private bool _replacingWorkingText;
    private bool _showingDraftDiff;
    private bool _draftRowsPending;
    private bool _canMapDisplayedRows = true;
    private bool _closed;
    private Task<bool>? _saveTask;

    internal Func<Task>? WorkingFileSaved { get; init; }
    internal Func<int?>? ReadActiveWorkingLine { get; set; }

    public bool CanEditWorkingFile => _workingFile is not null && _canMapDisplayedRows && !IsLoading && !IsGoingToProjectFile && Error is null
        && Document is { IsBinary: false, IsTooLarge: false };
    public bool HasUnsavedEdits => _workingFile is { } file && WorkingText != file.Text;
    internal bool EditingSnapshotReady => _workingFile is not null;
    internal bool CanMapWorkingRows => CanEditWorkingFile && !_draftRowsPending;
    internal int? EditableWorkingLine(DiffRow? row, bool split, int column) =>
        !CanMapWorkingRows ? null : split
            ? column == 1 ? row?.Right?.Number : null
            : row?.Line?.NewNumber;
    public string WorkingNewLine { get; private set; } = "\n";

    [ObservableProperty]
    private bool isSaving;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEdits))]
    private string workingText = "";

    partial void OnWorkingTextChanged(string value)
    {
        if (!_replacingWorkingText && _workingFile is not null) _ = RefreshDraftDiffAsync();
    }

    private async Task PrepareWorkingEditAsync(DiffDocument document, CancellationToken token)
    {
        if (!AllowWorkingFileEdit || !(Request.WorkingTree || Request.Untracked) || Preloaded is not null
            || Request.File.Kind == ChangeKind.Deleted || document.IsBinary || document.IsTooLarge)
            return;
        _workingFile = null;
        try
        {
            var request = Request;
            var snapshotTask = WorkingFileEdit.OpenAsync(_repositoryPath, request.File.Path, token);
            var before = request.Untracked || request.File.Kind == ChangeKind.Added || request.CommitHash == DiffRequest.EmptyTree
                ? Task.FromResult(new FileContent(false, false, []))
                : _git.GetFileContentAsync(_repositoryPath, request.CommitHash, request.File.OldPath ?? request.File.Path, cancellationToken: token);
            await Task.WhenAll(snapshotTask, before);
            var snapshot = await snapshotTask;
            var source = await before;
            token.ThrowIfCancellationRequested();
            if (source.IsBinary || source.IsTooLarge) return;
            _baseLines = source.Lines;
            var lastBaseLine = document.Hunks.SelectMany(hunk => hunk.Lines).LastOrDefault(line => line.OldNumber == source.Lines.Count);
            // Without an EOF hunk Git has not reported a change to the final separator.
            _baseEndsWithNewline = lastBaseLine is not null ? !lastBaseLine.NoNewlineAtEnd
                : snapshot.Text.EndsWith('\n') || snapshot.Text.EndsWith('\r');
            _workingFile = snapshot;
            WorkingNewLine = WorkingTextLines.PreferredSeparator(snapshot.Text);
            _replacingWorkingText = true;
            try { WorkingText = snapshot.Text; }
            finally { _replacingWorkingText = false; }
            OnPropertyChanged(nameof(CanEditWorkingFile));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or GitOperationException or ArgumentException)
        {
            if (!token.IsCancellationRequested)
                ActionError = ex is GitOperationException git ? GitErrorFormatter.Describe(git).Title : ex.Message;
        }
    }

    private (int BeforeHunk, DiffHunk Context)? RetainWorkingContext(DiffDocument document, int? activeLine)
    {
        if (FullFile || activeLine is not { } caret || document.Hunks.Count == 0) return null;

        // A reverted hunk drops out of Git's grouped patch. Put its edited line and its
        // neighbors back in the view without adding a hunk to the actual patch.
        var beforeHunk = 0;
        var previousOld = 0;
        var previousNew = 0;
        var nextNew = int.MaxValue;
        for (; beforeHunk < document.Hunks.Count; beforeHunk++)
        {
            var hunk = document.Hunks[beforeHunk];
            nextNew = hunk.Lines.FirstOrDefault(line => line.NewNumber.HasValue)?.NewNumber ?? hunk.NewStart + 1;
            if (caret < nextNew) break;

            previousNew = hunk.Lines.LastOrDefault(line => line.NewNumber.HasValue)?.NewNumber ?? hunk.NewStart;
            if (caret <= previousNew) return null;
            previousOld = hunk.Lines.LastOrDefault(line => line.OldNumber.HasValue)?.OldNumber ?? hunk.OldStart;
        }
        if (beforeHunk == document.Hunks.Count) nextNew = int.MaxValue;

        const int contextSize = 3;
        var first = Math.Max(caret - contextSize, previousNew + 1);
        var last = Math.Min(caret + contextSize, nextNew - 1);
        var text = WorkingText.AsSpan();
        var lines = new List<DiffLine>();
        for (var number = 1; number <= last; number++)
        {
            var end = text.IndexOfAny('\r', '\n');
            if (number >= first)
            {
                var current = (end < 0 ? text : text[..end]).ToString();
                var old = previousOld + number - previousNew;
                var hasBaseLine = old <= _baseLines.Count;
                var oldText = hasBaseLine ? _baseLines[old - 1] : "";
                lines.Add(new DiffLine(DiffLineKind.Context, hasBaseLine ? old : null, number, current, end < 0 && text.Length > 0)
                {
                    OldContextText = oldText == current ? null : oldText,
                    OldContextNoNewlineAtEnd = hasBaseLine && old == _baseLines.Count && !_baseEndsWithNewline
                });
            }
            if (end < 0) break;
            text = text[(end + WorkingTextLines.SeparatorLength(text[end..]))..];
        }

        return lines.Count > 0 ? (beforeHunk, new DiffHunk("", previousOld + first - previousNew, first, lines)) : null;
    }

    private async Task RefreshDraftDiffAsync()
    {
        using var load = _draftDiffs.Begin();
        _draftRowsPending = true;
        var before = _baseLines;
        var baseEndsWithNewline = _baseEndsWithNewline;
        var text = WorkingText;
        var request = Request;
        var options = RenderOptions();
        var previous = _rowProjection;
        try
        {
            var (draft, rendered) = await Task.Run(() =>
            {
                var document = LiveWorkingDiff.Build(before, baseEndsWithNewline, text, request, load.Token);
                return (document, DiffRowBuilder.Project(document, options, previous, load.Token));
            }, load.Token);
            if (_draftDiffs.IsCurrent(load) && !_closed)
            {
                _draftRowsPending = false;
                PresentDocument(draft, showingDraft: true, preservePosition: true, rendered: rendered);
            }
        }
        catch (OperationCanceledException) when (load.Token.IsCancellationRequested) { }
        finally
        {
            if (_draftDiffs.Complete(load)) _draftRowsPending = false;
        }
    }

    internal async Task<bool> SaveWorkingEditAsync()
    {
        while (_saveTask is { IsCompleted: false } pending)
            if (!await pending) return false;
        if (_workingFile is not { } snapshot || !HasUnsavedEdits) return true;
        return await (_saveTask = SaveWorkingEditAsync(snapshot, WorkingText));
    }

    internal Task DiscardWorkingEditAsync()
    {
        _draftDiffs.Cancel();
        _rowProjection = null;
        _workingFile = null;
        WorkingText = "";
        ActionError = null;
        return LoadAsync();
    }

    private async Task<bool> SaveWorkingEditAsync(WorkingFileEdit snapshot, string text)
    {
        IsSaving = true;
        ActionError = null;
        try
        {
            _workingFile = await snapshot.SaveAsync(text);
            OnPropertyChanged(nameof(HasUnsavedEdits));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ActionError = ex.Message;
            return false;
        }
        finally { IsSaving = false; }

        // The full disk diff remains the authority for partial-commit checkboxes. Keep later keystrokes on the draft.
        var request = Request;
        try
        {
            if (HasUnsavedEdits || _closed) return true;
            var canonical = await _git.GetDiffAsync(_repositoryPath, request);
            if (!HasUnsavedEdits && !_closed && Request == request)
            {
                if (canonical.IsTooLarge) await RefreshDraftDiffAsync();
                else await PresentDiskDiffAsync(canonical, CancellationToken.None, preservePosition: true);
                if (!request.FullFile && !request.IgnoreWhitespace)
                    Selection?.Reset(canonical.Hunks.Count, canonical.PatchFingerprint);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or GitOperationException or ArgumentException)
        {
            if (!_closed) ActionError = ex is GitOperationException git ? GitErrorFormatter.Describe(git).Title : ex.Message;
        }
        finally
        {
            if (WorkingFileSaved is { } refresh) _ = refresh();
        }
        return true;
    }

    private async Task PresentDiskDiffAsync(DiffDocument document, CancellationToken token, bool preservePosition = false)
    {
        _draftDiffs.Cancel();
        _draftRowsPending = false;
        if (_workingFile is not null)
        {
            // Git displays a UTF BOM as a patch character. The editable source starts after the BOM.
            document = document with
            {
                Hunks = document.Hunks.Select(hunk => hunk with
                {
                    Lines = hunk.Lines.Select(line => line.OldNumber == 1 || line.NewNumber == 1
                        ? line with
                        {
                            Text = line.Text.StartsWith('\uFEFF') ? line.Text[1..] : line.Text,
                            OldContextText = line.OldNumber == 1 && line.OldContextText is { } old && old.StartsWith('\uFEFF')
                                ? old[1..] : line.OldContextText
                        }
                        : line).ToArray()
                }).ToArray()
            };

            // The editable snapshot can differ from the patch after a disk change or a Git conversion.
            var workingLines = WorkingTextLines.NormalizeSeparators(WorkingText).Split('\n');
            if (document.IsEmpty || document.Hunks.SelectMany(hunk => hunk.Lines).Any(line => line.NewNumber is { } number
                && (number < 1 || number > workingLines.Length || !string.Equals(workingLines[number - 1], line.Text, StringComparison.Ordinal))))
            {
                token.ThrowIfCancellationRequested();
                // Partial commits need the original Git hunks even when their rows cannot locate edits in the working file.
                if (document.Hunks.Count > 0 && Selection is not null && !FullFile && !IgnoreWhitespace)
                {
                    PresentDocument(document, showingDraft: false, preservePosition, canMapDisplayedRows: false);
                    return;
                }
                await RefreshDraftDiffAsync();
                return;
            }

            // Preserve a place for the caret after the final separator while still using Git's real patch fingerprint.
            if (workingLines[^1].Length == 0 && document.Hunks.Count > 0)
            {
                var lastHunk = document.Hunks[^1];
                if (WorkingText.Length == 0 || lastHunk.Lines.Any(line => line.NewNumber == workingLines.Length - 1))
                {
                    var hunks = document.Hunks.ToArray();
                    hunks[^1] = lastHunk with { Lines = [.. lastHunk.Lines, new(DiffLineKind.Context, null, workingLines.Length, "")] };
                    document = document with { Hunks = hunks };
                }
            }
        }
        PresentDocument(document, showingDraft: false, preservePosition);
    }

    private void PresentDocument(DiffDocument document, bool showingDraft, bool preservePosition, bool canMapDisplayedRows = true,
        DiffRowBuilder.Projection? rendered = null)
    {
        var line = preservePosition ? CurrentRow?.Right?.Number ?? CurrentRow?.Line?.NewNumber : null;
        _showingDraftDiff = showingDraft;
        _canMapDisplayedRows = canMapDisplayedRows;
        Document = document;
        RebuildRows(line, rendered, preservePosition);
    }
}
