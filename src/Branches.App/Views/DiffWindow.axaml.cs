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
    private CancellationTokenSource? _editorLoad;
    private bool _confirmingDiscard;

    public DiffWindow() : this(null!) { }

    public DiffWindow(DiffViewModel viewModel)
    {
        InitializeComponent();
        if (viewModel is not null) AttachViewModel(viewModel);
        Opened += async (_, _) => await LoadAsync();
        Closing += OnClosing;
        Closed += (_, _) => DetachViewModel();
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerWheelChangedEvent, (_, e) => e.Handled |= _viewModel is { IsImage: false, ShowDiff: true } && HScroll.HandleWheel(e), RoutingStrategies.Tunnel);
    }

    internal bool CanReuse => _viewModel is not { IsEditing: true } and not { IsOpeningEditor: true }
        and not { IsSaving: true } and not { IsGoingToProjectFile: true };
    public HorizontalScroll HScroll { get; } = new();
    private ListBox ActiveList => _viewModel?.SideBySide != false ? SplitList : UnifiedList;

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
        DataContext = viewModel;
        Title = L.T("diff.titleFor", viewModel.Title);
        viewModel.SplitRows.CollectionChanged += OnSplitRowsChanged;
        viewModel.UnifiedRows.CollectionChanged += OnUnifiedRowsChanged;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void DetachViewModel()
    {
        if (_viewModel is not { } previous) return;
        _editorLoad?.Cancel();
        previous.CancelLoading();
        previous.SplitRows.CollectionChanged -= OnSplitRowsChanged;
        previous.UnifiedRows.CollectionChanged -= OnUnifiedRowsChanged;
        previous.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = null;
    }

    private void OnSplitRowsChanged(object? sender, NotifyCollectionChangedEventArgs e) => HScroll.Reset();

    private void OnUnifiedRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset) HScroll.Reset();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DiffViewModel.SideBySide)) HScroll.Reset();
        if (e.PropertyName == nameof(DiffViewModel.CurrentRow) && _viewModel?.CurrentRow is { } row)
            Dispatcher.UIThread.Post(() => { if (ReferenceEquals(sender, _viewModel)) ActiveList.ScrollIntoView(row); });
    }

    private async Task LoadAsync()
    {
        if (_viewModel is not { } viewModel) return;
        try { await viewModel.LoadAsync(); }
        catch (Exception ex) { AppLog.Write(ex); }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is { IsEditing: true } editor)
        {
            if (e.Key == Key.S && OsPlatform.IsCommand(e.KeyModifiers))
            {
                _ = editor.SaveWorkingEditAsync();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                _ = EndEditAsync();
                e.Handled = true;
            }
            return;
        }
        if (e.Key == Key.F7 && _viewModel?.IsImage != true)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) _viewModel?.PreviousChange();
            else _viewModel?.NextChange();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private async void EditWorkingFile_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { CanEditWorkingFile: true } viewModel) return;
        using var request = new CancellationTokenSource();
        _editorLoad = request;
        try
        {
            await viewModel.BeginWorkingEditAsync(request.Token);
            if (!ReferenceEquals(_viewModel, viewModel) || !viewModel.IsEditing) return;
            WorkingEditor.Focus();
            var caret = 0;
            for (var line = 1; line < viewModel.EditStartLine; line++)
            {
                var next = viewModel.WorkingText.IndexOf('\n', caret);
                if (next < 0) break;
                caret = next + 1;
            }
            WorkingEditor.CaretIndex = caret;
        }
        finally
        {
            if (ReferenceEquals(_editorLoad, request)) _editorLoad = null;
        }
    }

    private async void SaveWorkingFile_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { } viewModel) await viewModel.SaveWorkingEditAsync();
    }

    private async void CancelWorkingEdit_Click(object? sender, RoutedEventArgs e) => await EndEditAsync();

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_viewModel is { IsSaving: true }) e.Cancel = true;
        if (_viewModel is not { HasUnsavedEdits: true }) return;
        e.Cancel = true;
        Dispatcher.UIThread.Post(async () =>
        {
            if (IsVisible && await EndEditAsync()) Close();
        });
    }

    private async Task<bool> EndEditAsync()
    {
        if (_viewModel is not { IsSaving: false } viewModel || _confirmingDiscard) return false;
        if (viewModel.HasUnsavedEdits)
        {
            _confirmingDiscard = true;
            try
            {
                var title = L.T("diff.discardWorkingEdits");
                if (!await new ConfirmDialog(title, L.T("diff.discardWorkingEditsMessage"), danger: true,
                    confirmText: L.T("diff.discardWorkingEditsButton")).ShowDialog<bool>(this)) return false;
            }
            finally { _confirmingDiscard = false; }
        }
        viewModel.EndWorkingEdit();
        return true;
    }

    private void OpenInIde_Click(object? sender, RoutedEventArgs e) => _viewModel?.OpenInIde();
    private async void GoToProjectFile_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } model || !await model.GoToProjectFileAsync() || !ReferenceEquals(_viewModel, model)) return;
        var owner = Owner;
        Close();
        owner?.Activate();
    }
    private void NextChange_Click(object? sender, RoutedEventArgs e) => _viewModel?.NextChange();
    private void PreviousChange_Click(object? sender, RoutedEventArgs e) => _viewModel?.PreviousChange();
}
