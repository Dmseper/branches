using System.Globalization;
using Branches.App.Highlight;
using Branches.App.Models;
using Branches.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Branches.App.Localization;

namespace Branches.App.ViewModels;

public sealed partial class CodeLineRow(int number, IReadOnlyList<TextRun> runs) : ObservableObject
{
    public int Number { get; } = number;
    public IReadOnlyList<TextRun> Runs { get; } = runs;
    public string NumberText => Number.ToString();
    internal FileLineChange? Change { get; init; }
    public DiffHunk? TextChange => Change?.Text;
    public DiffHunk? DeletionBefore => Change?.Before;
    public DiffHunk? DeletionAfter => Change?.After;
    public bool IsAdded => TextChange is not null && !IsModified;
    public bool IsModified => Change?.IsModified == true;
    public bool HasChangedText => TextChange is not null;
    public bool HasDeletionBefore => DeletionBefore is not null;
    public bool HasDeletionAfter => DeletionAfter is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BlameLabel), nameof(HasBlameCommit))]
    private FileBlameLine? blame;

    public bool HasBlameCommit => Blame?.Hash is not null;
    public string BlameLabel => Blame is { Hash: not null } line
        ? $"{line.Date.ToLocalTime().ToString("d", CultureInfo.CurrentUICulture)}  {line.Author}" : L.T("fileView.blameUncommitted");
}

/// <summary>Read-only file at the selected revision: Open repository version in a commit file's context menu.</summary>
public sealed partial class FileViewViewModel : ObservableObject
{
    private readonly IGitFilePreviewReader? _git;
    private readonly IProjectFilesService? _workingFiles;
    private readonly Func<CancellationToken, Task<DiffDocument>>? _readWorkingDiff;
    private readonly string _repositoryPath;
    private readonly string _hash;
    private readonly ChangedFile _file;
    private readonly bool _fromParent;
    private readonly int _parentIndex;
    private IReadOnlyList<string> _lines = [];
    private Dictionary<int, FileLineChange> _lineChanges = [];
    private readonly PreviewLoadRequest _loading = new();

    private readonly Action<ChangedFile, int>? _openInIde;

    public bool CanOpenInIde => _openInIde is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActionError))]
    private string? actionError;

    public bool HasActionError => ActionError is not null;

    /// <summary>Selected line: where the file opens in the IDE.</summary>
    [ObservableProperty]
    private CodeLineRow? selectedRow;

    /// <summary>Opens the working copy in the IDE at the selected line: the current file on disk, rather than the revision's version.</summary>
    public void OpenInIde()
    {
        if (_openInIde is null) return;
        ActionError = null;
        try { _openInIde(_file, SelectedRow?.Number ?? 1); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException) { ActionError = ex.Message; }
    }

    public FileViewViewModel(IGitFilePreviewReader git, string repositoryPath, string hash, ChangedFile file, bool fromParent, int parentIndex, string commitTitle,
        Action<ChangedFile, int>? openInIde = null)
    {
        _openInIde = openInIde;
        _git = git;
        _repositoryPath = repositoryPath;
        _hash = hash;
        _file = file;
        _fromParent = fromParent;
        _parentIndex = parentIndex;
        Title = file.Path;
        Subtitle = (fromParent ? L.T("fileView.versionBeforeDeletion") : L.T("fileView.versionInCommit")) + commitTitle;
    }

    /// <summary>Read-only preview of the current file on disk, including untracked files.</summary>
    public FileViewViewModel(IProjectFilesService files, string root, string relativePath,
        Action<ChangedFile, int>? openInIde = null, Func<CancellationToken, Task<DiffDocument>>? readWorkingDiff = null)
    {
        _workingFiles = files;
        _readWorkingDiff = readWorkingDiff;
        _repositoryPath = root;
        _hash = "";
        _file = new ChangedFile(ChangeKind.Modified, relativePath);
        _openInIde = openInIde;
        Title = relativePath;
        Subtitle = L.T("image.workingCopy");
    }

    public string Title { get; }
    public string Subtitle { get; }
    public BulkObservableCollection<CodeLineRow> Rows { get; } = new();

    [ObservableProperty]
    private bool showWhitespace;

    [ObservableProperty]
    private bool syntaxHighlighting = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Message))]
    private bool isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(Message))]
    private string? error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowContent))]
    [NotifyPropertyChangedFor(nameof(Message))]
    [NotifyPropertyChangedFor(nameof(LineCountText))]
    [NotifyPropertyChangedFor(nameof(HasDeletionInEmptyFile), nameof(EmptyFileDeletion), nameof(CanAnnotate))]
    private FileContent? content;

    public bool IsImage => ImagePreviewService.IsImagePath(_file.Path);
    public ImagePreviewViewModel Images { get; } = new(false);
    public bool HasError => Error is not null;
    public bool ShowContent => !IsImage && Content is { IsBinary: false, IsTooLarge: false } && Error is null;
    public DiffHunk? EmptyFileDeletion => Content is { Lines.Count: 0 } ? _lineChanges.GetValueOrDefault(0)?.After : null;
    public bool HasDeletionInEmptyFile => EmptyFileDeletion is not null;
    public string LineCountText => Content is { IsBinary: false, IsTooLarge: false } c ? $"{c.Lines.Count} {L.Plural("plural.line", c.Lines.Count)}" : "";

    public string? Message => IsImage ? null : Error is not null ? null
        : IsLoading && Content is null ? L.T("common.loading")
        : Content is null ? null
        : Content.IsBinary ? L.T("fileView.binaryFileContentsCannot")
        : Content.IsTooLarge ? L.T("fileView.fileTooLargeView")
        : Content.Lines.Count == 0 ? L.T("fileView.fileEmpty")
        : null;

    partial void OnShowWhitespaceChanged(bool value) => RebuildRows();

    partial void OnSyntaxHighlightingChanged(bool value) => RebuildRows();

    internal void CopyDisplayOptionsFrom(FileViewViewModel previous)
    {
        Images.ShareDecodeGate(previous.Images);
        ShowWhitespace = previous.ShowWhitespace;
        SyntaxHighlighting = previous.SyntaxHighlighting;
    }

    public async Task LoadAsync()
    {
        using var request = _loading.Begin();
        CancelBlame();
        _blameLines = null;
        ShowBlame = false;
        BlameError = null;
        IsLoading = true;
        Error = null;

        try
        {
            if (IsImage)
            {
                Content = null; _lines = []; Rows.ReplaceAll([]);
                var image = _workingFiles is not null
                    ? await _workingFiles.ReadImageAsync(_repositoryPath, _file.Path, request.Token)
                    : await _git!.GetImageFileContentAsync(_repositoryPath, _hash, _file.Path, _fromParent, _parentIndex, request.Token);
                if (!_loading.IsCurrent(request)) return;
                await Images.LoadFileAsync(image, request.Token);
                return;
            }
            var result = _workingFiles is not null
                ? await _workingFiles.ReadTextAsync(_repositoryPath, _file.Path, request.Token)
                : await _git!.GetFileContentAsync(_repositoryPath, _hash, _file.Path, _fromParent, _parentIndex, request.Token);
            if (!_loading.IsCurrent(request)) return;
            var lineChanges = await ReadLineChangesAsync(result, request.Token);
            if (!_loading.IsCurrent(request)) return;
            _lineChanges = lineChanges;
            _lines = result.Lines;
            Content = result;
            RebuildRows();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!_loading.IsCurrent(request)) return;
            Error = ex is GitOperationException git ? GitErrorFormatter.Describe(git).Title : ex.Message;
            Content = null;
            Rows.ReplaceAll([]);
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
        CancelBlame();
        IsLoading = false;
        Images.Clear();
    }

    private async Task<Dictionary<int, FileLineChange>> ReadLineChangesAsync(FileContent file, CancellationToken token)
    {
        if (_readWorkingDiff is null || file.IsBinary || file.IsTooLarge) return [];
        try
        {
            return FileLineChanges.FromDiff(await _readWorkingDiff(token), file.Lines);
        }
        catch (Exception ex) when (ex is GitOperationException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            AppLog.Write(ex);
            return [];
        }
    }

    private void RebuildRows()
    {
        if (Content is not { IsBinary: false, IsTooLarge: false }) return;
        var language = SyntaxHighlighting ? Languages.ForPath(_file.Path) : null;
        var tokens = SyntaxHighlighter.HighlightLines(_lines, language);
        var rows = new List<CodeLineRow>(_lines.Count);
        for (var i = 0; i < _lines.Count; i++)
            rows.Add(new CodeLineRow(i + 1, RunBuilder.Build(_lines[i], tokens[i], null, null, ShowWhitespace))
            {
                Change = _lineChanges.GetValueOrDefault(i + 1),
                Blame = _blameLines is { Count: > 0 } ? _blameLines[i] : null
            });
        Rows.ReplaceAll(rows);
    }
}
