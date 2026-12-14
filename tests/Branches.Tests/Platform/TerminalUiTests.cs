using Avalonia;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Terminal;
using Branches.App.ViewModels;
using Branches.App.Views;
using Iciclecreek.Terminal;

namespace Branches.Tests;

/// <summary>
/// Terminal panel in the window. Layout and keyboard tests use a missing shell unless a real process is needed.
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
    public async Task ClosingWarnsWhileAHiddenTerminalRunsACommandButNotAfterItReturnsToBash()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/bash")) return;
        var root = Directory.CreateDirectory(TestGit.NewRoot("terminal-close")).FullName;
        var (window, vm) = await OpenAsync();
        try
        {
            // Iciclecreek auto-loads its styles once per process, but headless tests recreate Application.
            window.Styles.Add((IStyle)AvaloniaXamlLoader.Load(new Uri("avares://Iciclecreek.Avalonia.Terminal/Themes/Generic.axaml")));
            vm.Terminal.NewTab(new TerminalProfile("bash", TerminalProfileKind.UnixShell, "/bin/bash",
                ["--noprofile", "--norc", "-i"]), root);
            DesignSystemTests.Settle(window);
            var terminal = Assert.Single(window.GetVisualDescendants().OfType<TerminalControl>());
            Assert.NotNull(terminal.Template);
            await Until(() => terminal.IsLive);
            await terminal.SendInputAsync("/bin/sh -c ': > running; read answer'; : > finished\r");
            await Until(() => File.Exists(Path.Combine(root, "running")));
            vm.Terminal.Hide();
            window.Close();
            var warning = Assert.Single(window.OwnedWindows.OfType<ConfirmDialog>());
            Assert.Equal(L.T("terminal.exitTitle"), warning.Title);
            warning.Close(false);
            Assert.True(window.IsVisible);

            await terminal.SendInputAsync("done\r");
            await Until(() => File.Exists(Path.Combine(root, "finished")));
            Assert.True(terminal.IsLive);
            window.Close();
            Assert.False(window.IsVisible);
        }
        finally
        {
            foreach (var dialog in window.OwnedWindows.OfType<ConfirmDialog>().ToList()) dialog.Close(false);
            vm.Terminal.CloseAll();
            if (window.IsVisible) window.Close();
            TestGit.DeleteDirectory(root);
        }

        static async Task Until(Func<bool> condition)
        {
            for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
            Assert.True(condition());
        }
    }

    [AvaloniaTheory]
    [InlineData(false, 1160, 640, 2)]
    [InlineData(true, 760, 480, 1)]
    public async Task NewTabFromProjectStartsAtTheSelectedRoot(bool compact, int width, int height, double scale)
    {
        var root = TestGit.NewRoot("branches-terminal-project");
        var project = Path.Combine(root, "rfs");
        var camel = Path.Combine(project, "camel");
        var robert = Path.Combine(root, "robert");
        Directory.CreateDirectory(Path.Combine(camel, ".git"));
        Directory.CreateDirectory(Path.Combine(robert, ".git"));
        if (OperatingSystem.IsLinux() && File.Exists("/bin/bash"))
        {
            var bash = Path.Combine(root, "bash");
            File.WriteAllText(bash, "#!/bin/sh\nexec /bin/bash --noprofile --norc\n");
            File.SetUnixFileMode(bash, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            TerminalProfileDetector.GetEnvironment = name => name == "SHELL" ? bash : null;
            TerminalProfileDetector.FileExists = path => path == bash;
        }
        var git = new FakeGitService { RootFor = path => path == project ? null : path };
        var vm = new MainWindowViewModel(git, new MemorySettingsService(new AppSettings
        {
            Repositories = [project, robert],
            SelectedRepository = project,
            Appearance = new AppearanceSettings { Compact = compact, ReduceMotion = true }
        }));
        var window = new MainWindow(vm) { Width = width, Height = height };
        window.SetRenderScaling(scale);
        try
        {
            window.Show();
            await vm.InitializeAsync();
            Assert.Equal(camel, Assert.Single(vm.Members).Path);
            window.KeyPress(Key.F12, RawInputModifiers.Alt, PhysicalKey.F12, null);
            DesignSystemTests.Settle(window);

            var panel = window.FindControl<TerminalPanel>("TerminalPanelView")!;
            var plus = panel.FindControl<Button>("NewTabButton")!;
            Click(plus);

            Assert.Equal(2, vm.Terminal.Tabs.Count);
            var shell = vm.Terminal.SelectedTab!.ActivePane.Profile.DisplayName;
            Assert.All(vm.Terminal.Tabs, tab =>
            {
                Assert.Equal(project, tab.ActivePane.Launch.WorkingDirectory);
                Assert.Equal($"{shell}-rfs", tab.Title);
            });
            AssertStartingDirectory(project);

            var profiles = panel.FindControl<Button>("ProfilesButton")!;
            var menu = Assert.IsType<MenuFlyout>(profiles.Flyout);
            Click(profiles);
            Assert.True(menu.IsOpen);
            var member = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, L.T("terminal.newTabIn", "camel")));
            member.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Hide();
            DesignSystemTests.Settle(window);
            var nested = vm.Terminal.SelectedTab!.ActivePane;
            Assert.Equal($"{shell}-camel", nested.Title);
            Assert.Equal(camel, nested.Launch.WorkingDirectory);
            Assert.Contains(camel, nested.Description);

            await vm.SelectRepositoryAsync(vm.Repositories.Single(repo => repo.Path == robert));
            Assert.Equal(robert, vm.SelectedRepository?.Path);
            DesignSystemTests.Settle(window);
            Click(plus);
            Assert.Equal(4, vm.Terminal.Tabs.Count);
            var selected = vm.Terminal.SelectedTab!;
            var keptPane = selected.ActivePane;
            Assert.Equal($"{shell}-robert", selected.Title);
            Assert.Equal(robert, selected.ActivePane.Launch.WorkingDirectory);
            Assert.Equal(project, vm.Terminal.Tabs[0].ActivePane.Folder);
            AssertStartingDirectory(robert);

            var heading = panel.FindControl<TextBlock>("TerminalHeading")!;
            var tabs = panel.FindControl<ListBox>("TerminalTabs")!;
            var tabsScroll = Assert.Single(tabs.GetVisualDescendants().OfType<ScrollViewer>());
            var first = Assert.IsType<ListBoxItem>(tabs.ContainerFromIndex(0));
            var firstTabContentX = first.TranslatePoint(default, panel)!.Value.X + tabsScroll.Offset.X;
            Assert.InRange(Math.Abs(heading.TranslatePoint(default, panel)!.Value.X - firstTabContentX), 0, 1 / scale);
            var toolbar = panel.FindControl<WrapPanel>("TerminalToolbar")!;
            var buttons = toolbar.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).ToArray();
            Assert.Equal(5, buttons.Length);
            foreach (var button in buttons)
            {
                var origin = button.TranslatePoint(default, toolbar)!.Value;
                Assert.InRange(origin.X + button.Bounds.Width, 0, toolbar.Bounds.Width + 1 / scale);
                Assert.InRange(Math.Abs(origin.Y + button.Bounds.Height / 2 - toolbar.Bounds.Height / 2), 0, 1 / scale);
            }
            DesignSnapshots.Save(window, "terminal", $"project-tabs-{width}.png");

            var keptView = Assert.Single(panel.GetVisualDescendants().OfType<TerminalControl>(), view => view.IsEffectivelyVisible);
            Click(panel.FindControl<Button>("SplitRightButton")!);
            Assert.Equal(2, selected.Panes.Count);
            Assert.All(selected.Panes, pane => Assert.Equal(robert, pane.Launch.WorkingDirectory));
            AssertStartingDirectory(robert);
            DesignSnapshots.Save(window, "terminal", $"project-split-{width}.png");

            var closePane = Assert.IsType<Button>(panel.FindControl<Button>("CloseActivePaneButton"));
            Assert.True(closePane.IsEffectivelyVisible);
            Click(closePane);
            Assert.Same(selected, vm.Terminal.SelectedTab);
            Assert.Same(keptPane, Assert.Single(selected.Panes));
            Assert.Same(keptView, Assert.Single(panel.GetVisualDescendants().OfType<TerminalControl>(), view => view.IsEffectivelyVisible));
            Assert.False(closePane.IsEffectivelyVisible);

            var close = Assert.IsType<ListBoxItem>(tabs.ContainerFromIndex(3)).GetVisualDescendants().OfType<Button>().Single();
            close.BringIntoView();
            DesignSystemTests.Settle(window);
            var closeCenter = close.TranslatePoint(new Point(close.Bounds.Width / 2, close.Bounds.Height / 2), window)!.Value;
            var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(closeCenter));
            Assert.Contains(close, hit.GetSelfAndVisualAncestors());
            Click(close);
            Assert.Equal(3, vm.Terminal.Tabs.Count);
            Assert.DoesNotContain(selected, vm.Terminal.Tabs);

            void Click(Button button)
            {
                var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                DesignSystemTests.Settle(window);
            }

            void AssertStartingDirectory(string expected)
            {
                var terminals = panel.GetVisualDescendants().OfType<TerminalControl>().Where(control => control.IsEffectivelyVisible).ToArray();
                Assert.NotEmpty(terminals);
                Assert.All(terminals, terminal => Assert.Equal(expected, terminal.StartingDirectory));
            }
        }
        finally
        {
            vm.Terminal.CloseAll();
            window.Close();
            TestGit.DeleteDirectory(root);
        }
    }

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
