using System.Collections.ObjectModel;
using Branches.App.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using Branches.App.Localization;

using Branches.App.Services;

namespace Branches.App.ViewModels;

/// <summary>A changed-file tree node: root, directory (possibly a collapsed directory chain), or file.</summary>
public sealed partial class FileNodeViewModel : ObservableObject, ITreeRow
{
    public FileNodeViewModel(string title, ChangedFile? file = null, string? secondary = null, int fileCount = 0)
    {
        Title = title;
        File = file;
        SecondaryText = secondary;
        FileCount = fileCount;
    }

    public string Title { get; }
    public ChangedFile? File { get; }
    public string? SecondaryText { get; }
    public int FileCount { get; }
    IReadOnlyList<ITreeRow> ITreeRow.Children => Children;
    public ITreeRow? Parent { get; set; }
    public int Depth => Parent is null ? 0 : Parent.Depth + 1;
    public bool CanExpand => Children.Count > 0;

    public ObservableCollection<FileNodeViewModel> Children { get; } = [];

    public bool IsFile => File is not null;
    public bool IsDirectory => File is null;
    public string CountText => IsDirectory ? L.Files(FileCount) : "";
    public bool HasSecondaryText => !string.IsNullOrEmpty(SecondaryText);
    public bool IsAdded => File?.Kind == ChangeKind.Added;
    public bool IsDeleted => File?.Kind == ChangeKind.Deleted;
    public bool IsRenamed => File?.Kind is ChangeKind.Renamed or ChangeKind.Copied;
    public bool IsModified => File is { Kind: not (ChangeKind.Added or ChangeKind.Deleted or ChangeKind.Renamed or ChangeKind.Copied) };

    public string? ToolTipText => File is null ? null
        : File.OldPath is { } old && old != File.Path ? $"{old} → {File.Path}"
        : File.Path;

    [ObservableProperty]
    private bool isExpanded = true;
}

public static class ChangedFilesTree
{
    /// <summary>Above this file count, subdirectories are collapsed by default to prevent an excessively long tree.</summary>
    public const int ExpandAllLimit = 300;

    public static IReadOnlyList<FileNodeViewModel> Build(IReadOnlyList<ChangedFile> files, string rootTitle, bool flat)
    {
        if (files.Count == 0) return [];
        return flat ? BuildFlat(files) : [BuildTree(files, rootTitle)];
    }

    private static IReadOnlyList<FileNodeViewModel> BuildFlat(IReadOnlyList<ChangedFile> files) =>
        files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .Select(f => new FileNodeViewModel(f.FileName, f, SecondaryOf(f)))
            .ToList();

    private static string? SecondaryOf(ChangedFile file)
    {
        if (file.OldPath is { } old && old != file.Path) return $"← {old}";
        // Display paths with "/", as git does, consistently across operating systems.
        return file.Directory.Length == 0 ? null : file.Directory;
    }

    private sealed class Folder(string name)
    {
        public string Name { get; } = name;
        public SortedDictionary<string, Folder> Folders { get; } = new(PathUtil.SortComparer);
        public List<ChangedFile> Files { get; } = [];
        public int Total => Files.Count + Folders.Values.Sum(f => f.Total);
    }

    private static FileNodeViewModel BuildTree(IReadOnlyList<ChangedFile> files, string rootTitle)
    {
        var root = new Folder(rootTitle);
        foreach (var file in files)
        {
            var folder = root;
            if (file.Directory.Length > 0)
            {
                foreach (var part in file.Directory.Split('/'))
                {
                    if (!folder.Folders.TryGetValue(part, out var child)) folder.Folders[part] = child = new Folder(part);
                    folder = child;
                }
            }
            folder.Files.Add(file);
        }

        var expandSubfolders = files.Count <= ExpandAllLimit;
        var node = new FileNodeViewModel(rootTitle, fileCount: root.Total);
        FillChildren(node, root, expandSubfolders);
        return node;
    }

    private static void FillChildren(FileNodeViewModel parent, Folder folder, bool expandSubfolders)
    {
        foreach (var sub in folder.Folders.Values)
        {
            // A directory chain containing no files and only one subdirectory is shown as a single row: "_assets/src/scss", like git paths.
            var current = sub;
            var title = sub.Name;
            while (current.Files.Count == 0 && current.Folders.Count == 1)
            {
                current = current.Folders.Values.Single();
                title += "/" + current.Name;
            }

            var node = new FileNodeViewModel(title, fileCount: current.Total) { IsExpanded = expandSubfolders };
            FillChildren(node, current, expandSubfolders);
            parent.Children.Add(node);
        }

        foreach (var file in folder.Files.OrderBy(f => f.FileName, StringComparer.OrdinalIgnoreCase))
            parent.Children.Add(new FileNodeViewModel(file.FileName, file, file.OldPath is { } old && old != file.Path ? $"← {old}" : null));
    }
}
