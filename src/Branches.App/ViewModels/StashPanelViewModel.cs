using System.Globalization;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Branches.App.ViewModels;

/// <summary>An entry in the Stash/Shelf window: a git stash or shelved changes in a project repository.</summary>
public sealed class StashItemViewModel
{
    public StashItemViewModel(ProjectMember member, StashEntry stash, bool showRepository)
    {
        Member = member;
        Stash = stash;
        Title = stash.Title;
        Subtitle = Join(showRepository ? member.Name : null, stash.Branch, Date(stash.Date));
    }

    public StashItemViewModel(ProjectMember member, ShelfEntry shelf, bool showRepository)
    {
        Member = member;
        Shelf = shelf;
        Title = shelf.Name;
        Subtitle = Join(showRepository ? member.Name : null, L.Files(shelf.Files.Count), Date(shelf.Date));
    }

    public ProjectMember Member { get; }
    public StashEntry? Stash { get; }
    public ShelfEntry? Shelf { get; }
    public bool IsStash => Stash is not null;
    public string Title { get; }
    public string Subtitle { get; }

    private static string Date(DateTimeOffset date) => CommitDateFormatter.Format(date, DateTime.Now);

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));
}

/// <summary>File in the selected entry: a stash commit change, or a ready-made diff from a shelf patch.</summary>
public sealed record StashFileViewModel(ChangedFile File, DiffDocument? Diff, string? Revision = null)
{
    public string FileName => File.FileName;
    public string Directory => File.Directory;
    public bool IsAdded => File.Kind == ChangeKind.Added;
    public bool IsDeleted => File.Kind == ChangeKind.Deleted;
    public bool IsModified => File.Kind is ChangeKind.Modified or ChangeKind.Renamed;
}

/// <summary>
/// Stash and Shelf window (like IDEA's Stash/Shelf tabs): stashes from all project repositories and the application's shelf;
/// the selected entry shows a file list with change previews.
/// </summary>
public sealed partial class StashPanelViewModel(IGitStashReader git, Func<IReadOnlyList<ProjectMember>> members) : ObservableObject
{
    private int _generation;
    private int _filesGeneration;

    public BulkObservableCollection<StashItemViewModel> Stashes { get; } = [];
    public BulkObservableCollection<StashItemViewModel> Shelves { get; } = [];
    public BulkObservableCollection<StashFileViewModel> Files { get; } = [];

    [ObservableProperty]
    private StashItemViewModel? selectedStash;

    [ObservableProperty]
    private StashItemViewModel? selectedShelf;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? error;

    public bool HasError => Error is not null;

    public string StashHeader => L.T("stash.stashHeader", Stashes.Count);
    public string ShelfHeader => L.T("stash.shelfHeader", Shelves.Count);
    public bool HasStashes => Stashes.Count > 0;
    public bool HasShelves => Shelves.Count > 0;

    /// <summary>Selected stash or shelf entry (selecting one list clears the selection in the other).</summary>
    public StashItemViewModel? Selected => SelectedStash ?? SelectedShelf;

    partial void OnSelectedStashChanged(StashItemViewModel? value)
    {
        if (value is not null) SelectedShelf = null;
        OnPropertyChanged(nameof(Selected));
        _ = LoadFilesAsync();
    }

    partial void OnSelectedShelfChanged(StashItemViewModel? value)
    {
        if (value is not null) SelectedStash = null;
        OnPropertyChanged(nameof(Selected));
        _ = LoadFilesAsync();
    }

    public async Task RefreshAsync()
    {
        var generation = ++_generation;
        var list = members().Where(m => m.State is not null).ToList();
        try
        {
            var results = await Task.WhenAll(list.Select(async m => (Member: m, Stashes: await git.GetStashesAsync(m.Path), Shelves: await git.GetShelvesAsync(m.Path))));
            if (generation != _generation) return;
            var retry = HasError;
            Error = null;
            var previous = Selected;
            var project = list.Count > 1;
            var stashKey = SelectedStash is { } s ? (s.Member.Path, s.Stash!.Hash) : default;
            var shelfKey = SelectedShelf is { } h ? (h.Member.Path, h.Shelf!.Id) : default;

            var nextStashes = results.SelectMany(r => r.Stashes.Select(entry => new StashItemViewModel(r.Member, entry, project))).ToList();
            var nextShelves = results.SelectMany(r => r.Shelves.Select(entry => new StashItemViewModel(r.Member, entry, project))).ToList();
            // The timer polls every three seconds. Keep selection and file previews for unchanged entries.
            if (!SameEntries(Stashes, nextStashes)) Stashes.ReplaceAll(nextStashes);
            if (!SameEntries(Shelves, nextShelves)) Shelves.ReplaceAll(nextShelves);
            // Preserve selection by stash commit (stash@{n} indices shift) and shelf ID.
            SelectedStash = Stashes.FirstOrDefault(i => (i.Member.Path, i.Stash!.Hash) == stashKey);
            SelectedShelf = SelectedStash is null ? Shelves.FirstOrDefault(i => (i.Member.Path, i.Shelf!.Id) == shelfKey) : null;
            if (retry && previous is not null && ReferenceEquals(previous, Selected)) await LoadFilesAsync();
            foreach (var name in new[] { nameof(StashHeader), nameof(ShelfHeader), nameof(HasStashes), nameof(HasShelves) }) OnPropertyChanged(name);
        }
        catch (Exception ex) when (ex is GitOperationException or InvalidOperationException or IOException)
        {
            if (generation == _generation) Error = ex is GitOperationException g ? GitErrorFormatter.Describe(g).Title : ex.Message;
        }
    }

    private static bool SameEntries(IReadOnlyList<StashItemViewModel> current, IReadOnlyList<StashItemViewModel> next)
    {
        if (current.Count != next.Count) return false;
        for (var i = 0; i < next.Count; i++)
        {
            var a = current[i];
            var b = next[i];
            if (a.Member != b.Member || a.Stash != b.Stash || a.Subtitle != b.Subtitle) return false;
            if (a.Shelf is { } shelf && b.Shelf is { } incoming &&
                (shelf != (incoming with { Files = shelf.Files }) || !shelf.Files.SequenceEqual(incoming.Files))) return false;
        }
        return true;
    }

    private async Task LoadFilesAsync()
    {
        var generation = ++_filesGeneration;
        Files.Clear();
        if (Selected is not { } item) return;
        try
        {
            var files = new List<StashFileViewModel>();
            if (item.Stash is { } stash)
            {
                var details = await git.GetCommitDetailsAsync(item.Member.Path, stash.Hash);
                files.AddRange(details.Files.Select(file => new StashFileViewModel(file, null)));
                // Git stores untracked files in a separate root commit.
                if (details.Parents.Count == 3)
                {
                    var extra = await git.GetCommitDetailsAsync(item.Member.Path, details.Parents[2]);
                    files.AddRange(extra.Files.Select(file => new StashFileViewModel(file, null, extra.Hash)));
                }
            }
            else
            {
                var changes = await git.GetShelfChangesAsync(item.Member.Path, item.Shelf!.Id);
                files.AddRange(changes.Select(change => new StashFileViewModel(change.File, change.Diff)));
            }
            if (generation != _filesGeneration) return;
            Files.AddRange(files);
        }
        catch (Exception ex) when (ex is GitOperationException or InvalidOperationException or IOException)
        {
            if (generation == _filesGeneration) Error = ex.Message;
        }
    }

    /// <summary>File view for the selected entry.</summary>
    public DiffViewModel? CreateDiff(StashFileViewModel file)
    {
        if (Selected is not { } item) return null;
        var title = item.Stash is { } stash ? $"{stash.Ref} · {stash.Title}" : L.T("stash.shelfTitle", item.Shelf!.Name);
        if (item.Stash is { } entry) return new DiffViewModel(git, item.Member.Path, new DiffRequest(file.Revision ?? entry.Hash, file.File), title);
        return new DiffViewModel(git, item.Member.Path, new DiffRequest(DiffRequest.EmptyTree, file.File), title) { Preloaded = file.Diff };
    }
}
