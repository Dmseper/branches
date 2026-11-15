using Avalonia.Controls;
using Avalonia.Interactivity;
using Branches.App.Localization;

namespace Branches.App.Views;

public readonly record struct TagInputResult(string Name, string? Message);

/// <summary>Creates a tag on a commit: a name and optional message (which makes the tag annotated).</summary>
public partial class TagDialog : Window
{
    private readonly Func<string, Task<string?>>? _validator;

    public TagDialog() : this("abcdef12") { }

    public TagDialog(string target, Func<string, Task<string?>>? validator = null)
    {
        InitializeComponent();
        _validator = validator;
        PromptText.Text = L.T("tag.tagCreatedCommit", target);
        NameBox.TextChanged += (_, _) => ErrorText.IsVisible = false;
        Opened += (_, _) => NameBox.Focus();
    }

    private async void Accept_Click(object? sender, RoutedEventArgs e)
    {
        var name = NameBox.Text?.Trim() ?? "";
        if (name.Length == 0) return;

        AcceptButton.IsEnabled = false;
        try
        {
            if (_validator is not null && await _validator(name) is { } error)
            {
                ErrorText.Text = error;
                ErrorText.IsVisible = true;
                NameBox.Focus();
                return;
            }
            var message = MessageBox.Text?.Trim();
            Close(new TagInputResult(name, string.IsNullOrEmpty(message) ? null : message));
        }
        finally
        {
            AcceptButton.IsEnabled = true;
        }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
