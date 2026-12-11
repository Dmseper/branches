using Branches.App.Models;
using Branches.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Branches.App.ViewModels;

public sealed partial class FileViewViewModel
{
    private readonly PreviewLoadRequest _savedMetadata = new();
    private WorkingFileEdit? _workingEdit;
    private Task<bool>? _workingSave;
    private IReadOnlyList<string> _draftLines = [];

    internal bool AllowWorkingFileEdit { get; init; }
    internal Func<Task>? WorkingFileSaved { get; init; }
    public bool CanEditWorkingFile => IsEditing && ShowContent && !IsLoading;
    public bool HasUnsavedEdits => _workingEdit is { } file && WorkingText != file.Text;
    public bool CanSaveWorkingFile => HasUnsavedEdits && !IsSaving;

    [ObservableProperty]
    private bool isOpeningEditor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditWorkingFile), nameof(Message), nameof(LineCountText), nameof(HasDeletionInEmptyFile))]
    private bool isEditing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveWorkingFile))]
    private bool isSaving;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedEdits), nameof(CanSaveWorkingFile), nameof(LineCountText), nameof(HasDeletionInEmptyFile))]
    private string workingText = "";

    public string WorkingNewLine { get; private set; } = "\n";

    private async Task<WorkingFileEdit?> ReadEditableSnapshotAsync(FileContent preview, CancellationTokenSource request)
    {
        if (!AllowWorkingFileEdit || _workingFiles is null || preview.IsBinary || preview.IsTooLarge) return null;
        IsOpeningEditor = true;
        try { return await WorkingFileEdit.OpenAsync(_repositoryPath, _file.Path, request.Token); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (_loading.IsCurrent(request)) ActionError = ex.Message;
            return null;
        }
        finally
        {
            if (_loading.IsCurrent(request)) IsOpeningEditor = false;
        }
    }

    private void SetWorkingSnapshot(WorkingFileEdit? snapshot)
    {
        _workingEdit = snapshot;
        WorkingNewLine = WorkingTextLines.PreferredSeparator(snapshot?.Text ?? "");
        var text = snapshot?.Text ?? "";
        if (text != WorkingText) WorkingText = text;
        else if (_draftLines.Count == 0) _draftLines = WorkingTextLines.Split(text, includeTrailingLine: true, _draftLines);
        IsEditing = snapshot is not null;
        NotifyWorkingSaveState();
    }

    partial void OnWorkingTextChanged(string value)
    {
        _draftLines = WorkingTextLines.Split(value, includeTrailingLine: true, _draftLines);
        if (!IsLoading && IsEditing) RebuildRows(updateInPlace: true);
    }

    internal Task WaitForWorkingSaveAsync() => _workingSave ?? Task.CompletedTask;

    internal Task<bool> SaveWorkingEditAsync()
    {
        if (_workingSave is { IsCompleted: false }) return _workingSave;
        if (!CanSaveWorkingFile || _workingEdit is not { } file) return Task.FromResult(false);
        return _workingSave = SaveWorkingEditAsync(file, WorkingText);
    }

    private async Task<bool> SaveWorkingEditAsync(WorkingFileEdit file, string draft)
    {
        IsSaving = true;
        ActionError = null;
        try
        {
            var saved = await file.SaveAsync(draft);
            _workingEdit = saved;
            var content = new FileContent(false, false, WorkingTextLines.Split(saved.Text, includeTrailingLine: false, _lines));
            Content = content;
            NotifyWorkingSaveState();
            _ = RefreshSavedMetadataAsync(content);
            if (WorkingFileSaved is { } refresh) _ = refresh();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ActionError = ex.Message;
            return false;
        }
        finally { IsSaving = false; }
    }

    private async Task RefreshSavedMetadataAsync(FileContent content)
    {
        using var request = _savedMetadata.Begin();
        try
        {
            var changes = await ReadLineChangesAsync(content, request.Token);
            if (!_savedMetadata.IsCurrent(request)) return;
            var blame = ShowBlame && BlameSource is { } source
                ? await source.Git.GetWorkingFileBlameAsync(source.RepositoryPath, source.Path, request.Token) : null;
            if (!_savedMetadata.IsCurrent(request)) return;
            _lineChanges = changes;
            _lines = content.Lines;
            _blameLines = blame is not null && BlameMatches(blame, _lines) ? blame : null;
            RebuildRows(updateInPlace: true);
            OnPropertyChanged(nameof(EmptyFileDeletion));
            OnPropertyChanged(nameof(HasDeletionInEmptyFile));
        }
        catch (OperationCanceledException) when (request.Token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or GitOperationException)
        {
            AppLog.Write(ex);
        }
        finally { _savedMetadata.Complete(request); }
    }

    internal void EndWorkingEdit()
    {
        WorkingText = _workingEdit?.Text ?? "";
        ActionError = null;
    }

    private void NotifyWorkingSaveState()
    {
        OnPropertyChanged(nameof(HasUnsavedEdits));
        OnPropertyChanged(nameof(CanSaveWorkingFile));
    }
}
