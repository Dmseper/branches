using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia.Threading;
using Branches.App.Localization;
using Branches.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Branches.App.ViewModels;

public sealed record QuestionLocation(string Path, string Revision, string Lines)
{
    public string Reference => $"{Path}:{Lines}";

    internal static QuestionLocation? FromLines(string path, string revision, IEnumerable<int> lines)
    {
        using var numbers = lines.GetEnumerator();
        if (!numbers.MoveNext()) return null;
        var start = numbers.Current;
        var end = start;
        var ranges = new List<string>();
        while (numbers.MoveNext())
        {
            var next = numbers.Current;
            if (next == end + 1) end = next;
            else
            {
                ranges.Add(Range(start, end));
                start = end = next;
            }
        }
        ranges.Add(Range(start, end));
        return new(path, revision, string.Join(", ", ranges));

        static string Range(int first, int last) => first == last ? $"{first}" : $"{first}-{last}";
    }
}

public sealed partial class QuestionItem(string repository, IReadOnlyList<QuestionLocation> locations, string excerpt) : ObservableObject
{
    public string Repository { get; } = repository;
    public IReadOnlyList<QuestionLocation> Locations { get; } = locations;
    public string Excerpt { get; } = excerpt;
    public bool HasCode => Locations.Count != 0 || Excerpt.Length > 0;
    internal bool IsBlank => !HasCode && string.IsNullOrWhiteSpace(Question);

    [ObservableProperty]
    private string question = "";
}

public sealed partial class QuestionListViewModel : ObservableObject
{
    private readonly ObservableCollection<QuestionItem> _items = [];
    private readonly QuestionHistoryStore? _store;
    private string? _revision;
    private bool _suggestName;
    private bool _applyingSuggestion;
    internal bool IsDraft => _revision is null && _suggestName && _items.All(item => item.IsBlank);
    public string? ProjectPath { get; private set; }
    public string ProjectName { get; private set; }
    public string PickerLabel => $"{ProjectName} · {Name}";
    private DispatcherTimer? _noteSave;
    private bool _dirty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PickerLabel))]
    private string name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdatedLabel))]
    private DateTimeOffset updatedAt;

    [ObservableProperty]
    private bool saveFailed;

    internal QuestionListViewModel(QuestionListRecord record, QuestionHistoryStore? store)
    {
        _store = store;
        Id = record.Id;
        _revision = record.Revision;
        ProjectPath = record.ProjectPath;
        ProjectName = record.ProjectName ?? QuestionHistoryViewModel.ProjectLabel(ProjectPath);
        name = record.Name;
        CreatedAt = record.CreatedAt;
        updatedAt = record.UpdatedAt;
        IsArchived = record.IsArchived;
        Items = new(_items);
        foreach (var item in record.Items)
            AddItem(new(item.Repository, item.Locations, item.Excerpt) { Question = item.Question });
    }

    internal Guid Id { get; }
    internal DateTimeOffset CreatedAt { get; }
    public bool IsArchived { get; private set; }
    public string CreatedLabel => L.T("questions.created", CreatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentUICulture));
    public string UpdatedLabel => L.T("questions.updated", UpdatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentUICulture));
    public ReadOnlyObservableCollection<QuestionItem> Items { get; }
    public bool HasItems => _items.Count != 0;

    internal void AssignProject(string path)
    {
        ProjectPath = path;
        ProjectName = QuestionHistoryViewModel.ProjectLabel(path);
        OnPropertyChanged(nameof(ProjectPath));
        OnPropertyChanged(nameof(ProjectName));
        OnPropertyChanged(nameof(PickerLabel));
        SaveChange();
    }

    internal void Add(QuestionItem item)
    {
        if (_items.Count == 0 && !item.HasCode && _revision is null) _suggestName = true;
        if (_items.LastOrDefault() is { IsBlank: true } blank)
        {
            blank.PropertyChanged -= ItemChanged;
            _items.Remove(blank);
        }
        if (_items.Count == 0 && item.HasCode) _suggestName = false;
        AddItem(item);
        if (item.IsBlank) return;
        SaveChange();
    }

    private void AddItem(QuestionItem item)
    {
        item.PropertyChanged += ItemChanged;
        _items.Add(item);
        OnPropertyChanged(nameof(HasItems));
    }

    internal void Remove(QuestionItem item)
    {
        if (!_items.Remove(item)) return;
        item.PropertyChanged -= ItemChanged;
        OnPropertyChanged(nameof(HasItems));
        SaveChange();
    }

    partial void OnNameChanged(string value)
    {
        if (_applyingSuggestion) return;
        _suggestName = false;
        SaveChange();
    }

    private void SuggestName()
    {
        if (!_suggestName || _items.Count == 0) return;
        var line = _items[0].Question.Trim().Split(['\r', '\n'], 2)[0].Trim();
        if (line.Length == 0) return;
        var text = new StringInfo(line);
        _applyingSuggestion = true;
        try { Name = text.LengthInTextElements > 72 ? text.SubstringByTextElements(0, 72) : line; }
        finally { _applyingSuggestion = false; }
    }

    private void ItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        MarkChanged();
        if (_store is null && !_suggestName) return;
        if (_noteSave is null)
        {
            _noteSave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _noteSave.Tick += (_, _) => Flush();
        }
        _noteSave.Stop();
        _noteSave.Start();
    }

    private void MarkChanged()
    {
        UpdatedAt = DateTimeOffset.UtcNow;
        _dirty = true;
    }

    private void SaveChange()
    {
        MarkChanged();
        Flush();
    }

    internal void Flush()
    {
        _noteSave?.Stop();
        if (!_dirty || IsDraft) return;
        SuggestName();
        if (_store is not { } store) return;
        SaveFailed = !store.Save(Snapshot(IsArchived, UpdatedAt), ref _revision);
        _dirty = SaveFailed;
    }

    internal bool TrySetArchived(bool archived)
    {
        SuggestName();
        var updated = DateTimeOffset.UtcNow;
        if (_store?.Save(Snapshot(archived, updated), ref _revision) == false) return false;
        _noteSave?.Stop();
        _dirty = false;
        SaveFailed = false;
        IsArchived = archived;
        UpdatedAt = updated;
        return true;
    }

    internal bool TryDelete()
    {
        if (_store?.Delete(Id, _revision) == false) return false;
        _noteSave?.Stop();
        _dirty = false;
        foreach (var item in _items) item.PropertyChanged -= ItemChanged;
        return true;
    }

    private QuestionListRecord Snapshot(bool archived, DateTimeOffset updated, IEnumerable<QuestionItem>? items = null) =>
        new(Id, Name, CreatedAt, updated, (items ?? _items).Where(item => !item.IsBlank)
            .Select(item => new QuestionRecord(item.Repository, item.Locations, item.Excerpt, item.Question)).ToArray(),
            archived, ProjectPath, ProjectPath is null ? null : ProjectName);

    // Publish the snapshots before changing either observable collection.
    internal bool Transfer(IReadOnlyList<QuestionItem> selected, QuestionListViewModel? destination)
    {
        if (IsArchived || IsDraft || selected.Count == 0 || destination == this ||
            destination is not null && (destination._store != _store || destination.IsArchived ||
                destination.IsDraft || selected.Any(item => item.IsBlank))) return false;
        var set = selected.ToHashSet();
        var moving = _items.Where(set.Contains).ToArray();
        if (moving.Length != set.Count) return false;
        var now = DateTimeOffset.UtcNow;
        var targetRevision = destination?._revision;
        if (_store is not null)
        {
            var source = Snapshot(false, now, _items.Where(item => !set.Contains(item)));
            var target = destination?.Snapshot(false, now, destination._items.Concat(moving));
            if (!_store.SaveChanges(source, ref _revision, target, ref targetRevision)) return false;
        }
        foreach (var item in moving)
        {
            item.PropertyChanged -= ItemChanged;
            _items.Remove(item);
            destination?.AddItem(item);
        }
        OnPropertyChanged(nameof(HasItems));
        BatchSaved(now);
        if (destination is not null)
        {
            destination._revision = targetRevision;
            destination.BatchSaved(now);
        }
        return true;
    }

    private void BatchSaved(DateTimeOffset updated)
    {
        _noteSave?.Stop();
        _dirty = false;
        SaveFailed = false;
        UpdatedAt = updated;
    }

    internal string ToMarkdown(IEnumerable<QuestionItem>? selection = null)
    {
        var markdown = new StringBuilder().Append("# ").Append(Name.Replace("\r", " ").Replace("\n", " ")).Append('\n');
        if (ProjectPath is not null) markdown.Append('\n').Append(InlineCode(ProjectName)).Append('\n');
        var number = 0;
        foreach (var item in (selection ?? Items).Where(item => !item.IsBlank))
        {
            markdown.Append("\n## ").Append(++number).Append("\n\n");
            if (!string.IsNullOrWhiteSpace(item.Question)) markdown.Append(item.Question.Trim()).Append("\n\n");
            foreach (var location in item.Locations)
                markdown.Append("- ").Append(InlineCode(item.Repository)).Append(" · ").Append(InlineCode(location.Reference))
                    .Append(" · ").Append(InlineCode(location.Revision)).Append('\n');
            if (!item.HasCode) continue;
            var fence = Backticks(item.Excerpt, minimum: 3);
            markdown.Append('\n').Append(fence).Append('\n').Append(item.Excerpt).Append('\n').Append(fence).Append('\n');
        }
        return markdown.ToString();
    }

    private static string InlineCode(string text)
    {
        text = text.Replace("\r", "\\r").Replace("\n", "\\n");
        var fence = Backticks(text, minimum: 1);
        return $"{fence} {text} {fence}";
    }

    private static string Backticks(string text, int minimum)
    {
        var length = minimum;
        var run = 0;
        foreach (var c in text)
        {
            run = c == '`' ? run + 1 : 0;
            length = Math.Max(length, run + 1);
        }
        return new string('`', length);
    }
}

public sealed partial class QuestionHistoryViewModel : ObservableObject
{
    private const int ActiveTab = 0;
    private const int ArchiveTab = 1;
    private readonly QuestionHistoryStore? _store;
    private readonly ObservableCollection<QuestionListViewModel> _lists = [];
    private readonly ObservableCollection<QuestionListViewModel> _archive = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrent), nameof(SelectedRow))]
    private QuestionListViewModel? current;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShowingArchive), nameof(VisibleLists), nameof(HasVisibleLists), nameof(ShowScopeTabs), nameof(EmptyMessage))]
    private int listTab;

    internal QuestionHistoryViewModel(QuestionHistoryStore? store = null)
    {
        _store = store;
        foreach (var record in (store?.Load() ?? []).OrderByDescending(record => record.CreatedAt))
            (record.IsArchived ? _archive : _lists).Add(new QuestionListViewModel(record, store));
        Lists = new(_lists);
        ArchivedLists = new(_archive);
        RefreshGroups();
    }

    public ReadOnlyObservableCollection<QuestionListViewModel> Lists { get; }
    public ReadOnlyObservableCollection<QuestionListViewModel> ArchivedLists { get; }
    public ReadOnlyObservableCollection<QuestionListViewModel> VisibleLists => IsShowingArchive ? ArchivedLists : Lists;
    public bool HasCurrent => Current is not null;
    internal bool CanAppend => Current is { IsArchived: false };
    public bool IsShowingArchive => ListTab == ArchiveTab;
    public bool HasVisibleLists => VisibleLists.Count != 0;
    public bool ShowScopeTabs => IsShowingArchive || ArchivedLists.Count != 0;
    public string EmptyMessage => IsShowingArchive ? L.T("questions.archiveEmpty") : L.T("questions.empty");

    partial void OnCurrentChanging(QuestionListViewModel? value) => Current?.Flush();

    partial void OnCurrentChanged(QuestionListViewModel? oldValue, QuestionListViewModel? newValue)
    {
        if (oldValue?.IsDraft == true)
        {
            _lists.Remove(oldValue);
            OnPropertyChanged(nameof(HasVisibleLists));
        }
        if (oldValue?.IsDraft == true || (newValue is not null && !NavigationRows.Contains(newValue)))
            RefreshGroups(reveal: newValue);
    }
    partial void OnListTabChanging(int value) => Current = null;
    partial void OnListTabChanged(int value) => RefreshGroups();

    internal QuestionListViewModel? Flush()
    {
        var lists = _lists.Concat(_archive);
        foreach (var list in lists) list.Flush();
        return lists.FirstOrDefault(list => list.SaveFailed);
    }

    internal bool SetArchived(QuestionListViewModel list, bool archived)
    {
        var source = archived ? _lists : _archive;
        var destination = archived ? _archive : _lists;
        if (list.IsDraft || !source.Contains(list) || !list.TrySetArchived(archived)) return false;

        var wasCurrent = ReferenceEquals(Current, list);
        if (wasCurrent) Current = null;
        source.Remove(list);
        var index = destination.TakeWhile(other => other.CreatedAt > list.CreatedAt).Count();
        destination.Insert(index, list);
        UpdateScope();
        if (wasCurrent)
        {
            ListTab = archived ? ArchiveTab : ActiveTab;
            Current = list;
        }
        return true;
    }

    internal bool Delete(QuestionListViewModel list)
    {
        var source = list.IsArchived ? _archive : _lists;
        if (!source.Contains(list) || !list.TryDelete()) return false;
        if (ReferenceEquals(Current, list)) Current = null;
        source.Remove(list);
        UpdateScope();
        return true;
    }

    private void UpdateScope()
    {
        RefreshGroups();
        OnPropertyChanged(nameof(HasVisibleLists));
        OnPropertyChanged(nameof(ShowScopeTabs));
    }

    internal void Add(QuestionItem item, bool createNew) => Add(item, createNew, ProjectPath);

    internal void Add(QuestionItem item, bool createNew, string? sourceProject)
    {
        var list = Current;
        if (createNew || list is null || list.IsArchived)
        {
            ListTab = ActiveTab;
            var now = DateTimeOffset.UtcNow;
            var number = Lists.Count + ArchivedLists.Count + 1;
            var name = L.T("questions.defaultName", number);
            while (_lists.Concat(_archive).Any(existing => existing.Name == name)) name = L.T("questions.defaultName", ++number);
            list = new(new QuestionListRecord(Guid.NewGuid(), name, now, now, [], ProjectPath: sourceProject), _store);
            list.Add(item);
            _lists.Insert(0, list);
            UpdateScope();
            Current = list;
            return;
        }
        list.Add(item);
    }
}
