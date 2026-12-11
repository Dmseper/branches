using Branches.App.Services;

namespace Branches.Tests;

public sealed class RecursiveCheckoutReplayWorktreeTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-replay-worktree");

    [Fact]
    public async Task VerifiesRegisteredModuleWithoutTouchingItsFilesOrRetainedCopies()
    {
        var (parent, child) = CreateGroup();
        var modules = Path.Combine(parent.Worktree, ".gitmodules");
        var draft = Path.Combine(child.Worktree, "file.txt");
        var backup = Path.Combine(child.GitDirectory, ".branches-checkout-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(modules, "uncommitted parent draft");
        File.WriteAllText(draft, "uncommitted child draft");
        File.WriteAllText(backup, "retained original changed by an open writer");
        var index = File.ReadAllBytes(child.Index);

        await new GitService().VerifyRecursiveCheckoutReplayWorktreesAsync(parent.Worktree, parent.GitDirectory,
            parent, [child], CancellationToken.None);

        Assert.Equal("uncommitted parent draft", File.ReadAllText(modules));
        Assert.Equal("uncommitted child draft", File.ReadAllText(draft));
        Assert.Equal("retained original changed by an open writer", File.ReadAllText(backup));
        Assert.Equal(index, File.ReadAllBytes(child.Index));
        Assert.Equal(child.SourceCommit, Git(child.Worktree, "rev-parse", "HEAD"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NestedRecoveryRequiresEachSubmoduleBeforeItsParent(bool reverse)
    {
        var leafOrigin = TestGit.CreateRepository(_root, "leaf-origin");
        var moduleOrigin = TestGit.CreateRepository(_root, "module-origin");
        var olderModuleCommit = Git(moduleOrigin, "rev-parse", "HEAD");
        TestGit.Run(moduleOrigin, "-c", "protocol.file.allow=always", "submodule", "add", "--name", "leaf-name", "--", leafOrigin, "vendor/leaf");
        TestGit.Run(moduleOrigin, "commit", "-m", "register nested module");
        var root = PathUtil.Canonical(TestGit.CreateRepository(_root, "root"));
        TestGit.Run(root, "-c", "protocol.file.allow=always", "submodule", "add", "--name", "module-name", "--", moduleOrigin, "module");
        TestGit.Run(root, "-c", "protocol.file.allow=always", "submodule", "update", "--init", "--recursive");
        TestGit.Run(root, "commit", "-m", "register module");

        var source = Git(root, "rev-parse", "HEAD");
        var module = Path.Combine(root, "module");
        var leaf = Path.Combine(module, "vendor", "leaf");
        var leafSource = Git(leaf, "rev-parse", "HEAD");
        TestGit.Commit(leaf, "edit leaf", "Branches Tests", DateTime.Now, "file.txt", "new leaf");
        TestGit.Run(module, "add", "--", "vendor/leaf");
        TestGit.Run(module, "-c", "user.name=Branches Tests", "-c", "user.email=branches-tests@example.invalid", "commit", "-m", "update leaf");
        TestGit.Run(root, "add", "--", "module");
        TestGit.Run(root, "commit", "-m", "update module");

        var parent = Endpoint(root, Git(root, "rev-parse", "--absolute-git-dir"), "branches-switch-", source,
            Git(root, "rev-parse", "HEAD"), "refs/heads/target");
        // A force operation can capture a local HEAD that differs from the root's source gitlink.
        var intermediate = Endpoint(module, Git(module, "rev-parse", "--absolute-git-dir"), "branches-recursive-leaf-", olderModuleCommit,
            Git(module, "rev-parse", "HEAD"), "HEAD");
        var descendant = Endpoint(leaf, Git(leaf, "rev-parse", "--absolute-git-dir"), "branches-recursive-leaf-", leafSource,
            Git(leaf, "rev-parse", "HEAD"), "HEAD");
        var service = new GitService();
        var draft = Path.Combine(leaf, "file.txt");
        File.WriteAllText(draft, "newer local draft");
        if (reverse)
            await Assert.ThrowsAnyAsync<IOException>(() => service.VerifyRecursiveCheckoutReplayWorktreesAsync(root,
                parent.GitDirectory, parent, [intermediate, descendant], CancellationToken.None));
        else
            await service.VerifyRecursiveCheckoutReplayWorktreesAsync(root, parent.GitDirectory, parent, [descendant, intermediate],
                CancellationToken.None);
        Assert.Equal("newer local draft", File.ReadAllText(draft));
    }

    [Theory]
    [InlineData("worktree")]
    [InlineData("scratch")]
    [InlineData("prepared-index")]
    public async Task RejectsSymbolicLinksInPathsThatRecoveryCouldUse(string component)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Symbolic link creation requires extra privileges on Windows.");
        var (parent, child) = CreateGroup();
        var outside = Path.Combine(_root, "unrelated");
        if (component == "worktree")
        {
            Directory.Move(child.Worktree, outside);
            Directory.CreateSymbolicLink(child.Worktree, outside);
        }
        else if (component == "scratch")
        {
            Directory.CreateDirectory(outside);
            var scratch = Path.GetDirectoryName(child.OriginalIndex)!;
            Directory.Move(scratch, scratch + ".retained");
            Directory.CreateSymbolicLink(scratch, outside);
        }
        else
        {
            File.WriteAllText(outside, "unrelated bytes");
            File.Delete(child.PreparedIndex);
            File.CreateSymbolicLink(child.PreparedIndex, outside);
        }

        await Assert.ThrowsAnyAsync<IOException>(() => new GitService().VerifyRecursiveCheckoutReplayWorktreesAsync(
            parent.Worktree, parent.GitDirectory, parent, [child], CancellationToken.None));
    }

    private (GitService.RecursiveCheckoutReplayRepository Parent, GitService.RecursiveCheckoutReplayRepository Child) CreateGroup()
    {
        var origin = TestGit.CreateRepository(_root, "origin");
        var parent = PathUtil.Canonical(TestGit.CreateRepository(_root, "parent"));
        TestGit.Run(parent, "config", "submodule.recurse", "false");
        TestGit.Run(parent, "-c", "protocol.file.allow=always", "submodule", "add", "--name", "configured-name", "--", origin, "nested/module");
        TestGit.Run(parent, "commit", "-m", "initial module");
        var parentSource = Git(parent, "rev-parse", "HEAD");
        var child = Path.Combine(parent, "nested", "module");
        var childSource = Git(child, "rev-parse", "HEAD");
        var childGit = PathUtil.Normalize(Git(child, "rev-parse", "--absolute-git-dir"));
        TestGit.Run(child, "config", "user.name", "Branches Tests");
        TestGit.Run(child, "config", "user.email", "branches-tests@example.invalid");
        TestGit.Commit(child, "updated module", "Branches Tests", DateTime.Now, "file.txt", "target bytes");
        var childDestination = Git(child, "rev-parse", "HEAD");
        TestGit.Run(parent, "switch", "-c", "target");
        TestGit.Run(parent, "add", "--", "nested/module");
        TestGit.Run(parent, "commit", "-m", "target module");
        var parentDestination = Git(parent, "rev-parse", "HEAD");
        var parentGit = PathUtil.Normalize(Git(parent, "rev-parse", "--absolute-git-dir"));
        TestGit.Run(parent, "switch", "main");
        TestGit.Run(child, "reset", "--hard", childSource);
        return (Endpoint(parent, parentGit, "branches-switch-", parentSource, parentDestination, "refs/heads/target"),
            Endpoint(child, childGit, "branches-recursive-leaf-", childSource, childDestination, "HEAD"));
    }

    private static GitService.RecursiveCheckoutReplayRepository Endpoint(string worktree, string gitDirectory,
        string prefix, string source, string destination, string reference)
    {
        gitDirectory = PathUtil.Normalize(gitDirectory);
        var scratch = Path.Combine(gitDirectory, prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        var index = Path.Combine(gitDirectory, "index");
        var original = Path.Combine(scratch, "original-index");
        var prepared = Path.Combine(scratch, "index");
        File.Copy(index, original);
        File.Copy(index, prepared);
        return new(worktree, gitDirectory, gitDirectory, index, original, prepared, "refs/heads/main", source, reference, destination);
    }

    private static string Git(string path, params string[] args)
    {
        var result = TestGit.TryRun(path, args);
        Assert.True(result.Exit == 0, result.Stderr);
        return result.Stdout.Trim();
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);
}
