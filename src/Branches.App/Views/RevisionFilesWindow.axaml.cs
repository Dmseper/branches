using Avalonia.Controls;
using Avalonia.Input;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Localization;

namespace Branches.App.Views;

/// <summary>All repository files at the selected revision, filtered by path; double-click opens a file in the viewer.</summary>
public partial class RevisionFilesWindow : Window
{
    private readonly IReadOnlyList<string> _files;
    private readonly Func<string, FileViewViewModel?> _createView;
    private readonly FilePreviewWindows _filePreviews;

    public RevisionFilesWindow() : this("", "", [], _ => null) { }

    public RevisionFilesWindow(string title, string subtitle, IReadOnlyList<string> files, Func<string, FileViewViewModel?> createView, FilePreviewWindows? filePreviews = null)
    {
        InitializeComponent();
        MultiSelection.Attach(FilesList, () => string.Join(Environment.NewLine, MultiSelection.Ordered<string>(FilesList).Select(r => r)));
        _filePreviews = filePreviews ?? new FilePreviewWindows(this, new Branches.App.Models.FileViewingSettings());
        WindowSelector.DataContext = _filePreviews.Preferences;
        _files = files;
        _createView = createView;
        Title = L.T("revisionFiles.titleFor", title);
        TitleText.Text = title;
        SubtitleText.Text = subtitle;
        ApplyFilter();
        SearchBox.TextChanged += (_, _) => ApplyFilter();
        AddHandler(KeyDownEvent, OnKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Opened += (_, _) => SearchBox.Focus();
    }

    private void ApplyFilter()
    {
        var query = SearchBox.Text?.Trim() ?? "";
        var visible = query.Length == 0 ? _files : _files.Where(f => f.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        FilesList.ItemsSource = visible;
        CountText.Text = query.Length == 0
            ? L.Files(_files.Count)
            : L.T("revisionFiles.found", visible.Count, L.Files(_files.Count));
        if (visible.Count > 0) FilesList.SelectedIndex = 0;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape when !FilesList.IsKeyboardFocusWithin || FilesList.Selection.Count == 0:
                Close();
                e.Handled = true;
                break;
            case Key.Down or Key.Up when SearchBox.IsFocused:
                var count = (FilesList.ItemsSource as IReadOnlyList<string>)?.Count ?? 0;
                if (count > 0) FilesList.SelectedIndex = Math.Clamp(FilesList.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, count - 1);
                e.Handled = true;
                break;
            case Key.Enter:
                OpenSelected();
                e.Handled = true;
                break;
        }
    }

    private void FilesList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.None) OpenSelected();
    }

    private void OpenSelected()
    {
        if (FilesList.Selection.Count != 1 || FilesList.SelectedItem is not string path) return;
        try
        {
            if (_createView(path) is { } view) _filePreviews.OpenFile(view);
        }
        catch (Exception ex)
        {
            AppLog.Write(ex);
        }
    }
}
