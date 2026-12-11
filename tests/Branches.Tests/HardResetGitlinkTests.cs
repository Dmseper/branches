using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class HardResetGitlinkTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-hard-reset-gitlink");

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task HardResetCreatesTheUninitializedSubmoduleDirectory(bool obstructingFile, bool tracked)
    {
        var (repo, original, target) = CreateRepository();
        var path = Path.Combine(repo, "module");
        TestGit.Run(repo, "reset", "--hard", original, "--");
        if (obstructingFile) File.WriteAllText(path, "obstruction");
        if (tracked) TestGit.Run(repo, "add", "--", "module");

        await new GitService().ResetAsync(repo, target, ResetMode.Hard);

        Assert.True(Directory.Exists(path));
        Assert.Empty(Directory.EnumerateFileSystemEntries(path));
        Assert.Equal(target, Head(repo));
        Assert.Empty(Output(repo, "status", "--porcelain"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HardResetOnlyRemovesTheDiscardedSubmoduleDirectoryWhenEmpty(bool initialized)
    {
        var (repo, original, _) = CreateRepository();
        var path = Path.Combine(repo, "module");
        if (initialized)
        {
            TestGit.Run(repo, "-c", "protocol.file.allow=always", "submodule", "update", "--init");
            File.WriteAllText(Path.Combine(path, "file.txt"), "draft inside submodule");
        }

        await new GitService().ResetAsync(repo, original, ResetMode.Hard);

        Assert.Equal(original, Head(repo));
        Assert.Empty(Output(repo, "ls-files", "--stage", "--", "module"));
        Assert.Equal(initialized, Directory.Exists(path));
        if (initialized) Assert.Equal("draft inside submodule", File.ReadAllText(Path.Combine(path, "file.txt")));
    }

    [Fact]
    public async Task HardResetDiscardsAStagedGitlinkWithoutResettingTheSubmoduleWorktree()
    {
        var (repo, _, target) = CreateRepository();
        var path = Path.Combine(repo, "module");
        TestGit.Run(repo, "-c", "protocol.file.allow=always", "submodule", "update", "--init");
        var originalGitlink = Output(repo, "ls-files", "--stage", "--", "module");
        TestGit.Run(path, "-c", "user.name=Branches Tests", "-c", "user.email=branches-tests@example.invalid",
            "commit", "--allow-empty", "-m", "advance the submodule");
        var newerCommit = Head(path);
        TestGit.Run(repo, "add", "--", "module");
        Assert.Contains(newerCommit, Output(repo, "ls-files", "--stage", "--", "module"));
        File.WriteAllText(Path.Combine(path, "file.txt"), "draft inside submodule");

        await new GitService().ResetAsync(repo, target, ResetMode.Hard);

        Assert.Equal(originalGitlink, Output(repo, "ls-files", "--stage", "--", "module"));
        Assert.Equal(newerCommit, Head(path));
        Assert.Equal("draft inside submodule", File.ReadAllText(Path.Combine(path, "file.txt")));
        Assert.Equal(" M module", Output(repo, "status", "--porcelain"));
    }

    [Fact]
    public async Task ResetKeepsTheDirectoryPopulatedDuringGitlinkRemoval()
    {
        var (repo, _, _) = CreateRepository();
        var module = Path.Combine(repo, "module");
        File.WriteAllText(Path.Combine(repo, ".gitattributes"), "file.txt filter=reset-module\n");
        TestGit.Run(repo, "add", ".gitattributes");
        TestGit.Run(repo, "commit", "-m", "configure a smudge filter");
        var original = Head(repo);
        TestGit.Run(repo, "rm", "-f", "module");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "replacement");
        TestGit.Run(repo, "commit", "-am", "remove submodule");
        var target = Head(repo);
        TestGit.Run(repo, "reset", "--hard", original, "--");
        Assert.Empty(Directory.EnumerateFileSystemEntries(module));
        var originalIndex = Output(repo, "ls-files", "--stage");
        var draft = Path.Combine(module, "draft.txt");
        var quotedDraft = GitHookScript.Literal(draft.Replace('\\', '/'));
        TestGit.Run(repo, "config", "filter.reset-module.smudge", $"printf 'late draft' > {quotedDraft} && cat");

        await Assert.ThrowsAsync<InvalidOperationException>(() => new GitService().ResetAsync(repo, target, ResetMode.Hard));

        Assert.Equal("late draft", File.ReadAllText(draft));
        Assert.Equal("initial", File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.Equal(originalIndex, Output(repo, "ls-files", "--stage"));
        Assert.Equal(original, Head(repo));
    }

    private (string Repo, string Original, string Target) CreateRepository()
    {
        var source = TestGit.CreateRepository(_root, "source");
        var repo = TestGit.CreateRepository(_root, "repo");
        TestGit.Run(repo, "config", "submodule.recurse", "false");
        var original = Head(repo);
        var path = Path.Combine(repo, "module");
        File.WriteAllText(Path.Combine(repo, ".gitmodules"), $"[submodule \"module\"]\n\tpath = module\n\turl = {source.Replace('\\', '/')}\n");
        TestGit.Run(repo, "add", ".gitmodules");
        TestGit.Run(repo, "update-index", "--add", "--cacheinfo", $"160000,{Head(source)},module");
        TestGit.Run(repo, "commit", "-m", "track the submodule");
        Directory.CreateDirectory(path);
        return (repo, original, Head(repo));
    }

    private static string Head(string repo) => Output(repo, "rev-parse", "HEAD");

    private static string Output(string repo, params string[] args)
    {
        var result = TestGit.TryRun(repo, args);
        Assert.True(result.Exit == 0, result.Stderr);
        return result.Stdout.TrimEnd();
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);
}
