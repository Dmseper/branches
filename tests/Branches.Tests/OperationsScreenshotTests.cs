using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Branches.App.Models;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

/// <summary>M5 screenshots: unfinished operation banner, branch menu, Push, comparison, dialogs. Run only when BRANCHES_SCREENSHOT_DIR is set.</summary>
public sealed class OperationsScreenshotTests
{
    private static readonly string? Directory = Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR");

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

    private static async Task<(MainWindow Window, MainWindowViewModel ViewModel, FakeGitService Git)> OpenAsync(FakeGitService git)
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
        await Task.Delay(100);
        Settle(window);
        return (window, viewModel, git);
    }

    [AvaloniaFact]
    public async Task MainWindow_WithConflictBanner()
    {
        if (Directory is null) return;
        var git = new FakeGitService
        {
            StateFor = path => FakeGitService.DefaultState(path) with { Operation = RepositoryOperation.Rebase },
            ConflictedFiles = ["web/controllers/NewsController.php", "web/web/css/pages/news.css", "README.md"]
        };
        var (window, _, _) = await OpenAsync(git);
        Save(window, "m5-banner.png");
    }

    [AvaloniaFact]
    public async Task MainWindow_BranchMenuWithOperations()
    {
        if (Directory is null) return;
        var git = new FakeGitService();
        var (window, viewModel, _) = await OpenAsync(git);
        var node = FindBranch(viewModel.BranchTree, "feature/one");
        viewModel.SelectedBranch = node;
        Settle(window);
        var menu = window.FindControl<ContextMenu>("BranchMenu")!;
        var tree = window.FindControl<TreeView>("BranchTree")!;
        // Headless does not raise Opening, so set item states with the same method the window calls.
        typeof(MainWindow).GetMethod("UpdateBranchMenuState", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(window, null);
        menu.Open(tree);
        await Task.Delay(100);
        Settle(window);
        Save(window, "m5-branch-menu.png");
    }

    private static BranchNodeViewModel? FindBranch(IEnumerable<BranchNodeViewModel> nodes, string name)
    {
        foreach (var node in nodes)
        {
            if (node.Branch?.Name == name) return node;
            if (FindBranch(node.Children, name) is { } found) return found;
        }
        return null;
    }

    [AvaloniaFact]
    public async Task MainWindow_CommitContextMenu()
    {
        if (Directory is null) return;
        var (window, viewModel, _) = await OpenAsync(new FakeGitService());
        viewModel.Log.SelectedRow = viewModel.Log.Rows[1];
        Settle(window);
        var menu = window.FindControl<ContextMenu>("LogMenu")!;
        var list = window.FindControl<ListBox>("LogList")!;
        typeof(MainWindow).GetMethod("LogMenu_Opening", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(window, [null, new System.ComponentModel.CancelEventArgs()]);
        menu.Open(list);
        await Task.Delay(100);
        Settle(window);
        Save(window, "m6-commit-menu.png");
    }

    [AvaloniaFact]
    public void ChoiceDialog_ResetWithPreview()
    {
        if (Directory is null) return;
        var window = new ChoiceDialog("Сбросить текущую ветку",
            "Сбросить «release_26_20» на 1a2b3c4d «fix: обложка профиля»?\n\n" +
            "Soft — только переместить ветку, изменения останутся в индексе.\n" +
            "Mixed — переместить ветку и очистить индекс, файлы останутся.\n" +
            "Hard — переместить ветку и перезаписать файлы: незакоммиченные изменения пропадут.\n" +
            "Keep — как Hard, но откажет, если затронуты локальные изменения.",
            ["Soft", "Mixed", "Hard", "Keep"],
            "Коммиты, которые покинут ветку (2):\n  9f8e7d6c  feat(RFS-1124): карточки новостей\n  5a4b3c2d  chore: стили виджета\n\nФайлы с незакоммиченными изменениями (1):\n  M web/controllers/NewsController.php");
        window.Show();
        Settle(window);
        Save(window, "m6-reset.png");
    }

    [AvaloniaFact]
    public void TagDialog_Empty()
    {
        if (Directory is null) return;
        var window = new TagDialog("1a2b3c4d «fix: обложка профиля»");
        window.Show();
        Settle(window);
        Save(window, "m6-tag.png");
    }

    [AvaloniaFact]
    public void RevisionFilesWindow_ListsFiles()
    {
        if (Directory is null) return;
        string[] files = ["README.md", "src/Branches.App/App.axaml", "src/Branches.App/Program.cs", "src/Branches.App/Views/MainWindow.axaml", "tests/Branches.Tests/Fakes.cs"];
        var window = new RevisionFilesWindow("1a2b3c4d · fix: обложка профиля", "5 файлов в дереве ревизии; двойной щелчок открывает файл", files, _ => null)
        {
            Width = 720,
            Height = 380
        };
        window.Show();
        Settle(window);
        Save(window, "m6-revision-files.png");
    }

    [AvaloniaTheory]
    [InlineData(1280, 720)]
    [InlineData(1024, 640)]
    [InlineData(780, 500)]
    public async Task MainWindow_AtSmallLogicalSizes(int width, int height)
    {
        if (Directory is null) return;
        var git = new FakeGitService
        {
            StateFor = path => FakeGitService.DefaultState(path) with { Operation = RepositoryOperation.Merge },
            ConflictedFiles = ["web/controllers/NewsController.php", "README.md"]
        };
        var settings = new AppSettings { Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath };
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(settings));
        var window = new MainWindow(viewModel) { Width = width, Height = height };
        window.Show();
        for (var i = 0; i < 300 && viewModel.Log.Rows.Count == 0; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        await Task.Delay(100);
        viewModel.Log.SelectedRow = viewModel.Log.Rows[1];
        for (var i = 0; i < 100 && !viewModel.Details.HasContainingText; i++) { await Task.Delay(20); Settle(window); }
        await Task.Delay(100);
        Settle(window);
        Save(window, $"m7-size-{width}x{height}.png");
    }

    [AvaloniaFact]
    public async Task MainWindow_WelcomeWhenNoRepositories()
    {
        if (Directory is null) return;
        var viewModel = new MainWindowViewModel(new FakeGitService(), new MemorySettingsService(new AppSettings()));
        var window = new MainWindow(viewModel) { Width = 1100, Height = 640 };
        window.Show();
        for (var i = 0; i < 100 && !viewModel.ShowWelcome; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Settle(window);
        Assert.True(viewModel.ShowWelcome);
        Save(window, "m7-welcome.png");
    }

    [AvaloniaFact]
    public void PushDialog_NewBranchWithCommits()
    {
        if (Directory is null) return;
        var commits = Enumerable.Range(1, 6).Select(i => new CommitSummary($"{i}a1b2c3d4e5f60718", $"feat(RFS-{1120 + i}): Изменение номер {i}", i % 2 == 0 ? "Dmitry" : "Борис", new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero).AddHours(-i))).ToList();
        var preview = new PushPreview(["origin", "upstream"], null, null, commits, false);
        var window = new PushDialog(new BranchInfo("feature/news-cards", BranchKind.Local, true), preview);
        window.Show();
        Settle(window);
        Save(window, "m5-push.png");
    }

    [AvaloniaFact]
    public void PushDialog_ForceWarning()
    {
        if (Directory is null) return;
        var preview = new PushPreview(["origin"], "origin", "release_26_20", [new CommitSummary("abcdef0123456789", "fix: правка после rebase", "Dmitry", new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero))], false);
        var window = new PushDialog(new BranchInfo("release_26_20", BranchKind.Local, true, "origin/release_26_20"), preview);
        window.Show();
        window.FindControl<CheckBox>("ForceBox")!.IsChecked = true;
        Settle(window);
        Save(window, "m5-push-force.png");
    }

    [AvaloniaFact]
    public void ChoiceDialog_SmartCheckout()
    {
        if (Directory is null) return;
        var window = new ChoiceDialog("Локальные изменения мешают переключению",
            "Чтобы переключиться на «release_26_20», нужно убрать локальные изменения.\n\nSmart Checkout отложит их, переключит ветку и вернёт изменения обратно. Force Checkout сбросит их безвозвратно.",
            ["Smart Checkout", "Force Checkout"], "web/controllers/NewsController.php\nweb/web/css/pages/news.css");
        window.Show();
        Settle(window);
        Save(window, "m5-smart-checkout.png");
    }

    [AvaloniaFact]
    public async Task CompareWindow_WithCommitsAndFiles()
    {
        if (Directory is null) return;
        var left = new[] { new CommitSummary("1111111111111111", "fix: обложка профиля", "Dmitry", new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero).AddHours(-2)) };
        var right = new[]
        {
            new CommitSummary("2222222222222222", "feat(RFS-1124): карточки новостей", "Dmitry", new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero).AddHours(-5)),
            new CommitSummary("3333333333333333", "chore: стили виджета", "Борис", new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero).AddHours(-8))
        };
        List<ChangedFile> files =
        [
            new(ChangeKind.Modified, "web/controllers/NewsController.php"),
            new(ChangeKind.Added, "web/web/_assets/src/scss/_news.scss"),
            new(ChangeKind.Deleted, "web/web/js/old-feed.js")
        ];
        var viewModel = new CompareViewModel("main ⇄ feature/news", "Коммиты только в одной из веток и файлы, которые изменила «feature/news» после общего предка с «main»",
            left, "Только в main", right, "Только в feature/news", files, "Изменённые файлы", false, _ => null);
        var window = new CompareWindow(viewModel) { Width = 1100, Height = 560 };
        window.Show();
        await Task.Delay(100);
        Settle(window);
        Save(window, "m5-compare.png");
    }

    [AvaloniaFact]
    public async Task CompareWindow_WorkingTreeFilesOnly()
    {
        if (Directory is null) return;
        List<ChangedFile> files = [new(ChangeKind.Modified, "README.md"), new(ChangeKind.Modified, "src/App.cs")];
        var viewModel = new CompareViewModel("Рабочая копия ⇄ main", "Файлы, которые в рабочей копии отличаются от «main»",
            [], "", [], "", files, "Изменённые файлы", false, _ => null, showCommits: false);
        var window = new CompareWindow(viewModel) { Width = 760, Height = 420 };
        window.Show();
        await Task.Delay(100);
        Settle(window);
        Save(window, "m5-worktree-diff.png");
    }

    [AvaloniaFact]
    public void SettingsWindow_WithUpdateOptions()
    {
        if (Directory is null) return;
        var settings = new EditorSettings();
        var editor = new Branches.App.Ide.EditorService(() => settings, () => { }, new Branches.App.Ide.IdeDetector(new EmptyEnvironment()));
        // A duplicate shortcut and typo demonstrate how the window reports settings issues.
        var keys = new Branches.App.Services.KeyBindingMap(new Dictionary<string, string> { ["update"] = "Ctrl+F", ["push"] = "Ctrl+Shift+Banana" });
        var window = new SettingsWindow(new SettingsViewModel(editor, settings, @"C:\work\Wedding-Templates", new OperationSettings { UpdateMode = PullMode.Rebase },
            keys: keys, openSettingsFile: () => { }));
        window.Show();
        Settle(window);
        Save(window, "m5-settings.png");
    }

    private sealed class EmptyEnvironment : Branches.App.Ide.IIdeEnvironment
    {
        public string? Variable(string name) => null;
        public bool FileExists(string path) => false;
        public IReadOnlyList<string> Files(string directory, string pattern) => [];
        public IReadOnlyList<string> Directories(string directory) => [];
        public string? ReadText(string path) => null;
    }
}
