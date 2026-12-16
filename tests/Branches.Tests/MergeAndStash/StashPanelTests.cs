using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

/// <summary>Stash/Shelf window through the main model with real git: list, entry files, applying, deleting, shelf.</summary>
public sealed class StashPanelTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-stash-panel");
    private readonly string _repo;

    public StashPanelTests()
    {
        _repo = TestGit.CreateRepository(_root, "repo");
    }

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

    private async Task<MainWindowViewModel> OpenAsync()
    {
        var viewModel = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings()));
        await viewModel.InitializeAsync();
        await viewModel.AddRepositoryAsync(_repo);
        viewModel.ToggleLeftPanel(LeftPanelMode.Stash);
        await viewModel.StashPanel.RefreshAsync();
        return viewModel;
    }

    private void Write(string file, string content) => File.WriteAllText(Path.Combine(_repo, file), content);

    [Fact]
    public async Task SelectedRenameLeavesIndexAndStashIntact()
    {
        TestGit.Run(_repo, "mv", "file.txt", "new.txt");
        var model = await OpenAsync();
        await model.CommitPanel.RefreshAsync();
        var change = Assert.Single(model.CommitPanel.AllFiles);
        var before = TestGit.TryRun(_repo, "status", "--short").Stdout;
        await model.StashChangesAsync(new StashRequest("rename", false, false), [change]);
        Assert.NotEmpty(model.ErrorTitle!);
        Assert.Equal(before, TestGit.TryRun(_repo, "status", "--short").Stdout);
        Assert.Empty(await new GitService().GetStashesAsync(_repo));
    }

    [Fact]
    public async Task UntrackedStashShowsFileAndItsSavedContent()
    {
        Write("extra.txt", "draft");
        var model = await OpenAsync();
        await model.StashChangesAsync(new StashRequest("draft", true, false));
        var panel = model.StashPanel;
        panel.SelectedStash = Assert.Single(panel.Stashes);
        for (var i = 0; i < 200 && panel.Files.Count == 0; i++) await Task.Delay(10);
        var file = Assert.Single(panel.Files);
        Assert.Equal("extra.txt", file.FileName);
        var diff = panel.CreateDiff(file)!;
        await diff.LoadAsync();
        Assert.Contains(diff.UnifiedRows, row => row.LineText == "draft");
    }

    [Fact]
    public async Task StashAll_IsListed_FilesAreShown_AndPopRestoresThem()
    {
        Write("file.txt", "changed");
        var viewModel = await OpenAsync();
        var panel = viewModel.StashPanel;

        await viewModel.StashChangesAsync(new StashRequest("panel stash", false, false));

        var item = Assert.Single(panel.Stashes);
        Assert.Equal("panel stash", item.Title);
        Assert.Contains("main", item.Subtitle);
        Assert.Equal("initial", File.ReadAllText(Path.Combine(_repo, "file.txt")));

        panel.SelectedStash = item;
        for (var i = 0; i < 100 && panel.Files.Count == 0; i++) await Task.Delay(10);
        var selectedFile = Assert.Single(panel.Files);
        Assert.Equal("file.txt", selectedFile.FileName);
        await panel.RefreshAsync();
        Assert.Same(item, panel.SelectedStash);
        Assert.Same(selectedFile, Assert.Single(panel.Files));
        var diff = panel.CreateDiff(panel.Files[0])!;
        await diff.LoadAsync();
        Assert.Contains(diff.UnifiedRows, r => r.LineText == "changed");

        await viewModel.ApplyStashAsync(item, pop: true, restoreIndex: false);
        Assert.Equal("changed", File.ReadAllText(Path.Combine(_repo, "file.txt")));
        Assert.Empty(panel.Stashes);
    }

    [Fact]
    public async Task StashSelectedFiles_FromTheCommitPanel_AndDrop()
    {
        Write("file.txt", "changed");
        Write("other.txt", "other");
        TestGit.Run(_repo, "add", "other.txt");
        var viewModel = await OpenAsync();
        await viewModel.CommitPanel.RefreshAsync();
        var file = viewModel.CommitPanel.AllFiles.Single(f => f.Change!.Path == "file.txt");

        await viewModel.StashChangesAsync(new StashRequest("only file", false, false), [file]);

        Assert.Equal("initial", File.ReadAllText(Path.Combine(_repo, "file.txt")));
        Assert.True(File.Exists(Path.Combine(_repo, "other.txt")));
        Assert.Equal(["other.txt"], viewModel.CommitPanel.AllFiles.Select(f => f.Change!.Path));

        await viewModel.DropStashAsync(viewModel.StashPanel.Stashes.Single());
        Assert.Empty(viewModel.StashPanel.Stashes);
    }

    [Theory]
    [InlineData("apply")]
    [InlineData("pop")]
    [InlineData("drop")]
    [InlineData("branch")]
    public async Task AStashSelectedBeforeATerminalPush_RemainsTheActionTarget(string action)
    {
        Write("file.txt", "selected edits");
        TestGit.Run(_repo, "stash", "push", "-m", "selected stash");
        var viewModel = await OpenAsync();
        var item = Assert.Single(viewModel.StashPanel.Stashes);

        Write("file.txt", "terminal edits");
        TestGit.Run(_repo, "stash", "push", "-m", "terminal stash");

        await RunStashActionAsync(viewModel, item, action);

        Assert.Equal(action == "drop" ? "initial" : "selected edits", File.ReadAllText(Path.Combine(_repo, "file.txt")));
        Assert.Equal(action == "branch" ? "from-stash" : "main", TestGit.TryRun(_repo, "branch", "--show-current").Stdout.Trim());
        Assert.Equal(action == "apply" ? ["terminal stash", "selected stash"] : new[] { "terminal stash" },
            viewModel.StashPanel.Stashes.Select(stash => stash.Title));
    }

    [Theory]
    [InlineData("apply")]
    [InlineData("pop")]
    [InlineData("drop")]
    [InlineData("branch")]
    public async Task AStashRemovedByTheTerminal_DoesNotAffectTheRemainingStash(string action)
    {
        Write("file.txt", "older edits");
        TestGit.Run(_repo, "stash", "push", "-m", "older stash");
        Write("file.txt", "selected edits");
        TestGit.Run(_repo, "stash", "push", "-m", "selected stash");
        var viewModel = await OpenAsync();
        var item = viewModel.StashPanel.Stashes.Single(stash => stash.Title == "selected stash");
        TestGit.Run(_repo, "stash", "drop");

        await RunStashActionAsync(viewModel, item, action);

        Assert.Equal("initial", File.ReadAllText(Path.Combine(_repo, "file.txt")));
        Assert.Equal("main", TestGit.TryRun(_repo, "branch", "--show-current").Stdout.Trim());
        Assert.Equal("older stash", Assert.Single(viewModel.StashPanel.Stashes).Title);
    }

    private static Task RunStashActionAsync(MainWindowViewModel viewModel, StashItemViewModel item, string action) => action switch
    {
        "apply" => viewModel.ApplyStashAsync(item, pop: false, restoreIndex: false),
        "pop" => viewModel.ApplyStashAsync(item, pop: true, restoreIndex: false),
        "drop" => viewModel.DropStashAsync(item),
        "branch" => viewModel.StashToBranchAsync(item, "from-stash"),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    [Fact]
    public async Task Shelve_FromTheCommitPanel_ShowsTheShelf_AndUnshelveReturnsIt()
    {
        Write("file.txt", "to the shelf");
        var viewModel = await OpenAsync();
        await viewModel.CommitPanel.RefreshAsync();

        await viewModel.ShelveAsync("feature idea", viewModel.CommitPanel.AllFiles.ToList());

        var shelf = Assert.Single(viewModel.StashPanel.Shelves);
        Assert.Equal("feature idea", shelf.Title);
        Assert.Empty(viewModel.CommitPanel.AllFiles);
        viewModel.StashPanel.SelectedShelf = shelf;
        for (var i = 0; i < 100 && viewModel.StashPanel.Files.Count == 0; i++) await Task.Delay(10);
        var diff = viewModel.StashPanel.CreateDiff(viewModel.StashPanel.Files[0])!;
        await diff.LoadAsync();
        Assert.Contains(diff.UnifiedRows, r => r.LineText == "to the shelf");

        await viewModel.UnshelveAsync(shelf, remove: true);
        Assert.Equal("to the shelf", File.ReadAllText(Path.Combine(_repo, "file.txt")));
        Assert.Empty(viewModel.StashPanel.Shelves);
    }

    [AvaloniaTheory]
    [InlineData(760, 480)]
    [InlineData(1200, 640)]
    public async Task SmartCheckoutConflict_LeavesAnInspectableRecoveryShelf(int width, int height)
    {
        TestGit.Run(_repo, "switch", "-c", "topic");
        Write("file.txt", "topic version\n");
        TestGit.Run(_repo, "commit", "-am", "topic change");
        TestGit.Run(_repo, "switch", "main");
        Write("file.txt", "local draft\n");
        var viewModel = new MainWindowViewModel(new GitService(),
            new MemorySettingsService(new AppSettings { Repositories = [_repo], SelectedRepository = _repo }));
        var window = new MainWindow(viewModel) { Width = width, Height = height };
        window.Show();
        try
        {
            await viewModel.InitializeAsync();
            viewModel.LocalChangesPrompt = _ => Task.FromResult(LocalChangesChoice.Smart);
            await viewModel.CheckoutBranchAsync(new BranchInfo("topic", BranchKind.Local, Repository: _repo));

            Assert.Equal("topic", viewModel.CurrentBranchName);
            Assert.True(viewModel.HasError);
            viewModel.ToggleLeftPanel(LeftPanelMode.Stash);
            await viewModel.StashPanel.RefreshAsync();
            var shelf = Assert.Single(viewModel.StashPanel.Shelves);
            Assert.Contains(shelf.Title, viewModel.ErrorDetails);
            viewModel.StashPanel.SelectedShelf = shelf;
            for (var i = 0; i < 100 && viewModel.StashPanel.Files.Count == 0; i++) await Task.Delay(10);
            var diff = viewModel.StashPanel.CreateDiff(Assert.Single(viewModel.StashPanel.Files))!;
            await diff.LoadAsync();
            Assert.Contains(diff.UnifiedRows, row => row.LineText == "local draft");
            Assert.Empty(viewModel.StashPanel.Stashes);

            if (Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR") is { } directory)
            {
                Directory.CreateDirectory(directory);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
#pragma warning disable CS0618
                window.CaptureRenderedFrame()!.Save(Path.Combine(directory, $"smart-checkout-recovery-{width}x{height}.png"));
#pragma warning restore CS0618
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    [Trait("TestTier", "UiAudit")]
    public async Task Panel_Screenshot()
    {
        var directory = Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR");
        Assert.SkipWhen(directory is null, "Set BRANCHES_SCREENSHOT_DIR to capture the stash panel.");
        Write("file.txt", "one");
        TestGit.Run(_repo, "stash", "push", "-m", "SVK-362: half-done cards");
        Write("file.txt", "two");
        TestGit.Run(_repo, "stash", "push", "-m", "experiment with colors");
        var viewModel = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings { Repositories = [_repo], SelectedRepository = _repo }));
        var window = new MainWindow(viewModel) { Width = 1200, Height = 640 };
        window.Show();
        await viewModel.InitializeAsync();
        Write("file.txt", "three");
        await viewModel.CommitPanel.RefreshAsync();
        await viewModel.ShelveAsync("idea for later", viewModel.CommitPanel.AllFiles.ToList());
        viewModel.ToggleLeftPanel(LeftPanelMode.Stash);
        await viewModel.StashPanel.RefreshAsync();
        viewModel.StashPanel.SelectedStash = viewModel.StashPanel.Stashes[0];
        for (var i = 0; i < 50; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
        window.UpdateLayout();
#pragma warning disable CS0618
        window.CaptureRenderedFrame()!.Save(Path.Combine(directory, "stash-panel.png"));
#pragma warning restore CS0618
        window.Close();
    }

    [Fact]
    public async Task ShelvingGroupsIdenticallyNamedFilesByRepositoryAndIgnoresSectionRows()
    {
        var other = TestGit.CreateRepository(_root, "other");
        Write("file.txt", "first edit");
        File.WriteAllText(Path.Combine(other, "file.txt"), "second edit");
        var settings = new AppSettings { Repositories = [_root], SelectedRepository = _root };
        var model = new MainWindowViewModel(new GitService(), new MemorySettingsService(settings));
        await model.InitializeAsync();
        await model.CommitPanel.RefreshAsync();
        var panel = model.CommitPanel;
        Assert.Equal(2, panel.AllFiles.Count());

        await model.ShelveAsync("both", [.. panel.Nodes, .. panel.AllFiles]);

        var shelves = model.StashPanel.Shelves.ToArray();
        Assert.Equal(2, shelves.Length);
        Assert.Empty(panel.AllFiles);
        foreach (var shelf in shelves) await model.UnshelveAsync(shelf, remove: true);
        Assert.Equal("first edit", File.ReadAllText(Path.Combine(_repo, "file.txt")));
        Assert.Equal("second edit", File.ReadAllText(Path.Combine(other, "file.txt")));
    }
}
