using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

/// <summary>
/// Saves screenshots of the main window for visual design review.
/// Runs only when BRANCHES_SCREENSHOT_DIR is set; does nothing in a normal test run.
/// </summary>
public sealed class ScreenshotTests
{
    private static readonly string? Directory = Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR");

    [AvaloniaFact]
    public async Task MainWindow_Default()
    {
        if (Directory is null) return;
        var (window, _) = await OpenAsync(1280, 780);
        Save(window, "main-default.png");
    }

    [AvaloniaFact]
    public async Task MainWindow_WithErrorAndSearch()
    {
        if (Directory is null) return;
        var git = new FakeGitService
        {
            CheckoutException = new GitOperationException("Не удалось переключить ветку.", new GitResult(false, "",
                "error: Your local changes to the following files would be overwritten by checkout:\n\tsrc/a.cs\nPlease commit", 1))
        };
        var (window, viewModel) = await OpenAsync(1280, 780, git);
        // The screenshot shows an error banner; otherwise the window would ask about Smart Checkout and wait for an answer the test cannot provide.
        viewModel.LocalChangesPrompt = null;
        viewModel.SearchText = "feature";
        await Task.Delay(400);
        var node = viewModel.BranchTree.SelectMany(n => n.Children).SelectMany(n => n.Children.Prepend(n)).First(n => n.Branch?.Name == "feature/one");
        viewModel.SelectedBranch = node;
        await viewModel.CheckoutBranchAsync(node.Branch!);
        Settle(window);
        Save(window, "main-error-search.png");
    }

    /// <summary>Another accent and compact density: the selection in the Appearance section.</summary>
    [AvaloniaFact]
    public async Task MainWindow_TealAccent_Compact()
    {
        if (Directory is null) return;
        try
        {
            Branches.App.Services.ThemeService.ApplyAccent("teal");
            Branches.App.Services.ThemeService.ApplyDensity(compact: true);
            var (window, viewModel) = await OpenAsync(1280, 780);
            viewModel.Log.SelectedRow = viewModel.Log.Rows[1];
            for (var i = 0; i < 50 && viewModel.Details.Commit is null; i++) { await Task.Delay(10); Settle(window); }
            Settle(window);
            Save(window, "main-teal-compact.png");
        }
        finally
        {
            Branches.App.Services.ThemeService.Apply(new AppearanceSettings());
        }
    }

    [AvaloniaFact]
    public void Settings_Appearance()
    {
        if (Directory is null) return;
        var settings = new SettingsViewModel(new Branches.App.Ide.EditorService(() => new EditorSettings(), () => { }), new EditorSettings(), null);
        settings.AttachAppearance(new AppearanceSettings(), () => { });
        var window = new SettingsWindow(settings) { Height = 560 };
        window.Show();
        for (var i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
        System.IO.Directory.CreateDirectory(Directory!);
#pragma warning disable CS0618
        window.CaptureRenderedFrame()!.Save(Path.Combine(Directory!, "settings-appearance.png"));
#pragma warning restore CS0618
        window.Close();
    }

    [AvaloniaFact]
    public async Task MainWindow_RepositoryFlyoutOpen()
    {
        if (Directory is null) return;
        var (window, _) = await OpenAsync(1280, 780);
        var button = window.FindControl<Avalonia.Controls.Button>("RepoButton")!;
        button.Flyout!.ShowAt(button);
        Settle(window);
        Save(window, "main-repo-flyout.png");
    }

    [AvaloniaFact]
    public async Task MainWindow_BranchMenuOpen()
    {
        if (Directory is null) return;
        var (window, viewModel) = await OpenAsync(1280, 780);
        var node = viewModel.BranchTree.SelectMany(n => n.Children).First(n => n.Branch?.Name == "RFS-1114");
        viewModel.SelectedBranch = node;
        Settle(window);
        var item = window.GetVisualDescendants().OfType<TreeViewItem>().Single(i => ReferenceEquals(i.DataContext, node));
        item.Focus();
        // As the user would do: Enter on the selected branch.
        window.KeyPress(Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Enter, null);
        Settle(window);
        Save(window, "main-branch-menu.png");
    }

    [AvaloniaFact]
    public async Task MainWindow_LogWithSelectionAndFilters()
    {
        if (Directory is null) return;
        var (window, viewModel) = await OpenAsync(1280, 780);
        viewModel.Log.SelectedRow = viewModel.Log.Rows.First(r => r.Subject.StartsWith("Merge branch 'RFS-1125'"));
        viewModel.SelectedBranch = viewModel.BranchTree.SelectMany(n => n.Children).First(n => n.Branch?.Name == "release_26_20");
        viewModel.Log.AuthorFilter = "Dmitry";
        for (var i = 0; i < 100 && viewModel.Log.Rows.Count == 0; i++) await Task.Delay(10);
        await Task.Delay(500);
        Settle(window);
        Save(window, "main-log-filters.png");
    }

    /// <summary>
    /// Two branches, two merges, tags and labels: the main branch runs on the left; RFS-1125 and RFS-1127 branch to the right and merge back.
    /// Children-before-parents order, as in git log --date-order.
    /// </summary>
    private static List<CommitInfo> RealisticHistory()
    {
        var start = new DateTimeOffset(new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc).Date.AddHours(12).AddMinutes(33));
        CommitInfo C(string hash, string subject, string author, int minutesAgo, string[] parents, params CommitRef[] refs) =>
            new(hash, parents, author, "dev@example.invalid", start.AddMinutes(-minutesAgo), refs, subject);

        var commits = new List<CommitInfo>
        {
            C("h01", "feat(RFS-1124): Карточки новостей турнира как на странице команд", "Dmitry", 0, ["h02"],
                new CommitRef(RefKind.Head, "HEAD"), new CommitRef(RefKind.LocalBranch, "release_26_20", true), new CommitRef(RefKind.RemoteBranch, "origin/release_26_20")),
            C("h02", "fix(RFS-1124): Обновление обложек профиля турнира", "Dmitry", 33, ["h03"]),
            C("h03", "fix(RFS-1124): Обновление отображения страниц турниров", "Dmitry", 45, ["h04"]),
            C("h04", "fix(RFS-1125): Скрытие заголовка финала в одной колонке без кубка", "Dmitry", 1400, ["h05"]),
            C("h05", "fix(RFS-1125): Скрытие навигации без прокрутки и адаптивная верстка списка команд", "Dmitry", 1420, ["h06"]),
            C("h06", "Merge branch 'RFS-1125' into 'release_26_20'", "Дмитрий Перепёлкин", 2080, ["h07", "h09"]),
            C("h07", "Merge branch 'RFS-1127' into 'release_26_20'", "Дмитрий Перепёлкин", 2100, ["h08", "h11"]),
            C("h08", "chore(RFS-1125): Повторное обновление merge request", "Dmitry", 2120, ["h10"]),
            C("h09", "fix(RFS-1125): Мобильная сетка в две колонки и скрытие стрелок без прокрутки", "Dmitry", 2140, ["h12"],
                new CommitRef(RefKind.LocalBranch, "RFS-1125"), new CommitRef(RefKind.RemoteBranch, "origin/RFS-1125")),
            C("h10", "fix(RFS-1125): Центрирование сетки в одной и двух колонках", "Dmitry", 2160, ["h13"]),
            C("h11", "chore(RFS-1127): удаление отдельных тестовых скриптов меню", "Dmitry", 3200, ["h14"],
                new CommitRef(RefKind.RemoteBranch, "origin/RFS-1127")),
            C("h12", "feat(RFS-1125): Подпись стадий скрывается у сетки из одной колонки", "Dmitry", 3300, ["h13"]),
            C("h13", "feat(RFS-1125): Шапка турнира и таблица в одном блоке", "Dmitry", 3400, ["h15"]),
            C("h14", "fix(RFS-1127): язык меню и ссылки проектов с параметрами", "Dmitry", 3500, ["h15"]),
            C("h15", "Merge branch 'RFS-1114' into 'master'", "Андрей Гурковский", 5000, ["h16", "h17"],
                new CommitRef(RefKind.Tag, "v26.19")),
            C("h16", "feat(RFS-1104): Фиксы тайтлов новостей и видео", "Борис Неаско", 6000, ["h18"],
                new CommitRef(RefKind.LocalBranch, "master"), new CommitRef(RefKind.RemoteBranch, "origin/master")),
            C("h17", "Rfs 1114", "Дмитрий Перепёлкин", 6100, ["h18"], new CommitRef(RefKind.LocalBranch, "RFS-1114")),
        };
        for (var i = 18; i <= 40; i++)
            commits.Add(C($"h{i}", $"fix(RFS-1{100 + i}): Правка вёрстки блока {i}", i % 3 == 0 ? "Борис Неаско" : "Dmitry", 6200 + i * 90,
                i == 40 ? [] : [$"h{i + 1}"]));
        return commits;
    }

    private static async Task<(MainWindow Window, MainWindowViewModel ViewModel)> OpenAsync(int width, int height, FakeGitService? git = null)
    {
        var state = (string path) => FakeGitService.DefaultState(path,
            new BranchInfo("RFS-1114", BranchKind.Local, Upstream: "origin/RFS-1114", Ahead: 2),
            new BranchInfo("RFS-1125", BranchKind.Local, Upstream: "origin/RFS-1125", Behind: 3),
            new BranchInfo("RFS-1127", BranchKind.Local, Upstream: "origin/RFS-1127", IsGone: true),
            new BranchInfo("release_26_20", BranchKind.Local, WorktreePath: TestPaths.P(@"C:\code\wt")),
            new BranchInfo("origin/RFS-1114", BranchKind.Remote),
            new BranchInfo("origin/release_26_20", BranchKind.Remote));
        git ??= new FakeGitService();
        git.StateFor = state;
        git.LogCommits = RealisticHistory();
        var settings = new AppSettings { Repositories = [FakeGitService.RepoPath, TestPaths.P(@"C:\code\other")], SelectedRepository = FakeGitService.RepoPath };
        settings.Favorites[FakeGitService.RepoPath] = ["Local:main"];
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(settings));
        var window = new MainWindow(viewModel) { Width = width, Height = height };
        window.Show();
        for (var i = 0; i < 300 && viewModel.BranchTree.Count == 0; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Settle(window);
        return (window, viewModel);
    }

    private static void Settle(MainWindow window)
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static void Save(MainWindow window, string fileName)
    {
        System.IO.Directory.CreateDirectory(Directory!);
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
#pragma warning disable CS0618 // The BitmapEncoderOptions overload requires a specific codec; the simple overload is enough for a diagnostic screenshot.
        frame.Save(Path.Combine(Directory!, fileName));
#pragma warning restore CS0618
    }
}
