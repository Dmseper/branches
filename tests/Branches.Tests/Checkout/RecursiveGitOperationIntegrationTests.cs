using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class RecursiveGitOperationIntegrationTests : IDisposable
{
    private const string LateDraft = "late independent draft";
    private readonly string _root = TestGit.NewRoot("branches-recursive-operation");

    [Theory]
    [InlineData("switch", "files")]
    [InlineData("force", "files")]
    [InlineData("reset", "files")]
    [InlineData("switch", "reftable")]
    [InlineData("force", "reftable")]
    [InlineData("reset", "reftable")]
    public async Task RecursiveOperationsPublishParentAndBothChildren(string operation, string format)
    {
        var fixture = CreateFixture(format);

        await RunOperationAsync(fixture, operation);

        AssertTargetState(fixture, operation == "reset" ? "main" : "topic");
        foreach (var child in fixture.Children) Assert.Empty(Git(child.Path, "status", "--short", "--untracked-files=all"));
        Assert.Empty(Git(fixture.Parent, "status", "--short", "--untracked-files=all"));
    }

    [Theory]
    [InlineData("switch", "files")]
    [InlineData("reset", "reftable")]
    public async Task RecursiveOperationsMaterializeChildrenWhenParentChangesOnlyGitlinks(string operation, string format)
    {
        var fixture = CreateFixture(format, changeParentFile: false);
        Assert.Equal("a-module\nz-module", Git(fixture.Parent, "diff", "--name-only", fixture.OldParent, fixture.NewParent));

        await RunOperationAsync(fixture, operation);

        AssertTargetState(fixture, operation == "reset" ? "main" : "topic", parentContents: "old parent");
    }

    [Theory]
    [InlineData("switch", true, true, false)]
    [InlineData("force", true, true, false)]
    [InlineData("reset", true, true, false)]
    [InlineData("switch", false, true, false)]
    [InlineData("force", false, true, false)]
    [InlineData("reset", false, true, false)]
    [InlineData("switch", true, false, false)]
    [InlineData("force", true, false, false)]
    [InlineData("reset", true, false, false)]
    [InlineData("switch", false, false, false)]
    [InlineData("force", false, false, false)]
    [InlineData("reset", false, false, false)]
    [InlineData("switch", true, true, true)]
    [InlineData("force", false, true, true)]
    [InlineData("reset", true, false, true)]
    public async Task RecursiveOperationsGuardParentWritesWhenAnUninitializedGitlinkChanges(
        string operation, bool addModule, bool writeLateDraft, bool emptyStorage)
    {
        var parent = InitRepository("parent", "files");
        var module = InitRepository("uncloned-module", "files");
        File.WriteAllText(Path.Combine(module, "child.txt"), "child contents");
        TestGit.Run(module, "add", "child.txt");
        TestGit.Run(module, "commit", "-m", "child");
        var moduleCommit = Git(module, "rev-parse", "HEAD");
        File.WriteAllText(Path.Combine(parent, ".gitattributes"), "a.txt filter=recursive\n");
        File.WriteAllText(Path.Combine(parent, "a.txt"), "old a");
        var draft = Path.Combine(parent, "z.txt");
        File.WriteAllText(draft, "old z");
        TestGit.Run(parent, "add", "--all");
        if (!addModule) StageModule();
        TestGit.Run(parent, "commit", "-m", "old parent");
        var original = Git(parent, "rev-parse", "HEAD");

        TestGit.Run(parent, "switch", "-c", "topic");
        File.WriteAllText(Path.Combine(parent, "a.txt"), "target a");
        File.WriteAllText(draft, "target z");
        TestGit.Run(parent, "add", "a.txt", "z.txt");
        if (addModule) StageModule();
        else
        {
            TestGit.Run(parent, "rm", ".gitmodules");
            TestGit.Run(parent, "rm", "--cached", "module");
        }
        TestGit.Run(parent, "commit", "-m", "target parent");
        var target = Git(parent, "rev-parse", "HEAD");
        TestGit.Run(parent, "switch", "main");
        TestGit.Run(parent, "config", "submodule.recurse", "true");
        var storage = Path.Combine(parent, ".git", "modules");
        Assert.False(Directory.Exists(storage));
        if (emptyStorage) Directory.CreateDirectory(storage);
        var originalIndex = IndexBytes(parent);
        var marker = Path.Combine(_root, "uninitialized-smudge-ran");
        var smudge = writeLateDraft ? WriteDraft(draft, marker) : $"printf yes > {Quote(marker)}";
        TestGit.Run(parent, "config", "filter.recursive.smudge", smudge + " && cat");

        var error = await Record.ExceptionAsync(() => RunOperationAsync(parent, target, operation));

        Assert.True(File.Exists(marker), $"The parent smudge filter must run. Operation error: {error}");
        if (writeLateDraft)
        {
            Assert.Equal(LateDraft, File.ReadAllText(draft));
            Assert.NotNull(error);
            Assert.Equal(original, Git(parent, "rev-parse", "HEAD"));
            Assert.Equal(originalIndex, IndexBytes(parent));
            Assert.Equal("old a", File.ReadAllText(Path.Combine(parent, "a.txt")));
        }
        else
        {
            Assert.Null(error);
            Assert.Equal(target, Git(parent, "rev-parse", "HEAD"));
            Assert.Equal("target z", File.ReadAllText(draft));
            Assert.Equal(addModule ? moduleCommit : "", Git(parent, "ls-files", "--format=%(objectname)", "--", "module"));
            Assert.Empty(Git(parent, "status", "--short"));
        }
        Assert.False(File.Exists(Path.Combine(parent, "module", ".git")));
        Assert.Equal(emptyStorage, Directory.Exists(storage));
        if (emptyStorage) Assert.Empty(Directory.EnumerateFileSystemEntries(storage));

        void StageModule()
        {
            File.WriteAllText(Path.Combine(parent, ".gitmodules"), "[submodule \"module\"]\n\tpath = module\n\turl = ../uncloned-module\n");
            TestGit.Run(parent, "add", ".gitmodules");
            TestGit.Run(parent, "update-index", "--add", "--cacheinfo", $"160000,{moduleCommit},module");
        }
    }

    [Theory]
    [InlineData("switch")]
    [InlineData("force")]
    [InlineData("reset")]
    public async Task RecursiveOperationsDoNotSkipAContinuingActiveSubmoduleWhenAnotherIsRemoved(string operation)
    {
        var parent = InitRepository("parent", "files");
        var seed = InitRepository("module-origin", "files");
        var before = Commit(seed, "old child");
        var after = Commit(seed, "new child");
        var modules = Path.Combine(parent, ".gitmodules");
        const string continuing = "[submodule \"continuing\"]\n\tpath = continuing\n\turl = ../module-origin\n";
        File.WriteAllText(modules, continuing + "[submodule \"gone\"]\n\tpath = gone\n\turl = ../module-origin\n");
        TestGit.Run(parent, "add", ".gitmodules");
        TestGit.Run(parent, "update-index", "--add", "--cacheinfo", $"160000,{before},continuing");
        TestGit.Run(parent, "update-index", "--add", "--cacheinfo", $"160000,{before},gone");
        TestGit.Run(parent, "commit", "-m", "old parent");
        var original = Git(parent, "rev-parse", "HEAD");
        TestGit.Run(parent, "switch", "-c", "topic");
        File.WriteAllText(modules, continuing);
        TestGit.Run(parent, "add", ".gitmodules");
        TestGit.Run(parent, "rm", "--cached", "gone");
        TestGit.Run(parent, "update-index", "--cacheinfo", $"160000,{after},continuing");
        TestGit.Run(parent, "commit", "-m", "target parent");
        var target = Git(parent, "rev-parse", "HEAD");
        TestGit.Run(parent, "switch", "main");
        TestGit.Run(parent, "config", "submodule.recurse", "true");
        TestGit.Run(parent, "config", "submodule.continuing.active", "true");

        await Assert.ThrowsAsync<GitOperationException>(() => RunOperationAsync(parent, target, operation));

        Assert.Equal(original, Git(parent, "rev-parse", "HEAD"));
        Assert.Equal(before, Git(parent, "rev-parse", ":continuing"));
        Assert.Equal(before, Git(parent, "rev-parse", ":gone"));

        static string Commit(string repository, string message)
        {
            TestGit.Run(repository, "commit", "--allow-empty", "-m", message);
            return Git(repository, "rev-parse", "HEAD");
        }
    }

    [Fact]
    public async Task RecursiveSwitchDoesNotIgnoreAnActiveNameInLocallyEditedGitmodules()
    {
        var parent = InitRepository("parent", "files");
        var module = InitRepository("module-origin", "files");
        TestGit.Run(module, "commit", "--allow-empty", "-m", "child");
        var child = Git(module, "rev-parse", "HEAD");
        var modules = Path.Combine(parent, ".gitmodules");
        const string registration = "[submodule \"module\"]\n\tpath = module\n\turl = ../module-origin\n";
        File.WriteAllText(modules, registration);
        TestGit.Run(parent, "add", ".gitmodules");
        TestGit.Run(parent, "commit", "-m", "register module");
        var original = Git(parent, "rev-parse", "HEAD");
        TestGit.Run(parent, "switch", "-c", "topic");
        TestGit.Run(parent, "update-index", "--add", "--cacheinfo", $"160000,{child},module");
        TestGit.Run(parent, "commit", "-m", "add gitlink");
        TestGit.Run(parent, "switch", "main");
        TestGit.Run(parent, "config", "submodule.recurse", "true");
        TestGit.Run(parent, "config", "submodule.local.active", "true");
        var local = registration.Replace("\"module\"", "\"local\"", StringComparison.Ordinal);
        File.WriteAllText(modules, local);

        await Assert.ThrowsAsync<GitOperationException>(() =>
            new GitService().CheckoutAsync(parent, new BranchInfo("topic", BranchKind.Local)));

        Assert.Equal(original, Git(parent, "rev-parse", "HEAD"));
        Assert.Empty(Git(parent, "ls-files", "--", "module"));
        Assert.Equal(local, File.ReadAllText(modules));
    }

    [Theory]
    [InlineData("switch", "files")]
    [InlineData("force", "files")]
    [InlineData("reset", "files")]
    [InlineData("switch", "reftable")]
    [InlineData("force", "reftable")]
    [InlineData("reset", "reftable")]
    public async Task RecursiveOperationsPreserveDraftWrittenBySecondChildSmudge(string operation, string format)
    {
        var fixture = CreateFixture(format);
        var marker = Path.Combine(_root, "smudge-ran");
        var second = fixture.Children[1];
        var draft = Path.Combine(second.Path, "z.txt");
        TestGit.Run(second.Path, "config", "filter.recursive.smudge",
            $"printf '{LateDraft}' > {Quote(draft)} && printf yes > {Quote(marker)} && cat");

        var error = await Record.ExceptionAsync(() => RunOperationAsync(fixture, operation));

        Assert.True(File.Exists(marker), "The second submodule's smudge filter must run to introduce the concurrent write.");
        Assert.Equal(LateDraft, File.ReadAllText(draft));
        AssertSourceState(fixture, (second.Name, LateDraft));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("switch", "files")]
    [InlineData("force", "files")]
    [InlineData("reset", "files")]
    [InlineData("switch", "reftable")]
    [InlineData("force", "reftable")]
    [InlineData("reset", "reftable")]
    public async Task RecursiveOperationsLeaveAllReposUnchangedWhenSecondChildFilterFails(string operation, string format)
    {
        var fixture = CreateFixture(format);
        var marker = Path.Combine(_root, "required-smudge-ran");
        var second = fixture.Children[1];
        TestGit.Run(second.Path, "config", "filter.recursive.required", "true");
        TestGit.Run(second.Path, "config", "filter.recursive.clean", "cat");
        TestGit.Run(second.Path, "config", "filter.recursive.smudge", $"printf yes > {Quote(marker)} && exit 1");

        var error = await Record.ExceptionAsync(() => RunOperationAsync(fixture, operation));

        Assert.True(File.Exists(marker), "Git must reach the failing required filter in the second submodule.");
        AssertSourceState(fixture);
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("switch", "files", false)]
    [InlineData("force", "files", false)]
    [InlineData("reset", "files", false)]
    [InlineData("switch", "reftable", false)]
    [InlineData("force", "reftable", false)]
    [InlineData("reset", "reftable", false)]
    [InlineData("switch", "files", true)]
    [InlineData("force", "files", true)]
    [InlineData("reset", "files", true)]
    [InlineData("switch", "reftable", true)]
    [InlineData("force", "reftable", true)]
    [InlineData("reset", "reftable", true)]
    public async Task RecursiveOperationsProtectNestedSubmoduleWorktrees(string operation, string format, bool writeLateDraft)
    {
        var (parent, middle, leaf) = CreateNestedFixture(format);
        var marker = Path.Combine(_root, "nested-smudge-ran");
        var draft = Path.Combine(leaf.Path, "z.txt");
        var smudge = $"printf yes > {Quote(marker)} && cat";
        if (writeLateDraft) smudge = $"printf '{LateDraft}' > {Quote(draft)} && " + smudge;
        TestGit.Run(leaf.Path, "config", "filter.recursive.smudge", smudge);

        var error = await Record.ExceptionAsync(() => RunOperationAsync(parent.Path, parent.Target, operation));

        Assert.True(File.Exists(marker), "The nested submodule's smudge filter must run.");
        if (writeLateDraft)
        {
            Assert.NotNull(error);
            Assert.Equal(LateDraft, File.ReadAllText(draft));
            foreach (var repository in new[] { parent, middle, leaf })
            {
                Assert.Equal(repository.Source, Git(repository.Path, "rev-parse", "HEAD"));
                Assert.Equal(repository.OriginalIndex, IndexBytes(repository.Path));
            }
            Assert.Equal("old parent", File.ReadAllText(Path.Combine(parent.Path, "file.txt")));
            Assert.Equal("old middle", File.ReadAllText(Path.Combine(middle.Path, "file.txt")));
        }
        else
        {
            Assert.Null(error);
            foreach (var repository in new[] { parent, middle, leaf })
            {
                Assert.Equal(repository.Target, Git(repository.Path, "rev-parse", "HEAD"));
                Assert.Empty(Git(repository.Path, "status", "--short", "--untracked-files=all"));
            }
            Assert.Equal("target parent", File.ReadAllText(Path.Combine(parent.Path, "file.txt")));
            Assert.Equal("target middle", File.ReadAllText(Path.Combine(middle.Path, "file.txt")));
            Assert.Equal("leaf new z", File.ReadAllText(draft));
            Assert.Equal(middle.Target, Git(parent.Path, "rev-parse", ":middle"));
            Assert.Equal(leaf.Target, Git(middle.Path, "rev-parse", ":leaf"));
            Assert.Equal(operation == "reset" ? "main" : "topic", Git(parent.Path, "symbolic-ref", "--short", "HEAD"));
        }
    }

    [Theory]
    [InlineData("switch", "files", "leaf-to-middle")]
    [InlineData("force", "files", "leaf-to-middle")]
    [InlineData("reset", "files", "leaf-to-middle")]
    [InlineData("force", "reftable", "leaf-to-middle")]
    [InlineData("reset", "reftable", "leaf-to-middle")]
    [InlineData("switch", "files", "leaf-to-root")]
    [InlineData("force", "files", "leaf-to-root")]
    [InlineData("reset", "files", "leaf-to-root")]
    [InlineData("force", "reftable", "leaf-to-root")]
    [InlineData("reset", "reftable", "leaf-to-root")]
    [InlineData("switch", "files", "root-to-leaf")]
    [InlineData("force", "files", "root-to-leaf")]
    [InlineData("reset", "files", "root-to-leaf")]
    [InlineData("force", "reftable", "root-to-leaf")]
    [InlineData("reset", "reftable", "root-to-leaf")]
    public async Task RecursiveOperationsPreserveDraftWrittenAcrossNestedWorktrees(string operation, string format, string direction)
    {
        var (parent, middle, leaf) = CreateNestedFixture(format, filterParent: direction == "root-to-leaf");
        var parentFile = Path.Combine(parent.Path, "file.txt");
        var middleFile = Path.Combine(middle.Path, "file.txt");
        var leafFile = Path.Combine(leaf.Path, "z.txt");
        var (filterRepository, filter, draft) = direction switch
        {
            "leaf-to-middle" => (leaf.Path, "recursive", middleFile),
            "leaf-to-root" => (leaf.Path, "recursive", parentFile),
            "root-to-leaf" => (parent.Path, "parent", leafFile),
            _ => throw new ArgumentOutOfRangeException(nameof(direction))
        };
        var marker = Path.Combine(_root, "cross-repository-smudge-ran");
        TestGit.Run(filterRepository, "config", $"filter.{filter}.smudge", WriteDraft(draft, marker) + " && cat");

        var error = await Record.ExceptionAsync(() => RunOperationAsync(parent.Path, parent.Target, operation));

        Assert.True(File.Exists(marker), $"The smudge filter must run. Operation error: {error}");
        Assert.Equal(LateDraft, File.ReadAllText(draft));
        AssertNestedSourceState(parent, middle, leaf);
        Assert.Equal(draft == parentFile ? LateDraft : "old parent", File.ReadAllText(parentFile));
        Assert.Equal(draft == middleFile ? LateDraft : "old middle", File.ReadAllText(middleFile));
        Assert.Equal(draft == leafFile ? LateDraft : "leaf old z", File.ReadAllText(leafFile));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("switch", "files")]
    [InlineData("force", "files")]
    [InlineData("reset", "files")]
    [InlineData("force", "reftable")]
    [InlineData("reset", "reftable")]
    public async Task RecursiveOperationsPreserveDraftWrittenIntoSiblingWorktree(string operation, string format)
    {
        var fixture = CreateFixture(format);
        var first = fixture.Children[0];
        var second = fixture.Children[1];
        var draft = Path.Combine(second.Path, "z.txt");
        var marker = Path.Combine(_root, "sibling-smudge-ran");
        TestGit.Run(first.Path, "config", "filter.recursive.smudge", WriteDraft(draft, marker) + " && cat");

        var error = await Record.ExceptionAsync(() => RunOperationAsync(fixture, operation));

        Assert.True(File.Exists(marker), $"The first sibling's smudge filter must run. Operation error: {error}");
        Assert.Equal(LateDraft, File.ReadAllText(draft));
        AssertSourceState(fixture, (second.Name, LateDraft));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task RecursiveResetWithPreviewPreservesDraftWrittenByParentCleanFilter(string format)
    {
        var (parent, middle, leaf) = CreateNestedFixture(format, filterParent: true);
        var draft = Path.Combine(leaf.Path, "z.txt");
        var marker = Path.Combine(_root, "preview-clean-ran");
        var armed = Path.Combine(_root, "preview-clean-armed");
        var parentFile = Path.Combine(parent.Path, "file.txt");
        File.WriteAllText(parentFile, "local parent edit");
        TestGit.Run(parent.Path, "config", "submodule.middle.ignore", "all");
        TestGit.Run(parent.Path, "config", "filter.parent.clean",
            $"if test -f {Quote(armed)} && ! test -f {Quote(marker)}; then {WriteDraft(draft, marker)} || exit 1; fi; cat");
        var service = new GitService();
        var preview = await service.GetResetPreviewAsync(parent.Path, parent.Target);
        Assert.Contains("M file.txt", preview.UncommittedFiles);
        Assert.False(File.Exists(marker));
        File.WriteAllText(armed, "armed");

        var error = await Record.ExceptionAsync(() => service.ResetAsync(parent.Path, parent.Target, ResetMode.Hard, preview: preview));

        Assert.True(File.Exists(marker), $"Reset preview validation must reach the clean filter. Operation error: {error}");
        Assert.Equal(LateDraft, File.ReadAllText(draft));
        AssertNestedSourceState(parent, middle, leaf);
        Assert.Equal("local parent edit", File.ReadAllText(parentFile));
        Assert.Equal("old middle", File.ReadAllText(Path.Combine(middle.Path, "file.txt")));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("force", "files", false)]
    [InlineData("reset", "files", false)]
    [InlineData("force", "reftable", false)]
    [InlineData("reset", "reftable", false)]
    [InlineData("force", "files", true)]
    [InlineData("reset", "files", true)]
    [InlineData("force", "reftable", true)]
    [InlineData("reset", "reftable", true)]
    public async Task RecursiveForceOperationsProtectShallowLeafWithoutOldGitlinkCommit(string operation, string format, bool writeLateDraft)
    {
        var parent = InitRepository("parent", format);
        var child = AddSubmodule(parent, "module", format, shallow: true);
        File.WriteAllText(Path.Combine(parent, "file.txt"), "old parent");
        TestGit.Run(parent, "add", "file.txt");
        TestGit.Run(parent, "update-index", "--cacheinfo", "160000", child.Source, child.Name);
        TestGit.Run(parent, "commit", "-m", "record old gitlink");
        var oldParent = Git(parent, "rev-parse", "HEAD");
        TestGit.Run(parent, "switch", "-c", "topic");
        File.WriteAllText(Path.Combine(parent, "file.txt"), "new parent");
        TestGit.Run(parent, "add", "file.txt", child.Name);
        TestGit.Run(parent, "commit", "-m", "record target gitlink");
        var targetParent = Git(parent, "rev-parse", "HEAD");
        TestGit.Run(parent, "-c", "submodule.recurse=false", "switch", "main");
        TestGit.Run(parent, "config", "submodule.recurse", "true");
        Assert.Equal("true", Git(child.Path, "rev-parse", "--is-shallow-repository"));
        Assert.NotEqual(0, TestGit.TryRun(child.Path, "cat-file", "-e", child.Source + "^{tree}").Exit);
        Assert.Equal(child.Target, Git(child.Path, "rev-parse", "HEAD"));

        var a = Path.Combine(child.Path, "a.txt");
        var z = Path.Combine(child.Path, "z.txt");
        File.WriteAllText(a, "local a edit");
        File.WriteAllText(z, "local z edit");
        var marker = Path.Combine(_root, "shallow-smudge-ran");
        var smudge = $"printf yes > {Quote(marker)} && cat";
        if (writeLateDraft) smudge = $"printf '{LateDraft}' > {Quote(z)} && " + smudge;
        TestGit.Run(child.Path, "config", "filter.recursive.smudge", smudge);
        var oldIndex = IndexBytes(child.Path);

        var error = await Record.ExceptionAsync(() => RunOperationAsync(parent, targetParent, operation));

        Assert.True(File.Exists(marker), $"The shallow leaf's smudge filter must run. Operation error: {error}");
        Assert.Equal(child.Target, Git(child.Path, "rev-parse", "HEAD"));
        if (writeLateDraft)
        {
            Assert.NotNull(error);
            Assert.Equal(oldParent, Git(parent, "rev-parse", "HEAD"));
            Assert.Equal(child.Source, Git(parent, "rev-parse", ":module"));
            Assert.Equal(oldIndex, IndexBytes(child.Path));
            Assert.Equal("local a edit", File.ReadAllText(a));
            Assert.Equal(LateDraft, File.ReadAllText(z));
        }
        else
        {
            Assert.Null(error);
            Assert.Equal(targetParent, Git(parent, "rev-parse", "HEAD"));
            Assert.Equal(child.Target, Git(parent, "rev-parse", ":module"));
            Assert.Equal(child.NewA, File.ReadAllText(a));
            Assert.Equal(child.NewZ, File.ReadAllText(z));
        }
    }

    [Fact]
    public async Task RecursiveCheckoutKeepsAllReposCommittedWhenCleanupRetainsAnOpenChildFile()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The file lifetime guard uses Linux file leases.");
        var fixture = CreateFixture("files");
        var capability = await new NativeGitRunner().RunWithInputAsync(fixture.Parent, ["update-ref", "--no-deref", "--stdin"],
            "start\nsymref-update HEAD refs/heads/branches-capability-probe\nabort\n", TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.SkipUnless(capability.Success, "Git must support symbolic updates in prepared reference transactions.");
        var child = fixture.Children[1];
        await using var writer = new FileStream(Path.Combine(child.Path, "z.txt"), FileMode.Open, FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete);

        var error = await Record.ExceptionAsync(() => RunOperationAsync(fixture, "switch"));

        AssertTargetState(fixture, "topic");
        var recovery = Assert.IsAssignableFrom<IOException>(error);
        var retained = Assert.Single(Directory.EnumerateFiles(fixture.Parent, ".branches-checkout-*", SearchOption.AllDirectories),
            path => recovery.Message.Contains(path, StringComparison.Ordinal));
        Assert.Equal(child.OldZ, File.ReadAllText(retained));
        writer.SetLength(0);
        await writer.WriteAsync("late independent draft"u8.ToArray());
        await writer.FlushAsync();
        Assert.Equal(LateDraft, File.ReadAllText(retained));
        Assert.Equal(child.NewZ, File.ReadAllText(Path.Combine(child.Path, "z.txt")));
    }

    private Fixture CreateFixture(string format, bool changeParentFile = true)
    {
        var parent = InitRepository("parent", format);
        TestGit.Run(parent, "config", "submodule.recurse", "false");
        var children = new[] { AddSubmodule(parent, "a-module", format), AddSubmodule(parent, "z-module", format) };

        File.WriteAllText(Path.Combine(parent, "file.txt"), "old parent");
        TestGit.Run(parent, "add", "--all");
        TestGit.Run(parent, "commit", "-m", "original parent");
        var original = Git(parent, "rev-parse", "HEAD");
        TestGit.Run(parent, "switch", "-c", "topic");
        foreach (var child in children) TestGit.Run(child.Path, "switch", "--detach", child.Target);
        if (changeParentFile) File.WriteAllText(Path.Combine(parent, "file.txt"), "new parent");
        TestGit.Run(parent, "add", "--all");
        TestGit.Run(parent, "commit", "-m", "target parent");
        var target = Git(parent, "rev-parse", "HEAD");
        TestGit.Run(parent, "switch", "main");
        foreach (var child in children)
        {
            TestGit.Run(child.Path, "switch", "-c", "keep-source", child.Source);
            Assert.Equal(child.Source, Git(parent, "rev-parse", ":" + child.Name));
        }
        TestGit.Run(parent, "config", "submodule.recurse", "true");
        return new Fixture(parent, original, target, IndexBytes(parent), children.Select(child => child with { OriginalIndex = IndexBytes(child.Path) }).ToArray());
    }

    private (NestedRepository Parent, NestedRepository Middle, NestedRepository Leaf) CreateNestedFixture(string format, bool filterParent = false)
    {
        var origin = InitRepository("middle-origin", format);
        var module = AddSubmodule(origin, "leaf", format);
        var oldMiddle = Commit(origin, "old middle");
        TestGit.Run(module.Path, "switch", "--detach", module.Target);
        var targetMiddle = Commit(origin, "target middle");

        var parent = InitRepository("parent", format);
        if (filterParent) File.WriteAllText(Path.Combine(parent, ".gitattributes"), "file.txt filter=parent\n");
        RunSubmoduleCommand(parent, "add", "--", origin, "middle");
        var middle = Path.Combine(parent, "middle");
        var leaf = Path.Combine(middle, "leaf");
        TestGit.Run(middle, "switch", "--detach", oldMiddle);
        TestGit.Run(parent, "add", "middle");
        RunSubmoduleCommand(parent, "update", "--init", "--recursive");
        var oldParent = Commit(parent, "old parent");
        TestGit.Run(parent, "switch", "-c", "topic");
        TestGit.Run(middle, "switch", "--detach", targetMiddle);
        var targetParent = Commit(parent, "target parent");
        TestGit.Run(parent, "-c", "submodule.recurse=false", "switch", "main");
        TestGit.Run(middle, "switch", "--detach", oldMiddle);
        TestGit.Run(leaf, "switch", "--detach", module.Source);
        TestGit.Run(parent, "config", "submodule.recurse", "true");
        TestGit.Run(middle, "config", "submodule.recurse", "false");
        Assert.Equal(format, Git(middle, "rev-parse", "--show-ref-format"));
        Assert.Equal(format, Git(leaf, "rev-parse", "--show-ref-format"));

        return (new(parent, oldParent, targetParent, IndexBytes(parent)), new(middle, oldMiddle, targetMiddle, IndexBytes(middle)),
            new(leaf, module.Source, module.Target, IndexBytes(leaf)));

        void RunSubmoduleCommand(string path, params string[] arguments) => TestGit.Run(path,
            ["-c", "protocol.file.allow=always", "-c", "init.defaultRefFormat=" + format, "submodule", .. arguments]);

        static string Commit(string path, string text)
        {
            File.WriteAllText(Path.Combine(path, "file.txt"), text);
            TestGit.Run(path, "add", "-A");
            TestGit.Run(path, "commit", "-m", text);
            return Git(path, "rev-parse", "HEAD");
        }
    }

    private sealed record NestedRepository(string Path, string Source, string Target, byte[] OriginalIndex);

    private Submodule AddSubmodule(string parent, string name, string format, bool shallow = false)
    {
        var origin = InitRepository(name + "-origin", format);
        var a = Path.Combine(origin, "a.txt");
        var z = Path.Combine(origin, "z.txt");
        File.WriteAllText(Path.Combine(origin, ".gitattributes"), "a.txt filter=recursive\n");
        File.WriteAllText(a, name + " old a");
        File.WriteAllText(z, name + " old z");
        TestGit.Run(origin, "add", "--all");
        TestGit.Run(origin, "commit", "-m", "original submodule");
        var source = Git(origin, "rev-parse", "HEAD");
        File.WriteAllText(a, name + " new a");
        File.WriteAllText(z, name + " new z");
        TestGit.Run(origin, "commit", "-am", "target submodule");
        var target = Git(origin, "rev-parse", "HEAD");
        string[] cloneOptions = shallow ? ["--depth=1"] : [];
        TestGit.Run(parent, ["-c", "protocol.file.allow=always", "-c", "init.defaultRefFormat=" + format,
            "submodule", "add", .. cloneOptions, "--", shallow ? new Uri(origin).AbsoluteUri : origin, name]);
        var path = Path.Combine(parent, name);
        Assert.Equal(format, Git(path, "rev-parse", "--show-ref-format"));
        if (!shallow) TestGit.Run(path, "switch", "--detach", source);
        return new Submodule(name, path, source, target, []);
    }

    private string InitRepository(string name, string format)
    {
        var path = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        var init = TestGit.TryRun(path, "init", "-b", "main", "--ref-format=" + format);
        Assert.SkipWhen(init.Exit != 0, $"Git does not support {format} references.");
        TestGit.Run(path, "config", "user.name", "Recursive Checkout Tests");
        TestGit.Run(path, "config", "user.email", "recursive-checkout@example.invalid");
        return path;
    }

    private static Task RunOperationAsync(Fixture fixture, string operation) => RunOperationAsync(fixture.Parent, fixture.NewParent, operation);

    private static Task RunOperationAsync(string repository, string target, string operation)
    {
        var git = new GitService();
        var branch = new BranchInfo("topic", BranchKind.Local);
        return operation switch
        {
            "switch" => git.CheckoutAsync(repository, branch),
            "force" => git.ForceCheckoutAsync(repository, branch),
            "reset" => git.ResetAsync(repository, target, ResetMode.Hard),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
    }

    private static void AssertTargetState(Fixture fixture, string branch, string parentContents = "new parent")
    {
        Assert.Equal(fixture.NewParent, Git(fixture.Parent, "rev-parse", "HEAD"));
        Assert.Equal(branch, Git(fixture.Parent, "symbolic-ref", "--short", "HEAD"));
        Assert.Equal(parentContents, File.ReadAllText(Path.Combine(fixture.Parent, "file.txt")));
        Assert.Equal(parentContents, Git(fixture.Parent, "show", ":file.txt"));
        foreach (var child in fixture.Children)
        {
            Assert.Equal(child.Target, Git(fixture.Parent, "rev-parse", ":" + child.Name));
            Assert.Equal(child.Target, Git(child.Path, "rev-parse", "HEAD"));
            Assert.Equal(1, TestGit.TryRun(child.Path, "symbolic-ref", "--quiet", "HEAD").Exit);
            Assert.Equal(child.Source, Git(child.Path, "rev-parse", "refs/heads/keep-source"));
            Assert.Equal(child.NewA, Git(child.Path, "show", ":a.txt"));
            Assert.Equal(child.NewZ, Git(child.Path, "show", ":z.txt"));
            Assert.Equal(child.NewA, File.ReadAllText(Path.Combine(child.Path, "a.txt")));
            Assert.Equal(child.NewZ, File.ReadAllText(Path.Combine(child.Path, "z.txt")));
        }
    }

    private static void AssertSourceState(Fixture fixture, (string Child, string Content)? draft = null)
    {
        Assert.Equal(fixture.OldParent, Git(fixture.Parent, "rev-parse", "HEAD"));
        Assert.Equal("main", Git(fixture.Parent, "symbolic-ref", "--short", "HEAD"));
        Assert.Equal("old parent", File.ReadAllText(Path.Combine(fixture.Parent, "file.txt")));
        Assert.Equal(fixture.OriginalIndex, IndexBytes(fixture.Parent));
        foreach (var child in fixture.Children)
        {
            Assert.Equal(child.Source, Git(fixture.Parent, "rev-parse", ":" + child.Name));
            Assert.Equal(child.Source, Git(child.Path, "rev-parse", "HEAD"));
            Assert.Equal("keep-source", Git(child.Path, "symbolic-ref", "--short", "HEAD"));
            Assert.Equal(child.OriginalIndex, IndexBytes(child.Path));
            Assert.Equal(child.OldA, File.ReadAllText(Path.Combine(child.Path, "a.txt")));
            Assert.Equal(draft is { } edit && edit.Child == child.Name ? edit.Content : child.OldZ,
                File.ReadAllText(Path.Combine(child.Path, "z.txt")));
        }
    }

    private static byte[] IndexBytes(string repo) => File.ReadAllBytes(Git(repo, "rev-parse", "--path-format=absolute", "--git-path", "index"));

    private static void AssertNestedSourceState(NestedRepository parent, NestedRepository middle, NestedRepository leaf)
    {
        Assert.Equal("main", Git(parent.Path, "symbolic-ref", "--short", "HEAD"));
        foreach (var repository in new[] { parent, middle, leaf })
        {
            Assert.Equal(repository.Source, Git(repository.Path, "rev-parse", "HEAD"));
            Assert.Equal(repository.OriginalIndex, IndexBytes(repository.Path));
        }
        Assert.Equal("leaf old a", File.ReadAllText(Path.Combine(leaf.Path, "a.txt")));
    }

    private static string WriteDraft(string draft, string marker) =>
        $"printf '{LateDraft}' > {Quote(draft)} && printf yes > {Quote(marker)}";

    private static string Git(string repo, params string[] arguments)
    {
        var (exit, stdout, stderr) = TestGit.TryRun(repo, arguments);
        Assert.True(exit == 0, $"git {string.Join(' ', arguments)} failed\n{stderr}");
        return stdout.Trim();
    }

    private static string Quote(string path) => GitHookScript.Literal(path.Replace('\\', '/'));

    public void Dispose() => TestGit.DeleteDirectory(_root);

    private sealed record Fixture(string Parent, string OldParent, string NewParent, byte[] OriginalIndex, Submodule[] Children);

    private sealed record Submodule(string Name, string Path, string Source, string Target, byte[] OriginalIndex)
    {
        public string OldA => Name + " old a";
        public string OldZ => Name + " old z";
        public string NewA => Name + " new a";
        public string NewZ => Name + " new z";
    }
}
