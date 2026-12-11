using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.App.Views;

/// <summary>Embedded terminal in the bottom panel: height, tool window bar button, keyboard shortcuts, and exiting with live processes.</summary>
public partial class MainWindow
{
    /// <summary>Always reserve space above the terminal for the log and panels.</summary>
    private const double MinContentHeight = 220;
    private const double MinQuestionContentHeight = 260;

    private bool _terminalExitConfirmed;

    private void WireTerminal()
    {
        TerminalPanelView.Attach(_viewModel);
        _viewModel.Terminal.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TerminalPanelViewModel.IsVisible) or nameof(TerminalPanelViewModel.Height)) ApplyTerminalLayout();
        };
        SizeChanged += (_, _) => ApplyTerminalLayout();
        ContentGrid.SizeChanged += (_, _) => ApplyTerminalLayout();
        Closing += OnClosingWithTerminals;
        Closed += (_, _) => _viewModel.Terminal.CloseAll();
        ApplyTerminalLayout();
    }

    private void ApplyTerminalLayout()
    {
        var visible = _viewModel.Terminal.IsVisible;
        TerminalPanelView.IsVisible = visible;
        TerminalSplitter.IsVisible = visible;
        var row = ContentGrid.RowDefinitions[2];
        if (!visible)
        {
            row.MinHeight = 0;
            row.Height = new GridLength(0);
            return;
        }
        // Layout is recalculated after banners/density resize the content, without overwriting saved preferences.
        var available = Math.Max(0, ContentGrid.Bounds.Height - TerminalSplitter.Bounds.Height);
        var reserved = _viewModel.IsQuestionsMode || MainQuestions.IsVisible
            ? Math.Min(MinQuestionContentHeight, Math.Max(0, available - TerminalSettings.MinHeight))
            : Math.Min(MinContentHeight, available / 3);
        var height = Math.Clamp(_viewModel.Terminal.Height, 0, Math.Max(0, available - reserved));
        row.MinHeight = 0;
        row.Height = new GridLength(height);
    }

    private void TerminalSplitter_DragCompleted(object? sender, Avalonia.Input.VectorEventArgs e)
    {
        var height = ContentGrid.RowDefinitions[2].ActualHeight;
        if (height > 0) _viewModel.Terminal.Height = height;
    }

    private void TerminalTool_Click(object? sender, RoutedEventArgs e) => _viewModel.Terminal.Toggle();

    /// <summary>Open in Terminal: a new embedded terminal tab in the repository directory.</summary>
    private void OpenInTerminal_Click(object? sender, RoutedEventArgs e) => Guard(() =>
    {
        RepoButton.Flyout?.Hide();
        if (_viewModel.SelectedRepository is { } repo) _viewModel.Terminal.NewTab(folder: repo.Path);
    });

    private void OpenInExternalTerminal_Click(object? sender, RoutedEventArgs e) =>
        Guard(() => { if (_viewModel.SelectedRepository is { } repo) ShellLauncher.OpenInTerminal(repo.Path); });

    /// <summary>Keyboard focus inside the terminal: all keys go there except commands for the terminal itself.</summary>
    private bool TerminalHasFocus => TerminalPanelView.IsKeyboardFocusWithin;

    private bool RunTerminalCommand(string command)
    {
        var terminal = _viewModel.Terminal;
        switch (command)
        {
            case KeyCommand.ToggleTerminal:
                terminal.Toggle();
                return true;
            case KeyCommand.NewTerminalTab:
                terminal.NewTab().RequestFocus();
                return true;
            case KeyCommand.SplitTerminalRight when terminal.IsVisible:
                terminal.Split(Orientation.Horizontal)?.RequestFocus();
                return true;
            case KeyCommand.SplitTerminalDown when terminal.IsVisible:
                terminal.Split(Orientation.Vertical)?.RequestFocus();
                return true;
            case KeyCommand.CloseTerminal when TerminalHasFocus:
                terminal.CloseActivePane();
                return true;
            case KeyCommand.NextTerminal when terminal.IsVisible:
                terminal.FocusNextPane();
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Closing the window (without hiding it in the tray) while shells are running asks for confirmation: they will exit too.
    /// Exiting from the tray menu and Windows shutdown do not ask.
    /// </summary>
    private async void OnClosingWithTerminals(object? sender, WindowClosingEventArgs e)
    {
        if (e.Cancel || _terminalExitConfirmed || e.CloseReason != WindowCloseReason.WindowClosing || !_viewModel.Terminal.HasRunningProcesses) return;
        e.Cancel = true;
        var confirmed = await new ConfirmDialog(L.T("terminal.exitTitle"), L.T("terminal.exitMessage"), L.T("terminal.exitConfirm"), danger: true)
            .ShowDialog<bool>(this);
        if (!confirmed) return;
        _terminalExitConfirmed = true;
        Close();
    }
}
