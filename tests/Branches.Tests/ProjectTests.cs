using Branches.App.Git.Graph;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.Tests;

public sealed class ProjectDetectorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "branches-detector", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string Folder(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(path);
        return path;
    }

    private string Repo(params string[] parts)
    {
        var path = Folder(parts);
        Directory.CreateDirectory(Path.Combine(path, ".git"));
        return path;
    }

    [Fact]
    public void Scan_FindsRepositoriesOneAndTwoLevelsDown_SortedByName()
    {
        var vue = Repo("p", "vue");
        var backend = Repo("p", "svk-digital-backend");
        var nested = Repo("p", "services", "docker");
        Repo("p", "services", "deep", "too-deep");

        Assert.Equal([nested, backend, vue], ProjectDetector.FindRepositories(Path.Combine(_root, "p")));
    }

    [Fact]
    public void Scan_SkipsServiceFolders_AndDoesNotLookInsideFoundRepositories()
    {
        var app = Repo("p", "app");
        Repo("p", "app", "vendor-lib");
        Repo("p", "node_modules", "left-pad");
        Repo("p", ".idea", "strange");

        Assert.Equal([app], ProjectDetector.FindRepositories(Path.Combine(_root, "p")));
    }

    [Fact]
    public void Scan_RecognisesWorktreesWithAGitFile()
    {
        var worktree = Folder("p", "feature-worktree");
        File.WriteAllText(Path.Combine(worktree, ".git"), "gitdir: C:/somewhere/.git/worktrees/x");
        Assert.Equal([worktree], ProjectDetector.FindRepositories(Path.Combine(_root, "p")));
    }

    [Fact]
    public void IdeaMappings_AddDeepRepositories_ToWhatScanningFinds()
    {
        var project = Folder("p");
        var vue = Repo("p", "vue");
        var backend = Repo("p", "svk-digital-backend");
        // vcs.xml is stale: it has no entry for this repository, but discovery finds it.
        var unmapped = Repo("p", "unmapped");
        // Too deep for discovery: included in the project only through vcs.xml.
        var deep = Repo("p", "services", "deep", "api");
        Folder("p", ".idea");
        File.WriteAllText(Path.Combine(project, ".idea", "vcs.xml"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <project version="4">
              <component name="VcsDirectoryMappings">
                <mapping directory="$PROJECT_DIR$/svk-digital-backend" vcs="Git" />
                <mapping directory="$PROJECT_DIR$/vue" vcs="Git" />
                <mapping directory="$PROJECT_DIR$/services/deep/api" vcs="Git" />
                <mapping directory="$PROJECT_DIR$" vcs="Git" />
                <mapping directory="$PROJECT_DIR$/../outside" vcs="Git" />
                <mapping directory="$PROJECT_DIR$/svn-thing" vcs="svn" />
                <mapping directory="$PROJECT_DIR$/missing" vcs="Git" />
              </component>
            </project>
            """);

        Assert.Equal([deep, backend, unmapped, vue], ProjectDetector.FindRepositories(project));
    }

    [Fact]
    public void Discovery_DoesNotTreatDirectoryLinksAsAdditionalProjectMembers()
    {
        if (OperatingSystem.IsWindows()) return;
        var project = Folder("p");
        var app = Repo("p", "app");
        var external = Repo("external", "api");
        Directory.CreateSymbolicLink(Path.Combine(project, "alias"), app);
        Directory.CreateSymbolicLink(Path.Combine(project, "external"), Path.GetDirectoryName(external)!);
        Folder("p", ".idea");
        File.WriteAllText(Path.Combine(project, ".idea", "vcs.xml"), """
            <project>
              <mapping directory="$PROJECT_DIR$/alias" vcs="Git" />
              <mapping directory="$PROJECT_DIR$/external/api" vcs="Git" />
            </project>
            """);

        Assert.Equal([app], ProjectDetector.FindRepositories(project));
    }

    [Fact]
    public void IdeaMappings_KeepAnExplicitLinkToADeepRepositoryInsideTheProject()
    {
        if (OperatingSystem.IsWindows()) return;
        var project = Folder("p");
        var app = Repo("p", "services", "backend", "api");
        Directory.CreateSymbolicLink(Path.Combine(project, "alias"), app);
        Folder("p", ".idea");
        File.WriteAllText(Path.Combine(project, ".idea", "vcs.xml"), """
            <project><mapping directory="$PROJECT_DIR$/alias" vcs="Git" /></project>
            """);

        Assert.Equal([app], ProjectDetector.FindRepositories(project));
    }

    [Fact]
    public void BrokenVcsXml_FallsBackToScanning()
    {
        var project = Folder("p");
        var app = Repo("p", "app");
        Folder("p", ".idea");
        File.WriteAllText(Path.Combine(project, ".idea", "vcs.xml"), "<project><broken");

        Assert.Empty(ProjectDetector.ReadIdeaMappings(project));
        Assert.Equal([app], ProjectDetector.FindRepositories(project));
    }

    [Fact]
    public void NothingFound_ForMissingOrEmptyFolders()
    {
        Assert.Empty(ProjectDetector.FindRepositories(Path.Combine(_root, "missing")));
        Assert.Empty(ProjectDetector.FindRepositories(Folder("empty", "a", "b")));
    }
}

public sealed class MergedLogTests
{
    private static readonly string A = TestPaths.P(@"C:\p\a");
    private static readonly string B = TestPaths.P(@"C:\p\b");

    private static CommitInfo Commit(string hash, int minutesAgo, params string[] parents) =>
        new(hash, parents, "A", "a@x", new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero).AddMinutes(-minutesAgo), [], "subject " + hash);

    private static FakeGitService Git(Dictionary<string, List<CommitInfo>> byPath) => new()
    {
        LogFor = (path, _) => byPath.TryGetValue(path, out var list) ? list : []
    };

    private static async Task<LogViewModel> LoadAsync(FakeGitService git, int pageSize = 1000)
    {
        var log = new LogViewModel(git, pageSize, TimeSpan.Zero);
        log.SetSources([new LogSource(A, "a", 0), new LogSource(B, "b", 1)]);
        await log.ReloadAsync();
        return log;
    }

    [Fact]
    public async Task Commits_AreMergedByDate_AndKnowTheirRepository()
    {
        var git = Git(new()
        {
            [A] = [Commit("a1", 1, "a2"), Commit("a2", 10)],
            [B] = [Commit("b1", 5, "b2"), Commit("b2", 20)]
        });
        var log = await LoadAsync(git);

        Assert.True(log.IsMultiRepository);
        Assert.Equal(["a1", "b1", "a2", "b2"], log.Rows.Select(r => r.Commit.Hash));
        Assert.Equal([A, B, A, B], log.Rows.Select(r => r.RepositoryPath));
        Assert.All(log.Rows, r => Assert.True(r.ShowRepository));
        Assert.Equal("b", log.Rows[1].RepositoryName);
    }

    [Fact]
    public async Task RepositoryColumn_NamesTheRepository_OnTheFirstRowOfEachRun()
    {
        var git = Git(new()
        {
            [A] = [Commit("a1", 1, "a2"), Commit("a2", 2, "a3"), Commit("a3", 30)],
            [B] = [Commit("b1", 10, "b2"), Commit("b2", 20)]
        });
        var log = await LoadAsync(git);

        // a1 a2 | b1 b2 | a3: the name appears where a run of commits from a repository begins.
        Assert.Equal(["a1", "a2", "b1", "b2", "a3"], log.Rows.Select(r => r.Commit.Hash));
        Assert.Equal(["a", "", "b", "", "a"], log.Rows.Select(r => r.RepositoryLabel));

        Assert.Equal(GraphMetrics.CollapsedRepositoryColumnWidth, log.Metrics.RepositoryColumnWidth);
        log.Metrics.RepositoryColumnExpanded = true;
        Assert.Equal(60, log.Metrics.RepositoryColumnWidth);
    }

    [Fact]
    public async Task EachRepositoryHasItsOwnLaneBlock_AndLanesPassThroughForeignRows()
    {
        var git = Git(new()
        {
            [A] = [Commit("a1", 1, "a2") with { Publication = CommitPublication.LocalOnly }, Commit("a2", 10)],
            [B] = [Commit("b1", 5, "b2"), Commit("b2", 20)]
        });
        var log = await LoadAsync(git);

        // Block A is column 0; block B is column 1.
        Assert.Equal(0, log.Rows[0].Graph.NodeColumn);
        Assert.Equal(1, log.Rows[1].Graph.NodeColumn);
        // In row b1, repository A's line (from a1 to a2) passes through column 0.
        Assert.Contains(log.Rows[1].Graph.Segments, s => s is { Kind: SegmentKind.PassThrough, FromColumn: 0, ToColumn: 0, IsUnpushed: true });
        Assert.Contains(log.Rows[1].Graph.Segments, s => s is { Kind: SegmentKind.FromNode, FromColumn: 1, IsUnpushed: false });
        Assert.Equal(2, log.Metrics.Columns);
    }

    [Fact]
    public async Task RepositoryFilter_ShowsOneRepository()
    {
        var git = Git(new() { [A] = [Commit("a1", 1)], [B] = [Commit("b1", 5)] });
        var log = await LoadAsync(git);

        Assert.Equal(["Все репозитории", "a", "b"], log.RepositoryChoices.Select(c => c.Name));
        log.RepositoryFilter = log.RepositoryChoices[2];
        for (var i = 0; i < 100 && log.Rows.Any(r => r.RepositoryPath == A); i++) await Task.Delay(10);

        Assert.Equal(["b1"], log.Rows.Select(r => r.Commit.Hash));
        Assert.True(log.HasAnyFilter);
    }

    [Fact]
    public async Task BranchFilter_ReadsOnlyRepositoriesThatHaveTheBranch()
    {
        var git = Git(new() { [A] = [Commit("a1", 1)], [B] = [Commit("b1", 5)] });
        var log = await LoadAsync(git);

        log.SetBranchFilter(["refs/heads/SVK-362"], "SVK-362", [B]);
        for (var i = 0; i < 100 && log.Rows.Any(r => r.RepositoryPath == A); i++) await Task.Delay(10);

        Assert.Equal(["b1"], log.Rows.Select(r => r.Commit.Hash));
        Assert.DoesNotContain(git.Calls, c => c.StartsWith($"log:{A}") && c.Contains("SVK-362"));
    }

    [Fact]
    public async Task Paging_ContinuesEachRepositoryWhereItStopped()
    {
        var a = Enumerable.Range(0, 6).Select(i => Commit($"a{i}", i * 10, i < 5 ? [$"a{i + 1}"] : [])).ToList();
        var b = Enumerable.Range(0, 6).Select(i => Commit($"b{i}", i * 10 + 5, i < 5 ? [$"b{i + 1}"] : [])).ToList();
        var git = Git(new() { [A] = a, [B] = b });
        var log = await LoadAsync(git, pageSize: 4);

        Assert.Equal(["a0", "b0", "a1", "b1"], log.Rows.Select(r => r.Commit.Hash));
        Assert.True(log.HasMore);
        await log.LoadMoreAsync();
        await log.LoadMoreAsync();
        await log.LoadMoreAsync();

        Assert.Equal(12, log.Rows.Count);
        Assert.Equal(a.Concat(b).OrderByDescending(c => c.AuthorDate).Select(c => c.Hash), log.Rows.Select(r => r.Commit.Hash));
        Assert.False(log.HasMore);
    }

    [Fact]
    public async Task SameHashInTwoRepositories_StaysTwoRows_AndParentNavigationStaysInTheRepository()
    {
        var git = Git(new()
        {
            [A] = [Commit("x1", 1, "x0"), Commit("x0", 30)],
            [B] = [Commit("y1", 5, "x0"), Commit("x0", 20)]
        });
        var log = await LoadAsync(git);
        Assert.Equal(2, log.Rows.Count(r => r.Commit.Hash == "x0"));

        log.SelectedRow = log.Rows.First(r => r.Commit.Hash == "y1");
        await log.SelectParentAsync();
        Assert.Equal(B, log.SelectedRow!.RepositoryPath);
    }

    [Fact]
    public async Task SingleRepository_BehavesAsBefore()
    {
        var git = Git(new() { [A] = [Commit("a1", 1)] });
        var log = new LogViewModel(git, 1000, TimeSpan.Zero);
        log.SetRepository(A);
        await log.ReloadAsync();

        Assert.False(log.IsMultiRepository);
        Assert.Empty(log.RepositoryChoices);
        Assert.False(log.Rows[0].ShowRepository);
        Assert.Equal(A, log.Rows[0].RepositoryPath);
    }
}
