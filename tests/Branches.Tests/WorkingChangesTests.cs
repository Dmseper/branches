using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

/// <summary>
/// Local changes and commits with real git: file status, committing selected files (excluding the rest),
/// partial commits by hunk (including CRLF), amend, rollback, new files, and .gitignore.
/// </summary>
public sealed class WorkingChangesTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-changes");
    private readonly string _repo;
    private readonly GitService _git = new();

    public WorkingChangesTests()
    {
        _repo = TestGit.CreateRepository(_root, "repo");
        TestGit.Run(_repo, "config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(_repo, "a.txt"), "a1\n");
        File.WriteAllText(Path.Combine(_repo, "b.txt"), "b1\n");
        File.WriteAllText(Path.Combine(_repo, "long.txt"), string.Join("\n", Enumerable.Range(1, 40).Select(i => $"line {i}")) + "\n");
        TestGit.Run(_repo, "add", ".");
        TestGit.Run(_repo, "commit", "-m", "base");
    }

    public void Dispose()
    {
        try { TestGit.DeleteDirectory(Path.GetDirectoryName(_root)!); }
        catch (IOException) { }
    }

    private void Write(string file, string content)
    {
        var full = Path.Combine(_repo, file);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private string Show(string revision) => TestGit.TryRun(_repo, "show", revision).Stdout;

    private string[] CommittedFiles() =>
        TestGit.TryRun(_repo, "show", "--name-only", "--format=", "HEAD").Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private async Task<WorkingChange> Change(string path) => (await _git.GetWorkingChangesAsync(_repo)).Single(c => c.Path == path);

    [Fact]
    public async Task Status_ListsModifiedStagedRenamedAndUntrackedFiles()
    {
        Write("a.txt", "a2\n");
        Write("new folder/новый.txt", "x");
        TestGit.Run(_repo, "mv", "b.txt", "c.txt");

        var changes = await _git.GetWorkingChangesAsync(_repo);

        Assert.Contains(changes, c => c is { Path: "a.txt", Index: '.', WorkTree: 'M', Group: WorkingChangeGroup.Changes });
        Assert.Contains(changes, c => c is { Path: "c.txt", OldPath: "b.txt", Kind: ChangeKind.Renamed, IsStaged: true });
        Assert.Contains(changes, c => c is { Path: "new folder/новый.txt", IsUntracked: true, Group: WorkingChangeGroup.Unversioned });
    }

    [Fact]
    public async Task Commit_TakesOnlySelectedFiles_EvenIfOthersWereStaged()
    {
        Write("a.txt", "a2\n");
        Write("b.txt", "b2\n");
        TestGit.Run(_repo, "add", "b.txt");
        Write("new.txt", "new");

        await _git.CommitAsync(_repo, new CommitSelection([await Change("a.txt"), await Change("new.txt")], []), "pick a and new", amend: false);

        Assert.Equal(["a.txt", "new.txt"], CommittedFiles().OrderBy(f => f));
        Assert.Equal("pick a and new", TestGit.TryRun(_repo, "log", "-1", "--format=%s").Stdout.Trim());
        // b.txt remains modified in the working tree; it was simply excluded from the commit.
        Assert.Equal("b2\n", File.ReadAllText(Path.Combine(_repo, "b.txt")));
        Assert.Contains(await _git.GetWorkingChangesAsync(_repo), c => c.Path == "b.txt");
    }

    [Fact]
    public async Task PartialCommit_TakesOnlyTheSelectedHunks()
    {
        var lines = Enumerable.Range(1, 40).Select(i => $"line {i}").ToList();
        lines[1] = "line 2 changed";
        lines[35] = "line 36 changed";
        Write("long.txt", string.Join("\n", lines) + "\n");

        var raw = await _git.GetWorkingFileDiffAsync(_repo, "long.txt");
        Assert.Equal(2, UnifiedDiffParser.Parse(raw).Hunks.Count);
        var patch = PatchBuilder.Build(raw, [1])!;

        await _git.CommitAsync(_repo, new CommitSelection([], [(await Change("long.txt"), patch)]), "only the second hunk", amend: false);

        var committed = TestGit.TryRun(_repo, "show", "HEAD:long.txt").Stdout;
        Assert.Contains("line 36 changed", committed);
        Assert.DoesNotContain("line 2 changed", committed);
        // The first hunk remains uncommitted in the working tree.
        Assert.Contains("line 2 changed", File.ReadAllText(Path.Combine(_repo, "long.txt")));
        Assert.Contains("-line 2\n+line 2 changed", TestGit.TryRun(_repo, "diff").Stdout);
    }

    [Fact]
    public async Task PartialCommit_KeepsCrlfLineEndings()
    {
        Write("crlf.txt", "one\r\ntwo\r\nthree\r\nfour\r\nfive\r\nsix\r\nseven\r\neight\r\nnine\r\nten\r\n");
        TestGit.Run(_repo, "add", "crlf.txt");
        TestGit.Run(_repo, "commit", "-m", "crlf");
        Write("crlf.txt", "ONE\r\ntwo\r\nthree\r\nfour\r\nfive\r\nsix\r\nseven\r\neight\r\nnine\r\nTEN\r\n");

        var raw = await _git.GetWorkingFileDiffAsync(_repo, "crlf.txt");
        await _git.CommitAsync(_repo, new CommitSelection([], [(await Change("crlf.txt"), PatchBuilder.Build(raw, [0])!)]), "crlf first", amend: false);

        var committed = TestGit.TryRun(_repo, "show", "HEAD:crlf.txt").Stdout;
        Assert.StartsWith("ONE\r\ntwo", committed);
        Assert.EndsWith("ten\r\n", committed);
    }

    [Fact]
    public async Task Amend_ReplacesTheLastCommit()
    {
        Write("a.txt", "a2\n");
        await _git.CommitAsync(_repo, new CommitSelection([await Change("a.txt")], []), "first try", amend: false);
        Write("b.txt", "b2\n");

        Assert.Equal("first try", await _git.GetHeadMessageAsync(_repo));
        await _git.CommitAsync(_repo, new CommitSelection([await Change("b.txt")], []), "amended", amend: true);

        Assert.Equal(["a.txt", "b.txt"], CommittedFiles().OrderBy(f => f));
        Assert.Equal("amended", await _git.GetHeadMessageAsync(_repo));
        Assert.Equal("base", TestGit.TryRun(_repo, "log", "-1", "--format=%s", "HEAD~1").Stdout.Trim());
    }

    [Fact]
    public async Task Rollback_RestoresTrackedFiles_AndDeletesNewOnes()
    {
        Write("a.txt", "changed\n");
        TestGit.Run(_repo, "add", "a.txt");
        Write("b.txt", "changed too\n");
        Write("new.txt", "new");
        Write("staged-new.txt", "staged new");
        TestGit.Run(_repo, "add", "staged-new.txt");

        await _git.RollbackAsync(_repo, await _git.GetWorkingChangesAsync(_repo));

        Assert.Equal("a1\n", File.ReadAllText(Path.Combine(_repo, "a.txt")));
        Assert.Equal("b1\n", File.ReadAllText(Path.Combine(_repo, "b.txt")));
        Assert.False(File.Exists(Path.Combine(_repo, "new.txt")));
        Assert.False(File.Exists(Path.Combine(_repo, "staged-new.txt")));
        Assert.Empty(await _git.GetWorkingChangesAsync(_repo));
    }

    [Fact]
    public async Task Rollback_KeepsRestoredFileWhenTheSamePathWasAlsoUntracked()
    {
        TestGit.Run(_repo, "rm", "--cached", "a.txt");
        Write("a.txt", "recreated\n");
        var changes = await _git.GetWorkingChangesAsync(_repo);
        Assert.Equal(2, changes.Count(c => c.Path == "a.txt"));

        await _git.RollbackAsync(_repo, changes);

        Assert.Equal("a1\n", File.ReadAllText(Path.Combine(_repo, "a.txt")));
        Assert.Empty(await _git.GetWorkingChangesAsync(_repo));
    }

    [Fact]
    public async Task Ignore_AppendsToGitignore_WithoutDuplicates()
    {
        Write("debug.log", "x");
        await _git.IgnoreAsync(_repo, ["debug.log"]);
        await _git.IgnoreAsync(_repo, ["debug.log"]);

        Assert.Equal("/debug.log\n", File.ReadAllText(Path.Combine(_repo, ".gitignore")));
        Assert.DoesNotContain(await _git.GetWorkingChangesAsync(_repo), c => c.Path == "debug.log");
    }

    [Fact]
    public async Task UntrackedFileDiff_ShowsTheWholeFileAsAdded()
    {
        Write("new.txt", "one\ntwo\n");
        var diff = await _git.GetUntrackedFileDiffAsync(_repo, "new.txt");
        Assert.Equal(["one", "two"], diff.Hunks.Single().Lines.Select(l => l.Text));
        Assert.All(diff.Hunks.Single().Lines, l => Assert.Equal(DiffLineKind.Added, l.Kind));
    }

    [Fact]
    public void Patch_WithNoSelectedHunks_IsNull() =>
        Assert.Null(PatchBuilder.Build("diff --git a/x b/x\n@@ -1 +1 @@\n-a\n+b\n", []));
}
