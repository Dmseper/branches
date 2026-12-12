using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.Tests;

public sealed class ProjectFilesViewModelTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("files-vm");
    public void Dispose() => TestGit.DeleteDirectory(_root);

    [Fact]
    public async Task TreeReadsOnlyExpandedFolders_AndClearingSearchRestoresSelection()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src", "deep"));
        File.WriteAllText(Path.Combine(_root, "src", "deep", "Needle.cs"), "text");
        var vm = new ProjectFilesViewModel(new ProjectFilesService());
        vm.SetRoot(_root);
        Assert.Empty(vm.Rows);
        await vm.RefreshAsync();
        Assert.Equal(2, vm.Rows.Count);
        var src = vm.Rows.Single(n => n.Name == "src");
        Assert.False(src.IsLoaded);
        await vm.ToggleAsync(src);
        vm.SelectedRow = src;
        Assert.Equal(3, vm.Rows.Count);
        Assert.False(vm.Rows.Single(n => n.Name == "deep").IsLoaded);
        vm.SearchText = "needle";
        await vm.SearchTask;
        Assert.Equal("src/deep/Needle.cs", Assert.Single(vm.Rows).Entry.RelativePath);
        vm.SearchText = "";
        Assert.Same(src, vm.SelectedRow);
        Assert.Equal(3, vm.Rows.Count);
        vm.CollapseAll();
        Assert.Equal(2, vm.Rows.Count);
        vm.Dispose();
    }

    [Fact]
    public async Task RefreshPreservesExpansionAndFindsCreatedAndDeletedFiles()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        File.WriteAllText(Path.Combine(_root, "src", "old.cs"), "text");
        using var vm = new ProjectFilesViewModel(new ProjectFilesService());
        vm.SetRoot(_root);
        await vm.RefreshAsync();
        var src = vm.Rows.Single(n => n.Name == "src");
        await vm.ToggleAsync(src);
        File.Delete(Path.Combine(_root, "src", "old.cs"));
        File.WriteAllText(Path.Combine(_root, "src", "new.cs"), "text");
        await vm.RefreshAsync();
        Assert.True(src.IsExpanded);
        Assert.Contains(vm.Rows, n => n.Name == "new.cs");
        Assert.DoesNotContain(vm.Rows, n => n.Name == "old.cs");
    }

    [Fact]
    public async Task SwitchingProjectsInvalidatesInFlightReadsAndSearches()
    {
        Directory.CreateDirectory(_root);
        using var vm = new ProjectFilesViewModel(new SlowFilesService());
        vm.SetRoot(_root);
        var loading = vm.RefreshAsync();
        Assert.True(vm.IsRefreshing);
        Assert.False(vm.ShowEmpty);
        vm.SearchText = "old";
        var searching = vm.SearchTask;
        vm.SetRoot(null);
        await loading;
        await searching;
        Assert.Empty(vm.Rows);
        Assert.Null(vm.RootPath);
        Assert.False(vm.IsSearching);
    }

    [Fact]
    public async Task SuspendAndReopenDuringLoad_DoesNotLoseDirectoryContents()
    {
        Directory.CreateDirectory(_root);
        using var vm = new ProjectFilesViewModel(new SlowFilesService());
        vm.SetRoot(_root);
        var first = vm.RefreshAsync();
        vm.Suspend();
        await vm.RefreshAsync();
        await first;
        Assert.Contains(vm.Rows, n => n.Name == "old.cs");
    }

    [Fact]
    public async Task RefreshDuringFirstExpansionReloadsTheExpandedDirectory()
    {
        var service = new ExpandingFilesService();
        using var vm = new ProjectFilesViewModel(service);
        vm.SetRoot(_root);
        await vm.RefreshAsync();
        var folder = vm.Rows.Single(n => n.Name == "src");
        var expanding = vm.ToggleAsync(folder);
        await service.Started.Task;
        await vm.RefreshAsync();
        service.Release.SetResult();
        await expanding;
        Assert.Contains(vm.Rows, n => n.Name == "current.cs");
        Assert.True(folder.IsLoaded);
    }

    [Fact]
    public async Task ClearingSearchAfterDeletionSelectsTheSurvivingParent()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        File.WriteAllText(Path.Combine(_root, "src", "old.cs"), "text");
        using var vm = new ProjectFilesViewModel(new ProjectFilesService());
        vm.SetRoot(_root);
        await vm.RefreshAsync();
        var folder = vm.Rows.Single(n => n.Name == "src");
        await vm.ToggleAsync(folder);
        vm.SelectedRow = vm.Rows.Single(n => n.Name == "old.cs");
        vm.SearchText = "old";
        await vm.SearchTask;
        File.Delete(Path.Combine(_root, "src", "old.cs"));
        await vm.RefreshAsync();
        await vm.SearchTask;
        vm.SearchText = "";
        Assert.Same(folder, vm.SelectedRow);
        Assert.Contains(vm.SelectedRow!, vm.Rows);
    }

    [Fact]
    public async Task SearchResultsAreSortedByNameThenPath_NotDiscoveryOrder()
    {
        Directory.CreateDirectory(Path.Combine(_root, "a"));
        Directory.CreateDirectory(Path.Combine(_root, "z"));
        foreach (var path in new[] { "z/zebra.txt", "a/beta.txt", "a/same.txt", "z/same.txt", "ALPHA.txt", "a/a.txt", "z/A.TXT" })
            File.WriteAllText(Path.Combine(_root, path), "text");
        using var vm = new ProjectFilesViewModel(new ProjectFilesService());
        vm.SetRoot(_root);
        vm.SearchText = ".txt";
        await vm.SearchTask;
        Assert.Equal(["a/a.txt", "z/A.TXT", "ALPHA.txt", "a/beta.txt", "a/same.txt", "z/same.txt", "z/zebra.txt"], vm.Rows.Select(r => r.Entry.RelativePath));
    }

    [Fact]
    public async Task GitStatusUpdatesCollapsedFoldersAndSelectedSearchRows()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        Directory.CreateDirectory(Path.Combine(repo, "src", "deep"));
        Directory.CreateDirectory(Path.Combine(repo, "destination"));
        File.WriteAllText(Path.Combine(repo, "src", "deep", "Tracked.cs"), "initial");
        File.WriteAllText(Path.Combine(repo, "destination", "keep"), "");
        File.WriteAllText(Path.Combine(repo, ".gitignore"), "*.log");
        File.WriteAllText(Path.Combine(repo, "ignored.log"), "ignored");
        TestGit.Run(repo, "add", ".");
        TestGit.Run(repo, "commit", "-m", "Add directories");
        var git = new GitService();
        using var vm = new ProjectFilesViewModel(new ProjectFilesService(), showIgnored: true)
        {
            ReadGitChangesAsync = async (root, token) =>
            {
                var status = new ProjectFileChanges(root);
                status.AddRepository(root, await git.GetWorkingChangesAsync(root, token));
                return status;
            }
        };
        vm.SetRoot(repo);
        await vm.RefreshAsync();
        var src = Row("src");
        Assert.False(src.IsLoaded);
        Assert.Equal(ProjectFileStatus.None, src.GitStatus);

        File.WriteAllText(Path.Combine(repo, "src", "deep", "Tracked.cs"), "edited externally");
        await vm.RefreshGitStatusAsync();
        Assert.False(src.IsLoaded);
        Assert.Equal(ProjectFileStatus.Modified, src.GitStatus);
        Assert.Equal(ProjectFileStatus.Modified, vm.Rows[0].GitStatus);
        Assert.Equal(ProjectFileStatus.None, Row("ignored.log").GitStatus);
        Assert.Equal(ProjectFileStatus.None, Row("destination").GitStatus);
        await vm.ToggleAsync(src);
        var deep = Row("deep");
        await vm.ToggleAsync(deep);
        Assert.Equal(ProjectFileStatus.Modified, Row("Tracked.cs").GitStatus);

        File.WriteAllText(Path.Combine(repo, "src", "deep", "New.cs"), "new");
        await vm.RefreshGitStatusAsync();
        vm.SelectedRow = Row("New.cs");
        Assert.Equal(ProjectFileStatus.Untracked, vm.SelectedRow.GitStatus);
        vm.SearchText = ".cs";
        await vm.SearchTask;
        var selected = Row("New.cs");
        vm.SelectedRow = selected;
        Assert.Equal(ProjectFileStatus.Untracked, selected.GitStatus);

        var search = vm.SearchTask;
        TestGit.Run(repo, "add", "src/deep/New.cs");
        await vm.RefreshGitStatusAsync();
        Assert.Same(search, vm.SearchTask);
        Assert.Same(selected, vm.SelectedRow);
        Assert.Equal(ProjectFileStatus.Added, selected.GitStatus);

        TestGit.Run(repo, "commit", "-m", "Add new file");
        TestGit.Run(repo, "restore", "src/deep/Tracked.cs");
        await vm.RefreshGitStatusAsync();
        await vm.SearchTask;
        Assert.Same(selected, vm.SelectedRow);
        Assert.All(vm.Rows, row => Assert.Equal(ProjectFileStatus.None, row.GitStatus));
        vm.SearchText = "";
        Assert.Equal("New.cs", vm.SelectedRow?.Name);
        Assert.Equal(ProjectFileStatus.None, src.GitStatus);

        TestGit.Run(repo, "mv", "src/deep/Tracked.cs", "destination/Tracked.cs");
        await vm.RefreshGitStatusAsync();
        Assert.True(deep.IsExpanded);
        Assert.DoesNotContain(vm.Rows, row => row.Name == "Tracked.cs");
        Assert.Equal(ProjectFileStatus.Modified, deep.GitStatus);
        var destination = Row("destination");
        Assert.Equal(ProjectFileStatus.Modified, destination.GitStatus);
        await vm.ToggleAsync(destination);
        Assert.Equal(ProjectFileStatus.Renamed, Row("Tracked.cs").GitStatus);

        File.Delete(Path.Combine(repo, "src", "deep", "New.cs"));
        await vm.RefreshGitStatusAsync();
        Assert.DoesNotContain(vm.Rows, row => row.Name == "New.cs");
        Assert.Empty(deep.Children);
        Assert.Equal(ProjectFileStatus.Modified, deep.GitStatus);

        ProjectFileNodeViewModel Row(string name) => vm.Rows.Single(row => row.Name == name);
    }

    [Fact]
    public async Task NewRootCancelsStatusReadAndDiscardsLateResults()
    {
        var oldRoot = Directory.CreateDirectory(Path.Combine(_root, "old")).FullName;
        var newRoot = Directory.CreateDirectory(Path.Combine(_root, "new")).FullName;
        File.WriteAllText(Path.Combine(newRoot, "same.cs"), "");
        var release = new TaskCompletionSource<ProjectFileChanges>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken oldToken = default;
        using var vm = new ProjectFilesViewModel(new ProjectFilesService())
        {
            ReadGitChangesAsync = (root, token) =>
            {
                if (root != oldRoot) return Task.FromResult(new ProjectFileChanges(root));
                oldToken = token;
                return release.Task;
            }
        };
        vm.SetRoot(oldRoot);
        var oldRefresh = vm.RefreshAsync();
        Assert.Same(oldRefresh, vm.RefreshGitStatusAsync());
        vm.SetRoot(newRoot);
        Assert.True(oldToken.IsCancellationRequested);
        await vm.RefreshAsync();
        var late = new ProjectFileChanges(oldRoot);
        late.AddRepository(oldRoot, [new("same.cs", '.', 'M')]);
        release.SetResult(late);
        await oldRefresh;
        Assert.All(vm.Rows, row => Assert.Equal(ProjectFileStatus.None, row.GitStatus));
    }

    [Fact]
    public async Task ProjectStatusesUseMemberPathsAndRemoveOnlyFailedMembersColors()
    {
        var left = TestGit.CreateRepository(_root, "left");
        TestGit.CreateRepository(_root, "right");
        var failure = new IOException("Git status failed");
        var failed = false;
        var git = new FakeGitService
        {
            RootFor = path => path == _root ? null : path,
            WorkingChangesFor = path => path == left
                ? failed ? throw failure : [new("file.txt", 'U', 'U')]
                : [new("file.txt", 'D', '.'), new("file.txt", '?', '.')],
        };
        var errors = new List<Exception>();
        var main = new MainWindowViewModel(git, new MemorySettingsService(new AppSettings()), errors.Add, new FakeWatcherFactory());
        await main.InitializeAsync();
        await main.AddRepositoryAsync(_root);
        try
        {
            var vm = main.ProjectFiles;
            await vm.RefreshAsync();
            await vm.ToggleAsync(vm.Rows.Single(row => row.Name == "left"));
            await vm.ToggleAsync(vm.Rows.Single(row => row.Name == "right"));
            Assert.Equal(ProjectFileStatus.Conflicted, Status("left"));
            Assert.Equal(ProjectFileStatus.Untracked, Status("right"));
            failed = true;
            await vm.RefreshGitStatusAsync();
            Assert.Equal(ProjectFileStatus.None, Status("left"));
            Assert.Equal(ProjectFileStatus.Untracked, Status("right"));
            Assert.Contains(failure, errors);

            ProjectFileStatus Status(string folder) =>
                vm.Rows.Single(row => row.Entry.RelativePath == folder + "/file.txt").GitStatus;
        }
        finally { main.CloseProjectFiles(); }
    }

    private sealed class ExpandingFilesService : IProjectFilesService
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _reads;
        public void Invalidate() { }
        public async Task<IReadOnlyList<ProjectFileEntry>> GetChildrenAsync(string root, string dir, bool ignored, CancellationToken cancellationToken = default)
        {
            if (dir.Length == 0) return [new("src", true)];
            if (Interlocked.Increment(ref _reads) == 1) { Started.SetResult(); await Release.Task; }
            return [new("src/current.cs", false)];
        }
        public async IAsyncEnumerable<ProjectFileSearchResult> SearchAsync(string root, string query, bool ignored,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        { await Task.CompletedTask; yield break; }
        public Task<Branches.App.Models.FileContent> ReadTextAsync(string root, string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Branches.App.Models.ImageFileContent> ReadImageAsync(string root, string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class SlowFilesService : IProjectFilesService
    {
        public void Invalidate() { }
        public async Task<IReadOnlyList<ProjectFileEntry>> GetChildrenAsync(string root, string dir, bool ignored, CancellationToken cancellationToken = default)
        {
            await Task.Delay(50); // Deliberately ignores cancellation to exercise stale-result protection.
            return [new("old.cs", false)];
        }
        public async IAsyncEnumerable<ProjectFileSearchResult> SearchAsync(string root, string query, bool ignored,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        { await Task.Delay(50); yield return new(new("old.cs", false)); }
        public Task<Branches.App.Models.FileContent> ReadTextAsync(string root, string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Branches.App.Models.ImageFileContent> ReadImageAsync(string root, string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
