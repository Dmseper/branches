using System.Globalization;
using Branches.App.Highlight;
using Branches.App.Models;
using Branches.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Branches.App.Localization;

namespace Branches.App.ViewModels;

public sealed partial class CodeLineRow(int number, string content, IReadOnlyList<TextRun> highlighted) : ObservableObject
{
    public int Number { get; } = number;
    private string _text = content;
    private IReadOnlyList<TextRun> _runs = highlighted;
    private FileLineChange? _change;
    public string Text { get => _text; private set => SetProperty(ref _text, value); }
    public IReadOnlyList<TextRun> Runs { get => _runs; private set => SetProperty(ref _runs, value); }
    public string NumberText => Number.ToString();
    internal FileLineChange? Change
    {
        get => _change;
        set
        {
            if (!SetProperty(ref _change, value)) return;
            OnPropertyChanged(nameof(TextChange));
            OnPropertyChanged(nameof(DeletionBefore));
            OnPropertyChanged(nameof(DeletionAfter));
            OnPropertyChanged(nameof(IsAdded));
            OnPropertyChanged(nameof(IsModified));
            OnPropertyChanged(nameof(HasChangedText));
            OnPropertyChanged(nameof(HasDeletionBefore));
            OnPropertyChanged(nameof(HasDeletionAfter));
        }
    }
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

    [ObservableProperty]
    private bool showBlameEntry = true;

    public bool HasBlameCommit => Blame?.Hash is not null;
    public string BlameLabel => Blame is { Hash: not null } line
        ? $"{line.Date.ToLocalTime().ToString("d", CultureInfo.CurrentUICulture)}  {line.Author}" : L.T("fileView.blameUncommitted");

    internal void Update(string line, IReadOnlyList<TextRun> runs, FileLineChange? change, FileBlameLine? blame, bool showBlameEntry)
    {
        Text = line;
        if (!ReferenceEquals(Runs, runs) && !Runs.SequenceEqual(runs)) Runs = runs;
        Change = change;
        Blame = blame;
        ShowBlameEntry = showBlameEntry;
    }
}

/// <summary>File at the selected revision or in the working copy.</summary>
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
    private IReadOnlyList<string> _renderedLines = [];
    private RenderedLine[] _rendered = [];
    private Language? _renderedLanguage;
    private bool _renderedWhitespace;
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

    /// <summary>Preview of the current file on disk, including untracked files.</summary>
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
    internal string RepositoryPath => _repositoryPath;
    internal string? WorkingPath => _workingFiles is null ? null : _file.Path;
    internal string QuestionRevision => _workingFiles is not null ? L.T("image.workingCopy")
        : _fromParent ? $"{_hash}^{_parentIndex + 1}" : _hash;
    public BulkObservableCollection<CodeLineRow> Rows { get; } = new();

    [ObservableProperty]
    private bool showWhitespace;

    [ObservableProperty]
    private bool syntaxHighlighting = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Message), nameof(CanEditWorkingFile))]
    private bool isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(ShowContent), nameof(CanEditWorkingFile))]
    [NotifyPropertyChangedFor(nameof(Message))]
    private string? error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowContent), nameof(CanEditWorkingFile))]
    [NotifyPropertyChangedFor(nameof(Message))]
    [NotifyPropertyChangedFor(nameof(LineCountText))]
    [NotifyPropertyChangedFor(nameof(HasDeletionInEmptyFile), nameof(EmptyFileDeletion), nameof(CanAnnotate))]
    private FileContent? content;

    public bool IsImage => ImagePreviewService.IsImagePath(_file.Path);
    public ImagePreviewViewModel Images { get; } = new(false);
    public bool HasError => Error is not null;
    public bool ShowContent => !IsImage && Content is { IsBinary: false, IsTooLarge: false } && Error is null;
    public DiffHunk? EmptyFileDeletion => Content is { Lines.Count: 0 } ? _lineChanges.GetValueOrDefault(0)?.After : null;
    public bool HasDeletionInEmptyFile => (!IsEditing || WorkingText.Length == 0) && EmptyFileDeletion is not null;
    public string LineCountText
    {
        get
        {
            if (Content is not { IsBinary: false, IsTooLarge: false } file) return "";
            var count = IsEditing ? _draftLines.Count : file.Lines.Count;
            return $"{count} {L.Plural("plural.line", count)}";
        }
    }

    public string? Message => IsEditing || IsImage ? null : Error is not null ? null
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
        _savedMetadata.Cancel();
        CancelBlame();
        _blameLines = null;
        ShowBlame = false;
        BlameError = null;
        IsLoading = true;
        Error = null;
        ActionError = null;

        try
        {
            if (IsImage)
            {
                Content = null; _lines = []; ClearRows();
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
            var snapshot = await ReadEditableSnapshotAsync(result, request);
            if (!_loading.IsCurrent(request)) return;
            if (snapshot is not null)
                result = new FileContent(false, false, WorkingTextLines.Split(snapshot.Text, includeTrailingLine: false, _lines));
            var lineChanges = await ReadLineChangesAsync(result, request.Token);
            if (!_loading.IsCurrent(request)) return;
            _lineChanges = lineChanges;
            _lines = result.Lines;
            Content = result;
            SetWorkingSnapshot(snapshot);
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
            ClearRows();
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
        _savedMetadata.Cancel();
        CancelBlame();
        IsLoading = false;
        IsOpeningEditor = false;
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

    private void RebuildRows(bool updateInPlace = false)
    {
        if (Content is not { IsBinary: false, IsTooLarge: false })
        {
            ClearRows();
            return;
        }
        var lines = IsEditing ? _draftLines : _lines;
        var language = SyntaxHighlighting ? Languages.ForPath(_file.Path) : null;
        var whitespace = ShowWhitespace;
        // The draft includes an editable row after a final newline. Git annotates the file's actual lines.
        var fileLineCount = IsEditing && lines.Count > 0 && lines[^1].Length == 0 ? lines.Count - 1 : lines.Count;
        var (savedPrefix, savedSuffix) = MatchingEdges(lines, fileLineCount, _lines);
        var (renderedPrefix, renderedSuffix) = ReferenceEquals(language, _renderedLanguage) && whitespace == _renderedWhitespace
            ? MatchingEdges(lines, lines.Count, _renderedLines) : (0, 0);
        var rendered = _rendered.Length == lines.Count ? _rendered : new RenderedLine[lines.Count];
        var inBlockComment = false;

        var preserved = updateInPlace && Math.Abs(Rows.Count - lines.Count) < 50 ? Math.Min(Rows.Count, lines.Count) : 0;
        var newRows = new List<CodeLineRow>(lines.Count - preserved);
        for (var i = 0; i < lines.Count; i++)
        {
            var previousLine = MatchingIndex(i, lines.Count, _rendered.Length, renderedPrefix, renderedSuffix);
            if (previousLine >= 0 && _rendered[previousLine].StartsInComment == inBlockComment)
            {
                rendered[i] = _rendered[previousLine];
                inBlockComment = rendered[i].EndsInComment;
            }
            else
            {
                var startsInComment = inBlockComment;
                var tokens = SyntaxHighlighter.HighlightLine(lines[i], language, ref inBlockComment);
                var runs = RunBuilder.Build(lines[i], tokens, null, null, whitespace);
                rendered[i] = new(runs, startsInComment, inBlockComment);
            }

            // A rendered line can stay the same while its working-copy annotations change after an edit or save.
            var showBlameEntry = i < fileLineCount;
            var sourceLine = showBlameEntry ? MatchingIndex(i, fileLineCount, _lines.Count, savedPrefix, savedSuffix) : -1;
            var change = sourceLine >= 0 ? _lineChanges.GetValueOrDefault(sourceLine + 1) : null;
            var blame = _blameLines is { } blames && sourceLine >= 0 && sourceLine < blames.Count ? blames[sourceLine] : null;
            if (i < preserved)
            {
                var row = Rows[i];
                row.Update(lines[i], rendered[i].Runs, change, blame, showBlameEntry);
                rendered[i] = rendered[i] with { Runs = row.Runs };
            }
            else
                newRows.Add(new CodeLineRow(i + 1, lines[i], rendered[i].Runs) { Change = change, Blame = blame, ShowBlameEntry = showBlameEntry });
        }

        _renderedLines = lines;
        _rendered = rendered;
        _renderedLanguage = language;
        _renderedWhitespace = whitespace;
        if (preserved == 0) Rows.ReplaceAll(newRows);
        else
        {
            while (Rows.Count > lines.Count) Rows.RemoveAt(Rows.Count - 1);
            Rows.AddRange(newRows);
        }
    }

    private void ClearRows()
    {
        _renderedLines = [];
        _rendered = [];
        if (Rows.Count > 0) Rows.ReplaceAll([]);
    }

    private static (int Prefix, int Suffix) MatchingEdges(IReadOnlyList<string> lines, int lineCount, IReadOnlyList<string> other)
    {
        if (ReferenceEquals(lines, other)) return (lineCount, 0);
        var shared = Math.Min(lineCount, other.Count);
        var prefix = 0;
        while (prefix < shared && lines[prefix] == other[prefix]) prefix++;
        var suffix = 0;
        while (suffix < shared - prefix && lines[lineCount - suffix - 1] == other[^(suffix + 1)]) suffix++;
        return (prefix, suffix);
    }

    private static int MatchingIndex(int index, int count, int previousCount, int prefix, int suffix) =>
        index < prefix ? index : index >= count - suffix ? index + previousCount - count : -1;

    private readonly record struct RenderedLine(IReadOnlyList<TextRun> Runs, bool StartsInComment, bool EndsInComment);
}
