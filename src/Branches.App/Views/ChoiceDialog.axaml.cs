using Avalonia.Controls.Templates;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Branches.App.Localization;

namespace Branches.App.Views;

/// <summary>
/// A dialog with several actions and an optional details list (files or commits).
/// Returns the selected button's index, or -1 on cancellation (Cancel is added automatically; Escape also cancels).
/// </summary>
public partial class ChoiceDialog : Window
{
    internal const int InlineLimit = 8;

    public ChoiceDialog() : this(L.T("dialog.choice"), L.T("dialog.whatDo"), [L.T("common.continue")]) { }

    public ChoiceDialog(string title, string message, IReadOnlyList<string> choices, string? details = null, string? cancelText = null,
        bool danger = false, bool wrapDetails = false)
    {
        InitializeComponent();
        RepositoryTabNavigation.Attach(LongChoices);
        Title = title;
        MessageText.Text = message;
        if (!string.IsNullOrEmpty(details))
        {
            DetailsBox.Text = details;
            DetailsBox.IsVisible = true;
            if (wrapDetails) DetailsBox.TextWrapping = TextWrapping.Wrap;
        }

        // Cancel is on the left, actions on the right; the first (primary) action is last, at the right edge.
        var cancel = new Button { Content = cancelText ?? L.T("common.cancel"), IsCancel = true };
        cancel.Click += (_, _) => Close(-1);
        ButtonsPanel.Children.Add(cancel);
        if (danger) Opened += (_, _) => cancel.Focus();
        if (choices.Count > InlineLimit)
        {
            ChoiceScroll.IsVisible = true;
            LongChoices.ItemTemplate = new FuncDataTemplate<int>((index, _) => CreateButton(index));
            LongChoices.ItemsSource = Enumerable.Range(0, choices.Count).ToArray();
        }
        else
        {
            for (var i = choices.Count - 1; i >= 0; i--) ButtonsPanel.Children.Add(CreateButton(i));
        }
        KeyDown += OnKeyDown;

        Button CreateButton(int index)
        {
            var button = new Button { Content = choices[index], IsDefault = index == 0 && !danger };
            if (choices.Count > InlineLimit)
                button.Content = new TextBlock { Text = choices[index], TextWrapping = TextWrapping.Wrap };
            if (index == 0) button.Classes.Add(danger ? "danger" : "primary");
            button.Click += (_, _) => Close(index);
            return button;
        }
    }

    /// <summary>Shows the dialog and returns the button index; closing the window cancels (-1) rather than choosing the first button.</summary>
    public async Task<int> ChooseAsync(Window owner) => await ShowDialog<int?>(owner) ?? -1;

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        Close(-1);
        e.Handled = true;
    }
}
