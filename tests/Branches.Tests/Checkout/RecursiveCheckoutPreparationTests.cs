using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class RecursiveCheckoutPreparationTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-recursive-leaf");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparesChildFilesAndIndexWithoutUpdatingTheLiveRepositories(bool force)
    {
        var (parent, module, before, after) = CreateFixture();
        var parentHead = ReadHead(parent);
        var index = Output(module, "rev-parse", "--absolute-git-dir") + "/index";
        var indexBefore = File.ReadAllBytes(index);
        File.WriteAllText(Path.Combine(module, "file.txt"), "unrelated working draft");

        using (var prepared = Assert.IsType<GitService.PreparedRecursiveCheckoutLeaf>(
            await new GitService().PrepareRecursiveCheckoutLeafAsync(module, before, after, force)))
        {
            Assert.Equal("target a", File.ReadAllText(Path.Combine(prepared.Worktree, "a.txt")));
            Assert.Equal("target z", File.ReadAllText(Path.Combine(prepared.Worktree, "z.txt")));
            Assert.Equal(force ? "initial" : "unrelated working draft", File.ReadAllText(Path.Combine(prepared.Worktree, "file.txt")));
            Assert.Equal("source a", File.ReadAllText(Path.Combine(module, "a.txt")));
            Assert.Equal("source z", File.ReadAllText(Path.Combine(module, "z.txt")));
            Assert.Equal("unrelated working draft", File.ReadAllText(Path.Combine(module, "file.txt")));
            Assert.Equal(before, ReadHead(module));
            Assert.Equal(parentHead, ReadHead(parent));
            Assert.Equal(indexBefore, File.ReadAllBytes(index));
            Assert.NotEqual(indexBefore, File.ReadAllBytes(prepared.PreparedIndex));
            Assert.NotEqual(0, TestGit.TryRun(module, "add", "--", "file.txt").Exit);
            Assert.True(File.Exists(index + ".lock"));
        }
        Assert.False(File.Exists(index + ".lock"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LeavesTheLateChildDraftInPlaceWhenSmudgeWritesDuringPreparation(bool force)
    {
        var (parent, module, before, after) = CreateFixture();
        var parentHead = ReadHead(parent);
        var index = Output(module, "rev-parse", "--absolute-git-dir") + "/index";
        var indexBefore = File.ReadAllBytes(index);
        var late = Path.Combine(module, "z.txt");
        TestGit.Run(module, "config", "filter.recursive-leaf.smudge",
            $"printf late > {GitHookScript.Literal(late.Replace('\\', '/'))} && cat");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new GitService().PrepareRecursiveCheckoutLeafAsync(module, before, after, force));

        Assert.Equal("late", File.ReadAllText(late));
        Assert.Equal("source a", File.ReadAllText(Path.Combine(module, "a.txt")));
        Assert.Equal(before, ReadHead(module));
        Assert.Equal(parentHead, ReadHead(parent));
        Assert.Equal(indexBefore, File.ReadAllBytes(index));
        Assert.False(File.Exists(index + ".lock"));
    }

    [Fact]
    public async Task FailedRequiredSmudgeDoesNotPublishPreparedChangesFromAnotherChild()
    {
        var (parent, first, before, after) = CreateFixture();
        TestGit.Run(parent, "-c", "protocol.file.allow=always", "submodule", "add", Path.Combine(_root, "nested"), "second");
        var second = Path.Combine(parent, "second");
        TestGit.Run(second, "switch", "--detach", before);
        TestGit.Run(second, "config", "filter.recursive-leaf.clean", "cat");
        TestGit.Run(second, "config", "filter.recursive-leaf.smudge", "exit 1");
        TestGit.Run(second, "config", "filter.recursive-leaf.required", "true");
        using var prepared = Assert.IsType<GitService.PreparedRecursiveCheckoutLeaf>(
            await new GitService().PrepareRecursiveCheckoutLeafAsync(first, before, after, force: false));

        var error = await Assert.ThrowsAsync<GitOperationException>(
            () => new GitService().PrepareRecursiveCheckoutLeafAsync(second, before, after, force: false));
        Assert.Contains("smudge filter recursive-leaf failed", error.Result.StandardError);
        Assert.Equal(before, ReadHead(first));
        Assert.Equal(before, ReadHead(second));
        Assert.Equal("source a", File.ReadAllText(Path.Combine(first, "a.txt")));
        Assert.Equal("source a", File.ReadAllText(Path.Combine(second, "a.txt")));
        Assert.Equal("source z", File.ReadAllText(Path.Combine(second, "z.txt")));
        Assert.Equal("target a", File.ReadAllText(Path.Combine(prepared.Worktree, "a.txt")));
    }

    [Theory]
    [InlineData("checkout")]
    [InlineData("force")]
    [InlineData("reset")]
    public async Task RecursiveOperationKeepsTheNewerDraftBeforeAnyRepoChanges(string operation)
    {
        var (parent, module, before, after) = CreateFixture();
        var oldParent = ReadHead(parent);
        var target = SetDestination(parent, [module], before, after);
        var parentIndex = Output(parent, "rev-parse", "--absolute-git-dir") + "/index";
        var moduleIndex = Output(module, "rev-parse", "--absolute-git-dir") + "/index";
        var parentBefore = File.ReadAllBytes(parentIndex);
        var moduleBefore = File.ReadAllBytes(moduleIndex);
        var late = GitHookScript.Literal(Path.Combine(module, "z.txt").Replace('\\', '/'));
        TestGit.Run(module, "config", "filter.recursive-leaf.smudge", $"printf late > {late} && cat");
        var service = new GitService();

        await Assert.ThrowsAsync<InvalidOperationException>(() => operation switch
        {
            "checkout" => service.CheckoutAsync(parent, new BranchInfo("topic", BranchKind.Local)),
            "force" => service.ForceCheckoutAsync(parent, new BranchInfo("topic", BranchKind.Local)),
            _ => service.ResetAsync(parent, target, ResetMode.Hard)
        });

        Assert.Equal("late", File.ReadAllText(Path.Combine(module, "z.txt")));
        Assert.Equal("source a", File.ReadAllText(Path.Combine(module, "a.txt")));
        Assert.Equal("initial", File.ReadAllText(Path.Combine(parent, "file.txt")));
        Assert.Equal(oldParent, ReadHead(parent));
        Assert.Equal(before, ReadHead(module));
        Assert.Equal(parentBefore, File.ReadAllBytes(parentIndex));
        Assert.Equal(moduleBefore, File.ReadAllBytes(moduleIndex));
        Assert.False(File.Exists(parentIndex + ".lock"));
        Assert.False(File.Exists(moduleIndex + ".lock"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecursiveCheckoutRespectsActiveConfigPrecedence(bool pathspec)
    {
        var (parent, first, before, after) = CreateFixture();
        var secondRelative = "inactive leaf";
        TestGit.Run(parent, "-c", "protocol.file.allow=always", "submodule", "add", "--name", "exclude-me",
            Path.Combine(_root, "nested"), secondRelative);
        var second = Path.Combine(parent, secondRelative);
        TestGit.Run(second, "switch", "--detach", before);
        TestGit.Run(parent, "add", "-A");
        TestGit.Run(parent, "commit", "-m", "record second submodule");
        var target = SetDestination(parent, [first, second], before, after);
        TestGit.Run(parent, "config", "--unset", "submodule.module.active");
        if (pathspec)
        {
            TestGit.Run(parent, "config", "--add", "submodule.active", ":(literal)module");
            TestGit.Run(parent, "config", "--unset", "submodule.exclude-me.active");
        }
        else
        {
            TestGit.Run(parent, "config", "--add", "submodule.active", ":(literal)module");
            TestGit.Run(parent, "config", "--add", "submodule.active", ":(literal)inactive leaf");
            TestGit.Run(parent, "config", "submodule.exclude-me.active", "false");
        }
        File.WriteAllText(Path.Combine(second, "z.txt"), "inactive draft");

        await new GitService().CheckoutAsync(parent, new BranchInfo("topic", BranchKind.Local));

        Assert.Equal(target, ReadHead(parent));
        Assert.Equal(after, ReadHead(first));
        Assert.Equal("target a", File.ReadAllText(Path.Combine(first, "a.txt")));
        Assert.Equal(before, ReadHead(second));
        Assert.Equal("inactive draft", File.ReadAllText(Path.Combine(second, "z.txt")));
    }

    [Theory]
    [InlineData("checkout")]
    [InlineData("force")]
    [InlineData("reset")]
    public async Task UnchangedGitlinkKeepsChildEditsOnlyOnOrdinaryCheckout(string operation)
    {
        var (parent, module, before, after) = CreateFixture();
        var target = SetDestination(parent, [], before, after);
        TestGit.Run(module, "switch", "--detach", after);
        File.WriteAllText(Path.Combine(module, "z.txt"), "existing draft");
        var git = new GitService();

        await (operation switch
        {
            "checkout" => git.CheckoutAsync(parent, new BranchInfo("topic", BranchKind.Local)),
            "force" => git.ForceCheckoutAsync(parent, new BranchInfo("topic", BranchKind.Local)),
            _ => git.ResetAsync(parent, target, ResetMode.Hard)
        });

        Assert.Equal(target, ReadHead(parent));
        var ordinary = operation == "checkout";
        Assert.Equal(ordinary ? after : before, ReadHead(module));
        Assert.Equal(ordinary ? "existing draft" : "source z", File.ReadAllText(Path.Combine(module, "z.txt")));
    }

    [Theory]
    [InlineData("checkout", false)]
    [InlineData("checkout", true)]
    [InlineData("force", false)]
    [InlineData("force", true)]
    [InlineData("reset", false)]
    [InlineData("reset", true)]
    public async Task RecursiveOperationReconstructsAnExistingSubmoduleWorktree(string operation, bool removeDirectory)
    {
        var (parent, module, before, after) = CreateFixture();
        var target = SetDestination(parent, [module], before, after);
        var gitDirectory = Output(module, "rev-parse", "--absolute-git-dir");
        if (removeDirectory) Directory.Delete(module, recursive: true);
        else File.Delete(Path.Combine(module, ".git"));
        Assert.True(Directory.Exists(gitDirectory));

        var service = new GitService();
        await (operation switch
        {
            "checkout" => service.CheckoutAsync(parent, new BranchInfo("topic", BranchKind.Local)),
            "force" => service.ForceCheckoutAsync(parent, new BranchInfo("topic", BranchKind.Local)),
            _ => service.ResetAsync(parent, target, ResetMode.Hard)
        });

        Assert.Equal(target, ReadHead(parent));
        Assert.True(File.Exists(Path.Combine(module, ".git")));
        Assert.Equal(after, ReadHead(module));
        Assert.Equal("target a", File.ReadAllText(Path.Combine(module, "a.txt")));
        Assert.Equal("target z", File.ReadAllText(Path.Combine(module, "z.txt")));
    }

    [Theory]
    [InlineData("checkout", false)]
    [InlineData("checkout", true)]
    [InlineData("force", false)]
    [InlineData("force", true)]
    [InlineData("reset", false)]
    [InlineData("reset", true)]
    public async Task ReconnectingASubmodulePreservesANewerParentWrite(string operation, bool removeDirectory)
    {
        var (parent, module, before, after) = CreateFixture();
        var draft = Path.Combine(parent, "z.txt");
        File.WriteAllText(Path.Combine(parent, ".gitattributes"), "file.txt filter=parent-write\n");
        File.WriteAllText(draft, "source");
        TestGit.Run(parent, "add", "-A");
        TestGit.Run(parent, "commit", "-m", "add parent filter and file");
        var oldParent = ReadHead(parent);
        SetDestination(parent, [module], before, after);
        TestGit.Run(parent, "switch", "topic");
        File.WriteAllText(draft, "target");
        TestGit.Run(parent, "commit", "-am", "update second parent file");
        var target = ReadHead(parent);
        TestGit.Run(parent, "switch", "main");
        var gitDirectory = Output(module, "rev-parse", "--absolute-git-dir");
        var parentIndex = File.ReadAllBytes(Path.Combine(parent, ".git", "index"));
        var childIndex = File.ReadAllBytes(Path.Combine(gitDirectory, "index"));
        if (removeDirectory) Directory.Delete(module, recursive: true);
        else File.Delete(Path.Combine(module, ".git"));
        TestGit.Run(parent, "config", "filter.parent-write.smudge", $"printf 'newer draft' > {GitHookScript.Literal(draft.Replace('\\', '/'))} && cat");

        var service = new GitService();
        await Assert.ThrowsAsync<InvalidOperationException>(() => operation switch
        {
            "checkout" => service.CheckoutAsync(parent, new BranchInfo("topic", BranchKind.Local)),
            "force" => service.ForceCheckoutAsync(parent, new BranchInfo("topic", BranchKind.Local)),
            _ => service.ResetAsync(parent, target, ResetMode.Hard)
        });

        Assert.Equal("newer draft", File.ReadAllText(draft));
        Assert.Equal(oldParent, ReadHead(parent));
        Assert.Equal(before, Output(gitDirectory, "--work-tree=.", "rev-parse", "HEAD"));
        Assert.Equal(parentIndex, File.ReadAllBytes(Path.Combine(parent, ".git", "index")));
        Assert.Equal(childIndex, File.ReadAllBytes(Path.Combine(gitDirectory, "index")));
        Assert.False(File.Exists(Path.Combine(module, ".git")));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public async Task ReconnectRestoresTheOriginalWorktreeWhenTheParentRejectsTheReferenceUpdate(
        bool removeDirectory, bool useDirectoryAlias, bool convertLineEndings)
    {
        Assert.SkipUnless(!useDirectoryAlias || !OperatingSystem.IsWindows(), "The alias fixture uses a Unix directory symlink.");
        var (parent, module, before, after) = CreateFixture();
        if (convertLineEndings) TestGit.Run(parent, "config", "core.autocrlf", "true");
        if (useDirectoryAlias)
        {
            var aliases = Directory.CreateDirectory(Path.Combine(_root, "aliases")).FullName;
            var alias = Path.Combine(aliases, "project");
            Directory.CreateSymbolicLink(alias, parent);
            parent = alias;
            module = Path.Combine(parent, "module");
        }
        var oldParent = ReadHead(parent);
        var target = SetDestination(parent, [module], before, after);
        var gitDirectory = Output(module, "rev-parse", "--absolute-git-dir");
        var parentIndex = File.ReadAllBytes(Path.Combine(parent, ".git", "index"));
        var childIndex = File.ReadAllBytes(Path.Combine(gitDirectory, "index"));
        var registration = Path.Combine(parent, ".gitmodules");
        var originalRegistration = File.ReadAllBytes(registration);
        if (removeDirectory) Directory.Delete(module, recursive: true);
        else
        {
            File.Delete(Path.Combine(module, ".git"));
            File.WriteAllText(Path.Combine(module, "untracked"), "keep");
        }
        var hooks = Directory.CreateDirectory(Path.Combine(_root, "parent-hooks")).FullName;
        TestGit.Run(parent, "config", "core.hooksPath", hooks.Replace('\\', '/'));
        var marker = GitHookScript.Literal(Path.Combine(_root, "hook-ran").Replace('\\', '/'));
        var gitfile = GitHookScript.Literal(Path.Combine(module, ".git").Replace('\\', '/'));
        await GitHookScript.WriteAsync(Path.Combine(hooks, "reference-transaction"), $$"""
            #!/bin/sh
            [ "$1" = prepared ] || exit 0
            while read -r old new ref; do
                if [ "$new" = {{target}} ] && [ "$ref" = refs/heads/main ]; then
                    [ -f {{gitfile}} ] && printf connected > {{marker}}
                    exit 1
                fi
            done
            """, default);

        await Assert.ThrowsAsync<GitOperationException>(() => new GitService().ResetAsync(parent, target, ResetMode.Hard));

        Assert.Equal("connected", File.ReadAllText(Path.Combine(_root, "hook-ran")));
        Assert.Equal(oldParent, ReadHead(parent));
        Assert.Equal(before, Output(gitDirectory, "--work-tree=.", "rev-parse", "HEAD"));
        Assert.Equal(parentIndex, File.ReadAllBytes(Path.Combine(parent, ".git", "index")));
        Assert.Equal(childIndex, File.ReadAllBytes(Path.Combine(gitDirectory, "index")));
        Assert.Equal(originalRegistration, File.ReadAllBytes(registration));
        Assert.False(File.Exists(Path.Combine(module, ".git")));
        Assert.Equal(!removeDirectory, Directory.Exists(module));
        if (!removeDirectory)
        {
            Assert.Equal("source a", File.ReadAllText(Path.Combine(module, "a.txt")));
            Assert.Equal("keep", File.ReadAllText(Path.Combine(module, "untracked")));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecursiveForceDoesNotRetryNativelyWhenALaterChildIsUnsupported(bool activateHookDuringSmudge)
    {
        var (parent, first, before, after) = CreateFixture();
        TestGit.Run(parent, "-c", "protocol.file.allow=always", "submodule", "add", Path.Combine(_root, "nested"), "second");
        var second = Path.Combine(parent, "second");
        TestGit.Run(second, "switch", "--detach", before);
        TestGit.Run(parent, "add", "second");
        TestGit.Run(parent, "commit", "-m", "record second module");
        var parentBefore = ReadHead(parent);
        SetDestination(parent, [first, second], before, after);

        var hook = Output(second, "rev-parse", "--path-format=absolute", "--git-path", "hooks/post-index-change");
        var stagedHook = Path.Combine(_root, "waiting-hook");
        await GitHookScript.WriteAsync(activateHookDuringSmudge ? stagedHook : hook, "#!/bin/sh\nexit 0\n", default);
        var liveDraft = Path.Combine(second, "z.txt");
        var marker = Path.Combine(_root, "first-smudge-ran");
        var smudge = $"printf late > {Quote(liveDraft)} && printf yes > {Quote(marker)}";
        if (activateHookDuringSmudge) smudge += $" && mv {Quote(stagedHook)} {Quote(hook)}";
        TestGit.Run(first, "config", "filter.recursive-leaf.smudge", smudge + " && cat");
        var repositories = new[] { parent, first, second };
        var indexes = repositories.Select(repo => Output(repo, "rev-parse", "--path-format=absolute", "--git-path", "index")).ToArray();
        var originalIndexes = indexes.Select(File.ReadAllBytes).ToArray();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new GitService().ForceCheckoutAsync(parent, new BranchInfo("topic", BranchKind.Local)));

        Assert.Equal(activateHookDuringSmudge, File.Exists(marker));
        Assert.True(File.Exists(hook));
        Assert.Equal(parentBefore, ReadHead(parent));
        Assert.Equal(before, ReadHead(first));
        Assert.Equal(before, ReadHead(second));
        for (var i = 0; i < indexes.Length; i++) Assert.Equal(originalIndexes[i], File.ReadAllBytes(indexes[i]));
        Assert.Equal("source a", File.ReadAllText(Path.Combine(first, "a.txt")));
        Assert.Equal("source a", File.ReadAllText(Path.Combine(second, "a.txt")));
        Assert.Equal(activateHookDuringSmudge ? "late" : "source z", File.ReadAllText(liveDraft));

        static string Quote(string path) => GitHookScript.Literal(path.Replace('\\', '/'));
    }

    private static string SetDestination(string parent, string[] moved, string before, string after)
    {
        TestGit.Run(parent, "switch", "-c", "topic");
        foreach (var module in moved) TestGit.Run(module, "switch", "--detach", after);
        File.WriteAllText(Path.Combine(parent, "file.txt"), "parent target");
        TestGit.Run(parent, "commit", "-am", "update parent and gitlinks");
        var target = ReadHead(parent);
        TestGit.Run(parent, "switch", "main");
        foreach (var module in moved) TestGit.Run(module, "switch", "--detach", before);
        TestGit.Run(parent, "config", "submodule.recurse", "true");
        return target;
    }

    private (string Parent, string Module, string Before, string After) CreateFixture()
    {
        var source = TestGit.CreateRepository(_root, "nested");
        File.WriteAllText(Path.Combine(source, ".gitattributes"), "a.txt filter=recursive-leaf\n");
        File.WriteAllText(Path.Combine(source, "a.txt"), "source a");
        File.WriteAllText(Path.Combine(source, "z.txt"), "source z");
        TestGit.Run(source, "add", "-A");
        TestGit.Run(source, "commit", "-m", "source");
        var before = ReadHead(source);
        File.WriteAllText(Path.Combine(source, "a.txt"), "target a");
        File.WriteAllText(Path.Combine(source, "z.txt"), "target z");
        TestGit.Run(source, "commit", "-am", "target");
        var after = ReadHead(source);

        var parent = TestGit.CreateRepository(_root, "outer");
        TestGit.Run(parent, "-c", "protocol.file.allow=always", "submodule", "add", source, "module");
        var module = Path.Combine(parent, "module");
        TestGit.Run(module, "switch", "--detach", before);
        TestGit.Run(parent, "add", "--", "module");
        TestGit.Run(parent, "commit", "-m", "link the submodule");
        return (parent, module, before, after);
    }

    private static string ReadHead(string repo) => Output(repo, "rev-parse", "HEAD");
    private static string Output(string repo, params string[] args) => TestGit.TryRun(repo, args).Stdout.Trim();

    public void Dispose() => TestGit.DeleteDirectory(_root);
}
