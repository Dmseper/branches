using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views.Controls;
using Branches.App.Localization;

namespace Branches.App.Views;

public partial class FileViewWindow : Window
{
    public FileViewWindow() : this(null) { }
    private FileViewViewModel? _viewModel;
    public HorizontalScroll HScroll { get; } = new();

    private void OpenInIde_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => _viewModel?.OpenInIde();

    public FileViewWindow(FileViewViewModel? viewModel)
    {
        InitializeComponent();
        if (viewModel is not null) AttachViewModel(viewModel);
        Opened += async (_, _) => await LoadAsync();
        Closed += (_, _) => DetachViewModel();
        AddHandler(PointerWheelChangedEvent, (_, e) => e.Handled |= _viewModel?.IsImage != true && HScroll.HandleWheel(e), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            Close();
            e.Handled = true;
        };
    }

    internal Task ReplaceFileAsync(FileViewViewModel viewModel)
    {
        if (_viewModel is { } previous) viewModel.CopyDisplayOptionsFrom(previous);
        DetachViewModel();
        AttachViewModel(viewModel);
        HScroll.Reset();
        foreach (var scroll in this.GetVisualDescendants().OfType<ScrollViewer>()) scroll.Offset = default;
        return LoadAsync();
    }

    private void AttachViewModel(FileViewViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        Title = L.T("fileView.titleFor", viewModel.Title);
        viewModel.Rows.CollectionChanged += OnRowsChanged;
    }

    private void DetachViewModel()
    {
        if (_viewModel is not { } previous) return;
        previous.CancelLoading();
        previous.Rows.CollectionChanged -= OnRowsChanged;
        _viewModel = null;
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset) HScroll.Reset();
    }

    private async Task LoadAsync()
    {
        if (_viewModel is not { } viewModel) return;
        try { await viewModel.LoadAsync(); }
        catch (Exception ex) { AppLog.Write(ex); }
    }
}
