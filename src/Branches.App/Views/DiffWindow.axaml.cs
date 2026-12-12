using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views.Controls;
using Branches.App.Localization;
using Branches.App.Platform;

namespace Branches.App.Views;

public partial class DiffWindow : Window
{
    private DiffViewModel? _viewModel;
    private Task<bool>? _finishingEdit;
    private bool _waitingToClose;
    private bool _allowClose;
    private readonly CodeSelection _splitSelection;
    private readonly CodeSelection _unifiedSelection;
    private readonly CodeEditorInput _editor;

    public DiffWindow() : this(null!) { }

    public DiffWindow(DiffViewModel viewModel)
    {
        InitializeComponent();
        _splitSelection = CreateTextSelection(SplitList, (row, column) =>
            row is DiffRow diff ? (column == 0 ? diff.Left : diff.Right)?.Text : null);
        _unifiedSelection = CreateTextSelection(UnifiedList, (row, _) => (row as DiffRow)?.Line?.Text);
        _editor = new CodeEditorInput(WorkingEditor,
            () => _viewModel is { CanEditWorkingFile: true } model ? model.WorkingText : null,
            () => _viewModel?.WorkingNewLine ?? "\n",
            text => { if (_viewModel is { } model) model.WorkingText = text; },
            () => _viewModel?.SaveWorkingEditAsync() ?? Task.FromResult(true));
        _editor.Attach(_splitSelection, (row, column) => _viewModel?.EditableWorkingLine(row as DiffRow, split: true, column),
            restrictToVisible: true, mappingReady: () => _viewModel?.CanMapWorkingRows == true);
        _editor.Attach(_unifiedSelection, (row, column) => _viewModel?.EditableWorkingLine(row as DiffRow, split: false, column),
            restrictToVisible: true, mappingReady: () => _viewModel?.CanMapWorkingRows == true);
        if (viewModel is not null) AttachViewModel(viewModel);
        Opened += async (_, _) => await LoadAsync();
        Closing += OnClosing;
        Closed += (_, _) => DetachViewModel();
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerWheelChangedEvent, (_, e) => e.Handled |= _viewModel is { IsImage: false } && HScroll.HandleWheel(e), RoutingStrategies.Tunnel);
    }

    internal bool CanReuse => _viewModel is not { HasUnsavedEdits: true } and not { IsSaving: true } and not { IsGoingToProjectFile: true };
    internal bool HasPendingWorkingEdit => _viewModel is { HasUnsavedEdits: true } or { IsSaving: true };
    internal void CaptureProject(string? path) => QuestionPreview.CaptureProject(path);
    internal QuestionHistoryViewModel Questions { get => QuestionPreview.Questions; set => QuestionPreview.Questions = value; }
    public HorizontalScroll HScroll { get; } = new();
    private ListBox ActiveList => _viewModel?.SideBySide != false ? SplitList : UnifiedList;

    private CodeSelection CreateTextSelection(ListBox list, Func<object?, int, string?> readLine)
    {
        var selection = new CodeSelection(list, readLine);
        var menu = new ContextMenu();
        var copy = selection.CreateCopyMenuItem();
        menu.Items.Add(copy);
        menu.Opening += (_, e) =>
        {
            copy.IsVisible = selection.HasSelection;
            e.Cancel = !selection.HasSelection;
        };
        list.ContextMenu = menu;
        selection.AddQuestionActions(menu, () => Questions.CanAppend,
            createNew => AddQuestion(selection, split: ReferenceEquals(list, SplitList), createNew));
        return selection;
    }

    private void Questions_Click(object? sender, RoutedEventArgs e) => QuestionPreview.Toggle();

    private void AddQuestion(CodeSelection selection, bool split, bool createNew)
    {
        if (_viewModel is not { Request: var request } model) return;
        var rows = selection.ReadSelectedRows().ToArray();
        var oldLines = new List<int>();
        var newLines = new List<int>();
        foreach (var selected in rows)
        {
            if (!selected.IncludesLine || selected.Row is not DiffRow row) continue;
            if (split)
            {
                if (selected.Column == 0 && row.Left?.Number is { } old) oldLines.Add(old);
                if (selected.Column == 1 && row.Right?.Number is { } current) newLines.Add(current);
            }
            else if (row.Line is { NewNumber: { } current }) newLines.Add(current);
            else if (row.Line is { OldNumber: { } old }) oldLines.Add(old);
        }

        var oldRevision = request.BaseRevision ?? (request.WorkingTree ? request.CommitHash : $"{request.CommitHash}^{request.ParentIndex + 1}");
        var newRevision = request.WorkingTree || request.Untracked ? L.T("image.workingCopy") : request.CommitHash;
        var locations = new List<QuestionLocation>(2);
        if (QuestionLocation.FromLines(request.File.OldPath ?? request.File.Path, oldRevision, oldLines) is { } before) locations.Add(before);
        if (QuestionLocation.FromLines(request.File.Path, newRevision, newLines) is { } after) locations.Add(after);
        if (locations.Count == 0) return;
        var repository = Path.GetFileName(Path.TrimEndingDirectorySeparator(model.RepositoryPath));
        QuestionPreview.Add(new QuestionItem(repository, locations, string.Join('\n', rows.Select(row => row.Text))), createNew);
    }

    internal Task ReplaceFileAsync(DiffViewModel viewModel)
    {
        if (_viewModel is { } previous) viewModel.CopyDisplayOptionsFrom(previous);
        DetachViewModel();
        AttachViewModel(viewModel);
        HScroll.Reset();
        foreach (var scroll in SplitList.GetVisualDescendants().Concat(UnifiedList.GetVisualDescendants()).OfType<ScrollViewer>())
            scroll.Offset = default;
        return LoadAsync();
    }

    private void AttachViewModel(DiffViewModel viewModel)
    {
        _viewModel = viewModel;
        viewModel.ReadActiveWorkingLine = () => _editor.ActiveWorkingLine;
        DataContext = viewModel;
        Title = L.T("diff.titleFor", viewModel.Title);
        viewModel.SplitRows.CollectionChanged += OnSplitRowsChanged;
        viewModel.UnifiedRows.CollectionChanged += OnUnifiedRowsChanged;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.RowNavigationRequested += NavigateToRow;
    }

    private void DetachViewModel()
    {
        if (_viewModel is not { } previous) return;
        _editor.Reset();
        previous.ReadActiveWorkingLine = null;
        previous.CancelLoading();
        previous.SplitRows.CollectionChanged -= OnSplitRowsChanged;
        previous.UnifiedRows.CollectionChanged -= OnUnifiedRowsChanged;
        previous.PropertyChanged -= OnViewModelPropertyChanged;
        previous.RowNavigationRequested -= NavigateToRow;
        _viewModel = null;
    }

    private void OnSplitRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_viewModel?.EditingSnapshotReady != true) HScroll.Reset();
    }

    private void OnUnifiedRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset && _viewModel?.EditingSnapshotReady != true) HScroll.Reset();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DiffViewModel.SideBySide))
        {
            _splitSelection.Clear();
            _unifiedSelection.Clear();
            HScroll.Reset();
            _editor.Refresh();
        }
    }

    private void NavigateToRow(DiffRow row)
    {
        var model = _viewModel;
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(model, _viewModel) && Equals(model?.CurrentRow, row)) ActiveList.ScrollIntoView(row);
        });
    }

    private async Task LoadAsync()
    {
        if (_viewModel is not { } viewModel) return;
        try { await viewModel.LoadAsync(); }
        catch (Exception ex) { AppLog.Write(ex); }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is { } editor && e.Key == Key.S && OsPlatform.IsCommand(e.KeyModifiers))
        {
            _ = editor.SaveWorkingEditAsync();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F7 && _viewModel?.IsImage != true)
        {
            NavigateChange(previous: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None
            && (ReferenceEquals(e.Source, ActiveList) || e.Source is ListBoxItem item
                && ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(item), ActiveList)))
        {
            e.Handled = TryEditCurrentRow();
        }
        else if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void NavigateChange(bool previous)
    {
        if (_viewModel is not { ChangeCount: > 0 } model) return;
        var wasEditing = WorkingEditor.IsFocused;
        if (previous) model.PreviousChange();
        else model.NextChange();
        if (wasEditing)
        {
            if (TryEditCurrentRow()) return;
            _editor.Deactivate();
            ActiveList.Focus(NavigationMethod.Directional);
        }
        if (model.CurrentRow is { } row) NavigateToRow(row);
    }

    private bool TryEditCurrentRow()
    {
        if (_viewModel is not { CanMapWorkingRows: true, CurrentRow: { } selected } model) return false;
        var split = model.SideBySide;
        var column = split ? 1 : 0;
        var workingLine = model.EditableWorkingLine(selected, split, column);
        if (workingLine is null && selected.IsChange)
        {
            // A change block can start with removed rows in the unified diff.
            var rows = split ? model.SplitRows : model.UnifiedRows;
            var index = rows.IndexOf(selected);
            for (var next = index + 1; index >= 0 && next < rows.Count && rows[next].IsChange && workingLine is null; next++)
                workingLine = model.EditableWorkingLine(rows[next], split, column);
        }
        if (workingLine is not { } line) return false;
        _editor.MoveToLine(line);
        return true;
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose || !HasPendingWorkingEdit) return;
        e.Cancel = true;
        if (_waitingToClose) return;
        _waitingToClose = true;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (!IsVisible || !await TryFinishWorkingEditAsync()) return;
                _allowClose = true;
                Close();
            }
            finally { _waitingToClose = false; }
        });
    }

    internal Task<bool> TryFinishWorkingEditAsync()
    {
        if (_finishingEdit is { IsCompleted: false } pending) return pending;
        if (!HasPendingWorkingEdit || _viewModel is not { } model) return Task.FromResult(true);
        return _finishingEdit = FinishWorkingEditAsync(model);
    }

    private async Task<bool> FinishWorkingEditAsync(DiffViewModel model)
    {
        if (await FlushAsync(model)) return true;
        var choice = await new ChoiceDialog(L.T("fileView.unsavedEditsTitle"), L.T("fileView.unsavedEditsMessage"),
            [L.T("diff.saveWorkingFile"), L.T("diff.discardWorkingEditsButton")], details: model.ActionError ?? model.Title,
            wrapDetails: true).ChooseAsync(this);
        if (choice == 0) return await FlushAsync(model);
        if (choice != 1) return false;
        _editor.Reset();
        await model.DiscardWorkingEditAsync();
        return true;
    }

    private static async Task<bool> FlushAsync(DiffViewModel viewModel)
    {
        while (viewModel.HasUnsavedEdits || viewModel.IsSaving)
            if (!await viewModel.SaveWorkingEditAsync()) return false;
        return true;
    }

    private void OpenInIde_Click(object? sender, RoutedEventArgs e) => _viewModel?.OpenInIde();
    private async void GoToProjectFile_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } model || !await TryFinishWorkingEditAsync() || !await model.GoToProjectFileAsync() || !ReferenceEquals(_viewModel, model)) return;
        var owner = Owner;
        Close();
        owner?.Activate();
    }
    private void NextChange_Click(object? sender, RoutedEventArgs e) => NavigateChange(previous: false);
    private void PreviousChange_Click(object? sender, RoutedEventArgs e) => NavigateChange(previous: true);
}
