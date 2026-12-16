using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Branches.App.ViewModels;
using Branches.App.Localization;

namespace Branches.App.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow() : this(null) { }

    public SettingsWindow(SettingsViewModel? viewModel)
    {
        InitializeComponent();
        VirtualRowNavigation.Attach(RepositoryRows);
        CustomArgumentsBox.PlaceholderText = L.T("settings.argumentsExampleGoto");
        DataContext = viewModel;
    }

    private async void Browse_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel viewModel) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("settings.selectEditorExecutable"),
            AllowMultiple = false,
            // macOS and Linux executables have no extension (.app is a directory), so filter only on Windows.
            FileTypeFilter = Platform.OsPlatform.IsWindows ? [new FilePickerFileType(L.T("settings.programs")) { Patterns = ["*.exe", "*.cmd", "*.bat"] }] : null
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) viewModel.CustomExecutable = path;
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
