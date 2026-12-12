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
        try { TestGit.DeleteDirectory(_root); }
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StageSelectedFile_TreatsBracketsAsPartOfTheName(bool addToVcs)
    {
        Write("[a].txt", "selected\n");
        Write("a.txt", "leave unstaged\n");

        if (addToVcs) await _git.AddToVcsAsync(_repo, ["[a].txt"]);
        else await _git.StageFileAsync(_repo, "[a].txt");

        Assert.True((await Change("[a].txt")).IsStaged);
        Assert.False((await Change("a.txt")).IsStaged);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedCommit_PreservesTheOriginalIndexAndWorkingFiles(bool splitIndex)
    {
        if (splitIndex)
        {
            TestGit.Run(_repo, "config", "core.splitIndex", "true");
            TestGit.Run(_repo, "config", "splitIndex.maxPercentChange", "0");
            TestGit.Run(_repo, "config", "splitIndex.sharedIndexExpire", "now");
            TestGit.Run(_repo, "update-index", "--split-index");
        }
        Write("a.txt", "selected\n");
        Write("b.txt", "staged content\n");
        TestGit.Run(_repo, "add", "b.txt");
        Write("b.txt", "different working content\n");
        Write("new.txt", "new and untracked\n");
        var hook = Path.Combine(_repo, ".git", "hooks", "pre-commit");
        await File.WriteAllTextAsync(hook, "#!/bin/sh\nexit 1\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        TestGit.Run(_repo, "config", "core.hooksPath", Path.GetDirectoryName(hook)!);
        var selection = new CommitSelection([await Change("a.txt"), await Change("new.txt")], []);
        var head = TestGit.TryRun(_repo, "rev-parse", "HEAD").Stdout;
        var index = Path.Combine(_repo, ".git", "index");
        var original = await File.ReadAllBytesAsync(index);

        await Assert.ThrowsAsync<GitOperationException>(() => _git.CommitAsync(_repo, selection, "reject", amend: false));

        Assert.Equal(original, await File.ReadAllBytesAsync(index));
        Assert.Equal(head, TestGit.TryRun(_repo, "rev-parse", "HEAD").Stdout);
        Assert.Equal("staged content\n", Show(":b.txt"));
        Assert.Equal("different working content\n", await File.ReadAllTextAsync(Path.Combine(_repo, "b.txt")));
        Assert.True((await Change("new.txt")).IsUntracked);
        Assert.False(File.Exists(index + ".lock"));
    }

    [Theory]
    [InlineData(null, 'H')]
    [InlineData("--skip-worktree", 'S')]
    [InlineData("--assume-unchanged", 'h')]
    public async Task SuccessfulCommit_LeavesAnExcludedStagedVersionIntact(string? flag, char status)
    {
        Write("a.txt", "selected\n");
        Write("b.txt", "staged content\n");
        TestGit.Run(_repo, "add", "b.txt");
        Write("b.txt", "different working content\n");
        if (flag is not null) TestGit.Run(_repo, "update-index", flag, "b.txt");

        await _git.CommitAsync(_repo, new CommitSelection([await Change("a.txt")], []), "one file", amend: false);

        Assert.Equal(["a.txt"], CommittedFiles());
        Assert.Equal("staged content\n", Show(":b.txt"));
        Assert.Equal($"{status} b.txt", TestGit.TryRun(_repo, "ls-files", "-v", "--", "b.txt").Stdout.Trim());
        Assert.Equal("different working content\n", await File.ReadAllTextAsync(Path.Combine(_repo, "b.txt")));
    }

    [Fact]
    public async Task Commit_DeletesASelectedStagedPathAndKeepsItsUntrackedReplacement()
    {
        TestGit.Run(_repo, "rm", "--cached", "b.txt");
        Write("b.txt", "untracked replacement\n");
        var deletion = Assert.Single(await _git.GetWorkingChangesAsync(_repo), c => c.Path == "b.txt" && c.Index == 'D');

        await _git.CommitAsync(_repo, new CommitSelection([deletion], []), "remove from Git", amend: false);

        Assert.NotEqual(0, TestGit.TryRun(_repo, "cat-file", "-e", "HEAD:b.txt").Exit);
        Assert.Equal("untracked replacement\n", await File.ReadAllTextAsync(Path.Combine(_repo, "b.txt")));
        Assert.True((await Change("b.txt")).IsUntracked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Commit_DeletesOnlyTheSelectedPathWhenADirectoryReplacesIt(bool stagedChild)
    {
        File.Delete(Path.Combine(_repo, "b.txt"));
        Write("b.txt/child.txt", "independent child\n");
        if (stagedChild)
        {
            TestGit.Run(_repo, "add", "--all", "--", "b.txt");
            Write("b.txt/child.txt", "different working bytes\n");
        }
        var deletion = Assert.Single(await _git.GetWorkingChangesAsync(_repo), c => c.Path == "b.txt" && c.Kind == ChangeKind.Deleted);

        await _git.CommitAsync(_repo, new CommitSelection([deletion], []), "remove file only", amend: false);

        Assert.Equal(["b.txt"], CommittedFiles());
        var child = await Change("b.txt/child.txt");
        Assert.Equal(stagedChild, child.IsStaged);
        if (stagedChild) Assert.Equal("independent child\n", Show(":b.txt/child.txt"));
    }

    [Fact]
    public async Task Commit_PreservesStagingRequestedByThePostCommitHook()
    {
        Write("a.txt", "selected\n");
        var hook = Path.Combine(_repo, ".git", "hooks", "post-commit");
        await File.WriteAllTextAsync(hook, "#!/bin/sh\nprintf 'generated\\n' > generated.txt\ngit add generated.txt\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        TestGit.Run(_repo, "config", "core.hooksPath", Path.GetDirectoryName(hook)!);

        await _git.CommitAsync(_repo, new CommitSelection([await Change("a.txt")], []), "one file", amend: false);

        Assert.Equal(["a.txt"], CommittedFiles());
        Assert.Equal("generated\n", Show(":generated.txt"));
    }

    [Fact]
    public async Task Commit_PreservesAnIndexFlagSetByThePostCommitHook()
    {
        Write("a.txt", "selected\n");
        Write("b.txt", "staged content\n");
        TestGit.Run(_repo, "add", "b.txt");
        var hook = Path.Combine(_repo, ".git", "hooks", "post-commit");
        await File.WriteAllTextAsync(hook, "#!/bin/sh\ngit update-index --assume-unchanged b.txt\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        TestGit.Run(_repo, "config", "core.hooksPath", Path.GetDirectoryName(hook)!);

        await _git.CommitAsync(_repo, new CommitSelection([await Change("a.txt")], []), "one file", amend: false);

        Assert.Equal("staged content\n", Show(":b.txt"));
        Assert.Equal("h b.txt", TestGit.TryRun(_repo, "ls-files", "-v", "--", "b.txt").Stdout.Trim());
    }

    [Fact]
    public async Task Commit_KeepsAnExplicitSplitIndex()
    {
        TestGit.Run(_repo, "update-index", "--split-index");
        Write("a.txt", "selected\n");
        Assert.NotEmpty(TestGit.TryRun(_repo, "rev-parse", "--shared-index-path").Stdout.Trim());

        await _git.CommitAsync(_repo, new CommitSelection([await Change("a.txt")], []), "one file", amend: false);

        Assert.Equal(["a.txt"], CommittedFiles());
        Assert.NotEmpty(TestGit.TryRun(_repo, "rev-parse", "--shared-index-path").Stdout.Trim());
    }

    [Fact]
    public async Task Commit_PreservesBothIndexesWhenPostCommitStagingOverlapsAnExcludedFile()
    {
        Write("a.txt", "selected\n");
        Write("generated", "staged before commit\n");
        TestGit.Run(_repo, "add", "--", "generated");
        var gitDir = Path.Combine(_repo, ".git");
        var hook = Path.Combine(gitDir, "hooks", "post-commit");
        await File.WriteAllTextAsync(hook, "#!/bin/sh\nrm -f generated\nmkdir generated\nprintf 'hook output\\n' > generated/child.txt\ngit add generated/child.txt\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        TestGit.Run(_repo, "config", "core.hooksPath", Path.GetDirectoryName(hook)!);
        var selection = new CommitSelection([await Change("a.txt")], []);

        var error = await Assert.ThrowsAsync<IOException>(() => _git.CommitAsync(_repo, selection, "one file", amend: false));

        Assert.Equal(["a.txt"], CommittedFiles());
        Assert.Equal("staged before commit\n", Show(":generated"));
        var recovery = Path.Combine(Assert.Single(Directory.GetDirectories(gitDir, "branches-commit-*")), "index");
        Assert.Contains(recovery, error.Message);
        var contents = await new NativeGitRunner().RunAsync(_repo, ["show", ":generated/child.txt"], TimeSpan.FromSeconds(10), default, indexFile: recovery);
        Assert.True(contents.Success, contents.StandardError);
        Assert.Equal("hook output\n", contents.StandardOutput);
        Assert.False(File.Exists(Path.Combine(gitDir, "index.lock")));
    }

    [Fact]
    public async Task PartialCommit_TakesOnlyTheSelectedHunks()
    {
        var lines = Enumerable.Range(1, 40).Select(i => $"line {i}").ToList();
        lines[1] = "line 2 changed";
        lines[35] = "line 36 changed";
        Write("long.txt", string.Join("\n", lines) + "\n");

        var raw = await _git.GetWorkingFilePatchAsync(_repo, "long.txt");
        Assert.Equal(2, UnifiedDiffParser.Parse(System.Text.Encoding.UTF8.GetString(raw)).Hunks.Count);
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

        var raw = await _git.GetWorkingFilePatchAsync(_repo, "crlf.txt");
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

    [Theory]
    [InlineData("report[1].txt", "report1.txt")]
    [InlineData("notes*.txt", "notes-copy.txt")]
    [InlineData("trail ", "trail")]
    [InlineData("with\\slash", "withslash")]
    public async Task Ignore_UsesALiteralFilename(string selected, string neighbor)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() && (selected.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || selected.EndsWith(' ')),
            "This filename is not available on Windows.");
        Write(selected, "selected");
        Write(neighbor, "neighbor");
        File.WriteAllText(Path.Combine(_repo, ".gitignore"), "# existing\r\n# final line");

        await _git.IgnoreAsync(_repo, [selected, selected]);
        await _git.IgnoreAsync(_repo, [selected]);

        Assert.Equal(0, TestGit.TryRun(_repo, "check-ignore", "--", selected).Exit);
        Assert.Equal(1, TestGit.TryRun(_repo, "check-ignore", "--", neighbor).Exit);
        var ignore = File.ReadAllText(Path.Combine(_repo, ".gitignore"));
        Assert.StartsWith("# existing\r\n# final line\r\n", ignore);
        Assert.Equal(4, ignore.Split("\r\n").Length);
    }

    [Fact]
    public async Task Ignore_KeepsTheTargetOfASymbolicIgnoreFileIntact()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating symbolic links may require privileges on Windows.");
        Write("rules.txt", "local content\n");
        File.CreateSymbolicLink(Path.Combine(_repo, ".gitignore"), "rules.txt");

        await Assert.ThrowsAnyAsync<IOException>(() => _git.IgnoreAsync(_repo, ["debug.log"]));

        Assert.Equal("local content\n", File.ReadAllText(Path.Combine(_repo, "rules.txt")));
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
        Assert.Null(PatchBuilder.Build("diff --git a/x b/x\n@@ -1 +1 @@\n-a\n+b\n"u8, []));
}
