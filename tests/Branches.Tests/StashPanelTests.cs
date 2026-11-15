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
                TestGit.DeleteDirectory(Path.GetDirectoryName(_root)!);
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
        Assert.Equal("file.txt", Assert.Single(panel.Files).FileName);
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

    [AvaloniaFact]
    public async Task Panel_Screenshot()
    {
        var directory = Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR");
        if (directory is null) return;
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
}
