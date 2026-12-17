using System.ComponentModel;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Localization;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.App.Views;

internal sealed record QuestionListMenuTarget(QuestionListViewModel List, bool IsCurrent, bool CanAssign);

public partial class QuestionsPanel : UserControl
{
    public static readonly StyledProperty<GridLength> ColumnWidthProperty =
        AvaloniaProperty.Register<QuestionsPanel, GridLength>(nameof(ColumnWidth), new GridLength(0));

    public GridLength ColumnWidth => GetValue(ColumnWidthProperty);
    public static readonly StyledProperty<bool> IsWorkspaceProperty =
        AvaloniaProperty.Register<QuestionsPanel, bool>(nameof(IsWorkspace));

    public bool IsWorkspace { get => GetValue(IsWorkspaceProperty); set => SetValue(IsWorkspaceProperty, value); }

    public static readonly StyledProperty<bool> IsExportingProperty = AvaloniaProperty.Register<QuestionsPanel, bool>(nameof(IsExporting));

    public bool IsExporting => GetValue(IsExportingProperty);

    private QuestionHistoryViewModel? _observedHistory;
    private Flyout? _listOptions;
    private readonly HashSet<QuestionItem> _observedCards = [];

    public QuestionsPanel()
    {
        InitializeComponent();
        VirtualRowNavigation.Attach(QuestionCards);
        MultiSelection.Attach(QuestionCards, () => Questions.Current is { } list ? Markdown(list) : "", "questions.copyMarkdown", menu: false);
        QuestionCards.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Delete || e.KeyModifiers != KeyModifiers.None || e.Source is TextBox || !DeleteNotes.IsVisible) return;
            e.Handled = true;
            DeleteNotes_Click(this, e);
        };
        DataContext = new QuestionHistoryViewModel();
        IsVisible = false;
        AttachedToVisualTree += (_, _) => ObserveHistory(Questions);
        DetachedFromVisualTree += (_, _) =>
        {
            _listOptions?.Hide();
            ObserveHistory(null);
        };
        DataContextChanged += (_, _) =>
        {
            if (this.IsAttachedToVisualTree()) ObserveHistory(Questions);
        };
    }

    internal QuestionHistoryViewModel Questions
    {
        get => (QuestionHistoryViewModel)DataContext!;
        set => DataContext = value;
    }

    private string? _sourceProject;
    private bool _isPreview;
    internal string? SourceProject => _isPreview ? _sourceProject : Questions.ProjectPath;

    internal void CaptureProject(string? path)
    {
        _sourceProject = path;
        _isPreview = true;
    }

    private void NewList_Click(object? sender, RoutedEventArgs e) => StartText(true);
    private void AddText_Click(object? sender, RoutedEventArgs e) => StartText(false);

    private void StartText(bool createNew)
    {
        if (Questions.Current is not { IsArchived: false } list || (createNew && !list.IsDraft)
            || list.Items.LastOrDefault()?.IsBlank != true)
            Questions.Add(new QuestionItem("", [], ""), createNew, SourceProject);
        ShowStatus(null);
        Dispatcher.UIThread.Post(() =>
        {
            if (QuestionCards.ItemCount == 0) return;
            QuestionScroll.ScrollToEnd();
            QuestionScroll.UpdateLayout();
            var last = QuestionCards.ContainerFromIndex(QuestionCards.ItemCount - 1);
            var editor = last?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
            editor?.Focus();
            editor?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void AssignProject_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: QuestionListMenuTarget target } || Questions.ProjectPath is not { } path) return;
        _listOptions?.Hide();
        Questions.AssignToProject(target.List, path);
        if (target.List.SaveFailed) ShowStatus(L.T("questions.historySaveFailed"), error: true);
    }

    internal void Add(QuestionItem item, bool createNew)
    {
        Questions.Add(item, createNew, SourceProject);
        ShowStatus(null);
        SetOpen(true);
        Dispatcher.UIThread.Post(QuestionScroll.ScrollToEnd, DispatcherPriority.Loaded);
    }

    internal void Toggle() => SetOpen(!IsVisible);
    internal void Hide() => SetOpen(false);

    private void ObserveHistory(QuestionHistoryViewModel? history)
    {
        if (_observedHistory is not null) _observedHistory.PropertyChanged -= HistoryChanged;
        _observedHistory = history;
        if (history is not null) history.PropertyChanged += HistoryChanged;
        ObserveSelection();
    }

    private void HistoryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(QuestionHistoryViewModel.HasVisibleLists)) UpdateSelectionActions();
        if (e.PropertyName != nameof(QuestionHistoryViewModel.Current)) return;
        QuestionCards.UnselectAll();
        QuestionScroll.ScrollToHome();
        _listOptions?.Hide();
        ShowStatus(null);
    }

    private void SetOpen(bool open)
    {
        if (!open)
        {
            _listOptions?.Hide();
            Questions.Current?.Flush();
        }
        IsVisible = open;
        SetValue(ColumnWidthProperty, open ? new GridLength(2, GridUnitType.Star) : new GridLength(0));
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => SetOpen(false);

    internal void OpenListOptions(Control anchor, QuestionListViewModel list)
    {
        var flyout = _listOptions ??= (Flyout)Resources["QuestionListOptions"]!;
        flyout.Hide();
        if (flyout.Content is Control content)
            content.DataContext = new QuestionListMenuTarget(list, ReferenceEquals(Questions.Current, list),
                !list.IsArchived && Questions.ProjectPath is { } path && !PathUtil.Comparer.Equals(path, list.ProjectPath));
        flyout.ShowAt(anchor);
    }

    private void CurrentListOptions_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control anchor && Questions.Current is { } list) OpenListOptions(anchor, list);
    }

    private void CloseList_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: QuestionListMenuTarget target } && ReferenceEquals(Questions.Current, target.List))
            Questions.Current = null;
    }

    private void ArchiveList_Click(object? sender, RoutedEventArgs e) => ChangeArchive(sender, archived: true);

    private void RestoreList_Click(object? sender, RoutedEventArgs e) => ChangeArchive(sender, archived: false);

    private void ChangeArchive(object? sender, bool archived)
    {
        if (sender is not Control { DataContext: QuestionListMenuTarget { List: var list } }) return;
        _listOptions?.Hide();
        if (!Questions.SetArchived(list, archived)) ShowStatus(L.T("questions.historySaveFailed"), error: true);
    }

    private async void DeleteList_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: QuestionListMenuTarget { List: var list } } || TopLevel.GetTopLevel(this) is not Window owner) return;
        _listOptions?.Hide();
        var dialog = new ConfirmDialog(L.T("questions.deleteList"), L.T("questions.deleteConfirm", list.Name),
            L.T("common.deleteButton"), danger: true);
        if (await dialog.ShowDialog<bool>(owner) && !Questions.Delete(list)) ShowStatus(L.T("questions.deleteFailed"), error: true);
    }

    private async void RenameList_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: QuestionListMenuTarget { List: var list } } || TopLevel.GetTopLevel(this) is not Window owner) return;
        _listOptions?.Hide();
        var dialog = new BranchInputDialog(L.T("questions.renameList"), L.T("questions.listName"), L.T("branchActions.renameButton"),
            initialText: list.Name, placeholder: "");
        if (await dialog.ShowDialog<BranchInputResult?>(owner) is { } result && Questions.Lists.Contains(list))
        {
            list.Name = result.Text;
            if (list.SaveFailed && !ReferenceEquals(list, Questions.Current)) ShowStatus(L.T("questions.historySaveFailed"), error: true);
        }
    }

    private QuestionItem[] SelectedNotes() => MultiSelection.Ordered<QuestionItem>(QuestionCards).ToArray();

    private string Markdown(QuestionListViewModel list) =>
        list.ToMarkdown(QuestionCards.Selection.Count == 0 ? null : SelectedNotes());

    private void CardsChanged(object? sender, SelectionChangedEventArgs e) => ObserveSelection();

    private void ObserveSelection()
    {
        foreach (var item in _observedCards) item.PropertyChanged -= CardEdited;
        _observedCards.Clear();
        if (_observedHistory is null) return;
        foreach (var item in QuestionCards.SelectedItems!.OfType<QuestionItem>())
            if (_observedCards.Add(item)) item.PropertyChanged += CardEdited;
        UpdateSelectionActions();
    }

    private void CardEdited(object? sender, PropertyChangedEventArgs e) => UpdateSelectionActions();

    private void UpdateSelectionActions()
    {
        var count = QuestionCards.Selection.Count;
        SelectionCount.IsVisible = count > 0;
        SelectionCount.Text = L.T("questions.selected", count);
        DeleteNotes.IsVisible = count > 0 && _observedHistory?.Current is { IsArchived: false, IsDraft: false };
        MoveNotes.IsVisible = DeleteNotes.IsVisible && Questions.Lists.Count > 1 && _observedCards.All(item => !item.IsBlank);
    }

    private async void MoveNotes_Click(object? sender, RoutedEventArgs e)
    {
        if (Questions.Current is not { } source || TopLevel.GetTopLevel(this) is not Window owner) return;
        var selected = SelectedNotes();
        var targets = Questions.Lists.Where(list => list != source && !list.IsDraft).ToArray();
        var choice = await new ChoiceDialog(L.T("questions.moveNotes"), L.T("questions.destination"),
            targets.Select(list => list.PickerLabel).ToArray()).ChooseAsync(owner);
        if (choice < 0 || source != Questions.Current || !Questions.Lists.Contains(targets[choice])) return;
        if (!source.Transfer(selected, targets[choice])) ShowStatus(L.T("questions.historySaveFailed"), error: true);
    }

    private async void DeleteNotes_Click(object? sender, RoutedEventArgs e)
    {
        if (Questions.Current is not { } source || TopLevel.GetTopLevel(this) is not Window owner) return;
        var selected = SelectedNotes();
        if (selected.Length == 0 || !await new ConfirmDialog(L.T("common.deleteButton"),
            L.T("questions.removeMany", selected.Length), L.T("common.deleteButton"), danger: true).ShowDialog<bool>(owner)) return;
        if (source == Questions.Current && !source.Transfer(selected, null)) ShowStatus(L.T("questions.historySaveFailed"), error: true);
    }

    private void Remove_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: QuestionItem item }) return;
        if (Questions.Current is { IsDraft: true }) Questions.Current = null;
        else if (Questions.Current is { IsArchived: false } list) list.Remove(item);
        ShowStatus(null);
    }

    private void RetryListSave_Click(object? sender, RoutedEventArgs e) => Questions.Current?.Flush();

    private async void Copy_Click(object? sender, RoutedEventArgs e)
    {
        if (Questions.Current is not { HasItems: true } list) return;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard ?? throw new InvalidOperationException();
            await clipboard.SetTextAsync(Markdown(list));
            if (ReferenceEquals(list, Questions.Current)) ShowStatus(L.T("questions.copied"));
        }
        catch (Exception ex)
        {
            AppLog.Write(ex);
            if (ReferenceEquals(list, Questions.Current)) ShowStatus(L.T("questions.copyFailed"), error: true);
        }
    }

    private async void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (IsExporting || Questions.Current is not { HasItems: true } list) return;
        var markdown = Markdown(list);
        SetValue(IsExportingProperty, true);
        ShowStatus(null);
        try
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider ?? throw new InvalidOperationException();
            using var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = L.T("questions.saveMarkdown"),
                SuggestedFileName = "notes.md",
                DefaultExtension = "md",
                FileTypeChoices = [new FilePickerFileType("Markdown") { Patterns = ["*.md"] }]
            });
            if (file is null) return;
            if (file.TryGetLocalPath() is { } path) await File.WriteAllTextAsync(path, markdown);
            else
            {
                await using var stream = await file.OpenWriteAsync();
                await WriteMarkdownAsync(stream, markdown);
            }
            if (ReferenceEquals(list, Questions.Current)) ShowStatus(L.T("questions.saved"));
        }
        catch (Exception ex)
        {
            AppLog.Write(ex);
            if (ReferenceEquals(list, Questions.Current)) ShowStatus(L.T("questions.saveFailed"), error: true);
        }
        finally { SetValue(IsExportingProperty, false); }
    }

    internal static Task WriteMarkdownAsync(Stream stream, string markdown)
    {
        if (stream.CanSeek) stream.SetLength(0);
        return stream.WriteAsync(Encoding.UTF8.GetBytes(markdown), CancellationToken.None).AsTask();
    }

    private void ShowStatus(string? status, bool error = false)
    {
        ExportStatus.Text = status;
        ExportStatus.Classes.Set("error", error);
        ExportStatus.IsVisible = status is not null;
    }
}
