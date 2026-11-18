using Avalonia.Controls;
using Avalonia.Input;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views.Controls;
using Branches.App.Localization;

namespace Branches.App.Views;

public partial class FileViewWindow : Window
{
    public FileViewWindow() : this(null) { }
    private FileViewViewModel? _viewModel;
    public HorizontalScroll HScroll => Viewer.HScroll;

    public FileViewWindow(FileViewViewModel? viewModel)
    {
        InitializeComponent();
        if (viewModel is not null) AttachViewModel(viewModel);
        Opened += async (_, _) => await LoadAsync();
        Closed += (_, _) => { _viewModel?.CancelLoading(); DataContext = null; _viewModel = null; };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            Close(); e.Handled = true;
        };
    }

    internal Task ReplaceFileAsync(FileViewViewModel viewModel)
    {
        if (_viewModel is { } previous)
        {
            viewModel.CopyDisplayOptionsFrom(previous);
            previous.CancelLoading();
        }
        AttachViewModel(viewModel);
        Viewer.ResetScroll();
        return LoadAsync();
    }

    private void AttachViewModel(FileViewViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        Title = L.T("fileView.titleFor", viewModel.Title);
    }

    private async Task LoadAsync()
    {
        if (_viewModel is not { } viewModel) return;
        try { await viewModel.LoadAsync(); }
        catch (Exception ex) { AppLog.Write(ex); }
    }
}
