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
