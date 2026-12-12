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
    private bool _closingAfterSave;
    private bool _handlingClose;
    public HorizontalScroll HScroll => Viewer.HScroll;
    internal void CaptureProject(string? path) => Viewer.CaptureProject(path);
    internal QuestionHistoryViewModel Questions { get => Viewer.Questions; set => Viewer.Questions = value; }
    internal bool CanReuse => !HasPendingWorkingEdit;
    internal bool HasPendingWorkingEdit => _viewModel is { HasUnsavedEdits: true } or { IsSaving: true };

    public FileViewWindow(FileViewViewModel? viewModel)
    {
        InitializeComponent();
        if (viewModel is not null) AttachViewModel(viewModel);
        Opened += async (_, _) => await LoadAsync();
        Closing += OnClosing;
        Closed += (_, _) => { _viewModel?.CancelLoading(); DataContext = null; _viewModel = null; };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            Close(); e.Handled = true;
        };
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closingAfterSave || !HasPendingWorkingEdit) return;
        e.Cancel = true;
        if (!await TryFinishWorkingEditAsync()) return;
        _closingAfterSave = true;
        Close();
    }

    internal async Task<bool> TryFinishWorkingEditAsync()
    {
        if (_handlingClose) return false;
        if (_viewModel is not { } file || !HasPendingWorkingEdit) return true;
        _handlingClose = true;
        try
        {
            await file.WaitForWorkingSaveAsync();
            while (file.HasUnsavedEdits)
            {
                if (await file.SaveWorkingEditAsync()) continue;
                var choice = await new ChoiceDialog(L.T("fileView.unsavedEditsTitle"), L.T("fileView.unsavedEditsMessage"),
                    [L.T("diff.saveWorkingFile"), L.T("diff.discardWorkingEditsButton")], details: file.ActionError ?? file.Title,
                    wrapDetails: true).ChooseAsync(this);
                if (choice < 0 || (choice == 0 && !await file.SaveWorkingEditAsync())) return false;
                if (choice == 1) file.EndWorkingEdit();
            }
            return true;
        }
        catch (Exception ex) { AppLog.Write(ex); return false; }
        finally { _handlingClose = false; }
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
