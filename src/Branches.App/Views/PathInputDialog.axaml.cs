using Avalonia.Controls;
using Avalonia.Interactivity;
using Branches.App.Localization;

namespace Branches.App.Views;

/// <summary>Manual folder path input, for example <c>\\wsl.localhost\Ubuntu\home\…</c>, which is easier to paste than find in a dialog.</summary>
public partial class PathInputDialog : Window
{
    public PathInputDialog() : this([]) { }

    /// <param name="suggestions">Suggestions (WSL distribution roots).</param>
    public PathInputDialog(IReadOnlyList<string> suggestions)
    {
        InitializeComponent();
        PathBox.ItemsSource = suggestions;
        PathBox.TextChanged += (_, _) => ErrorText.IsVisible = false;
        Opened += (_, _) => PathBox.Focus();
    }

    private void Accept_Click(object? sender, RoutedEventArgs e)
    {
        var value = (PathBox.Text ?? "").Trim().Trim('"');
        if (value.Length == 0) return;
        if (!Directory.Exists(value))
        {
            ErrorText.Text = L.T("pathDialog.notFound", value);
            ErrorText.IsVisible = true;
            return;
        }
        Close(value);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
