using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

/// <summary>Commit window with real git: changes tree, checkboxes, committing selected files and hunks, projects, rollback.</summary>
public sealed class CommitPanelTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-commit-panel");

    public void Dispose()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                TestGit.DeleteDirectory(_root);
                return;
            }
            catch (IOException) when (attempt < 40)
            {
                Thread.Sleep(100);
            }
        }
    }

    private static async Task<MainWindowViewModel> OpenAsync(string path)
    {
        var viewModel = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings()));
        await viewModel.InitializeAsync();
        await viewModel.AddRepositoryAsync(path);
        viewModel.ShowCommitPanel();
        await viewModel.CommitPanel.RefreshAsync();
        return viewModel;
    }

    private static ChangeNodeViewModel File(MainWindowViewModel viewModel, string path) =>
        viewModel.CommitPanel.AllFiles.Single(f => f.Change!.Path == path);

    private string Repo(string name = "repo")
    {
        var repo = TestGit.CreateRepository(_root, name);
        TestGit.Run(repo, "config", "core.autocrlf", "false");
        return repo;
    }

    [Fact]
    public async Task Tree_GroupsChanges_NewFilesUncheckedByDefault()
    {
        var repo = Repo();
        System.IO.File.WriteAllText(Path.Combine(repo, "file.txt"), "changed");
        System.IO.File.WriteAllText(Path.Combine(repo, "new.txt"), "new");

        var viewModel = await OpenAsync(repo);
        var panel = viewModel.CommitPanel;

        Assert.Equal(["Изменения", "Неотслеживаемые файлы"], panel.Nodes.Select(n => n.Title));
        Assert.Equal(["1 файл", "1 файл"], panel.Nodes.Select(n => n.CountText));
        Assert.True(panel.Nodes[0].IsBold);
        Assert.False(panel.Nodes[1].IsBold);
        // A single repository has no repository node: files appear directly in the section.
        Assert.All(panel.Nodes, n => Assert.All(n.Children, c => Assert.True(c.IsFile)));
        Assert.True(File(viewModel, "file.txt").IsChecked);
        Assert.False(File(viewModel, "new.txt").IsChecked);
        Assert.Equal(1, panel.SelectedCount);
        Assert.Equal("1 из 2", panel.SelectionText);

        // The section checkbox selects all its files.
        panel.Nodes[1].IsChecked = true;
        Assert.True(File(viewModel, "new.txt").IsChecked);
        Assert.Equal(2, panel.SelectedCount);
    }

    [Fact]
    public async Task Commit_TakesCheckedFiles_ClearsTheMessage_AndRemembersIt()
    {
        var repo = Repo();
        System.IO.File.WriteAllText(Path.Combine(repo, "file.txt"), "changed");
        System.IO.File.WriteAllText(Path.Combine(repo, "new.txt"), "new");
        var viewModel = await OpenAsync(repo);
        var panel = viewModel.CommitPanel;
        File(viewModel, "new.txt").IsChecked = true;
        File(viewModel, "file.txt").IsChecked = false;
        panel.Message = "add new file";

        Assert.True(await viewModel.CommitChangesAsync());

        Assert.Equal("add new file", TestGit.TryRun(repo, "log", "-1", "--format=%s").Stdout.Trim());
        Assert.Equal("new.txt", TestGit.TryRun(repo, "show", "--name-only", "--format=", "HEAD").Stdout.Trim());
        Assert.Equal("", panel.Message);
        Assert.Equal("add new file", panel.RecentMessages[0]);
        Assert.Equal(["file.txt"], panel.AllFiles.Select(f => f.Change!.Path));
        // The log already shows the new commit.
        for (var i = 0; i < 100 && viewModel.Log.Rows.FirstOrDefault()?.Subject != "add new file"; i++) await Task.Delay(20);
        Assert.Equal("add new file", viewModel.Log.Rows[0].Subject);
    }

    [AvaloniaFact]
    public async Task Commit_SelectionSurvivesRefreshForATrackedDeletionAndUntrackedReplacement()
    {
        var repo = Repo();
        TestGit.Run(repo, "rm", "--cached", "file.txt");
        var workingFile = Path.Combine(repo, "file.txt");
        await System.IO.File.WriteAllTextAsync(workingFile, "working replacement");
        var viewModel = await OpenAsync(repo);
        var panel = viewModel.CommitPanel;

        await panel.RefreshAsync();

        var deletion = Assert.Single(panel.AllFiles, file => file.IsDeleted);
        var replacement = Assert.Single(panel.AllFiles, file => file.IsUntracked);
        Assert.True(deletion.IsChecked);
        Assert.False(replacement.IsChecked);
        panel.Message = "tracked deletion only";
        Assert.True(await viewModel.CommitChangesAsync());
        Assert.NotEqual(0, TestGit.TryRun(repo, "cat-file", "-e", "HEAD:file.txt").Exit);
        Assert.Equal("working replacement", await System.IO.File.ReadAllTextAsync(workingFile));
        Assert.True(Assert.Single(panel.AllFiles).IsUntracked);
    }

    [AvaloniaFact]
    public async Task HunkCheckboxesInTheDiff_MakeAPartialCommit()
    {
        var repo = Repo();
        var lines = Enumerable.Range(1, 30).Select(i => $"line {i}").ToList();
        System.IO.File.WriteAllText(Path.Combine(repo, "long.txt"), string.Join("\n", lines) + "\n");
        TestGit.Run(repo, "add", ".");
        TestGit.Run(repo, "commit", "-m", "long");
        lines[1] = "first change";
        lines[26] = "second change";
        System.IO.File.WriteAllText(Path.Combine(repo, "long.txt"), string.Join("\n", lines) + "\n");

        var viewModel = await OpenAsync(repo);
        var file = File(viewModel, "long.txt");
        var diff = viewModel.CreateWorkingDiff(file)!;
        await diff.LoadAsync();
        Assert.True(diff.CanSelectHunks);
        var toggles = diff.SplitRows.Where(r => r.HasToggle).Select(r => r.Toggle!).ToList();
        Assert.Equal(2, toggles.Count);
        Assert.All(toggles, t => Assert.True(t.IsIncluded));

        toggles[0].IsIncluded = false;
        Assert.Null(file.IsChecked);
        viewModel.CommitPanel.Message = "only the second change";
        Assert.True(await viewModel.CommitChangesAsync());

        var committed = TestGit.TryRun(repo, "show", "HEAD:long.txt").Stdout;
        Assert.Contains("second change", committed);
        Assert.DoesNotContain("first change", committed);
        Assert.Contains("first change", System.IO.File.ReadAllText(Path.Combine(repo, "long.txt")));
        Assert.True(File(viewModel, "long.txt").IsChecked);
    }

    [Fact]
    public async Task Project_CommitsInEveryRepositoryWithSelectedFiles()
    {
        var project = Path.Combine(_root, "project");
        var backend = TestGit.CreateRepository(project, "backend");
        var front = TestGit.CreateRepository(project, "front");
        TestGit.CreateRepository(project, "docker");
        System.IO.File.WriteAllText(Path.Combine(backend, "file.txt"), "backend change");
        System.IO.File.WriteAllText(Path.Combine(front, "file.txt"), "front change");

        var viewModel = await OpenAsync(project);
        var panel = viewModel.CommitPanel;
        // As in IDEA: the section is at the top, containing repositories with a color, file count and branch; file paths are relative to the project root.
        var section = Assert.Single(panel.Nodes);
        Assert.Equal("Изменения", section.Title);
        Assert.Equal("2 файла", section.CountText);
        Assert.Equal(["backend", "front"], section.Children.Select(n => n.Title));
        Assert.All(section.Children, r =>
        {
            Assert.True(r.IsRepository);
            Assert.Equal("1 файл", r.CountText);
            Assert.Equal("main", r.Branch);
        });
        Assert.Equal("backend", Assert.Single(section.Children[0].Children).SecondaryText);
        panel.Message = "SVK-1: both sides";

        Assert.True(await viewModel.CommitChangesAsync());

        Assert.Equal("SVK-1: both sides", TestGit.TryRun(backend, "log", "-1", "--format=%s").Stdout.Trim());
        Assert.Equal("SVK-1: both sides", TestGit.TryRun(front, "log", "-1", "--format=%s").Stdout.Trim());
        Assert.Empty(panel.Nodes);
    }

    [Fact]
    public async Task Rollback_RestoresSelectedFilesOnly()
    {
        var repo = Repo();
        System.IO.File.WriteAllText(Path.Combine(repo, "file.txt"), "changed");
        System.IO.File.WriteAllText(Path.Combine(repo, "new.txt"), "new");
        var viewModel = await OpenAsync(repo);

        await viewModel.RollbackChangesAsync([File(viewModel, "file.txt")]);

        Assert.Equal("initial", System.IO.File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.True(System.IO.File.Exists(Path.Combine(repo, "new.txt")));
        Assert.Equal(["new.txt"], viewModel.CommitPanel.AllFiles.Select(f => f.Change!.Path));
    }

    [Fact]
    public async Task Amend_FillsTheLastMessage_AndChangesTheLastCommit()
    {
        var repo = Repo();
        System.IO.File.WriteAllText(Path.Combine(repo, "file.txt"), "changed");
        var viewModel = await OpenAsync(repo);
        var panel = viewModel.CommitPanel;

        panel.Amend = true;
        for (var i = 0; i < 100 && panel.Message.Length == 0; i++) await Task.Delay(10);
        Assert.Equal("initial", panel.Message);
        panel.Message = "initial, amended";
        Assert.True(await viewModel.CommitChangesAsync());

        Assert.Equal("1", TestGit.TryRun(repo, "rev-list", "--count", "HEAD").Stdout.Trim());
        Assert.Equal("initial, amended", TestGit.TryRun(repo, "log", "-1", "--format=%s").Stdout.Trim());
        Assert.False(panel.Amend);
    }

    [AvaloniaFact]
    public async Task CommitKey_OpensThePanel_AndScreenshot()
    {
        var repo = Repo();
        System.IO.File.WriteAllText(Path.Combine(repo, "file.txt"), "changed");
        Directory.CreateDirectory(Path.Combine(repo, "src", "app"));
        System.IO.File.WriteAllText(Path.Combine(repo, "src", "app", "main.ts"), "new");
        var viewModel = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings { Repositories = [repo], SelectedRepository = repo }));
        var window = new MainWindow(viewModel) { Width = 1300, Height = 720 };
        window.Show();
        await viewModel.InitializeAsync();

        window.KeyPress(Avalonia.Input.Key.K, OperatingSystem.IsMacOS() ? Avalonia.Input.RawInputModifiers.Meta : Avalonia.Input.RawInputModifiers.Control, Avalonia.Input.PhysicalKey.K, "k");
        for (var i = 0; i < 100 && viewModel.CommitPanel.AllFiles.Count() < 2; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(20); }

        Assert.True(viewModel.IsCommitShown);
        Assert.True(window.FindControl<CommitPanelView>("CommitPanelView")!.IsEffectivelyVisible);
        Assert.Equal(2, viewModel.CommitPanel.AllFiles.Count());

        if (Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR") is { } directory)
        {
            viewModel.CommitPanel.Message = "feat: карточки новостей";
            for (var i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
#pragma warning disable CS0618
            window.CaptureRenderedFrame()!.Save(Path.Combine(directory, "commit-panel.png"));
#pragma warning restore CS0618
        }

        // Pressing the tool window button again hides the panel.
        viewModel.ToggleLeftPanel(LeftPanelMode.Commit);
        Assert.False(viewModel.BranchesPanelVisible);
        viewModel.ToggleLeftPanel(LeftPanelMode.Branches);
        Assert.True(viewModel.IsBranchesShown);
        window.Close();
    }

    /// <summary>Screenshot of the Commit window in a project with two repositories (only when BRANCHES_SCREENSHOT_DIR is set).</summary>
    [AvaloniaFact]
    [Trait("TestTier", "UiAudit")]
    public async Task Screenshot_ProjectCommitPanel()
    {
        if (Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR") is not { } directory) return;
        var project = Path.Combine(_root, "project");
        var docker = TestGit.CreateRepository(project, "docker");
        var web = TestGit.CreateRepository(project, "web");
        System.IO.File.WriteAllText(Path.Combine(docker, "file.txt"), "docker change");
        System.IO.File.WriteAllText(Path.Combine(web, "file.txt"), "web change");
        System.IO.File.WriteAllText(Path.Combine(docker, "bsr.sql"), "select 1;");
        var viewModel = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings { Repositories = [project], SelectedRepository = project }));
        var window = new MainWindow(viewModel) { Width = 1300, Height = 720 };
        window.Show();
        await viewModel.InitializeAsync();

        viewModel.ToggleLeftPanel(LeftPanelMode.Commit);
        for (var i = 0; i < 100 && viewModel.CommitPanel.AllFiles.Count() < 3; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(20); }
        Assert.Equal(3, viewModel.CommitPanel.AllFiles.Count());
        for (var i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
#pragma warning disable CS0618
        window.CaptureRenderedFrame()!.Save(Path.Combine(directory, "commit-panel-project.png"));
#pragma warning restore CS0618
        window.Close();
    }
}
