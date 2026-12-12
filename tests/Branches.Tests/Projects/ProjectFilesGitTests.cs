using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class ProjectFilesGitTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("files-git");
    public void Dispose() => TestGit.DeleteDirectory(_root);

    [Fact]
    public async Task EmptyGitDirectoryDoesNotBlockProjectWithNestedRepository()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        var repo = TestGit.CreateRepository(_root, "web");
        File.WriteAllText(Path.Combine(repo, ".gitignore"), "*.tmp\n");
        File.WriteAllText(Path.Combine(repo, "ignored.tmp"), "ignored");

        var service = new ProjectFilesService();
        Assert.Equal("web", Assert.Single(await service.GetChildrenAsync(_root, "", false)).RelativePath);
        var entries = await service.GetChildrenAsync(_root, "web", false);
        Assert.Equal(["web/.gitignore", "web/file.txt"], entries.Select(e => e.RelativePath));
    }

    [Fact]
    public async Task GitHandlesNestedNegationsGlobalRulesAndUnusualNames()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        File.WriteAllText(Path.Combine(_root, "global-ignore"), "*.global\n");
        TestGit.Run(repo, "config", "core.excludesFile", Path.Combine(_root, "global-ignore"));
        File.WriteAllText(Path.Combine(repo, ".git", "info", "exclude"), "*.local\n");
        File.WriteAllText(Path.Combine(repo, ".gitignore"), "*.tmp\n");
        Directory.CreateDirectory(Path.Combine(repo, "src"));
        File.WriteAllText(Path.Combine(repo, "src", ".gitignore"), "!keep.tmp\n");
        foreach (var name in new[] { "keep.tmp", "drop.tmp", "secret.global", "secret.local", "Мой файл.cs", "-option.cs" })
            File.WriteAllText(Path.Combine(repo, "src", name), "text");
        if (!OperatingSystem.IsWindows()) File.WriteAllText(Path.Combine(repo, "src", "strange\nname.tmp"), "text");
        var entries = await new ProjectFilesService().GetChildrenAsync(repo, "src", false);
        Assert.Equal(["-option.cs", ".gitignore", "keep.tmp", "Мой файл.cs"], entries.Select(e => e.Name));
    }

    [Fact]
    public async Task WorktreeGitFileIsHiddenAndGitIndexIsReadFromTheWorktree()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var worktree = Path.Combine(_root, "worktree");
        TestGit.Run(repo, "worktree", "add", "-b", "work", worktree);
        var service = new ProjectFilesService();
        Assert.DoesNotContain(await service.GetChildrenAsync(worktree, "", true), e => e.Name == ".git");
        Assert.Contains(await service.GetChildrenAsync(worktree, "", false), e => e.Name == "file.txt");
    }

    [Fact]
    public async Task PreviewDiffFollowsAStagedRenameAndShowsTheWorkingCopy()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "first unchanged line\nold\nlast unchanged line\n");
        TestGit.Run(repo, "commit", "-am", "original text");
        TestGit.Run(repo, "config", "status.renames", "true");
        TestGit.Run(repo, "mv", "--", "file.txt", "-renamed [file].txt");
        File.WriteAllText(Path.Combine(repo, "-renamed [file].txt"), "first unchanged line\nchanged\nlast unchanged line\n");

        var diff = await new GitService().GetWorkingFilePreviewDiffAsync(repo, "-renamed [file].txt");
        Assert.Equal(
            [new DiffLine(DiffLineKind.Removed, 2, null, "old"), new DiffLine(DiffLineKind.Added, null, 2, "changed")],
            Assert.Single(diff.Hunks).Lines);
    }

    [Fact]
    public async Task PreviewDiffShowsAllWorkingLinesOfAFileStagedForTheFirstCommit()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        TestGit.Run(repo, "init", "-b", "main");
        var file = Path.Combine(repo, "first.txt");
        File.WriteAllText(file, "staged\n");
        TestGit.Run(repo, "add", "--", "first.txt");
        File.WriteAllText(file, "staged\nstill editing\n");

        var diff = await new GitService().GetWorkingFilePreviewDiffAsync(repo, "first.txt");
        Assert.Equal(
            [new DiffLine(DiffLineKind.Added, null, 1, "staged"), new DiffLine(DiffLineKind.Added, null, 2, "still editing")],
            Assert.Single(diff.Hunks).Lines);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BlameFollowsFileRenamesAndLeavesLocalLinesUncommitted(bool commitRename)
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var original = OperatingSystem.IsWindows() ? "источник [a].txt" : "источник\t[a].txt";
        File.WriteAllText(Path.Combine(repo, original), "original\r\nlast without newline");
        TestGit.Run(repo, "add", "--", original);
        TestGit.Run(repo, "-c", "user.name=First Author", "commit", "--date=2025-03-04T12:30:00+00:00", "-m", "Add attributed file");
        var hash = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        TestGit.Run(repo, "config", "status.renames", "true");
        TestGit.Run(repo, "mv", "--", original, "-new [name].txt");
        if (commitRename) TestGit.Run(repo, "commit", "-m", "Rename the file");
        File.WriteAllText(Path.Combine(repo, "-new [name].txt"), "original\r\nnew local line\r\nlast without newline");

        var annotations = Assert.IsAssignableFrom<IReadOnlyList<FileBlameLine>>(
            await new GitService().GetWorkingFileBlameAsync(repo, "-new [name].txt"));
        Assert.Collection(annotations,
            first =>
            {
                Assert.Equal(new FileBlameLine(1, 1, "original", hash, original, "First Author",
                    new DateTimeOffset(2025, 3, 4, 12, 30, 0, TimeSpan.Zero), "Add attributed file"), first);
            },
            local => { Assert.Equal(2, local.Number); Assert.Equal("new local line", local.Text); Assert.Null(local.Hash); },
            last =>
            {
                Assert.Equal(3, last.Number);
                Assert.Equal(2, last.OriginalNumber);
                Assert.Equal(hash, last.Hash);
                Assert.Equal("last without newline", last.Text);
            });
    }

    [Fact]
    public async Task StdinRunnerPreservesNulsAndHonorsTimeoutCancellationAndOutputLimits()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        File.WriteAllText(Path.Combine(repo, ".gitignore"), "*.tmp\n");
        var runner = new NativeGitRunner();
        var input = "one.tmp\0two.tmp\0";
        var result = await runner.RunWithInputAsync(repo, ["check-ignore", "--stdin", "-z"], input, TimeSpan.FromSeconds(10), default);
        Assert.True(result.Success);
        Assert.Equal(input, result.StandardOutput);
        var limited = await runner.RunWithInputAsync(repo, ["check-ignore", "--stdin", "-z"], input, TimeSpan.FromSeconds(10), default, 2);
        Assert.True(limited.OutputTruncated);
        string[] wait = ["-c", "alias.files-wait=!sleep 10", "files-wait"];
        var timed = await runner.RunWithInputAsync(repo, wait, new string('a', 1_000_000), TimeSpan.FromMilliseconds(100), default);
        Assert.True(timed.TimedOut);
        using var cancellation = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunWithInputAsync(repo, wait, input, TimeSpan.FromSeconds(10), cancellation.Token));
    }

    [WslFact]
    public async Task WslIgnoresUseDistributionGitAndPreserveUnicode()
    {
        var linux = "/tmp/branches-files-" + Guid.NewGuid().ToString("N");
        var windows = $@"\\wsl.localhost\{WslEnvironment.Distro}" + linux.Replace('/', '\\');
        WslEnvironment.Exec("mkdir", "-p", linux);
        try
        {
            WslEnvironment.Exec("git", "-C", linux, "init");
            File.WriteAllText(Path.Combine(windows, ".gitignore"), "*.tmp\n");
            File.WriteAllText(Path.Combine(windows, "Мой файл.tmp"), "text");
            File.WriteAllText(Path.Combine(windows, "visible.cs"), "text");
            var entries = await new ProjectFilesService().GetChildrenAsync(windows, "", false);
            Assert.Contains(entries, e => e.Name == "visible.cs");
            Assert.DoesNotContain(entries, e => e.Name == "Мой файл.tmp");
        }
        finally { WslEnvironment.Exec("rm", "-rf", linux); }
    }

    [Fact]
    public async Task RevisionAndWorkingPreviewKeepTheSameBlankLinesAndEmbeddedCarriageReturns()
    {
        var repo = TestGit.CreateRepository(_root, "preview");
        TestGit.Run(repo, "config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "first\r\nsecond\rthird\n\n");
        TestGit.Run(repo, "commit", "-am", "line endings");
        var hash = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        var revision = await new GitService().GetFileContentAsync(repo, hash, "file.txt");
        var working = await new ProjectFilesService().ReadTextAsync(repo, "file.txt");
        Assert.Equal(["first", "second\rthird", ""], revision.Lines);
        Assert.Equal(revision.Lines, working.Lines);
    }
}
