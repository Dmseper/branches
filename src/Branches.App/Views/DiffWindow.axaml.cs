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

namespace Branches.App.Views;

public partial class DiffWindow : Window
{
    private DiffViewModel? _viewModel;

    public DiffWindow() : this(null!) { }

    public DiffWindow(DiffViewModel viewModel)
    {
        InitializeComponent();
        if (viewModel is not null) AttachViewModel(viewModel);
        Opened += async (_, _) => await LoadAsync();
        Closed += (_, _) => DetachViewModel();
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerWheelChangedEvent, (_, e) => e.Handled |= _viewModel?.IsImage != true && HScroll.HandleWheel(e), RoutingStrategies.Tunnel);
    }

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

    private void OpenInIde_Click(object? sender, RoutedEventArgs e) => _viewModel?.OpenInIde();
    private void NextChange_Click(object? sender, RoutedEventArgs e) => _viewModel?.NextChange();
    private void PreviousChange_Click(object? sender, RoutedEventArgs e) => _viewModel?.PreviousChange();
}
