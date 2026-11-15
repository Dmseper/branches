using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

/// <summary>Stash and shelf with real git: listing, creation options, apply/pop/drop, branch from stash, shelve/unshelve.</summary>
public sealed class StashShelfTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-stash");
    private readonly string _repo;
    private readonly GitService _git = new();

    public StashShelfTests()
    {
        _repo = TestGit.CreateRepository(_root, "repo");
        TestGit.Run(_repo, "config", "core.autocrlf", "false");
    }

    public void Dispose()
    {
        try { TestGit.DeleteDirectory(Path.GetDirectoryName(_root)!); }
        catch (IOException) { }
    }

    private void Write(string file, string content) => File.WriteAllText(Path.Combine(_repo, file), content);
    private string Read(string file) => File.ReadAllText(Path.Combine(_repo, file));

    [Fact]
    public async Task Stash_WithMessageAndUntracked_IsListed_AndPoppedBack()
    {
        Write("file.txt", "changed");
        Write("new.txt", "new");

        Assert.True(await _git.StashAsync(_repo, new StashRequest("work in progress", IncludeUntracked: true, KeepIndex: false)));

        var stash = Assert.Single(await _git.GetStashesAsync(_repo));
        Assert.Equal(0, stash.Index);
        Assert.Equal("main", stash.Branch);
        Assert.Equal("work in progress", stash.Title);
        Assert.Equal("initial", Read("file.txt"));
        Assert.False(File.Exists(Path.Combine(_repo, "new.txt")));

        var outcome = await _git.ApplyStashAsync(_repo, 0, pop: true, restoreIndex: false);
        Assert.False(outcome.HasConflicts);
        Assert.Equal("changed", Read("file.txt"));
        Assert.Equal("new", Read("new.txt"));
        Assert.Empty(await _git.GetStashesAsync(_repo));
    }

    [Fact]
    public async Task Stash_OnlySelectedPaths_KeepsTheRest()
    {
        Write("file.txt", "changed");
        Write("other.txt", "x");
        TestGit.Run(_repo, "add", "other.txt");
        TestGit.Run(_repo, "commit", "-m", "other");
        Write("other.txt", "y");

        await _git.StashAsync(_repo, new StashRequest("only file", false, false, ["file.txt"]));

        Assert.Equal("initial", Read("file.txt"));
        Assert.Equal("y", Read("other.txt"));
    }

    [Fact]
    public async Task Apply_KeepsTheStash_Drop_RemovesIt_AndNothingToStashIsReported()
    {
        Assert.False(await _git.StashAsync(_repo, new StashRequest("nothing", false, false)));
        Write("file.txt", "first");
        await _git.StashAsync(_repo, new StashRequest("first", false, false));
        Write("file.txt", "second");
        await _git.StashAsync(_repo, new StashRequest("second", false, false));

        Assert.Equal(["second", "first"], (await _git.GetStashesAsync(_repo)).Select(s => s.Title));
        await _git.ApplyStashAsync(_repo, 1, pop: false, restoreIndex: false);
        Assert.Equal("first", Read("file.txt"));
        Assert.Equal(2, (await _git.GetStashesAsync(_repo)).Count);

        await _git.DropStashAsync(_repo, 0);
        Assert.Equal(["first"], (await _git.GetStashesAsync(_repo)).Select(s => s.Title));
    }

    [Fact]
    public async Task ApplyThatConflicts_IsReportedAsConflicts()
    {
        Write("file.txt", "stashed");
        await _git.StashAsync(_repo, new StashRequest("s", false, false));
        Write("file.txt", "committed meanwhile");
        TestGit.Run(_repo, "commit", "-am", "meanwhile");

        var outcome = await _git.ApplyStashAsync(_repo, 0, pop: true, restoreIndex: false);

        Assert.True(outcome.HasConflicts);
        Assert.Contains("<<<<<<<", Read("file.txt"));
        // Pop with conflicts does not delete the stash.
        Assert.Single(await _git.GetStashesAsync(_repo));
    }

    [Fact]
    public async Task StashToBranch_CreatesTheBranchWithTheChanges()
    {
        Write("file.txt", "for a branch");
        await _git.StashAsync(_repo, new StashRequest("s", false, false));

        await _git.StashToBranchAsync(_repo, 0, "from-stash");

        Assert.Equal("from-stash", TestGit.TryRun(_repo, "branch", "--show-current").Stdout.Trim());
        Assert.Equal("for a branch", Read("file.txt"));
        Assert.Empty(await _git.GetStashesAsync(_repo));
    }

    [Fact]
    public async Task Shelve_SavesSelectedChanges_AndUnshelve_BringsThemBackOnAnotherBranch()
    {
        Write("file.txt", "shelved change\n");
        Write("new.txt", "new file\n");
        Write("kept.txt", "not shelved\n");
        var changes = await _git.GetWorkingChangesAsync(_repo);

        var entry = await _git.ShelveAsync(_repo, "half done", changes.Where(c => c.Path != "kept.txt").ToList());

        Assert.Equal("initial", Read("file.txt"));
        Assert.False(File.Exists(Path.Combine(_repo, "new.txt")));
        Assert.True(File.Exists(Path.Combine(_repo, "kept.txt")));
        var shelf = Assert.Single(await _git.GetShelvesAsync(_repo));
        Assert.Equal("half done", shelf.Name);
        Assert.Equal(["file.txt", "new.txt"], shelf.Files.OrderBy(f => f));
        var files = await _git.GetShelfChangesAsync(_repo, entry.Id);
        Assert.Contains(files, f => f.File is { Path: "new.txt", Kind: ChangeKind.Added });
        Assert.Contains(files, f => f.File.Path == "file.txt" && f.Diff.Hunks.Count == 1);

        TestGit.Run(_repo, "switch", "-c", "elsewhere");
        var outcome = await _git.UnshelveAsync(_repo, entry.Id, remove: true);

        Assert.False(outcome.HasConflicts);
        Assert.Equal("shelved change\n", Read("file.txt"));
        Assert.Equal("new file\n", Read("new.txt"));
        Assert.Empty(await _git.GetShelvesAsync(_repo));
        // Changes return unstaged, as they were originally.
        Assert.DoesNotContain(await _git.GetWorkingChangesAsync(_repo), c => c.Path == "file.txt" && c.IsStaged);
    }

    [Fact]
    public async Task ShelfIds_CannotEscapeTheShelfFolder() =>
        await Assert.ThrowsAsync<ArgumentException>(() => _git.DeleteShelfAsync(_repo, "../../x"));
}
