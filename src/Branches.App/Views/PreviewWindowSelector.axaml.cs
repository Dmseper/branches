using Avalonia.Controls;
using Avalonia.Interactivity;
using Branches.App.Models;

namespace Branches.App.Views;

public partial class PreviewWindowSelector : UserControl
{
    public PreviewWindowSelector()
    {
        InitializeComponent();
        // Flyout menu items receive the same shared mode as the file list.
        DataContextChanged += (_, _) =>
        {
            SameWindowItem.DataContext = DataContext;
            NewWindowItem.DataContext = DataContext;
        };
    }
    private void SameWindow_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is FileViewingSettings settings) settings.OpenFilesInNewWindow = false;
    }
    private void NewWindow_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is FileViewingSettings settings) settings.OpenFilesInNewWindow = true;
    }
}
