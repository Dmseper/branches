using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Branches.App.Localization;

namespace Branches.App.Views;

/// <param name="RepositoryPaths">Paths of checked project repositories (null means no selection was offered).</param>
public readonly record struct BranchInputResult(string Text, bool Checkout, IReadOnlyList<string>? RepositoryPaths = null);

public sealed record BranchRepositoryOption(string Path, string Label, string Detail);

public partial class BranchInputDialog : Window
{
    private readonly Func<string, Task<string?>>? _validator;

    public BranchInputDialog() : this(L.T("branchDialog.branch"), L.T("branchDialog.branchName"), L.T("common.ready")) { }

    public BranchInputDialog(string title, string prompt, string acceptText, bool showCheckout = false,
        string initialText = "", Func<string, Task<string?>>? validator = null, IReadOnlyList<BranchRepositoryOption>? repositories = null,
        string? placeholder = null)
    {
        InitializeComponent();
        if (repositories is { Count: > 1 })
        {
            // In a project, create the branch in every checked repository; all are checked by default.
            RepositoriesPanel.IsVisible = true;
            foreach (var (path, label, detail) in repositories)
            {
                var text = string.IsNullOrEmpty(detail) ? label : $"{label}  ·  {detail}";
                var checkBox = new CheckBox
                {
                    Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
                    Tag = path,
                    IsChecked = true
                };
                AutomationProperties.SetName(checkBox, text);
                RepositoriesPanel.Children.Add(checkBox);
            }
        }
        _validator = validator;
        Title = title;
        PromptText.Text = prompt;
        AcceptButton.Content = acceptText;
        CheckoutBox.IsVisible = showCheckout;
        InputBox.Text = initialText;
        if (placeholder is not null) InputBox.PlaceholderText = placeholder;
        InputBox.TextChanged += (_, _) => ErrorText.IsVisible = false;
        Opened += (_, _) => { InputBox.Focus(); InputBox.SelectAll(); };
    }

    private async void Accept_Click(object? sender, RoutedEventArgs e)
    {
        var value = InputBox.Text?.Trim() ?? "";
        if (value.Length == 0) return;

        if (_validator is not null)
        {
            AcceptButton.IsEnabled = false;
            try
            {
                var error = await _validator(value);
                if (!IsVisible || InputBox.Text?.Trim() != value) return;
                if (error is not null)
                {
                    ErrorText.Text = error;
                    ErrorText.IsVisible = true;
                    InputBox.Focus();
                    return;
                }
            }
            finally
            {
                AcceptButton.IsEnabled = true;
            }
        }

        IReadOnlyList<string>? selected = null;
        if (RepositoriesPanel.IsVisible)
        {
            selected = RepositoriesPanel.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag!).ToList();
            if (selected.Count == 0)
            {
                ErrorText.Text = L.T("common.selectLeastOneRepository");
                ErrorText.IsVisible = true;
                return;
            }
        }

        Close(new BranchInputResult(value, CheckoutBox.IsChecked == true, selected));
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
