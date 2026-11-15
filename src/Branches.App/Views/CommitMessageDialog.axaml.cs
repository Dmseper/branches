using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Branches.App.Views;

/// <summary>
/// Commit message input (Edit Commit Message, Squash Commits, Squash Into). Enter inserts a newline; Ctrl+Enter confirms.
/// Empty messages are rejected.
/// </summary>
public partial class CommitMessageDialog : Window
{
    public CommitMessageDialog() : this("", "", "") { }

    /// <param name="warning">Warning below the field (for example, that commits are already on the server); empty means none.</param>
    public CommitMessageDialog(string title, string prompt, string message, string warning = "")
    {
        InitializeComponent();
        Title = title;
        PromptText.Text = prompt;
        PromptText.IsVisible = prompt.Length > 0;
        MessageBox.Text = message;
        WarningText.Text = warning;
        WarningText.IsVisible = warning.Length > 0;
        MessageBox.TextChanged += (_, _) => AcceptButton.IsEnabled = !string.IsNullOrWhiteSpace(MessageBox.Text);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Platform.OsPlatform.IsCommand(e.KeyModifiers))
            {
                Accept();
                e.Handled = true;
            }
        };
        Opened += (_, _) =>
        {
            MessageBox.Focus();
            MessageBox.CaretIndex = MessageBox.Text?.Length ?? 0;
        };
    }

    private void Accept()
    {
        var text = MessageBox.Text?.Trim() ?? "";
        if (text.Length > 0) Close(text);
    }

    private void Accept_Click(object? sender, RoutedEventArgs e) => Accept();

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
