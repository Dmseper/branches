using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Branches.App.Views;

/// <summary>Tag or revision input with tag suggestions; <c>validator</c> checks whether the revision exists.</summary>
public partial class RevisionInputDialog : Window
{
    private readonly Func<string, Task<string?>>? _validator;

    public RevisionInputDialog() : this("", []) { }

    /// <param name="validator">Returns an error message, or null if the revision is found.</param>
    public RevisionInputDialog(string prompt, IReadOnlyList<string> suggestions, Func<string, Task<string?>>? validator = null)
    {
        InitializeComponent();
        _validator = validator;
        PromptText.Text = prompt;
        RevisionBox.ItemsSource = suggestions;
        RevisionBox.TextChanged += (_, _) => ErrorText.IsVisible = false;
        Opened += (_, _) => RevisionBox.Focus();
    }

    private async void Accept_Click(object? sender, RoutedEventArgs e)
    {
        var value = RevisionBox.Text?.Trim() ?? "";
        if (value.Length == 0) return;
        AcceptButton.IsEnabled = false;
        try
        {
            if (_validator is not null && await _validator(value) is { } error)
            {
                ErrorText.Text = error;
                ErrorText.IsVisible = true;
                return;
            }
            Close(value);
        }
        finally
        {
            AcceptButton.IsEnabled = true;
        }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
