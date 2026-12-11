using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Branches.App.ViewModels;

internal sealed record FileBlameSource(IGitService Git, string RepositoryPath, string Path);

public sealed partial class FileViewViewModel
{
    internal FileBlameSource? BlameSource { get; init; }
    private readonly PreviewLoadRequest _blameLoading = new();
    private IReadOnlyList<FileBlameLine>? _blameLines;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BlameCommandText))]
    private bool showBlame;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BlameCommandText))]
    private bool isBlameLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBlameError))]
    private string? blameError;

    public bool HasBlameError => BlameError is not null;
    public bool CanAnnotate => BlameSource is not null && ShowContent && Content is { Lines.Count: > 0 };
    public string BlameCommandText => ShowBlame || IsBlameLoading ? L.T("fileView.blameHide") : L.T("fileView.blameShow");

    internal async Task ToggleBlameAsync()
    {
        BlameError = null;
        if (ShowBlame || IsBlameLoading)
        {
            CancelBlame();
            ShowBlame = false;
            return;
        }
        if (!CanAnnotate || BlameSource is not { } source) return;
        if (_blameLines is not null)
        {
            ShowBlame = true;
            return;
        }

        using var request = _blameLoading.Begin();
        IsBlameLoading = true;
        try
        {
            var annotations = await source.Git.GetWorkingFileBlameAsync(source.RepositoryPath, source.Path, request.Token);
            if (!_blameLoading.IsCurrent(request)) return;
            if (annotations is not null && !BlameMatches(annotations, _lines))
            {
                BlameError = L.T("fileView.blameFileChanged");
                return;
            }
            _blameLines = annotations ?? [];
            if (annotations is not null) RebuildRows(updateInPlace: true);
            ShowBlame = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is GitOperationException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (_blameLoading.IsCurrent(request)) BlameError = ex is GitOperationException git ? GitErrorFormatter.Describe(git).Title : ex.Message;
        }
        finally
        {
            if (_blameLoading.Complete(request)) IsBlameLoading = false;
        }
    }

    private static bool BlameMatches(IReadOnlyList<FileBlameLine> annotations, IReadOnlyList<string> lines) =>
        annotations.Count == lines.Count && !annotations.Where((line, i) =>
            lines[i] != (i == 0 && line.Text.StartsWith('\uFEFF') ? line.Text[1..] : line.Text)).Any();

    private void CancelBlame()
    {
        _blameLoading.Cancel();
        IsBlameLoading = false;
    }

    internal async Task<(CommitDetails Details, DiffViewModel? Diff)> ReadBlameCommitAsync(FileBlameLine line, CancellationToken token)
    {
        if (BlameSource is not { } source || line.Hash is not { } hash) throw new InvalidOperationException();
        var details = await source.Git.GetCommitDetailsAsync(source.RepositoryPath, hash, cancellationToken: token);
        var file = details.Files.FirstOrDefault(file => file.Path == line.Path);
        for (var parent = 1; file is null && parent < details.Parents.Count; parent++)
        {
            details = await source.Git.GetCommitDetailsAsync(source.RepositoryPath, hash, parent, token);
            file = details.Files.FirstOrDefault(file => file.Path == line.Path);
        }
        var diff = file is null ? null : new DiffViewModel(source.Git, source.RepositoryPath,
            new DiffRequest(hash, file, details.ParentIndex), details.Subject, _openInIde)
        {
            InitialLine = line.OriginalNumber
        };
        return (details, diff);
    }
}
