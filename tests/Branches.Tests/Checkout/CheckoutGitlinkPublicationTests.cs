using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class CheckoutGitlinkPublicationTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-checkout-gitlink");

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task CheckoutProtectsANewerWriteWhenTheRepositoryContainsAGitlink(bool force, bool changeGitlink)
    {
        var (repo, original, _, _) = PrepareCheckout(changeGitlink);
        var file = Path.Combine(repo, "b.txt");
        var savedIndex = Output(repo, "ls-files", "--stage");
        var quoted = GitHookScript.Literal(file.Replace('\\', '/'));
        TestGit.Run(repo, "config", "filter.checkout-gitlink.smudge", $"printf 'late draft' > {quoted} && cat");

        var git = new GitService();
        var topic = new BranchInfo("topic", BranchKind.Local);
        await Assert.ThrowsAsync<InvalidOperationException>(() => force ? git.ForceCheckoutAsync(repo, topic) : git.CheckoutAsync(repo, topic));

        Assert.Equal("late draft", File.ReadAllText(file));
        Assert.Equal("source a", File.ReadAllText(Path.Combine(repo, "a.txt")));
        Assert.Equal(savedIndex, Output(repo, "ls-files", "--stage"));
        Assert.Equal(original, Output(repo, "rev-parse", "HEAD"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckoutChangesTheGitlinkAndPreservesTheInitializedSubmodule(bool force)
    {
        var (repo, _, target, nestedTarget) = PrepareCheckout(changeGitlink: true);
        TestGit.Run(repo, "-c", "protocol.file.allow=always", "submodule", "update", "--init");
        var module = Path.Combine(repo, "module");
        var nestedHead = Output(module, "rev-parse", "HEAD");
        File.WriteAllText(Path.Combine(module, "file.txt"), "submodule draft");

        var git = new GitService();
        var topic = new BranchInfo("topic", BranchKind.Local);
        await (force ? git.ForceCheckoutAsync(repo, topic) : git.CheckoutAsync(repo, topic));

        Assert.Equal(target, Output(repo, "rev-parse", "HEAD"));
        Assert.Contains(nestedTarget, Output(repo, "ls-files", "--stage", "--", "module"));
        Assert.Equal(nestedHead, Output(module, "rev-parse", "HEAD"));
        Assert.Equal("submodule draft", File.ReadAllText(Path.Combine(module, "file.txt")));
    }

    [Theory]
    [InlineData(false, false, null)]
    [InlineData(false, true, null)]
    [InlineData(true, false, null)]
    [InlineData(true, true, null)]
    [InlineData(false, true, "--assume-unchanged")]
    [InlineData(true, true, "--skip-worktree")]
    public async Task OrdinaryCheckoutRequiresACleanSubmoduleBeforeReplacingItWithAFile(bool sparse, bool dirty, string? flag)
    {
        var (repo, source, _, _) = PrepareCheckout(changeGitlink: false);
        var path = Path.Combine(repo, "module");
        TestGit.Run(repo, "switch", "-c", "regular");
        TestGit.Run(repo, "rm", "-q", "--cached", "module");
        if (Directory.Exists(path)) Directory.Delete(path);
        File.WriteAllText(path, "ordinary replacement");
        TestGit.Run(repo, "add", "--", "module");
        TestGit.Run(repo, "commit", "-m", "replace submodule with file");
        var target = Output(repo, "rev-parse", "HEAD");
        TestGit.Run(repo, "switch", "main");
        if (sparse) TestGit.Run(repo, "sparse-checkout", "set", "--cone", "--sparse-index", "--skip-checks", "module");
        TestGit.Run(repo, "-c", "protocol.file.allow=always", "submodule", "update", "--init");
        if (dirty) File.WriteAllText(Path.Combine(path, "file.txt"), "private submodule draft");
        if (flag is not null)
        {
            TestGit.Run(path, "update-index", flag, "file.txt");
            Assert.Empty(Output(path, "status", "--porcelain"));
        }

        var checkout = new GitService().CheckoutAsync(repo, new BranchInfo("regular", BranchKind.Local));
        if (dirty)
        {
            await Assert.ThrowsAsync<GitOperationException>(() => checkout);
            Assert.Equal(source, Output(repo, "rev-parse", "HEAD"));
            Assert.Equal("private submodule draft", File.ReadAllText(Path.Combine(path, "file.txt")));
        }
        else
        {
            await checkout;
            Assert.Equal(target, Output(repo, "rev-parse", "HEAD"));
            Assert.Equal("ordinary replacement", File.ReadAllText(path));
        }
    }

    private (string Repo, string Source, string Destination, string NestedDestination) PrepareCheckout(bool changeGitlink)
    {
        var nested = TestGit.CreateRepository(_root, "nested");
        var nestedSource = Output(nested, "rev-parse", "HEAD");
        TestGit.Commit(nested, "next", "Checkout test", DateTime.Now, "file.txt", "changed submodule");
        var nestedDestination = Output(nested, "rev-parse", "HEAD");
        var repo = TestGit.CreateRepository(_root, "outer");
        TestGit.Run(repo, "config", "submodule.recurse", "false");
        File.WriteAllText(Path.Combine(repo, ".gitattributes"), "a.txt filter=checkout-gitlink\n");
        File.WriteAllText(Path.Combine(repo, ".gitmodules"), $"[submodule \"module\"]\n\tpath = module\n\turl = {nested.Replace('\\', '/')}\n");
        File.WriteAllText(Path.Combine(repo, "a.txt"), "source a");
        File.WriteAllText(Path.Combine(repo, "b.txt"), "source b");
        TestGit.Run(repo, "add", "-A");
        TestGit.Run(repo, "update-index", "--add", "--cacheinfo", $"160000,{nestedSource},module");
        TestGit.Run(repo, "commit", "-m", "add gitlink");
        var source = Output(repo, "rev-parse", "HEAD");

        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(Path.Combine(repo, "a.txt"), "target a");
        File.WriteAllText(Path.Combine(repo, "b.txt"), "target b");
        TestGit.Run(repo, "add", "--", "a.txt", "b.txt");
        if (changeGitlink) TestGit.Run(repo, "update-index", "--cacheinfo", $"160000,{nestedDestination},module");
        TestGit.Run(repo, "commit", "-m", "prepare topic");
        var destination = Output(repo, "rev-parse", "HEAD");
        TestGit.Run(repo, "switch", "main");
        return (repo, source, destination, nestedDestination);
    }

    private static string Output(string repository, params string[] arguments) => TestGit.TryRun(repository, arguments).Stdout.Trim();

    public void Dispose() => TestGit.DeleteDirectory(_root);
}
