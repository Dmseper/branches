using Avalonia.Controls;
using Avalonia.Interactivity;
using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Views;

/// <summary>
/// Stash or Shelve: a message (shelf name), plus Include untracked files and Keep staged changes for stash.
/// Returns a <see cref="StashRequest"/>, or null on cancellation.
/// </summary>
public partial class StashDialog : Window
{
    private readonly bool _shelve;

    public StashDialog() : this(shelve: false, "") { }

    public StashDialog(bool shelve, string prompt)
    {
        InitializeComponent();
        _shelve = shelve;
        Title = shelve ? L.T("stash.shelveTitle") : L.T("stash.stashTitle");
        PromptText.Text = prompt;
        PromptText.IsVisible = prompt.Length > 0;
        NameBox.PlaceholderText = shelve ? L.T("stash.shelfNamePlaceholder") : L.T("stash.messagePlaceholder");
        AcceptButton.Content = shelve ? L.T("stash.shelve") : L.T("stash.stash");
        UntrackedBox.IsVisible = !shelve;
        KeepIndexBox.IsVisible = !shelve;
        Opened += (_, _) => NameBox.Focus();
    }

    private void Accept_Click(object? sender, RoutedEventArgs e)
    {
        var name = NameBox.Text?.Trim() ?? "";
        // A shelf needs a name so it can be found later; git generates a stash message itself.
        if (_shelve && name.Length == 0) name = L.T("stash.defaultShelfName");
        Close(new StashRequest(name, UntrackedBox.IsChecked == true, KeepIndexBox.IsChecked == true));
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
