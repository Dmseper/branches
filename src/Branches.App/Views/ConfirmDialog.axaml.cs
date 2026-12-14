using Avalonia.Controls;
using Avalonia.Interactivity;
using Branches.App.Localization;

namespace Branches.App.Views;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog() : this(L.T("dialog.confirmation"), L.T("dialog.continue")) { }

    /// <param name="danger">
    /// Irreversible action (hard reset, deletion, discarding changes): red button and icon; Enter does not confirm because
    /// Cancel has focus.
    /// </param>
    public ConfirmDialog(string title, string message, string? confirmText = null, string? cancelText = null,
        bool danger = false, bool focusCancel = false)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText ?? L.T("common.deleteButton");
        CancelButton.Content = cancelText ?? L.T("common.cancel");
        IsDanger = danger;
        if (danger || focusCancel)
        {
            ConfirmButton.IsDefault = false;
            Opened += (_, _) => CancelButton.Focus();
        }
        if (!danger) return;
        DangerIcon.IsVisible = true;
        ConfirmButton.Classes.Remove("primary");
        ConfirmButton.Classes.Add("danger");
    }

    public bool IsDanger { get; }

    private void Confirm_Click(object? sender, RoutedEventArgs e) => Close(true);
    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
