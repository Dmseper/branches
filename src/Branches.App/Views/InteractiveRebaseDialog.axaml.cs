using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Branches.App.Models;
using Branches.App.ViewModels;

namespace Branches.App.Views;

/// <summary>
/// Interactively Rebase from Here. Returns rebase steps, or null on cancellation. Alt+↑/↓ reorders commits;
/// p, r, e, s, f, and d set the selected row's action, as in a git rebase -i list.
/// </summary>
public partial class InteractiveRebaseDialog : Window
{
    private readonly InteractiveRebaseViewModel _viewModel = null!;

    public InteractiveRebaseDialog() : this(new InteractiveRebaseViewModel([]), "", "") { }

    public InteractiveRebaseDialog(InteractiveRebaseViewModel viewModel, string prompt, string warning)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        PromptText.Text = prompt;
        WarningText.Text = warning;
        WarningText.IsVisible = warning.Length > 0;
        viewModel.PropertyChanged += (_, _) => UpdateStart();
        foreach (var row in viewModel.Rows) row.PropertyChanged += (_, _) => UpdateStart();
        UpdateStart();
        RowsList.AddHandler(KeyDownEvent, OnRowsKeyDown, RoutingStrategies.Tunnel);
        Opened += (_, _) => RowsList.Focus();
    }

    private void UpdateStart() => StartButton.IsEnabled = _viewModel.Error is null && _viewModel.HasChanges;

    private void OnRowsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Up or Key.Down)
        {
            if (e.Key == Key.Up) _viewModel.MoveUpCommand.Execute(null);
            else _viewModel.MoveDownCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None || _viewModel.SelectedRow is not { } row) return;
        RewriteAction? action = e.Key switch
        {
            Key.P => RewriteAction.Pick,
            Key.R => RewriteAction.Reword,
            Key.E => RewriteAction.Edit,
            Key.S => RewriteAction.Squash,
            Key.F => RewriteAction.Fixup,
            Key.D => RewriteAction.Drop,
            _ => null
        };
        if (action is { } chosen)
        {
            row.SetAction(chosen);
            e.Handled = true;
        }
    }

    private void Start_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel.Error is null && _viewModel.HasChanges) Close(_viewModel.Steps());
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
