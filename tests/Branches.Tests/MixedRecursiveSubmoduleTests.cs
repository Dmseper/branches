using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class MixedRecursiveSubmoduleTests : IDisposable
{
    private const string ContinuingName = "z-continuing";
    private const string RenamedContinuingSection = "renamed-continuing";
    private const string RemovedName = "a-removed";
    private const string MiddleName = "middle";
    private const string TargetBranch = "mixed-transition";
    private const string LocalChildBranch = "local-draft";
    private const string OldContents = "original contents";
    private const string NewContents = "target contents";
    private readonly string _root = TestGit.NewRoot("branches-mixed-recursive");

    [Theory]
    [InlineData("checkout")]
    [InlineData("force")]
    [InlineData("reset")]
    public async Task RecursiveTransitionPublishesBothChildrenAndPreservesUntrackedFiles(string operation)
    {
        var fixture = CreateFixture();
        var keptFiles = new[]
        {
            Path.Combine(fixture.Removed.Worktree, "files", "notes.txt"),
            Path.Combine(fixture.Removed.Worktree, "files", "cache.tmp"),
            Path.Combine(fixture.Continuing.Worktree, "files", "notes.txt")
        };
        foreach (var path in keptFiles) File.WriteAllText(path, Path.GetFileName(path));
        var identities = keptFiles.Select(WorkingTreeFile.CapturePathIdentity).ToArray();
        var removedHeadLog = fixture.Removed.HeadLog();

        await RunAsync(fixture, operation);

        Assert.Equal(fixture.Target, Git(fixture.Parent, "rev-parse", "HEAD"));
        Assert.Equal(operation == "reset" ? "main" : TargetBranch, Git(fixture.Parent, "branch", "--show-current"));
        Assert.Empty(Git(fixture.Parent, "diff", "--cached", "--name-only", fixture.Target));
        Assert.Empty(Git(fixture.Parent, "ls-files", "--stage", "--", RemovedName));
        Assert.Equal(fixture.ChildTarget, Git(fixture.Parent, "rev-parse", ":" + ContinuingName));
        Assert.Equal(NewContents, File.ReadAllText(fixture.ParentFile));
        Assert.Equal(ContinuingName, Git(fixture.Parent, "config", "--file", ".gitmodules", "--get", $"submodule.{ContinuingName}.path"));
        Assert.Equal(1, TestGit.TryRun(fixture.Parent, "config", "--file", ".gitmodules", "--get", $"submodule.{RemovedName}.path").Exit);

        AssertChildRemoved(fixture, removedHeadLog);

        AssertChildContinued(fixture);
        for (var index = 0; index < keptFiles.Length; index++)
        {
            Assert.Equal(Path.GetFileName(keptFiles[index]), File.ReadAllText(keptFiles[index]));
            Assert.Equal(identities[index], WorkingTreeFile.CapturePathIdentity(keptFiles[index]));
        }
    }

    [Theory]
    [InlineData("checkout", false)]
    [InlineData("force", false)]
    [InlineData("reset", false)]
    [InlineData("checkout", true)]
    [InlineData("force", true)]
    [InlineData("reset", true)]
    public async Task MixedTransitionAbortsBeforePublishingWhenASmudgeFilterWritesToTheRemovedChild(string operation, bool parentFilter)
    {
        var fixture = CreateFixture();
        const string draft = "concurrent child draft";
        var marker = InstallConcurrentWriteFilter(fixture, parentFilter ? fixture.Parent : fixture.Continuing.Worktree, draft);
        var originals = SaveMetadata(fixture);

        var error = await Record.ExceptionAsync(() => RunAsync(fixture, operation));

        Assert.True(File.Exists(marker), $"The smudge filter must run before the safety check. Operation error: {error}");
        Assert.True(File.Exists(fixture.Removed.TrackedFile), "The file written by the filter was removed with the submodule.");
        Assert.Equal(draft, File.ReadAllText(fixture.Removed.TrackedFile));
        AssertSourceState(fixture, originals);
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("checkout")]
    [InlineData("force")]
    [InlineData("reset")]
    public async Task TransitionRefusesAnActiveRegistrationRenameBeforeRemovingTheOtherChild(string operation)
    {
        var fixture = CreateFixture(renamedSectionActive: true);
        var originals = SaveMetadata(fixture);

        var error = await Record.ExceptionAsync(() => RunAsync(fixture, operation));

        Assert.True(File.Exists(fixture.Removed.TrackedFile), "The operation removed the unrelated submodule before refusing the registration change.");
        Assert.Equal(OldContents, File.ReadAllText(fixture.Removed.TrackedFile));
        AssertSourceState(fixture, originals);
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("force")]
    [InlineData("reset")]
    public async Task ForcedTransitionUsesTheCommittedRegistrationWhenTheLiveContinuingNameWasRenamed(string operation)
    {
        var fixture = CreateFixture();
        TestGit.Run(fixture.Parent, "config", "--file", ".gitmodules", "--rename-section",
            $"submodule.{ContinuingName}", $"submodule.{RenamedContinuingSection}");
        TestGit.Run(fixture.Parent, "config", $"submodule.{RenamedContinuingSection}.active", "true");
        var originalGitfile = File.ReadAllBytes(fixture.Continuing.Gitfile);
        var removedHeadLog = fixture.Removed.HeadLog();

        await RunAsync(fixture, operation);

        Assert.Equal(fixture.Target, Git(fixture.Parent, "rev-parse", "HEAD"));
        Assert.Equal(NewContents, File.ReadAllText(fixture.ParentFile));
        Assert.Equal(ContinuingName, Git(fixture.Parent, "config", "--file", ".gitmodules", "--get", $"submodule.{ContinuingName}.path"));
        Assert.Equal(1, TestGit.TryRun(fixture.Parent, "config", "--file", ".gitmodules", "--get", $"submodule.{RenamedContinuingSection}.path").Exit);
        Assert.Equal(originalGitfile, File.ReadAllBytes(fixture.Continuing.Gitfile));
        AssertChildRemoved(fixture, removedHeadLog);
        AssertChildContinued(fixture);
    }

    [Theory]
    [InlineData("checkout")]
    [InlineData("force")]
    [InlineData("reset")]
    public async Task TransitionLeavesAContinuingChildWithAnInactiveRenamedRegistrationUntouched(string operation)
    {
        var fixture = CreateFixture(renamedSectionActive: false);
        var contents = operation == "checkout" ? OldContents : "inactive child draft";
        if (operation != "checkout") File.WriteAllText(fixture.Continuing.TrackedFile, contents);
        var removedHeadLog = fixture.Removed.HeadLog();
        var originals = ChildMetadataPaths(fixture.Continuing).ToDictionary(path => path, File.ReadAllBytes);

        await RunAsync(fixture, operation);

        Assert.Equal(fixture.Target, Git(fixture.Parent, "rev-parse", "HEAD"));
        Assert.Equal(NewContents, File.ReadAllText(fixture.ParentFile));
        Assert.Equal(fixture.ChildTarget, Git(fixture.Parent, "rev-parse", ":" + ContinuingName));
        Assert.Equal(contents, File.ReadAllText(fixture.Continuing.TrackedFile));
        Assert.Equal(fixture.Continuing.Source, Git(fixture.Continuing.Worktree, "rev-parse", "HEAD"));
        Assert.Equal(LocalChildBranch, Git(fixture.Continuing.Worktree, "branch", "--show-current"));
        foreach (var (path, bytes) in originals) Assert.Equal(bytes, File.ReadAllBytes(path));
        AssertChildRemoved(fixture, removedHeadLog);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckoutLeavesBothChildrenUntouchedWhenTheirOlderActiveRegistrationHasLocalEdits(bool staged)
    {
        var fixture = CreateFixture(renamedSectionActive: false);
        const string draft = "local edit before deactivation";
        File.WriteAllText(fixture.Continuing.TrackedFile, draft);
        if (staged) TestGit.Run(fixture.Continuing.Worktree, "add", "files/tracked.txt");
        var originals = SaveMetadata(fixture);

        var error = await Record.ExceptionAsync(() => RunAsync(fixture, "checkout"));

        Assert.True(File.Exists(fixture.Removed.TrackedFile), "Checkout removed the sibling before checking the outgoing active worktree.");
        Assert.Equal(OldContents, File.ReadAllText(fixture.Removed.TrackedFile));
        AssertSourceState(fixture, originals, continuingContents: draft);
        Assert.NotNull(error);
    }

    [Fact]
    public async Task CheckoutAdvancesAnAbsorbedMiddleWithAMixedTransitionInsideIt()
    {
        var (outer, outerTarget, inner) = CreateNestedFixture();
        var removedHeadLog = inner.Removed.HeadLog();

        await new GitService().CheckoutAsync(outer, new BranchInfo(TargetBranch, BranchKind.Local),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(outerTarget, Git(outer, "rev-parse", "HEAD"));
        Assert.Equal(inner.Target, Git(outer, "rev-parse", ":" + MiddleName));
        Assert.Equal(inner.Target, Git(inner.Parent, "rev-parse", "HEAD"));
        Assert.Empty(Git(inner.Parent, "branch", "--show-current"));
        Assert.Equal(inner.Source, Git(inner.Parent, "rev-parse", "refs/heads/" + LocalChildBranch));
        Assert.Equal(NewContents, File.ReadAllText(inner.ParentFile));
        Assert.Empty(Git(inner.Parent, "ls-files", "--stage", "--", RemovedName));
        AssertChildRemoved(inner, removedHeadLog);
        AssertChildContinued(inner);
    }

    [Fact]
    public async Task HardResetDoesNotPublishAnyPartOfANestedMixedTransitionAfterAConcurrentWrite()
    {
        var (outer, outerTarget, inner) = CreateNestedFixture();
        const string draft = "concurrent nested draft";
        var marker = InstallConcurrentWriteFilter(inner, inner.Continuing.Worktree, draft);
        var outerSource = Git(outer, "rev-parse", "HEAD");
        var outerIndex = Path.Combine(outer, ".git", "index");
        var originalIndex = File.ReadAllBytes(outerIndex);
        var originals = SaveMetadata(inner);

        var error = await Record.ExceptionAsync(() => new GitService().ResetAsync(outer, outerTarget, ResetMode.Hard,
            TestContext.Current.CancellationToken));

        Assert.True(File.Exists(marker), $"The nested smudge filter must run before the safety check. Operation error: {error}");
        Assert.Equal(draft, File.ReadAllText(inner.Removed.TrackedFile));
        Assert.Equal(outerSource, Git(outer, "rev-parse", "HEAD"));
        Assert.Equal(originalIndex, File.ReadAllBytes(outerIndex));
        AssertSourceState(inner, originals, branch: LocalChildBranch);
        Assert.NotNull(error);
    }

    private static void AssertChildContinued(Fixture fixture)
    {
        Assert.True(File.Exists(fixture.Continuing.Gitfile));
        Assert.Equal(fixture.ChildTarget, Git(fixture.Parent, "rev-parse", ":" + ContinuingName));
        Assert.Equal(fixture.ChildTarget, Git(fixture.Continuing.Worktree, "rev-parse", "HEAD"));
        Assert.Empty(Git(fixture.Continuing.Worktree, "branch", "--show-current"));
        Assert.Equal(fixture.Continuing.Source, Git(fixture.Continuing.Worktree, "rev-parse", "refs/heads/" + LocalChildBranch));
        Assert.Equal(NewContents, Git(fixture.Continuing.Worktree, "show", ":files/tracked.txt"));
        Assert.Equal(NewContents, File.ReadAllText(fixture.Continuing.TrackedFile));
        Assert.NotEmpty(Git(fixture.Continuing.Worktree, "config", "--local", "--get", "core.worktree"));
        Assert.Equal(fixture.ChildTarget, Git(fixture.Continuing.Worktree, "reflog", "-1", "--format=%H", "HEAD"));
    }

    private static void AssertChildRemoved(Fixture fixture, byte[] removedHeadLog)
    {
        Assert.False(File.Exists(fixture.Removed.Gitfile));
        Assert.False(File.Exists(fixture.Removed.TrackedFile));
        Assert.True(File.Exists(fixture.Removed.AdminFile("index")));
        Assert.Empty(Git(fixture.Parent, "--git-dir=" + fixture.Removed.Admin, "--work-tree=" + fixture.Parent, "ls-files", "--stage"));
        Assert.Equal(1, TestGit.TryRun(fixture.Parent, "--git-dir=" + fixture.Removed.Admin,
            "config", "--local", "--get", "core.worktree").Exit);
        Assert.Equal("refs/heads/" + LocalChildBranch,
            Git(fixture.Parent, "--git-dir=" + fixture.Removed.Admin, "--work-tree=" + fixture.Parent, "symbolic-ref", "HEAD"));
        Assert.Equal(fixture.Removed.Source,
            Git(fixture.Parent, "--git-dir=" + fixture.Removed.Admin, "--work-tree=" + fixture.Parent, "rev-parse", "HEAD"));
        Assert.Equal(removedHeadLog, fixture.Removed.HeadLog());
    }

    private static IEnumerable<string> ChildMetadataPaths(Child child) =>
        [child.AdminFile("index"), child.AdminFile("config"), child.Gitfile, child.AdminFile("logs/HEAD")];

    private static Dictionary<string, byte[]> SaveMetadata(Fixture fixture) => new[]
        {
            Path.Combine(Git(fixture.Parent, "rev-parse", "--absolute-git-dir"), "index"), Path.Combine(fixture.Parent, ".gitmodules")
        }.Concat(ChildMetadataPaths(fixture.Removed)).Concat(ChildMetadataPaths(fixture.Continuing))
        .ToDictionary(path => path, File.ReadAllBytes);

    private void AssertSourceState(Fixture fixture, IReadOnlyDictionary<string, byte[]> originals,
        string continuingContents = OldContents, string branch = "main")
    {
        Assert.Equal(fixture.Source, Git(fixture.Parent, "rev-parse", "HEAD"));
        Assert.Equal(branch, Git(fixture.Parent, "branch", "--show-current"));
        Assert.Equal(OldContents, File.ReadAllText(fixture.ParentFile));
        Assert.Equal(continuingContents, File.ReadAllText(fixture.Continuing.TrackedFile));
        foreach (var (path, bytes) in originals)
        {
            Assert.True(File.Exists(path), $"The operation removed {Path.GetRelativePath(_root, path)}.");
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
        foreach (var child in new[] { fixture.Continuing, fixture.Removed })
        {
            Assert.Equal(child.Source, Git(child.Worktree, "rev-parse", "HEAD"));
            Assert.Equal(LocalChildBranch, Git(child.Worktree, "branch", "--show-current"));
        }
    }

    private Fixture CreateFixture(bool? renamedSectionActive = null)
    {
        var continuingOrigin = CreateChildOrigin("continuing-origin");
        var continuingSource = Git(continuingOrigin, "rev-parse", "HEAD");
        File.WriteAllText(Path.Combine(continuingOrigin, "files", "tracked.txt"), NewContents);
        TestGit.Run(continuingOrigin, "commit", "-am", "advance submodule");
        var childTarget = Git(continuingOrigin, "rev-parse", "HEAD");
        var removedOrigin = CreateChildOrigin("removed-origin");

        var parent = TestGit.CreateRepository(_root, "parent");
        TestGit.Run(parent, "config", "submodule.recurse", "false");
        var continuing = AddChild(parent, ContinuingName, continuingOrigin, continuingSource);
        var removed = AddChild(parent, RemovedName, removedOrigin, Git(removedOrigin, "rev-parse", "HEAD"));
        var parentFile = Path.Combine(parent, "0-parent.txt");
        var gitmodules = Path.Combine(parent, ".gitmodules");
        File.WriteAllText(parentFile, OldContents);
        File.WriteAllText(Path.Combine(parent, ".gitattributes"), "0-parent.txt filter=mixed\n");
        TestGit.Run(parent, "add", "--all");
        TestGit.Run(parent, "commit", "-m", "parent with both submodules");
        var source = Git(parent, "rev-parse", "HEAD");
        var originalRegistration = File.ReadAllBytes(gitmodules);

        TestGit.Run(parent, "switch", "-c", TargetBranch);
        TestGit.Run(parent, "rm", "--cached", RemovedName);
        TestGit.Run(parent, "config", "--file", ".gitmodules", "--remove-section", $"submodule.{RemovedName}");
        if (renamedSectionActive is { } active)
        {
            TestGit.Run(parent, "config", "--file", ".gitmodules", "--rename-section", $"submodule.{ContinuingName}", $"submodule.{RenamedContinuingSection}");
            TestGit.Run(parent, "config", $"submodule.{ContinuingName}.active", "true");
            TestGit.Run(parent, "config", $"submodule.{RenamedContinuingSection}.active", active ? "true" : "false");
        }
        File.WriteAllText(parentFile, NewContents);
        TestGit.Run(parent, "add", ".gitmodules", "0-parent.txt");
        TestGit.Run(parent, "update-index", "--cacheinfo", $"160000,{childTarget},{ContinuingName}");
        TestGit.Run(parent, "commit", "-m", "advance one submodule and remove another");
        var target = Git(parent, "rev-parse", "HEAD");

        TestGit.Run(parent, "symbolic-ref", "HEAD", "refs/heads/main");
        TestGit.Run(parent, "read-tree", "--reset", "main");
        File.WriteAllBytes(gitmodules, originalRegistration);
        File.WriteAllText(parentFile, OldContents);
        TestGit.Run(parent, "config", "submodule.recurse", "true");
        Assert.Empty(Git(parent, "status", "--porcelain"));
        return new(parent, parentFile, source, target, childTarget, continuing, removed);
    }

    private (string Outer, string Target, Fixture Inner) CreateNestedFixture()
    {
        var origin = CreateFixture();
        var outer = TestGit.CreateRepository(_root, "outer");
        TestGit.Run(outer, "config", "submodule.recurse", "false");
        var middle = AddChild(outer, MiddleName, origin.Parent, origin.Source).Worktree;
        TestGit.Run(outer, "-c", "protocol.file.allow=always", "submodule", "update", "--init", "--recursive");
        TestGit.Run(middle, "switch", "-C", LocalChildBranch, origin.Source);
        var continuing = ReadInitializedChild(ContinuingName);
        var removed = ReadInitializedChild(RemovedName);
        TestGit.Run(outer, "add", "--all");
        TestGit.Run(outer, "commit", "-m", "parent with nested submodules");

        TestGit.Run(outer, "switch", "-c", TargetBranch);
        TestGit.Run(outer, "update-index", "--cacheinfo", $"160000,{origin.Target},{MiddleName}");
        TestGit.Run(outer, "commit", "-m", "advance the middle submodule");
        var target = Git(outer, "rev-parse", "HEAD");
        TestGit.Run(outer, "symbolic-ref", "HEAD", "refs/heads/main");
        TestGit.Run(outer, "read-tree", "--reset", "main");
        TestGit.Run(outer, "config", "submodule.recurse", "true");
        TestGit.Run(middle, "config", "submodule.recurse", "false");
        Assert.Empty(Git(outer, "status", "--porcelain"));

        var inner = new Fixture(middle, Path.Combine(middle, Path.GetFileName(origin.ParentFile)), origin.Source,
            origin.Target, origin.ChildTarget, continuing, removed);
        return (outer, target, inner);

        Child ReadInitializedChild(string name)
        {
            var path = Path.Combine(middle, name);
            TestGit.Run(path, "switch", "-c", LocalChildBranch);
            return new(path, Git(path, "rev-parse", "--absolute-git-dir"), Git(path, "rev-parse", "HEAD"));
        }
    }

    private string InstallConcurrentWriteFilter(Fixture fixture, string filterRepository, string draft)
    {
        var marker = Path.Combine(_root, "filter-ran");
        var file = ShellPath(fixture.Removed.TrackedFile);
        var directory = ShellPath(Path.GetDirectoryName(fixture.Removed.TrackedFile)!);
        TestGit.Run(filterRepository, "config", "filter.mixed.smudge",
            $"mkdir -p {directory} && printf '%s' {GitHookScript.Literal(draft)} > {file} && printf yes > {ShellPath(marker)} && cat");
        return marker;
    }

    private string CreateChildOrigin(string name)
    {
        var origin = TestGit.CreateRepository(_root, name);
        Directory.CreateDirectory(Path.Combine(origin, "files"));
        File.WriteAllText(Path.Combine(origin, "files", "tracked.txt"), OldContents);
        File.WriteAllText(Path.Combine(origin, ".gitattributes"), "files/tracked.txt filter=mixed\n");
        File.WriteAllText(Path.Combine(origin, ".gitignore"), "*.tmp\n");
        TestGit.Run(origin, "add", "--all");
        TestGit.Run(origin, "commit", "-m", "submodule source");
        return origin;
    }

    private static Child AddChild(string parent, string name, string origin, string source)
    {
        TestGit.Run(parent, "-c", "protocol.file.allow=always", "submodule", "add", "--", origin, name);
        var worktree = Path.Combine(parent, name);
        TestGit.Run(worktree, "switch", "-c", LocalChildBranch, source);
        return new(worktree, Git(worktree, "rev-parse", "--absolute-git-dir"), source);
    }

    private static Task RunAsync(Fixture fixture, string operation)
    {
        var git = new GitService();
        var branch = new BranchInfo(TargetBranch, BranchKind.Local);
        return operation switch
        {
            "checkout" => git.CheckoutAsync(fixture.Parent, branch),
            "force" => git.ForceCheckoutAsync(fixture.Parent, branch),
            "reset" => git.ResetAsync(fixture.Parent, fixture.Target, ResetMode.Hard),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
    }

    private static string ShellPath(string path) => GitHookScript.Literal(path.Replace('\\', '/'));

    private static string Git(string directory, params string[] args)
    {
        var result = TestGit.TryRun(directory, args);
        Assert.True(result.Exit == 0, $"git {string.Join(' ', args)} failed: {result.Stderr}");
        return result.Stdout.ReplaceLineEndings("\n").TrimEnd();
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);

    private sealed record Fixture(string Parent, string ParentFile, string Source, string Target, string ChildTarget, Child Continuing, Child Removed);

    private sealed record Child(string Worktree, string Admin, string Source)
    {
        public string TrackedFile => Path.Combine(Worktree, "files", "tracked.txt");
        public string Gitfile => Path.Combine(Worktree, ".git");
        public byte[] HeadLog() => File.ReadAllBytes(AdminFile("logs/HEAD"));
        public string AdminFile(string path) => Path.Combine(Admin, path);
    }
}
