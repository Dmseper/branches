using System.Collections.ObjectModel;
using Branches.App.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using Branches.App.Localization;

namespace Branches.App.ViewModels;

/// <summary>Comparison window: commit lists for each side (when needed) and a changed-file tree that opens diffs.</summary>
public sealed partial class CompareViewModel : ObservableObject
{
    private readonly IReadOnlyList<ChangedFile> _files;
    private readonly Func<ChangedFile, DiffViewModel?> _createDiff;

    public CompareViewModel(string title, string subtitle,
        IReadOnlyList<CommitSummary> left, string leftTitle, IReadOnlyList<CommitSummary> right, string rightTitle,
        IReadOnlyList<ChangedFile> files, string filesTitle, bool isTruncated,
        Func<ChangedFile, DiffViewModel?> createDiff, bool showCommits = true)
    {
        Title = title;
        Subtitle = subtitle;
        Left = left;
        LeftTitle = $"{leftTitle} ({left.Count}{(isTruncated ? "+" : "")})";
        Right = right;
        RightTitle = $"{rightTitle} ({right.Count}{(isTruncated ? "+" : "")})";
        FilesTitle = $"{filesTitle} ({files.Count})";
        ShowCommits = showCommits;
        IsTruncated = isTruncated;
        _files = files;
        _createDiff = createDiff;
        Rebuild();
    }

    public string Title { get; }
    public string Subtitle { get; }
    public IReadOnlyList<CommitSummary> Left { get; }
    public string LeftTitle { get; }
    public IReadOnlyList<CommitSummary> Right { get; }
    public string RightTitle { get; }
    public string FilesTitle { get; }
    public bool ShowCommits { get; }
    public bool IsTruncated { get; }
    public bool HasFiles => _files.Count > 0;
    public bool IsEmpty => _files.Count == 0 && Left.Count == 0 && Right.Count == 0;
    public string EmptyText => ShowCommits ? L.T("compare.branchesIdentical") : L.T("compare.workingTreeMatchesSelected");

    public BulkObservableCollection<FileNodeViewModel> Files { get; } = [];

    [ObservableProperty]
    private FileNodeViewModel? selectedFile;

    partial void OnSelectedFileChanging(FileNodeViewModel? value) => ITreeRow.Reveal(value);

    [ObservableProperty]
    private bool flatFiles;

    partial void OnFlatFilesChanged(bool value) => Rebuild();

    private void Rebuild()
    {
        Files.Clear();
        Files.ReplaceAll(ChangedFilesTree.Build(_files, L.T("compare.filesTab"), FlatFiles));
    }

    public DiffViewModel? CreateDiff(FileNodeViewModel? node) =>
        node?.File is { } file ? _createDiff(file) : null;
}
