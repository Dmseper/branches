using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

/// <summary>M3 screenshots: changed files panel and diff window. Runs only when BRANCHES_SCREENSHOT_DIR is set.</summary>
[Trait("TestTier", "UiAudit")]
public sealed class DetailsScreenshotTests
{
    private static readonly string? Directory = Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR");

    private static List<ChangedFile> RealisticFiles() =>
    [
        new(ChangeKind.Modified, "web/controllers/NewsController.php"),
        new(ChangeKind.Modified, "web/modules/tournament/views/news/index.php"),
        new(ChangeKind.Added, "web/web/_assets/src/scss/_news.scss"),
        new(ChangeKind.Modified, "web/web/css/pages/news.css"),
        new(ChangeKind.Deleted, "web/web/js/widgets/news/old-feed.js"),
        new(ChangeKind.Renamed, "web/web/js/widgets/news/feed.js", "web/web/js/widgets/news/feed-legacy.js", 91),
        new(ChangeKind.Added, "web/widgets/views/news/_news-alt.php"),
        new(ChangeKind.Modified, "web/widgets/views/news/news.php"),
        new(ChangeKind.Modified, "README.md")
    ];

    private static CommitDetails DetailsFor(string hash, int parentIndex, int parents = 1) => new(
        hash, Enumerable.Range(1, parents).Select(i => $"{i}f0e0d0c0b0a09080").ToList(),
        "feat(RFS-1124): Карточки новостей турнира как на странице команд",
        "Карточки новостей турнира теперь выглядят так же, как на странице команд:\n- единая сетка в две колонки;\n- обложка 814×366 вместо обрезки 870×295.\n\nОбновлены стили и шаблоны виджета новостей.",
        "Dmitry", "perepelkin@example.invalid", new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero).AddMinutes(-20),
        "Дмитрий Перепёлкин", "perepelkin@example.invalid", new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero).AddMinutes(-20), RealisticFiles(), parentIndex);

    private static async Task<(MainWindow Window, MainWindowViewModel ViewModel)> OpenAsync(FakeGitService git)
    {
        var settings = new AppSettings { Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath };
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(settings));
        var window = new MainWindow(viewModel) { Width = 1360, Height = 780 };
        window.Show();
        for (var i = 0; i < 300 && viewModel.Log.Rows.Count == 0; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Settle(window);
        return (window, viewModel);
    }

    private static FakeGitService NewGit(int parents = 1)
    {
        var commits = new List<CommitInfo>
        {
            new("h01", parents == 2 ? ["h02", "h09"] : ["h02"], "Dmitry", "d@x", new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero).AddMinutes(-20),
                [new CommitRef(RefKind.Head, "HEAD"), new CommitRef(RefKind.LocalBranch, "release_26_20", true), new CommitRef(RefKind.RemoteBranch, "origin/release_26_20")],
                "feat(RFS-1124): Карточки новостей турнира как на странице команд"),
            new("h02", ["h03"], "Dmitry", "d@x", new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero).AddMinutes(-90), [], "fix(RFS-1124): Обновление обложек профиля турнира"),
            new("h09", ["h03"], "Борис", "b@x", new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero).AddMinutes(-120), [new CommitRef(RefKind.LocalBranch, "RFS-1125")], "fix(RFS-1125): Мобильная сетка"),
            new("h03", [], "Dmitry", "d@x", new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero).AddMinutes(-200), [], "chore: initial")
        };
        return new FakeGitService
        {
            LogCommits = commits,
            DetailsFor = (hash, parent) => DetailsFor(hash, parent, parents) with { Parents = commits.First(c => c.Hash == hash).Parents },
            ContainingRefs = ["HEAD", "release_26_20", "origin/release_26_20"],
            StateFor = path => FakeGitService.DefaultState(path)
        };
    }

    private static DiffDocument RealisticDiff() => new(false,
    [
        new DiffHunk("@@ -12,9 +12,11 @@ class NewsController extends Controller", 12, 12,
        [
            new DiffLine(DiffLineKind.Context, 12, 12, "    public function actionIndex()"),
            new DiffLine(DiffLineKind.Context, 13, 13, "    {"),
            new DiffLine(DiffLineKind.Removed, 14, null, "        $news = News::find()->limit(10)->all();"),
            new DiffLine(DiffLineKind.Removed, 15, null, "        $cover = '870x295';"),
            new DiffLine(DiffLineKind.Added, null, 14, "        $news = News::find()"),
            new DiffLine(DiffLineKind.Added, null, 15, "            ->where(['tournament_id' => $id])"),
            new DiffLine(DiffLineKind.Added, null, 16, "            ->limit(10)->all();"),
            new DiffLine(DiffLineKind.Added, null, 17, "        $cover = '814x366';"),
            new DiffLine(DiffLineKind.Context, 16, 18, ""),
            new DiffLine(DiffLineKind.Context, 17, 19, "        return $this->render('index', ['news' => $news]);"),
            new DiffLine(DiffLineKind.Context, 18, 20, "    }")
        ]),
        new DiffHunk("@@ -40,4 +42,4 @@", 40, 42,
        [
            new DiffLine(DiffLineKind.Context, 40, 42, "    private function cover($item)"),
            new DiffLine(DiffLineKind.Removed, 41, null, "        return $item->cover ?: '/img/stub-870.png';"),
            new DiffLine(DiffLineKind.Added, null, 43, "        return $item->cover ?: '/img/stub-814.png';"),
            new DiffLine(DiffLineKind.Context, 42, 44, "    }")
        ])
    ]);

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

    [AvaloniaFact]
    public async Task MainWindow_WithChangedFilesAndCommitInfo()
    {
        if (Directory is null) return;
        var (window, viewModel) = await OpenAsync(NewGit());
        viewModel.Log.SelectedRow = viewModel.Log.Rows[0];
        for (var i = 0; i < 100 && !viewModel.Details.HasContainingText; i++) { await Task.Delay(20); Settle(window); }
        await Task.Delay(300);
        Settle(window);
        Save(window, "m3-details.png");
    }

    [AvaloniaFact]
    public async Task MainWindow_MergeCommitWithParentChoice_AndFlatList()
    {
        if (Directory is null) return;
        var (window, viewModel) = await OpenAsync(NewGit(parents: 2));
        viewModel.Details.FlatFiles = true;
        viewModel.Log.SelectedRow = viewModel.Log.Rows[0];
        for (var i = 0; i < 100 && !viewModel.Details.HasContainingText; i++) { await Task.Delay(20); Settle(window); }
        await Task.Delay(300);
        Settle(window);
        Save(window, "m3-details-merge-flat.png");
    }

    [AvaloniaFact]
    public async Task MainWindow_SeveralCommitsSelected()
    {
        if (Directory is null) return;
        var (window, viewModel) = await OpenAsync(NewGit());
        viewModel.Log.SetSelection(viewModel.Log.Rows.Take(3));
        for (var i = 0; i < 100 && viewModel.Details.RangeCommits.Count == 0; i++) { await Task.Delay(20); Settle(window); }
        await Task.Delay(300);
        Settle(window);
        Save(window, "m3-range.png");
    }

    [AvaloniaFact]
    public async Task DiffWindow_SideBySide()
    {
        if (Directory is null) return;
        await SaveDiff(sideBySide: true, "m3-diff-side-by-side.png");
    }

    [AvaloniaFact]
    public async Task DiffWindow_Unified()
    {
        if (Directory is null) return;
        await SaveDiff(sideBySide: false, "m3-diff-unified.png");
    }

    [AvaloniaFact]
    public async Task FileViewWindow_ShowsTheFileAtARevision()
    {
        if (Directory is null) return;
        string[] code =
        [
            "<?php",
            "",
            "namespace app\\controllers;",
            "",
            "/**",
            " * Новости турнира.",
            " */",
            "class NewsController extends Controller",
            "{",
            "    // Список карточек",
            "    public function actionIndex($id = 10)",
            "    {",
            "        $news = News::find()->where(['tournament_id' => $id])->all();",
            "        return $this->render('index', ['news' => $news]);",
            "    }",
            "}"
        ];
        var git = new FakeGitService { FileContentFor = (_, _) => new FileContent(false, false, code) };
        var view = new FileViewViewModel(git, FakeGitService.RepoPath, "abc1234", new ChangedFile(ChangeKind.Modified, "web/controllers/NewsController.php"), false, 0,
            "ba79f1eb · feat(RFS-1124): Карточки новостей турнира");
        var window = new FileViewWindow(view) { Width = 1000, Height = 460 };
        window.Show();
        for (var i = 0; i < 100 && view.Content is null; i++) { await Task.Delay(20); Settle(window); }
        await Task.Delay(200);
        Settle(window);
        Save(window, "m3-file-view.png");
    }

    [AvaloniaFact]
    public async Task DiffWindow_WithWhitespaceShown()
    {
        if (Directory is null) return;
        await SaveDiff(sideBySide: true, "m3-diff-whitespace.png", showWhitespace: true);
    }

    private static async Task SaveDiff(bool sideBySide, string file, bool showWhitespace = false)
    {
        var git = new FakeGitService { DiffFor = _ => RealisticDiff() };
        var request = new DiffRequest("h01", new ChangedFile(ChangeKind.Modified, "web/controllers/NewsController.php"));
        var viewModel = new DiffViewModel(git, FakeGitService.RepoPath, request, "ba79f1eb · feat(RFS-1124): Карточки новостей турнира как на странице команд")
        {
            SideBySide = sideBySide,
            ShowWhitespace = showWhitespace
        };
        var window = new DiffWindow(viewModel) { Width = 1240, Height = 560 };
        window.Show();
        for (var i = 0; i < 100 && viewModel.Document is null; i++) { await Task.Delay(20); Settle(window); }
        viewModel.NextChange();
        await Task.Delay(200);
        Settle(window);
        Save(window, file);
    }
}
