using Avalonia;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Branches.App.Models;
using Branches.App.Terminal;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

/// <summary>
/// Terminal panel in the window. The shell is a nonexistent program: these tests check layout and keys rather than a process.
/// Overrides shell discovery, so it does not run in parallel with similar tests.
/// </summary>
[Collection(nameof(PlatformCollection))]
public sealed class TerminalUiTests : IDisposable
{
    public TerminalUiTests()
    {
        TerminalProfileDetector.FindInPath = _ => null;
        TerminalProfileDetector.FileExists = _ => false;
        TerminalProfileDetector.WslDistros = () => [];
        TerminalProfileDetector.GetEnvironment = name => name == "ComSpec" ? "branches-test-missing-shell.exe" : null;
        TerminalProfileDetector.EtcShells = () => [];
    }

    public void Dispose() => TerminalProfileDetector.ResetHooks();

    private static async Task<(MainWindow Window, MainWindowViewModel ViewModel)> OpenAsync()
    {
        var viewModel = new MainWindowViewModel(new FakeGitService(), new MemorySettingsService(new AppSettings
        {
            Repositories = [FakeGitService.RepoPath],
            SelectedRepository = FakeGitService.RepoPath
        }));
        var window = new MainWindow(viewModel);
        window.Show();
        for (var i = 0; i < 300 && viewModel.BranchTree.Count == 0; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return (window, viewModel);
    }

    private static Grid ContentGrid(MainWindow window) => window.FindControl<Grid>("ContentGrid")!;

    [AvaloniaFact]
    public async Task SplitTreeUsesABoundedScrollableViewport()
    {
        var (window, viewModel) = await OpenAsync();
        try
        {
            window.Width = 760; window.Height = 480;
            viewModel.Terminal.Toggle();
            for (var i = 0; i < 7; i++) viewModel.Terminal.Split(Avalonia.Layout.Orientation.Horizontal);
            DesignSystemTests.Settle(window);
            var host = window.FindControl<TerminalPanel>("TerminalPanelView")!;
            var viewport = host.GetVisualDescendants().OfType<ScrollViewer>()
                .FirstOrDefault(s => s.Name == "SplitViewport");
            Assert.NotNull(viewport);
            Assert.True(viewport.Extent.Width > viewport.Viewport.Width);
            Assert.Equal(8, viewModel.Terminal.SelectedTab!.Panes.Count);
            var originalViews = host.GetVisualDescendants().OfType<TerminalPaneView>().ToArray();
            viewModel.Terminal.Split(Avalonia.Layout.Orientation.Vertical);
            DesignSystemTests.Settle(window);
            Assert.All(originalViews, view => Assert.Contains(view, host.GetVisualDescendants().OfType<TerminalPaneView>()));
        }
        finally { viewModel.Terminal.CloseAll(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task ExitedShellActionsAndMessageFitNarrowSplitPanes()
    {
        var (window, vm) = await OpenAsync();
        try
        {
            window.Width = 760; vm.Terminal.Toggle();
            for (var i = 0; i < 6; i++) vm.Terminal.Split(Avalonia.Layout.Orientation.Horizontal);
            foreach (var pane in vm.Terminal.SelectedTab!.Panes) pane.ReportExited(42);
            DesignSystemTests.Settle(window);
            foreach (var view in window.GetVisualDescendants().OfType<TerminalPaneView>())
            foreach (var button in view.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
            {
                var p = button.TranslatePoint(default, view)!.Value;
                Assert.True(p.X >= 0 && p.X + button.Bounds.Width <= view.Bounds.Width + .1 && p.Y + button.Bounds.Height <= view.Bounds.Height + .1,
                    $"{button.Content}: {p} {button.Bounds}; pane {view.Bounds}");
            }
        }
        finally { vm.Terminal.CloseAll(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task OperationBannerToastAndTerminalStayInsideTheMinimumWindow()
    {
        var git = new FakeGitService
        {
            StateFor = path => FakeGitService.DefaultState(path) with { Operation = RepositoryOperation.Merge },
            ConflictedFiles = ["src/very/long/path/file.cs", "README.md"]
        };
        var vm = new MainWindowViewModel(git, new MemorySettingsService(new AppSettings
        { Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath }));
        var window = new MainWindow(vm) { Width = 760, Height = 480 };
        try
        {
            window.Show(); await vm.InitializeAsync(); vm.Terminal.Toggle();
            vm.ReportError(new InvalidOperationException(string.Join(" ", Enumerable.Repeat("Detailed operation failure", 40))));
            DesignSystemTests.Settle(window);
            Assert.True(window.FindControl<Border>("OperationToast")!.IsEffectivelyVisible);
            var content = ContentGrid(window);
            var panel = window.FindControl<TerminalPanel>("TerminalPanelView")!;
            var p = panel.TranslatePoint(default, content)!.Value;
            Assert.True(p.Y >= 0 && p.Y + panel.Bounds.Height <= content.Bounds.Height + 0.1,
                $"terminal {p} {panel.Bounds}; content {content.Bounds}");
            Assert.True(content.Bounds.Height >= 120, content.Bounds.ToString());
        }
        finally { vm.Terminal.CloseAll(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task AltF12_ShowsPanelWithTabAndGivesItHeight_AndHidesItAgain()
    {
        var (window, viewModel) = await OpenAsync();
        var panel = window.FindControl<TerminalPanel>("TerminalPanelView")!;
        Assert.False(panel.IsVisible);

        window.KeyPress(Key.F12, RawInputModifiers.Alt, PhysicalKey.F12, null);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.True(viewModel.Terminal.IsVisible);
        Assert.True(panel.IsVisible);
        Assert.Single(viewModel.Terminal.Tabs);
        Assert.True(ContentGrid(window).RowDefinitions[2].ActualHeight >= TerminalSettings.MinHeight);
        Assert.True(panel.Bounds.Height > 0);
        var branches = window.FindControl<Border>("BranchesPanel")!;
        var details = window.FindControl<Border>("DetailsPanel")!;
        Assert.Equal(branches.TranslatePoint(default, window)!.Value.X, panel.TranslatePoint(default, window)!.Value.X, 1);
        Assert.Equal(details.TranslatePoint(new Point(details.Bounds.Width, 0), window)!.Value.X,
            panel.TranslatePoint(new Point(panel.Bounds.Width, 0), window)!.Value.X, 1);
        DesignSnapshots.Save(window, "alignment", "terminal-card-edges.png");

        window.KeyPress(Key.F12, RawInputModifiers.Alt, PhysicalKey.F12, null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(viewModel.Terminal.IsVisible);
        Assert.False(panel.IsVisible);
        viewModel.Terminal.CloseAll();
    }

    [AvaloniaFact]
    public async Task RailButton_TogglesPanel()
    {
        var (window, viewModel) = await OpenAsync();
        var button = window.FindControl<ToggleButton>("TerminalToolButton")!;

        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.True(viewModel.Terminal.IsVisible);
        Assert.True(window.FindControl<TerminalPanel>("TerminalPanelView")!.IsVisible);
        viewModel.Terminal.CloseAll();
    }

    /// <summary>While the terminal has focus, Branches shortcuts (Ctrl+F for search) are passed to the program running in the terminal.</summary>
    [AvaloniaFact]
    public async Task GlobalShortcuts_DoNotFireWhileTerminalHasFocus()
    {
        var (window, viewModel) = await OpenAsync();
        viewModel.Terminal.Toggle();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var newTab = window.FindControl<TerminalPanel>("TerminalPanelView")!.FindControl<Button>("NewTabButton")!;
        newTab.Focus();

        window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, "f");

        Assert.False(window.BranchTreeContent.FindControl<TextBox>("SearchBox")!.IsFocused);
        Assert.False(window.CommitLogContent.FindControl<TextBox>("LogSearchBox")!.IsFocused);
        viewModel.Terminal.CloseAll();
    }
}
