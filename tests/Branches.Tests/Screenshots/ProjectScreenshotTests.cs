using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

/// <summary>
/// M9 screenshots of a multi-repository project. Run only when BRANCHES_SCREENSHOT_DIR is set; the project folder is
/// BRANCHES_PROJECT_DIR (a real project, read-only) or a temporary folder containing three repositories.
/// </summary>
[Collection(nameof(LanguageCollection))]
[Trait("TestTier", "UiAudit")]
public sealed class ProjectScreenshotTests : IDisposable
{
    private static readonly string? Directory = Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR");
    private static readonly string? RealProject = Environment.GetEnvironmentVariable("BRANCHES_PROJECT_DIR");
    private readonly string _root = TestGit.NewRoot("branches-project-shots");

    public void Dispose()
    {
        Branches.App.Localization.L.SetLanguage("ru");
        try { TestGit.DeleteDirectory(_root); }
        catch (IOException) { }
    }

    private string ProjectFolder()
    {
        if (RealProject is not null) return RealProject;
        var project = Path.Combine(_root, "svk-nuxt");
        foreach (var name in new[] { "svk-digital-backend", "svk-digital-docker", "vue" })
        {
            var repo = TestGit.CreateRepository(project, name);
            TestGit.Commit(repo, $"{name}: первая задача", "Dmitry", new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc).AddHours(-5), "a.txt", "a");
            if (name != "svk-digital-docker")
            {
                TestGit.Run(repo, "switch", "-c", "SVK-362");
                TestGit.Commit(repo, $"{name}: SVK-362 карточки", "Dmitry", new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc).AddHours(-2), "b.txt", "b");
            }
            if (name == "vue")
            {
                TestGit.Run(repo, "branch", "dev", "main");
                TestGit.Run(repo, "branch", "fix/frontend-stability", "main");
            }
        }
        return project;
    }

    private static void Settle(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static void Save(Window window, string fileName)
    {
        System.IO.Directory.CreateDirectory(Directory!);
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
#pragma warning disable CS0618
        frame.Save(Path.Combine(Directory!, fileName));
#pragma warning restore CS0618
    }

    private async Task<(MainWindow Window, MainWindowViewModel ViewModel)> OpenAsync(bool groupByRepository = false)
    {
        var folder = ProjectFolder();
        var settings = new AppSettings { Repositories = [folder], SelectedRepository = folder, Layout = new LayoutSettings { GroupByRepository = groupByRepository } };
        var viewModel = new MainWindowViewModel(new GitService(), new MemorySettingsService(settings));
        var window = new MainWindow(viewModel) { Width = 1400, Height = 820 };
        window.Show();
        for (var i = 0; i < 600 && (viewModel.Log.Rows.Count == 0 || viewModel.BranchTree.Count == 0); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        await Task.Delay(200);
        Settle(window);
        return (window, viewModel);
    }

    [AvaloniaFact]
    public async Task Project_TreeAndLog()
    {
        if (Directory is null) return;
        var (window, viewModel) = await OpenAsync();
        Assert.True(viewModel.IsMultiRepository);
        Save(window, "m9-project.png");
    }

    [AvaloniaFact]
    public async Task Project_GroupedByRepository()
    {
        if (Directory is null) return;
        var (window, viewModel) = await OpenAsync(groupByRepository: true);
        Save(window, "m9-project-grouped.png");

        viewModel.LogRepositoryColumnExpanded = true;
        Settle(window);
        Save(window, "m9-log-repository-column.png");
    }

    [AvaloniaFact]
    public async Task Project_BranchWidget_AndRepositorySubmenu()
    {
        if (Directory is null) return;
        var (window, viewModel) = await OpenAsync();
        typeof(MainWindow).GetMethod("OpenBranchWidget", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(window, null);
        for (var i = 0; i < 50; i++) { Settle(window); await Task.Delay(20); }
        var popup = window.FindControl<Popup>("BranchWidgetPopup")!;
        Assert.True(popup.IsOpen);
        var widget = window.FindControl<BranchWidget>("BranchWidgetView")!;
        SaveTopLevel(widget, "m9-widget.png");

        var repository = widget.RootItems.First(i => i.Kind == WidgetItemKind.Repository);
        var list = widget.FindControl<ListBox>("RootList")!;
        list.SelectedItem = repository;
        list.Focus();
        widget.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Right });
        for (var i = 0; i < 20; i++) { Settle(window); await Task.Delay(20); }
        SaveTopLevel(widget, "m9-widget-repository.png");
    }

    /// <summary>Window and widget in other languages: verify that translations fit and Chinese characters render.</summary>
    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("zh")]
    public async Task Project_InOtherLanguages(string language)
    {
        if (Directory is null) return;
        Branches.App.Localization.L.SetLanguage(language);
        var (window, _) = await OpenAsync();
        Save(window, $"m10-{language}.png");

        typeof(MainWindow).GetMethod("OpenBranchWidget", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(window, null);
        for (var i = 0; i < 50; i++) { Settle(window); await Task.Delay(20); }
        SaveTopLevel(window.FindControl<BranchWidget>("BranchWidgetView")!, $"m10-{language}-widget.png");
    }

    /// <summary>The widget lives in a popup: capture its top level (in headless mode this may be the window itself).</summary>
    private static void SaveTopLevel(Control control, string fileName)
    {
        var top = TopLevel.GetTopLevel(control)!;
        System.IO.Directory.CreateDirectory(Directory!);
        var frame = top.CaptureRenderedFrame();
        Assert.NotNull(frame);
#pragma warning disable CS0618
        frame.Save(Path.Combine(Directory!, fileName));
#pragma warning restore CS0618
    }
}
