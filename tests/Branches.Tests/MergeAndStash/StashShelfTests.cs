using System.Globalization;
using Branches.App.Git;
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
        try { TestGit.DeleteDirectory(_root); }
        catch (IOException) { }
    }

    private void Write(string file, string content) => File.WriteAllText(Path.Combine(_repo, file), content);
    private string Read(string file) => File.ReadAllText(Path.Combine(_repo, file));

    [Fact]
    public async Task Shelf_KeepsAnIgnoredFileInPlaceOfAParentDirectory()
    {
        Directory.CreateDirectory(Path.Combine(_repo, "parent"));
        Write("parent/child", "tracked");
        TestGit.Run(_repo, "add", "parent/child");
        TestGit.Run(_repo, "commit", "-m", "track child");
        File.AppendAllText(Path.Combine(_repo, ".git", "info", "exclude"), "\n/parent\n");
        Directory.Delete(Path.Combine(_repo, "parent"), recursive: true);
        Write("parent", "ignored local content");
        var deletion = Assert.Single(await _git.GetWorkingChangesAsync(_repo));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _git.ShelveAsync(_repo, "safe", [deletion]));

        Assert.Equal("ignored local content", Read("parent"));
        Assert.Empty(await _git.GetShelvesAsync(_repo));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unshelve_RejectsObstructionsBeforeApplyingAnyPartOfTheSnapshot(bool staged)
    {
        Write("file.txt", "shelved edit");
        Write("incoming.txt", "shelved incoming file");
        if (staged) TestGit.Run(_repo, "add", "incoming.txt");
        var shelf = await _git.ShelveAsync(_repo, "obstruction", await _git.GetWorkingChangesAsync(_repo));
        if (staged) File.AppendAllText(Path.Combine(_repo, ".git", "info", "exclude"), "\n/incoming.txt\n");
        Write("incoming.txt", "local file");

        await Assert.ThrowsAsync<InvalidOperationException>(() => _git.UnshelveAsync(_repo, shelf.Id, remove: true));

        Assert.Equal("local file", Read("incoming.txt"));
        Assert.Equal("initial", Read("file.txt"));
        Assert.Single(await _git.GetShelvesAsync(_repo));
        File.Delete(Path.Combine(_repo, "incoming.txt"));
        Assert.False((await _git.UnshelveAsync(_repo, shelf.Id, remove: true)).HasConflicts);
        Assert.Equal("shelved edit", Read("file.txt"));
        Assert.Equal("shelved incoming file", Read("incoming.txt"));
        Assert.Empty(await _git.GetShelvesAsync(_repo));
    }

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

        var outcome = await _git.ApplyStashAsync(_repo, stash.Hash, pop: true, restoreIndex: false);
        Assert.False(outcome.HasConflicts);
        Assert.Equal("changed", Read("file.txt"));
        Assert.Equal("new", Read("new.txt"));
        Assert.Empty(await _git.GetStashesAsync(_repo));
    }

    [Theory]
    [InlineData("sha1")]
    [InlineData("sha256")]
    public async Task Stash_TitleWithAUnitSeparatorPreservesTheWholeListAndObjectIds(string objectFormat)
    {
        var repo = Path.Combine(_root, objectFormat);
        Directory.CreateDirectory(repo);
        TestGit.Run(repo, "init", "-b", "main", $"--object-format={objectFormat}");
        TestGit.Run(repo, "config", "user.email", "branches-tests@example.invalid");
        TestGit.Run(repo, "config", "user.name", "Branches Tests");
        var file = Path.Combine(repo, "file.txt");
        await File.WriteAllTextAsync(file, "initial");
        TestGit.Run(repo, "add", "file.txt");
        TestGit.Run(repo, "commit", "-m", "initial");

        const string olderTitle = "черновик\u001fпродолжение";
        await File.WriteAllTextAsync(file, "older change");
        TestGit.Run(repo, "stash", "push", "-m", olderTitle);
        var olderId = TestGit.TryRun(repo, "rev-parse", "refs/stash").Stdout.Trim();
        await File.WriteAllTextAsync(file, "newer change");
        TestGit.Run(repo, "stash", "push", "-m", "newer");
        var newerId = TestGit.TryRun(repo, "rev-parse", "refs/stash").Stdout.Trim();

        var stashes = await _git.GetStashesAsync(repo);
        Assert.Collection(stashes,
            entry => AssertStash(entry, 0, newerId, "newer"),
            entry => AssertStash(entry, 1, olderId, olderTitle));

        var outcome = await _git.ApplyStashAsync(repo, stashes[1].Hash, pop: false, restoreIndex: false);
        Assert.False(outcome.HasConflicts);
        Assert.Equal("older change", await File.ReadAllTextAsync(file));

        void AssertStash(StashEntry entry, int index, string id, string title)
        {
            var date = TestGit.TryRun(repo, "show", "-s", "--format=%ct", id).Stdout.Trim();
            Assert.Equal(index, entry.Index);
            Assert.Equal(id, entry.Hash);
            Assert.Equal(title, entry.Title);
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(long.Parse(date, CultureInfo.InvariantCulture)), entry.Date);
        }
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stash_ReportsSuccess_WhenTheTitleContainsTheNoChangesMessage(bool smartCheckout)
    {
        const string title = "No local changes to save in the other repository";
        Write("file.txt", "changed");

        var created = smartCheckout
            ? await _git.StashPushAsync(_repo, title)
            : await _git.StashAsync(_repo, new StashRequest(title, false, false));

        Assert.True(created);
        Assert.Equal(title, Assert.Single(await _git.GetStashesAsync(_repo)).Title);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StashAndShelf_TreatSelectedPathsLiterally(bool useShelf)
    {
        Write("[a].txt", "first original\n");
        Write("a.txt", "second original\n");
        TestGit.Run(_repo, "add", ".");
        TestGit.Run(_repo, "commit", "-m", "two files");
        Write("[a].txt", "first edit\n");
        Write("a.txt", "second edit\n");

        if (useShelf)
        {
            var selected = (await _git.GetWorkingChangesAsync(_repo)).Single(c => c.Path == "[a].txt");
            var shelf = await _git.ShelveAsync(_repo, "one file", [selected]);
            Assert.Equal("[a].txt", Assert.Single(await _git.GetShelfChangesAsync(_repo, shelf.Id)).File.Path);
        }
        else await _git.StashAsync(_repo, new StashRequest("one file", false, false, ["[a].txt"]));

        Assert.Equal("first original\n", Read("[a].txt"));
        Assert.Equal("second edit\n", Read("a.txt"));
    }

    [Fact]
    public async Task Shelf_PreservesNonUtf8TextBytes()
    {
        byte[] edited = [.. "initial\n"u8, 0xE9, (byte)'\n'];
        var path = Path.Combine(_repo, "file.txt");
        await File.WriteAllBytesAsync(path, edited);
        var changes = await _git.GetWorkingChangesAsync(_repo);

        var entry = await _git.ShelveAsync(_repo, "non-UTF-8 text", changes);
        Assert.Equal("initial", Read("file.txt"));
        var outcome = await _git.UnshelveAsync(_repo, entry.Id, remove: false);

        Assert.False(outcome.HasConflicts);
        Assert.Equal(edited, await File.ReadAllBytesAsync(path));
    }

    [Theory]
    [InlineData("space b/file.txt")]
    [InlineData("quote\"and\ttab.txt")]
    public async Task Shelf_PreviewsTheExactPath_AndUnshelvesItUnstaged(string file)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() && file.Contains('"'), "Windows filenames cannot contain a quote or tab.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_repo, file))!);
        Write(file, "original\n");
        TestGit.Run(_repo, "add", "--", file);
        TestGit.Run(_repo, "commit", "-m", "tracked file");
        Write(file, "edited\n");

        var changes = await _git.GetWorkingChangesAsync(_repo);
        var entry = await _git.ShelveAsync(_repo, "unusual filename", changes);
        Assert.Equal("original\n", Read(file));
        var preview = await _git.GetShelfChangesAsync(_repo, entry.Id);
        var outcome = await _git.UnshelveAsync(_repo, entry.Id, remove: false);

        Assert.False(outcome.HasConflicts);
        Assert.Equal("edited\n", Read(file));
        var change = Assert.Single(await _git.GetWorkingChangesAsync(_repo));
        Assert.Equal(file, change.Path);
        Assert.False(change.IsStaged);
        Assert.Equal(file, Assert.Single(preview).File.Path);
    }

    [Fact]
    public async Task Apply_KeepsTheStash_Drop_RemovesIt_AndNothingToStashIsReported()
    {
        Assert.False(await _git.StashAsync(_repo, new StashRequest("nothing", false, false)));
        Write("file.txt", "first");
        await _git.StashAsync(_repo, new StashRequest("first", false, false));
        Write("file.txt", "second");
        await _git.StashAsync(_repo, new StashRequest("second", false, false));

        var stashes = await _git.GetStashesAsync(_repo);
        Assert.Equal(["second", "first"], stashes.Select(s => s.Title));
        await _git.ApplyStashAsync(_repo, stashes[1].Hash, pop: false, restoreIndex: false);
        Assert.Equal("first", Read("file.txt"));
        Assert.Equal(2, (await _git.GetStashesAsync(_repo)).Count);

        await _git.DropStashAsync(_repo, stashes[0].Hash);
        Assert.Equal(["first"], (await _git.GetStashesAsync(_repo)).Select(s => s.Title));
    }

    [Fact]
    public async Task ApplyThatConflicts_IsReportedAsConflicts()
    {
        Write("file.txt", "stashed");
        await _git.StashAsync(_repo, new StashRequest("s", false, false));
        var stash = Assert.Single(await _git.GetStashesAsync(_repo));
        Write("file.txt", "committed meanwhile");
        TestGit.Run(_repo, "commit", "-am", "meanwhile");

        var outcome = await _git.ApplyStashAsync(_repo, stash.Hash, pop: true, restoreIndex: false);

        Assert.True(outcome.HasConflicts);
        Assert.Contains("<<<<<<<", Read("file.txt"));
        // Pop with conflicts does not delete the stash.
        Assert.Single(await _git.GetStashesAsync(_repo));
    }

    [Theory]
    [InlineData("apply")]
    [InlineData("apply-index")]
    [InlineData("pop")]
    [InlineData("shelf")]
    public async Task RestoreRejectedByAnExistingConflictReportsTheGitErrorAndKeepsTheEntry(string operation)
    {
        TestGit.Commit(_repo, "unrelated base", "Tester", DateTime.Now, "unrelated.txt", "base\n");
        Write("file.txt", "saved change");
        string entry;
        if (operation == "shelf")
        {
            entry = (await _git.ShelveAsync(_repo, "fixture", await _git.GetWorkingChangesAsync(_repo))).Id;
        }
        else
        {
            await _git.StashAsync(_repo, new StashRequest("fixture", false, false));
            entry = Assert.Single(await _git.GetStashesAsync(_repo)).Hash;
        }
        var branch = TestGit.TryRun(_repo, "branch", "--show-current").Stdout.Trim();
        TestGit.Run(_repo, "switch", "-c", "other");
        TestGit.Commit(_repo, "other change", "Tester", DateTime.Now, "unrelated.txt", "other\n");
        TestGit.Run(_repo, "switch", branch);
        TestGit.Commit(_repo, "local change", "Tester", DateTime.Now, "unrelated.txt", "local\n");
        var merge = TestGit.TryRun(_repo, "merge", "--no-edit", "other");
        Assert.NotEqual(0, merge.Exit);
        var before = TestGit.TryRun(_repo, "ls-files", "--unmerged", "-z").Stdout;
        Assert.Contains("unrelated.txt", before);

        var error = await Assert.ThrowsAsync<GitOperationException>(() => operation switch
        {
            "shelf" => _git.UnshelveAsync(_repo, entry, remove: true),
            "pop" => _git.StashPopAsync(_repo),
            _ => _git.ApplyStashAsync(_repo, entry, pop: true, restoreIndex: operation == "apply-index")
        });

        Assert.NotEqual(0, error.Result.ExitCode);
        Assert.NotEmpty(error.Result.StandardError);
        Assert.Equal(before, TestGit.TryRun(_repo, "ls-files", "--unmerged", "-z").Stdout);
        Assert.Equal("initial", Read("file.txt"));
        if (operation == "shelf") Assert.Equal(entry, Assert.Single(await _git.GetShelvesAsync(_repo)).Id);
        else Assert.Equal(entry, Assert.Single(await _git.GetStashesAsync(_repo)).Hash);
    }

    [Fact]
    public async Task RestoringAShelfThatCreatesAConflictReportsItAndKeepsTheEntry()
    {
        Write("file.txt", "shelved edit");
        var shelf = await _git.ShelveAsync(_repo, "conflict", await _git.GetWorkingChangesAsync(_repo));
        TestGit.Commit(_repo, "local edit", "Tester", DateTime.Now, "file.txt", "local edit");

        var outcome = await _git.UnshelveAsync(_repo, shelf.Id, remove: true);

        Assert.True(outcome.HasConflicts);
        Assert.Equal(["file.txt"], await _git.GetConflictedFilesAsync(_repo));
        Assert.Contains("<<<<<<<", Read("file.txt"));
        Assert.Equal(shelf.Id, Assert.Single(await _git.GetShelvesAsync(_repo)).Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExplicitStashIndexSelectionOverridesTheRepositoryDefault(bool restoreIndex)
    {
        TestGit.Run(_repo, "config", "stash.index", "true");
        Write("file.txt", "staged change");
        TestGit.Run(_repo, "add", "file.txt");
        Write("file.txt", "working change");
        await _git.StashAsync(_repo, new StashRequest("fixture", false, false));
        var stash = Assert.Single(await _git.GetStashesAsync(_repo));

        var outcome = await _git.ApplyStashAsync(_repo, stash.Hash, pop: false, restoreIndex);

        Assert.False(outcome.HasConflicts);
        Assert.Equal(restoreIndex ? "staged change" : "initial", TestGit.TryRun(_repo, "show", ":file.txt").Stdout);
        Assert.Equal("working change", Read("file.txt"));
        Assert.Equal(stash.Hash, Assert.Single(await _git.GetStashesAsync(_repo)).Hash);
    }

    [Fact]
    public async Task APartiallyAppliedStashReportsTheUntrackedFileObstructionAndKeepsTheEntry()
    {
        Write("file.txt", "saved tracked change");
        Write("untracked.txt", "saved untracked file");
        await _git.StashAsync(_repo, new StashRequest("fixture", IncludeUntracked: true, KeepIndex: false));
        var stash = Assert.Single(await _git.GetStashesAsync(_repo));
        Write("untracked.txt", "local untracked file");

        var error = await Assert.ThrowsAsync<GitOperationException>(() =>
            _git.ApplyStashAsync(_repo, stash.Hash, pop: true, restoreIndex: false));

        Assert.Contains("untracked", error.Result.StandardError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("saved tracked change", Read("file.txt"));
        Assert.Equal("local untracked file", Read("untracked.txt"));
        Assert.Empty(await _git.GetConflictedFilesAsync(_repo));
        Assert.Equal(stash.Hash, Assert.Single(await _git.GetStashesAsync(_repo)).Hash);
    }

    [Fact]
    public async Task StashToBranch_CreatesTheBranchWithTheChanges()
    {
        Write("file.txt", "for a branch");
        await _git.StashAsync(_repo, new StashRequest("s", false, false));
        var stash = Assert.Single(await _git.GetStashesAsync(_repo));

        await _git.StashToBranchAsync(_repo, stash.Hash, "from-stash");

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

    [Theory]
    [InlineData("different working version")]
    [InlineData("initial")]
    public async Task Shelf_RestoresDistinctIndexAndWorkingVersions(string working)
    {
        Write("file.txt", "version in the index");
        TestGit.Run(_repo, "add", "file.txt");
        Write("file.txt", working);
        Write("new.txt", "untracked");
        var changes = await _git.GetWorkingChangesAsync(_repo);

        var shelf = await _git.ShelveAsync(_repo, "index and working", changes);

        Assert.Equal("initial", Read("file.txt"));
        Assert.Empty(await _git.GetWorkingChangesAsync(_repo));
        Assert.Contains(await _git.GetShelfChangesAsync(_repo, shelf.Id), file => file.File.Path == "file.txt");
        TestGit.Run(_repo, "gc", "--quiet", "--prune=now");
        Assert.Empty(await _git.GetStashesAsync(_repo));

        var outcome = await _git.UnshelveAsync(_repo, shelf.Id, remove: true);

        Assert.False(outcome.HasConflicts);
        Assert.Equal("version in the index", TestGit.TryRun(_repo, "show", ":file.txt").Stdout);
        Assert.Equal(working, Read("file.txt"));
        Assert.Contains(await _git.GetWorkingChangesAsync(_repo), change => change.Path == "new.txt" && change.IsUntracked);
        Assert.Empty(await _git.GetShelvesAsync(_repo));
    }

    [Fact]
    public async Task Shelf_RestoresDistinctVersionsBeforeTheFirstCommit()
    {
        var unborn = Path.Combine(_root, "unborn");
        Directory.CreateDirectory(unborn);
        TestGit.Run(unborn, "init", "-b", "main");
        var file = Path.Combine(unborn, "file.txt");
        await File.WriteAllTextAsync(file, "stage");
        TestGit.Run(unborn, "add", "file.txt");
        await File.WriteAllTextAsync(file, "working");

        var shelf = await _git.ShelveAsync(unborn, "before initial commit", await _git.GetWorkingChangesAsync(unborn));
        Assert.Empty(await _git.GetWorkingChangesAsync(unborn));
        var result = await _git.UnshelveAsync(unborn, shelf.Id, remove: false);

        Assert.False(result.HasConflicts);
        Assert.NotEqual(0, TestGit.TryRun(unborn, "rev-parse", "--verify", "HEAD").Exit);
        Assert.Equal("stage", TestGit.TryRun(unborn, "show", ":file.txt").Stdout);
        Assert.Equal("working", await File.ReadAllTextAsync(file));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Shelf_DoesNotDiscardAnEditMadeAfterTheSnapshot(int capture)
    {
        Write("file.txt", "first edit");
        var runner = new EditAfterShelfCapture(capture, () => Write("file.txt", "later edit"));
        var git = new GitService(runnerFor: _ => runner);
        var changes = await git.GetWorkingChangesAsync(_repo);

        await Assert.ThrowsAsync<InvalidOperationException>(() => git.ShelveAsync(_repo, "concurrent edit", changes));

        Assert.Equal("later edit", Read("file.txt"));
        Assert.Empty(await git.GetShelvesAsync(_repo));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shelf_DoesNotOverwriteUncapturedFilesAtASelectedDeletion(bool directory)
    {
        Write(".gitignore", directory ? "file.txt/\n" : "file.txt\n");
        TestGit.Run(_repo, "add", ".gitignore");
        TestGit.Run(_repo, "commit", "-m", "ignore replacement");
        var replacement = Path.Combine(_repo, "file.txt");
        if (directory)
        {
            File.Delete(replacement);
            Directory.CreateDirectory(replacement);
            replacement = Path.Combine(replacement, "child.txt");
        }
        else TestGit.Run(_repo, "rm", "--cached", "file.txt");
        await File.WriteAllTextAsync(replacement, "keep these bytes");
        var changes = await _git.GetWorkingChangesAsync(_repo);
        var deletion = Assert.Single(changes);
        Assert.Equal(ChangeKind.Deleted, deletion.Kind);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _git.ShelveAsync(_repo, "selected deletion", changes));

        Assert.Equal("keep these bytes", await File.ReadAllTextAsync(replacement));
        Assert.Empty(await _git.GetShelvesAsync(_repo));
    }

    [Fact]
    public async Task Shelf_RestoresAnUntrackedFileAsUntrackedBeforeTheFirstCommit()
    {
        var unborn = Path.Combine(_root, "unborn");
        Directory.CreateDirectory(unborn);
        TestGit.Run(unborn, "init", "-b", "main");
        var file = Path.Combine(unborn, "new.txt");
        await File.WriteAllTextAsync(file, "new");
        var shelf = await _git.ShelveAsync(unborn, "first file", await _git.GetWorkingChangesAsync(unborn));

        await _git.UnshelveAsync(unborn, shelf.Id, remove: true);

        Assert.Equal("new", await File.ReadAllTextAsync(file));
        Assert.True(Assert.Single(await _git.GetWorkingChangesAsync(unborn)).IsUntracked);
        Assert.Empty(await _git.GetShelvesAsync(unborn));
    }

    [Fact]
    public async Task Shelf_UsesExactPathsWhenGitDiffPrefixesAreDisabled()
    {
        Directory.CreateDirectory(Path.Combine(_repo, "dir"));
        Write("target.txt", "baseline\n");
        Write("dir/target.txt", "baseline\n");
        TestGit.Run(_repo, "add", ".");
        TestGit.Run(_repo, "commit", "-m", "two distinct files");
        TestGit.Run(_repo, "config", "diff.noprefix", "true");
        Write("dir/target.txt", "staged version\n");
        TestGit.Run(_repo, "add", "dir/target.txt");
        Write("dir/target.txt", "working version\n");

        var shelf = await _git.ShelveAsync(_repo, "literal path", await _git.GetWorkingChangesAsync(_repo));
        await _git.UnshelveAsync(_repo, shelf.Id, remove: true);

        Assert.Equal("baseline\n", Read("target.txt"));
        Assert.Equal("working version\n", Read("dir/target.txt"));
        Assert.Equal("staged version\n", TestGit.TryRun(_repo, "show", ":dir/target.txt").Stdout);
    }

    [Fact]
    public async Task Shelf_DeleteIsRetryableWhenTheSnapshotRefIsAlreadyGone()
    {
        Write("file.txt", "staged version");
        TestGit.Run(_repo, "add", "file.txt");
        var shelf = await _git.ShelveAsync(_repo, "staged", await _git.GetWorkingChangesAsync(_repo));
        TestGit.Run(_repo, "update-ref", "-d", "refs/branches/shelves/" + shelf.Id);

        await _git.DeleteShelfAsync(_repo, shelf.Id);

        Assert.Empty(await _git.GetShelvesAsync(_repo));
    }

    [Fact]
    public async Task Shelf_ProtectsTheIndexDuringRollback()
    {
        Write("other.txt", "content another Git client tries to stage");
        TestGit.Run(_repo, "add", "other.txt");
        TestGit.Run(_repo, "commit", "-m", "other content");
        var blob = TestGit.TryRun(_repo, "rev-parse", "HEAD:other.txt").Stdout.Trim();
        Write("file.txt", "selected edit");
        int? externalExit = null;
        var runner = new EditAfterShelfCapture(0, () => { }, beforeRestore: () =>
            externalExit = TestGit.TryRun(_repo, "update-index", "--cacheinfo", $"100644,{blob},file.txt").Exit);
        var git = new GitService(runnerFor: _ => runner);

        var shelf = await git.ShelveAsync(_repo, "selection", await git.GetWorkingChangesAsync(_repo));

        Assert.NotNull(externalExit);
        Assert.NotEqual(0, externalExit);
        Assert.Equal("initial", Read("file.txt"));
        Assert.False(File.Exists(Path.Combine(_repo, ".git", "index.lock")));
        await git.UnshelveAsync(_repo, shelf.Id, remove: true);
        Assert.Equal("selected edit", Read("file.txt"));
    }

    private sealed class EditAfterShelfCapture(int capture, Action edit, Action? beforeRestore = null) : IGitRunner
    {
        private readonly NativeGitRunner _native = new();
        private int _workingDiffs;
        public bool RejectFirstRemoval { get; init; }
        public int RemovalAttempts { get; private set; }

        public Task<GitResult> RunAsync(string? path, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken token,
            int? outputLimit = null, string? indexFile = null, IReadOnlySet<int>? outputLines = null)
        {
            if (RejectFirstRemoval && args is ["update-ref", "-d", _, _] && ++RemovalAttempts == 1)
                return Task.FromResult(new GitResult(false, "", "ref lock busy", 1));
            if (args.Contains("restore") && args.Contains("--worktree")) beforeRestore?.Invoke();
            return _native.RunAsync(path, args, timeout, token, outputLimit, indexFile, outputLines);
        }

        public Task<GitResult> RunWithInputAsync(string path, IReadOnlyList<string> args, string input, TimeSpan timeout,
            CancellationToken token, int? outputLimit = null, string? indexFile = null)
        {
            if (args.Contains("restore") && args.Contains("--worktree")) beforeRestore?.Invoke();
            return _native.RunWithInputAsync(path, args, input, timeout, token, outputLimit, indexFile);
        }

        public async Task<BinaryGitResult> RunBinaryAsync(string? path, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken token, int outputLimit, string? indexFile = null)
        {
            var result = await _native.RunBinaryAsync(path, args, timeout, token, outputLimit, indexFile);
            if (result.Success && args.Contains("diff") && args.Contains("--binary") && !args.Contains("--cached") && ++_workingDiffs == capture) edit();
            return result;
        }
    }

    [Fact]
    public async Task ShelfIds_CannotEscapeTheShelfFolder() =>
        await Assert.ThrowsAsync<ArgumentException>(() => _git.DeleteShelfAsync(_repo, "../../x"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShelfCancellationReleasesTheIndexAndKeepsOnlyPublishedSnapshots(bool published)
    {
        Write("file.txt", "selected edit");
        using var cancellation = new CancellationTokenSource();
        var runner = published
            ? new EditAfterShelfCapture(0, () => { }, beforeRestore: cancellation.Cancel)
            : new EditAfterShelfCapture(2, cancellation.Cancel) { RejectFirstRemoval = true };
        var git = new GitService(runnerFor: _ => runner);
        var changes = await git.GetWorkingChangesAsync(_repo);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            git.ShelveAsync(_repo, "interrupted", changes, cancellation.Token));

        if (!published) Assert.Equal(2, runner.RemovalAttempts);
        var gitDir = Path.Combine(_repo, ".git");
        Assert.False(File.Exists(Path.Combine(gitDir, "index.lock")));
        Assert.Empty(Directory.EnumerateDirectories(gitDir, "branches-shelf-*"));
        var shelves = await git.GetShelvesAsync(_repo);
        var refs = TestGit.TryRun(_repo, "for-each-ref", "--format=%(refname)", "refs/branches/shelves/");
        Assert.Equal(0, refs.Exit);
        if (published)
            Assert.Equal("refs/branches/shelves/" + Assert.Single(shelves).Id, refs.Stdout.Trim());
        else
        {
            Assert.Empty(shelves);
            Assert.Empty(refs.Stdout);
            Assert.Equal("selected edit", Read("file.txt"));
        }
    }
}
