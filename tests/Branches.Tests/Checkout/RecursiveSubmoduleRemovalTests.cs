using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class RecursiveSubmoduleRemovalTests : IDisposable
{
    private const string ModuleName = "module";
    private const string DestinationBranch = "without-module";
    private const string ChildBranch = "local-child";
    private readonly string _root = TestGit.NewRoot("branches-recursive-removal");

    [Theory]
    [InlineData("checkout", false)]
    [InlineData("force", false)]
    [InlineData("reset", false)]
    [InlineData("checkout", true)]
    [InlineData("force", true)]
    [InlineData("reset", true)]
    public async Task RecursiveRemovalRetainsChildHistoryAndUntrackedContent(string operation, bool keepUntracked)
    {
        var fixture = CreateRepository();
        var untracked = Path.Combine(fixture.Module, "nested", "scratch.txt");
        var ignored = Path.Combine(fixture.Module, "nested", "cache.tmp");
        WorkingTreeFile.FileIdentity? untrackedIdentity = null;
        WorkingTreeFile.FileIdentity? ignoredIdentity = null;
        if (keepUntracked)
        {
            File.WriteAllText(untracked, "untracked contents");
            File.WriteAllText(ignored, "ignored contents");
            Assert.Equal("? nested/scratch.txt\n! nested/cache.tmp", Git(fixture.Module, "status", "--porcelain=v2", "--ignored", "-uall"));
            untrackedIdentity = WorkingTreeFile.CapturePathIdentity(untracked);
            ignoredIdentity = WorkingTreeFile.CapturePathIdentity(ignored);
        }

        await RunOperationAsync(fixture, operation);

        AssertRemoved(fixture, worktreeRetained: keepUntracked);
        Assert.Equal(operation == "reset" ? "main" : DestinationBranch, Git(fixture.Parent, "branch", "--show-current"));
        if (keepUntracked)
        {
            Assert.Equal("untracked contents", File.ReadAllText(untracked));
            Assert.Equal("ignored contents", File.ReadAllText(ignored));
            Assert.Equal(untrackedIdentity, WorkingTreeFile.CapturePathIdentity(untracked));
            Assert.Equal(ignoredIdentity, WorkingTreeFile.CapturePathIdentity(ignored));
            Assert.Equal(2, Directory.EnumerateFiles(fixture.Module, "*", SearchOption.AllDirectories).Count());
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RecursiveHardResetUsesTheFirstPopulatedStageToIdentifyAnInitializedSubmodule(bool? firstStageIsGitlink)
    {
        var fixture = CreateRepository(conflictOnly: true);
        var blob = Git(fixture.Parent, "rev-parse", "HEAD:file.txt");
        var stages = firstStageIsGitlink switch
        {
            true => $"160000 {fixture.ChildCommit} 1\t{ModuleName}\n100644 {blob} 2\t{ModuleName}",
            false => $"100644 {blob} 1\t{ModuleName}\n160000 {fixture.ChildCommit} 2\t{ModuleName}",
            null => $"160000 {fixture.ChildCommit} 2\t{ModuleName}"
        };
        var result = await new NativeGitRunner().RunWithInputAsync(fixture.Parent, ["update-index", "--index-info"], stages + "\n",
            TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(result.Success, result.StandardError);
        Assert.Equal(stages, Git(fixture.Parent, "ls-files", "--stage", "--", ModuleName));
        Assert.Empty(Git(fixture.Parent, "ls-tree", fixture.SourceCommit, "--", ModuleName));
        Assert.Empty(Git(fixture.Parent, "ls-tree", fixture.TargetCommit, "--", ModuleName));
        File.WriteAllText(fixture.ChildFile, "existing tracked draft");

        await RunOperationAsync(fixture, "reset");

        if (firstStageIsGitlink == false)
        {
            Assert.Equal(fixture.TargetCommit, Git(fixture.Parent, "rev-parse", "HEAD"));
            Assert.Empty(Git(fixture.Parent, "ls-files", "--stage", "--", ModuleName));
            Assert.Equal("?? module/", Git(fixture.Parent, "status", "--porcelain"));
            Assert.Equal("existing tracked draft", File.ReadAllText(fixture.ChildFile));
            Assert.True(File.Exists(Path.Combine(fixture.Module, ".git")));
            Assert.NotEmpty(Git(fixture.Module, "ls-files", "--stage"));
            Assert.NotEmpty(Git(fixture.Module, "config", "--local", "--get", "core.worktree"));
            AssertChildHistory(fixture);
        }
        else
        {
            AssertRemoved(fixture, worktreeRetained: false);
            Assert.Empty(Git(fixture.Parent, "status", "--porcelain"));
        }
    }

    [Fact]
    public async Task RecursiveHardResetDoesNotUseAnUnmergedRegistrationMissingFromDisk()
    {
        var fixture = CreateRepository();
        var registration = Git(fixture.Parent, "rev-parse", "HEAD:.gitmodules");
        TestGit.Run(fixture.Parent, "update-index", "--force-remove", ".gitmodules");
        var command = await new NativeGitRunner().RunWithInputAsync(fixture.Parent, ["update-index", "--index-info"],
            $"100644 {registration} 2\t.gitmodules\n", TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(command.Success, command.StandardError);
        File.Delete(Path.Combine(fixture.Parent, ".gitmodules"));
        File.WriteAllText(fixture.ChildFile, "uncommitted child draft");
        var childIndex = File.ReadAllBytes(Path.Combine(fixture.ChildAdmin, "index"));
        var childConfig = File.ReadAllBytes(Path.Combine(fixture.ChildAdmin, "config"));

        await RunOperationAsync(fixture, "reset");

        Assert.Equal(fixture.TargetCommit, Git(fixture.Parent, "rev-parse", "HEAD"));
        Assert.Equal("uncommitted child draft", File.ReadAllText(fixture.ChildFile));
        Assert.True(File.Exists(Path.Combine(fixture.Module, ".git")));
        Assert.Equal(childIndex, File.ReadAllBytes(Path.Combine(fixture.ChildAdmin, "index")));
        Assert.Equal(childConfig, File.ReadAllBytes(Path.Combine(fixture.ChildAdmin, "config")));
        AssertChildHistory(fixture);
    }

    [Theory]
    [InlineData("post-index-change")]
    [InlineData("reference-transaction")]
    public async Task ParentHooksSeeThatTheRemovedSubmoduleDirectoryIsGone(string hook)
    {
        var fixture = CreateRepository();
        var hooks = Directory.CreateDirectory(Path.Combine(_root, "parent-hooks")).FullName;
        TestGit.Run(fixture.Parent, "config", "core.hooksPath", hooks.Replace('\\', '/'));
        var marker = Path.Combine(_root, "hook-observation");
        var before = hook == "reference-transaction" ? "[ \"$1\" = prepared ] || exit 0\ncat >/dev/null" : "";
        await GitHookScript.WriteAsync(Path.Combine(hooks, hook), $$"""
            #!/bin/sh
            {{before}}
            if [ -d {{ShellPath(fixture.Module)}} ]; then
                printf present > {{ShellPath(marker)}}
            else
                printf absent > {{ShellPath(marker)}}
            fi
            """, TestContext.Current.CancellationToken);

        await RunOperationAsync(fixture, "reset");

        Assert.Equal("absent", File.ReadAllText(marker));
        AssertRemoved(fixture, worktreeRetained: false);
    }

    [Theory]
    [InlineData("checkout", false)]
    [InlineData("force", false)]
    [InlineData("reset", false)]
    [InlineData("checkout", true)]
    [InlineData("force", true)]
    [InlineData("reset", true)]
    public async Task RecursiveCheckoutPreservesTheGitSemanticsOfAPathReplacingTheModule(string operation, bool directory)
    {
        var fixture = CreateRepository(replacement: directory ? ModuleName + "/new.txt" : ModuleName);
        var originalChildIndex = File.ReadAllBytes(Path.Combine(fixture.ChildAdmin, "index"));
        var originalConfig = File.ReadAllBytes(Path.Combine(fixture.ChildAdmin, "config"));

        await RunOperationAsync(fixture, operation);

        Assert.Equal(fixture.TargetCommit, Git(fixture.Parent, "rev-parse", "HEAD"));
        Assert.Empty(Git(fixture.Parent, "status", "--porcelain"));
        if (directory)
        {
            Assert.Equal("initial", File.ReadAllText(Path.Combine(fixture.Module, "new.txt")));
            Assert.False(File.Exists(fixture.ChildFile));
            Assert.False(File.Exists(Path.Combine(fixture.Module, ".git")));
            AssertChildIndexEmptied(fixture);
        }
        else
        {
            Assert.Equal("initial", File.ReadAllText(fixture.Module));
            Assert.Equal(originalChildIndex, File.ReadAllBytes(Path.Combine(fixture.ChildAdmin, "index")));
            Assert.Equal(originalConfig, File.ReadAllBytes(Path.Combine(fixture.ChildAdmin, "config")));
        }
        AssertChildHistory(fixture);
    }

    [Theory]
    [InlineData("checkout")]
    [InlineData("force")]
    [InlineData("reset")]
    public async Task RecursiveRemovalPreservesATrackedChildWriteMadeByAParentFilter(string operation)
    {
        var fixture = CreateRepository();
        const string draft = "late tracked child draft";
        var marker = Path.Combine(_root, "filter-ran");
        TestGit.Run(fixture.Parent, "config", "filter.removal.smudge",
            $"printf yes > {ShellPath(marker)} && printf '%s' '{draft}' > {ShellPath(fixture.ChildFile)} && cat");
        var parentIndex = File.ReadAllBytes(Path.Combine(fixture.Parent, ".git", "index"));
        var childIndex = File.ReadAllBytes(Path.Combine(fixture.ChildAdmin, "index"));

        var error = await Record.ExceptionAsync(() => RunOperationAsync(fixture, operation));

        Assert.True(File.Exists(marker), $"The parent smudge filter must run. Operation error: {error}");
        Assert.True(File.Exists(fixture.ChildFile), "The later write was removed with the submodule.");
        Assert.Equal(draft, File.ReadAllText(fixture.ChildFile));
        Assert.NotNull(error);
        Assert.Equal("initial", File.ReadAllText(Path.Combine(fixture.Parent, "file.txt")));
        Assert.Equal(fixture.SourceCommit, Git(fixture.Parent, "rev-parse", "HEAD"));
        Assert.Equal(parentIndex, File.ReadAllBytes(Path.Combine(fixture.Parent, ".git", "index")));
        Assert.Equal(childIndex, File.ReadAllBytes(Path.Combine(fixture.ChildAdmin, "index")));
        Assert.True(File.Exists(Path.Combine(fixture.Module, ".git")));
        AssertChildHistory(fixture);
    }

    [Fact]
    public async Task RecursiveHardResetRestoresTheRemovedChildWhenParentReferencesAreRejected()
    {
        var fixture = CreateRepository();
        var childGitfile = Path.Combine(fixture.Module, ".git");
        var childIndex = Path.Combine(fixture.ChildAdmin, "index");
        var childConfig = Path.Combine(fixture.ChildAdmin, "config");
        var parentGit = Path.Combine(fixture.Parent, ".git");
        var parentFile = Path.Combine(fixture.Parent, "file.txt");
        File.WriteAllText(fixture.ChildFile, "unstaged child edit before reset");
        File.WriteAllText(parentFile, "unstaged parent edit before reset");
        var originalFiles = new[]
        {
            childGitfile, childIndex, childConfig, fixture.ChildFile,
            Path.Combine(fixture.Module, "file.txt"), Path.Combine(fixture.Module, ".gitignore"),
            Path.Combine(parentGit, "index"), parentFile, Path.Combine(fixture.Parent, ".gitmodules")
        }.ToDictionary(path => path, File.ReadAllBytes);
        var originalOrigHead = TestGit.TryRun(fixture.Parent, "rev-parse", "--verify", "ORIG_HEAD");
        var hooks = Directory.CreateDirectory(Path.Combine(_root, "parent-hooks")).FullName;
        TestGit.Run(fixture.Parent, "config", "core.hooksPath", hooks.Replace('\\', '/'));
        var marker = Path.Combine(_root, "ref-rejection-observation");
        await GitHookScript.WriteAsync(Path.Combine(hooks, "reference-transaction"), $$"""
            #!/bin/sh
            [ "$1" = prepared ] || exit 0
            reject=no
            while read -r old new ref; do
                if [ "$new" = {{fixture.TargetCommit}} ] && [ "$ref" = refs/heads/main ]; then reject=yes; fi
            done
            [ "$reject" = yes ] || exit 0
            if [ -e {{ShellPath(childGitfile)}} ] || [ -e {{ShellPath(fixture.ChildFile)}} ]; then
                printf 'worktree still connected' > {{ShellPath(marker)}}
            elif [ ! -f {{ShellPath(childIndex)}} ]; then
                printf 'child index missing' > {{ShellPath(marker)}}
            else
                unset GIT_INDEX_FILE
                indexed=$(git --git-dir={{ShellPath(fixture.ChildAdmin)}} --work-tree={{ShellPath(fixture.Parent)}} ls-files --stage) || exit 1
                git config --file {{ShellPath(childConfig)}} --get core.worktree >/dev/null
                configured=$?
                if [ -z "$indexed" ] && [ "$configured" -eq 1 ]; then
                    printf 'child removed and metadata prepared' > {{ShellPath(marker)}}
                else
                    printf 'child metadata still connected' > {{ShellPath(marker)}}
                fi
            fi
            exit 1
            """, TestContext.Current.CancellationToken);

        var error = await Record.ExceptionAsync(() => RunOperationAsync(fixture, "reset"));

        Assert.True(File.Exists(marker), $"Git must run the parent prepared reference hook. Operation error: {error}");
        Assert.Equal("child removed and metadata prepared", File.ReadAllText(marker));
        Assert.NotNull(error);
        Assert.Equal(fixture.SourceCommit, Git(fixture.Parent, "rev-parse", "HEAD"));
        Assert.Equal("refs/heads/main", Git(fixture.Parent, "symbolic-ref", "HEAD"));
        foreach (var (path, bytes) in originalFiles)
        {
            Assert.True(File.Exists(path), $"Rollback did not restore {Path.GetRelativePath(_root, path)}.");
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
        Assert.Equal(originalOrigHead, TestGit.TryRun(fixture.Parent, "rev-parse", "--verify", "ORIG_HEAD"));
        AssertChildHistory(fixture);
    }

    private Fixture CreateRepository(bool conflictOnly = false, string? replacement = null)
    {
        var seed = TestGit.CreateRepository(_root, "seed");
        Directory.CreateDirectory(Path.Combine(seed, "nested"));
        File.WriteAllText(Path.Combine(seed, "nested", "tracked.txt"), "child contents");
        File.WriteAllText(Path.Combine(seed, ".gitignore"), "*.tmp\n");
        TestGit.Run(seed, "add", "--all");
        TestGit.Run(seed, "commit", "-m", "child files");

        var parent = TestGit.CreateRepository(_root, "parent");
        TestGit.Run(parent, "config", "submodule.recurse", "false");
        TestGit.Run(parent, "-c", "protocol.file.allow=always", "submodule", "add", seed, ModuleName);
        var module = Path.Combine(parent, ModuleName);
        File.WriteAllText(Path.Combine(parent, ".gitattributes"), "file.txt filter=removal\n");
        TestGit.Run(parent, "add", ".gitattributes");
        TestGit.Run(parent, "commit", "-m", "parent with module");
        var withModule = Git(parent, "rev-parse", "HEAD");
        var childAdmin = Git(module, "rev-parse", "--absolute-git-dir");
        TestGit.Run(module, "switch", "-c", ChildBranch);
        var childCommit = Git(module, "rev-parse", "HEAD");
        var childHeadLog = File.ReadAllBytes(Path.Combine(childAdmin, "logs", "HEAD"));
        Assert.NotEmpty(Git(module, "config", "--local", "--get", "core.worktree"));

        TestGit.Run(parent, "switch", "-c", DestinationBranch);
        TestGit.Run(parent, "rm", "--cached", ModuleName);
        if (!conflictOnly) TestGit.Run(parent, "rm", ".gitmodules");
        if (replacement is not null)
        {
            var blob = Git(parent, "rev-parse", "HEAD:file.txt");
            TestGit.Run(parent, "update-index", "--add", "--cacheinfo", $"100644,{blob},{replacement}");
        }
        File.WriteAllText(Path.Combine(parent, "file.txt"), "parent target");
        TestGit.Run(parent, "add", "file.txt");
        TestGit.Run(parent, "commit", "-m", "remove gitlink");
        var target = Git(parent, "rev-parse", "HEAD");

        if (conflictOnly)
        {
            TestGit.Run(parent, "switch", "-C", "main");
            File.WriteAllText(Path.Combine(parent, "file.txt"), "initial");
            TestGit.Run(parent, "commit", "-am", "different parent without gitlink");
        }
        else
        {
            // Restore the source index without touching the initialized child working directory.
            TestGit.Run(parent, "symbolic-ref", "HEAD", "refs/heads/main");
            TestGit.Run(parent, "read-tree", "--reset", "main");
            File.WriteAllText(Path.Combine(parent, "file.txt"), "initial");
            File.WriteAllText(Path.Combine(parent, ".gitmodules"), Git(parent, "show", "main:.gitmodules") + "\n");
            Assert.Equal(withModule, Git(parent, "rev-parse", "HEAD"));
        }

        TestGit.Run(parent, "config", "submodule.recurse", "true");
        return new(parent, module, childAdmin, childCommit, childHeadLog, Git(parent, "rev-parse", "HEAD"), target);
    }

    private static Task RunOperationAsync(Fixture fixture, string operation)
    {
        var service = new GitService();
        var branch = new BranchInfo(DestinationBranch, BranchKind.Local);
        return operation switch
        {
            "checkout" => service.CheckoutAsync(fixture.Parent, branch),
            "force" => service.ForceCheckoutAsync(fixture.Parent, branch),
            "reset" => service.ResetAsync(fixture.Parent, fixture.TargetCommit, ResetMode.Hard),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
    }

    private static void AssertRemoved(Fixture fixture, bool worktreeRetained)
    {
        Assert.Equal(fixture.TargetCommit, Git(fixture.Parent, "rev-parse", "HEAD"));
        Assert.Empty(Git(fixture.Parent, "ls-files", "--stage", "--", ModuleName));
        Assert.Empty(Git(fixture.Parent, "diff", "--cached", "--name-only", fixture.TargetCommit));
        Assert.Equal("parent target", File.ReadAllText(Path.Combine(fixture.Parent, "file.txt")));
        Assert.Equal(worktreeRetained, Directory.Exists(fixture.Module));
        Assert.False(File.Exists(Path.Combine(fixture.Module, ".git")));
        Assert.False(File.Exists(fixture.ChildFile));
        AssertChildIndexEmptied(fixture);
        AssertChildHistory(fixture);
    }

    private static void AssertChildIndexEmptied(Fixture fixture)
    {
        Assert.True(File.Exists(Path.Combine(fixture.ChildAdmin, "index")));
        Assert.Empty(Git(fixture.Parent, "--git-dir=" + fixture.ChildAdmin, "--work-tree=" + fixture.Parent, "ls-files", "--stage"));
        var worktree = TestGit.TryRun(fixture.Parent, "--git-dir=" + fixture.ChildAdmin, "config", "--local", "--get", "core.worktree");
        Assert.Equal(1, worktree.Exit);
        Assert.Empty(worktree.Stdout);
    }

    private static void AssertChildHistory(Fixture fixture)
    {
        Assert.Equal("refs/heads/" + ChildBranch,
            Git(fixture.Parent, "--git-dir=" + fixture.ChildAdmin, "--work-tree=" + fixture.Parent, "symbolic-ref", "HEAD"));
        Assert.Equal(fixture.ChildCommit,
            Git(fixture.Parent, "--git-dir=" + fixture.ChildAdmin, "--work-tree=" + fixture.Parent, "rev-parse", "HEAD"));
        Assert.Equal(fixture.ChildHeadLog, File.ReadAllBytes(Path.Combine(fixture.ChildAdmin, "logs", "HEAD")));
    }

    private static string ShellPath(string path) => GitHookScript.Literal(path.Replace('\\', '/'));

    private static string Git(string directory, params string[] arguments)
    {
        var result = TestGit.TryRun(directory, arguments);
        Assert.True(result.Exit == 0, $"git {string.Join(' ', arguments)} failed: {result.Stderr}");
        return result.Stdout.ReplaceLineEndings("\n").TrimEnd();
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);

    private sealed record Fixture(string Parent, string Module, string ChildAdmin, string ChildCommit, byte[] ChildHeadLog,
        string SourceCommit, string TargetCommit)
    {
        public string ChildFile => Path.Combine(Module, "nested", "tracked.txt");
    }
}
