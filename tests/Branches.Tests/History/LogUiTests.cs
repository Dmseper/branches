using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Git.Graph;
using Branches.App.Models;
using Branches.App.ViewModels;
using Branches.App.Views;
using Branches.App.Views.Controls;

namespace Branches.Tests;

/// <summary>Commit log in a real window: row rendering, keyboard, filters, loading more on scroll.</summary>
public sealed class LogUiTests
{
    private static List<CommitInfo> Merge()
    {
        CommitInfo C(string hash, string subject, params string[] parents) =>
            new(hash, parents, "Dmitry", "d@x", new DateTimeOffset(2026, 10, 19, 12, 0, 0, TimeSpan.Zero), [], subject);
        return [C("m", "merge", "a", "f"), C("f", "feature", "base"), C("a", "main", "base"), C("base", "root")];
    }

    private static async Task<(MainWindow Window, MainWindowViewModel ViewModel)> OpenAsync(List<CommitInfo> commits, int pageSize = 1000)
    {
        var git = new FakeGitService { LogCommits = commits };
        var settings = new AppSettings { Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath };
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(settings), logPageSize: pageSize);
        var window = new MainWindow(viewModel) { Width = 1200, Height = 700 };
        window.Show();
        for (var i = 0; i < 300 && viewModel.Log.Rows.Count == 0; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Settle(window);
        return (window, viewModel);
    }

    private static void Settle(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    [AvaloniaFact]
    public async Task UnpushedGraphEdgesAreDashedWithTheSameColorAndThickness()
    {
        var commits = Merge();
        commits[0] = commits[0] with { Publication = CommitPublication.LocalOnly };
        commits[1] = commits[1] with { Publication = CommitPublication.Published };
        var (window, _) = await OpenAsync(commits);
        try
        {
            var labels = window.CommitLogContent.GetVisualDescendants().OfType<TextBlock>().ToList();
            var local = labels.Single(label => label.Text == "merge");
            var published = labels.Single(label => label.Text == "feature");
            Assert.Same(local.Foreground, published.Foreground);
            var cells = window.CommitLogContent.GetVisualDescendants().OfType<GraphCell>().ToList();
            var merge = cells.Single(cell => cell.Row?.Hash == "m");
            Assert.Equal(2, merge.Row!.Segments.Select(segment => segment.Color).Distinct().Count());
            foreach (var segment in merge.Row.Segments)
            {
                Assert.True(segment.IsUnpushed);
                var original = GraphCell.PenFor(segment with { IsUnpushed = false });
                var dashed = GraphCell.PenFor(segment);
                Assert.Same(original.Brush, dashed.Brush);
                Assert.Equal(original.Thickness, dashed.Thickness);
                Assert.Null(original.DashStyle);
                Assert.NotEmpty(Assert.IsAssignableFrom<IEnumerable<double>>(dashed.DashStyle?.Dashes));
            }
            var boundary = cells.Single(cell => cell.Row?.Hash == "f").Row!;
            Assert.Contains(boundary.Segments, segment => segment is { Kind: SegmentKind.ToNode, IsUnpushed: true });
            Assert.Contains(boundary.Segments, segment => segment is { Kind: SegmentKind.FromNode, IsUnpushed: false });
            DesignSnapshots.Save(window, "log", "commit-publication.png");
        }
        finally { window.Close(); }
    }

    /// <summary>During the initial log load, placeholder rows fill the empty space; they disappear when rows arrive.</summary>
    [AvaloniaFact]
    public async Task FirstLoad_ShowsSkeletonRows_UntilCommitsArrive()
    {
        var gate = new TaskCompletionSource();
        var git = new FakeGitService { LogCommits = Merge(), LogGate = gate };
        var settings = new AppSettings { Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath };
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(settings));
        var window = new MainWindow(viewModel) { Width = 1200, Height = 700 };
        window.Show();
        for (var i = 0; i < 300 && !viewModel.Log.IsLoading; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
        Settle(window);

        var skeleton = window.CommitLogContent.FindControl<ItemsControl>("LogSkeleton")!;
        Assert.True(viewModel.Log.ShowSkeleton);
        Assert.True(skeleton.IsEffectivelyVisible);
        Assert.False(viewModel.Log.IsEmpty);
        if (Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR") is { } directory)
        {
#pragma warning disable CS0618
            window.CaptureRenderedFrame()!.Save(Path.Combine(directory, "log-skeleton.png"));
#pragma warning restore CS0618
        }

        gate.SetResult();
        for (var i = 0; i < 300 && viewModel.Log.Rows.Count == 0; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
        Settle(window);
        Assert.False(viewModel.Log.ShowSkeleton);
        Assert.False(skeleton.IsVisible);
        window.Close();
    }

    /// <summary>
    /// The toolbar is the window title bar: on Windows, everything inside an element with the TitleBar role becomes a drag area, and
    /// without the User role, clicking a button would move the window instead of executing the action.
    /// </summary>
    [AvaloniaFact]
    public async Task TitleBarButtons_AreInteractive_NotDragArea()
    {
        var (window, _) = await OpenAsync(Merge());
        var titleBar = window.FindControl<Border>("TitleBar")!;
        Assert.Equal(WindowDecorationsElementRole.TitleBar, Avalonia.Controls.Chrome.WindowDecorationProperties.GetElementRole(titleBar));
        var buttons = titleBar.GetVisualDescendants().OfType<Button>().ToList();
        Assert.True(buttons.Count >= 6);
        Assert.All(buttons, b => Assert.Equal(WindowDecorationsElementRole.User, Avalonia.Controls.Chrome.WindowDecorationProperties.GetElementRole(b)));
        window.Close();
    }

    [AvaloniaFact]
    public async Task FullScreen_IsNotOffered_AndF11KeepsNormalOrMaximizedState()
    {
        var (window, _) = await OpenAsync(Merge());
        Assert.Null(window.FindControl<StackPanel>("FullScreenControls"));
        Assert.True(window.CanMinimize);
        Assert.True(window.CanMaximize);
        // The decoration template draws the window buttons: it has no fullscreen button and reserves no space for one.
        var theme = Assert.IsType<Avalonia.Styling.ControlTheme>(Avalonia.Application.Current!.FindResource(typeof(Avalonia.Controls.Chrome.WindowDrawnDecorations)));
        var template = theme.Setters.OfType<Avalonia.Styling.Setter>().Select(s => s.Value).OfType<Avalonia.Controls.Chrome.IWindowDrawnDecorationsTemplate>().Single();
        var scope = template.Build().NameScope;
        Assert.Null(scope.Find<Button>("PART_FullScreenButton"));
        Assert.Null(scope.Find<Button>("PART_PopoverFullScreenButton"));
        var captions = scope.Find<StackPanel>("PART_OverlayPanel")!.Children.OfType<Button>().ToList();
        Assert.Equal(["PART_MinimizeButton", "PART_MaximizeButton", "PART_CloseButton"], captions.Select(b => b.Name));

        window.KeyPress(Key.F11, RawInputModifiers.None, PhysicalKey.F11, null);
        Assert.Equal(WindowState.Normal, window.WindowState);
        window.WindowState = WindowState.Maximized;
        window.KeyPress(Key.F11, RawInputModifiers.None, PhysicalKey.F11, null);
        Assert.Equal(WindowState.Maximized, window.WindowState);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.Equal(WindowState.Maximized, window.WindowState);
        window.Close();
    }

    private static ListBoxItem FocusRow(MainWindow window, CommitRowViewModel row)
    {
        var viewModel = (MainWindowViewModel)window.DataContext!;
        viewModel.Log.SelectedRow = row;
        Settle(window);
        var item = window.GetVisualDescendants().OfType<ListBoxItem>().Single(i => ReferenceEquals(i.DataContext, row));
        Assert.True(item.Focus());
        return item;
    }

    [AvaloniaFact]
    public async Task Rows_AreRenderedWithGraphCells()
    {
        var (window, viewModel) = await OpenAsync(Merge());

        var cells = window.GetVisualDescendants().OfType<GraphCell>().ToList();

        Assert.Equal(4, viewModel.Log.Rows.Count);
        Assert.Equal(4, cells.Count);
        Assert.All(cells, c => Assert.NotNull(c.Row));
        Assert.Equal(viewModel.Log.Metrics.Width, cells[0].Width);
    }

    [AvaloniaFact]
    public async Task RefLabelsAndSubjects_AreShownInRows()
    {
        var commits = FakeGitService.LinearCommits(3,
            (0, new CommitRef(RefKind.LocalBranch, "main", IsCurrent: true)), (0, new CommitRef(RefKind.RemoteBranch, "origin/main")), (1, new CommitRef(RefKind.Tag, "v1")));
        var (window, _) = await OpenAsync(commits);

        var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();

        Assert.Contains("origin & main", texts);
        Assert.Contains("v1", texts);
        Assert.Contains("commit 0", texts);
    }

    [AvaloniaFact]
    public async Task RightArrow_SelectsParent_LeftArrow_SelectsChild()
    {
        var (window, viewModel) = await OpenAsync(Merge());
        FocusRow(window, viewModel.Log.Rows[0]);

        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        await Task.Delay(50);
        Assert.Equal("a", viewModel.Log.SelectedRow!.Commit.Hash);

        window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
        Assert.Equal("m", viewModel.Log.SelectedRow!.Commit.Hash);
    }

    [AvaloniaFact]
    public async Task DownArrow_MovesSelectionThroughTheList()
    {
        var (window, viewModel) = await OpenAsync(Merge());
        FocusRow(window, viewModel.Log.Rows[0]);

        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);

        Assert.Equal("f", viewModel.Log.SelectedRow!.Commit.Hash);
    }

    [AvaloniaFact]
    public async Task CtrlF_InsideTheLog_OpensProjectSearch()
    {
        var (window, viewModel) = await OpenAsync(Merge());
        FocusRow(window, viewModel.Log.Rows[0]);

        window.KeyPress(Key.F, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control, PhysicalKey.F, "f");

        var dialog = Assert.Single(window.OwnedWindows.OfType<ProjectSearchDialog>());
        dialog.Close();
        window.Close();
    }

    [AvaloniaFact]
    public async Task TypingInTheCommitSearch_UpdatesTheViewModelFilter()
    {
        var (window, viewModel) = await OpenAsync(Merge());

        window.CommitLogContent.FindControl<TextBox>("LogSearchBox")!.Text = "fix";

        Assert.Equal("fix", viewModel.Log.TextFilter);
    }

    [AvaloniaFact]
    public async Task EscapeInTheCommitSearch_ClearsIt()
    {
        var (window, viewModel) = await OpenAsync(Merge());
        var box = window.CommitLogContent.FindControl<TextBox>("LogSearchBox")!;
        box.Text = "fix";
        box.Focus();

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);

        Assert.Equal("", viewModel.Log.TextFilter);
    }

    [AvaloniaFact]
    public async Task BranchChip_AppearsForABranchFilterAndClearsItOnClick()
    {
        var (window, viewModel) = await OpenAsync(Merge());
        var chipText = () => window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        Assert.DoesNotContain("release", chipText());

        viewModel.Log.SetBranchFilter(["refs/heads/release"], "release");
        Settle(window);
        Assert.Contains("release", chipText());

        var chip = window.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Command == viewModel.Log.ClearBranchFilterCommand);
        chip.Command!.Execute(null);
        Settle(window);

        Assert.False(viewModel.Log.HasBranchFilter);
        Assert.DoesNotContain("release", chipText());
    }

    [AvaloniaFact]
    public async Task ScrollingToTheEnd_LoadsTheNextPage()
    {
        var (window, viewModel) = await OpenAsync(FakeGitService.LinearCommits(300), pageSize: 40);
        var scroll = window.CommitLogContent.FindControl<ListBox>("LogList")!.GetVisualDescendants().OfType<ScrollViewer>().First();
        // Pages load with a buffer of about 60 rows ahead, rather than loading the entire log at once.
        for (var i = 0; i < 100; i++)
        {
            Settle(window);
            await Task.Delay(10);
        }
        var beforeScroll = viewModel.Log.Rows.Count;
        Assert.InRange(beforeScroll, 41, 299);

        scroll.Offset = new Vector(0, scroll.Extent.Height);
        for (var i = 0; i < 300 && viewModel.Log.Rows.Count < 300; i++)
        {
            Settle(window);
            scroll.Offset = new Vector(0, scroll.Extent.Height);
            await Task.Delay(10);
        }

        Assert.Equal(300, viewModel.Log.Rows.Count);
        Assert.False(viewModel.Log.HasMore);
    }

    [AvaloniaFact]
    public async Task EmptyRepositoryLog_ShowsAnExplanation()
    {
        var git = new FakeGitService { LogCommits = [] };
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(new AppSettings
        {
            Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath
        }));
        var window = new MainWindow(viewModel) { Width = 1200, Height = 700 };
        window.Show();
        for (var i = 0; i < 100; i++)
        {
            Settle(window);
            if (viewModel.Log.IsEmpty) break;
            await Task.Delay(10);
        }

        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "В репозитории пока нет коммитов");
    }

    [AvaloniaFact]
    public async Task LogFailure_ShowsAToastAndIsRecordedInTheErrorLog()
    {
        var git = new FakeGitService { LogException = new InvalidOperationException("журнал недоступен") };
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(new AppSettings
        {
            Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath
        }));
        var window = new MainWindow(viewModel) { Width = 1200, Height = 700 };
        window.Show();
        for (var i = 0; i < 100 && !viewModel.Log.HasError; i++)
        {
            Settle(window);
            await Task.Delay(10);
        }
        Settle(window);

        var title = window.FindControl<TextBlock>("OperationToastTitle")!;
        Assert.True(title.IsEffectivelyVisible);
        Assert.Equal("журнал недоступен", title.Text);
        Assert.Equal("журнал недоступен", Assert.Single(viewModel.Notifications.Errors).Details);
        window.Close();
    }

    [AvaloniaFact]
    public async Task SelectedCommit_IsSummarisedInTheStatusBar()
    {
        var (window, viewModel) = await OpenAsync(Merge());

        viewModel.Log.SelectedRow = viewModel.Log.Rows[1];
        Settle(window);

        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == viewModel.Log.SelectedSummary && t.Text!.StartsWith("f"));
    }
}
