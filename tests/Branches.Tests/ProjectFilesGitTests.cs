using Branches.App.Git;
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
}
