using Avalonia;
using Branches.App.Styles;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Branches.App.Localization;
using Branches.App.Services;
using Branches.App.Terminal;
using Branches.App.ViewModels;
using Iciclecreek.Terminal;

namespace Branches.App.Views;

/// <summary>
/// One on-screen terminal: emulator control with a process, a directory-unavailable banner above, and a process-exited banner below.
/// Created once per terminal and moved between splits (<see cref="BeginReparent"/>), so the shell and its output
/// survive layout rebuilds and tab switches.
/// </summary>
public sealed class TerminalPaneView : Border
{
    private readonly TerminalPaneViewModel _pane;
    private readonly TerminalControl _terminal;
    private readonly Border _notice;
    private readonly Border _exit;
    private readonly TextBlock _exitText = new() { VerticalAlignment = VerticalAlignment.Center };

    public TerminalPaneView(TerminalPaneViewModel pane, double fontSize, Action activated)
    {
        _pane = pane;
        BorderThickness = DesignResources.Get<Thickness>("BorderThin");
        BorderBrush = Brushes.Transparent;
        CornerRadius = DesignResources.Get<CornerRadius>("RadiusSm");
        ClipToBounds = true;

        _terminal = new TerminalControl
        {
            FontFamily = Resource<FontFamily>("MonoFont") ?? FontFamily.Default,
            FontSize = fontSize,
            BufferSize = 10_000,
            Background = Resource<IBrush>("InsetBrush") ?? Brushes.Black,
            Foreground = Resource<IBrush>("TextBrush") ?? Brushes.White,
            SelectionBrush = Resource<IBrush>("SelectionBrush") ?? Brushes.SteelBlue,
            CursorColor = DesignResources.Get<ISolidColorBrush>("AccentBrush").Color,
            CursorStyle = XTerm.Common.CursorStyle.Bar
        };
        _terminal.Bind(TerminalControl.CursorColorProperty, _terminal.GetResourceObservable("SystemAccentColor"));
        ApplyLaunch();
        // The control starts the process when first displayed; process exit is reported from outside the UI thread.
        _terminal.ProcessExited += OnProcessExited;
        _terminal.GotFocus += (_, _) => activated();

        var noticeText = new TextBlock { Text = pane.FolderNotice, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var noticeClose = IconButton("IconX", L.T("terminal.dismiss"));
        _notice = Banner("warning", noticeText, noticeClose);
        _notice.IsVisible = pane.FolderNotice is not null;
        noticeClose.Click += (_, _) => _notice.IsVisible = false;
        DockPanel.SetDock(_notice, Dock.Top);

        var restart = TextButton(L.T("terminal.restart"));
        restart.Click += (_, _) => _pane.Restart();
        var close = TextButton(L.T("terminal.close"));
        close.Click += (_, _) => CloseRequested?.Invoke();
        _exit = Banner("error", _exitText, restart, close);
        _exit.IsVisible = false;
        DockPanel.SetDock(_exit, Dock.Bottom);

        var terminalContent = new Border { Padding = DesignResources.Get<Thickness>("TerminalPadding"), Child = _terminal };
        Child = new DockPanel { Children = { _notice, _exit, terminalContent } };
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => MinimumSizeChanged?.Invoke());

        pane.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TerminalPaneViewModel.ExitCode))
            {
                _exit.IsVisible = pane.HasExited;
                _exitText.Text = pane.ExitMessage;
                MinimumSizeChanged?.Invoke();
            }
            else if (e.PropertyName == nameof(TerminalPaneViewModel.FolderNotice))
            {
                noticeText.Text = pane.FolderNotice;
                _notice.IsVisible = pane.FolderNotice is not null;
                MinimumSizeChanged?.Invoke();
            }
        };
        pane.RestartRequested += Relaunch;
        pane.FocusRequested += () => Dispatcher.UIThread.Post(() => _terminal.Focus(), DispatcherPriority.Input);
    }

    /// <summary>Close button on the process-exited banner.</summary>
    public event Action? CloseRequested;
    internal event Action? MinimumSizeChanged;

    internal bool HasRunningProcesses => !_pane.HasExited && _terminal.IsLive &&
        !TerminalActivity.IsIdleShell(_terminal.Pid, _pane.Launch.Executable);

    internal Size MinimumLayoutSize
    {
        get
        {
            var width = DesignResources.Get<double>("TerminalPaneMinWidth");
            _notice.Measure(new Size(width, double.PositiveInfinity));
            _exit.Measure(new Size(width, double.PositiveInfinity));
            var textArea = Math.Max(DesignResources.Get<double>("TerminalPaneMinHeight"), Math.Ceiling(_terminal.FontSize * 1.5) * 3);
            var padding = DesignResources.Get<Thickness>("TerminalPadding");
            return new Size(width, textArea + (_notice.IsVisible ? _notice.DesiredSize.Height : 0) +
                (_exit.IsVisible ? _exit.DesiredSize.Height : 0) + padding.Top + padding.Bottom + BorderThickness.Top + BorderThickness.Bottom);
        }
    }

    /// <summary>Border highlight indicating the active terminal in a split.</summary>
    public bool IsActive
    {
        set => BorderBrush = value ? Resource<IBrush>("AccentFillBrush") ?? Brushes.Transparent : Brushes.Transparent;
    }

    /// <summary>Call before removing the terminal from the layout; otherwise the control would kill its process on detachment.</summary>
    public void BeginReparent() => _terminal.BeginReparent();

    public void EndReparent() => _terminal.EndReparent();

    /// <summary>The terminal has closed: terminate the process and release emulator resources.</summary>
    public void Shutdown()
    {
        _terminal.ProcessExited -= OnProcessExited;
        try
        {
            if (_terminal.IsLive) _terminal.Kill();
        }
        catch (InvalidOperationException) { }
        _terminal.Dispose();
    }

    private void ApplyLaunch()
    {
        var launch = _pane.Launch;
        _terminal.Process = launch.Executable;
        // Build the Windows argument string ourselves: the library quotes every argument, which prevents wsl.exe from recognizing options.
        _terminal.VerbatimCommandLine = OperatingSystem.IsWindows();
        _terminal.ProcessArgs = OperatingSystem.IsWindows()
            ? launch.Args.Count == 0 ? [] : [launch.WindowsArguments]
            : launch.Args.ToList();
        _terminal.StartingDirectory = launch.WorkingDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    private async void Relaunch()
    {
        _exit.IsVisible = false;
        ApplyLaunch();
        _terminal.ClearScreen();
        try
        {
            await _terminal.LaunchProcess();
        }
        catch (Exception ex)
        {
            AppLog.Write(ex);
            _pane.ExitCode = -1;
        }
        _pane.RequestFocus();
    }

    private void OnProcessExited(object? sender, ProcessExitedEventArgs e) =>
        Dispatcher.UIThread.Post(() => _pane.ReportExited(e.ExitCodeKnown ? e.ExitCode : -1));

    private static T? Resource<T>(string key) =>
        Application.Current?.TryGetResource(key, Application.Current.ActualThemeVariant, out var value) == true && value is T typed ? typed : default;

    private static Border Banner(string kind, TextBlock text, params Button[] buttons)
    {
        var actions = new WrapPanel { Orientation = Orientation.Horizontal };
        actions.Classes.Add("actions");
        foreach (var button in buttons) actions.Children.Add(button);
        text.TextWrapping = TextWrapping.Wrap;
        var banner = new Border { Margin = DesignResources.Get<Thickness>("InsetSmall"), Padding = DesignResources.Get<Thickness>("BannerPadding"),
            Child = new StackPanel { Spacing = DesignResources.Get<double>("GapSmall"), Children = { text, actions } } };
        banner.Classes.Add("banner");
        banner.Classes.Add(kind);
        return banner;
    }

    private static Button TextButton(string text)
    {
        var button = new Button { Content = text };
        button.Classes.Add("flat");
        return button;
    }

    private static Button IconButton(string icon, string tip)
    {
        var path = new Avalonia.Controls.Shapes.Path { Data = Resource<Geometry>(icon) };
        path.Classes.Add("ico");
        var frame = new Viewbox { Child = new Canvas { Width = DesignResources.Get<double>("IconCanvasSize"), Height = DesignResources.Get<double>("IconCanvasSize"), Children = { path } } };
        frame.Classes.Add("iconFrame");
        frame.Classes.Add("small");
        var button = new Button { Content = frame };
        button.Classes.Add("flat");
        button.Classes.Add("icon");
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, tip);
        return button;
    }
}
