using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.Tests;

/// <summary>End-to-end M5 checks: ViewModel with real git (conflicts and banner, Smart Checkout, Update).</summary>
public sealed class OperationsViewModelTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-opsvm");

    public void Dispose()
    {
        // A background log reload may still have git running in the repository directory: retry deletion several times.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                TestGit.DeleteDirectory(_root);
                return;
            }
            catch (IOException) when (attempt < 40)
            {
                Thread.Sleep(100);
            }
        }
    }

    private static async Task<MainWindowViewModel> OpenAsync(string repo, OperationSettings? operations = null)
    {
        var settings = new AppSettings { Repositories = [repo], SelectedRepository = repo, Operations = operations ?? new OperationSettings() };
        var viewModel = new MainWindowViewModel(new GitService(), new MemorySettingsService(settings));
        await viewModel.InitializeAsync();
        return viewModel;
    }

    private static BranchInfo Local(MainWindowViewModel viewModel, string name) =>
        Flatten(viewModel.BranchTree).Select(n => n.Branch).First(b => b is { Kind: BranchKind.Local } && b.Name == name)!;

    private static IEnumerable<BranchNodeViewModel> Flatten(IEnumerable<BranchNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in Flatten(node.Children)) yield return child;
        }
    }

    [Fact]
    public async Task MergeConflict_ShowsBanner_ThenResolveAndContinue()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.PrepareConflict(repo);
        var viewModel = await OpenAsync(repo);

        await viewModel.MergeAsync(Local(viewModel, "other"), MergeMode.Default);

        Assert.False(viewModel.HasError);
        Assert.True(viewModel.HasOperation);
        Assert.Equal(RepositoryOperation.Merge, viewModel.ActiveOperation);
        Assert.Equal(["file.txt"], viewModel.ConflictedFiles.Select(f => f.Path));
        Assert.False(viewModel.CanSkipOperation);

        File.WriteAllText(Path.Combine(repo, "file.txt"), "resolved");
        viewModel.ConflictedFiles[0].MarkResolvedCommand.Execute(null);
        await WaitAsync(() => viewModel.ConflictedFiles.Count == 0);

        await viewModel.ContinueOperationAsync();
        Assert.False(viewModel.HasOperation);
        Assert.False(viewModel.HasError);
    }

    [Fact]
    public async Task RebaseConflict_AbortRestoresRepository()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.PrepareConflict(repo);
        TestGit.Run(repo, "switch", "other");
        var viewModel = await OpenAsync(repo);

        await viewModel.RebaseOntoAsync(Local(viewModel, "main"));
        Assert.Equal(RepositoryOperation.Rebase, viewModel.ActiveOperation);
        Assert.True(viewModel.CanSkipOperation);

        await viewModel.AbortOperationAsync();
        Assert.False(viewModel.HasOperation);
        Assert.Equal("other side", File.ReadAllText(Path.Combine(repo, "file.txt")));
    }

    [Fact]
    public async Task Checkout_WithLocalChanges_SmartCheckoutCarriesChangesAcross()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "topic text");
        TestGit.Run(repo, "commit", "-am", "topic");
        TestGit.Run(repo, "switch", "main");
        File.WriteAllText(Path.Combine(repo, "unrelated.txt"), "keep me");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "dirty");
        TestGit.Run(repo, "add", "unrelated.txt");

        var viewModel = await OpenAsync(repo);
        LocalChangesRequest? asked = null;
        viewModel.LocalChangesPrompt = request =>
        {
            asked = request;
            return Task.FromResult(LocalChangesChoice.Smart);
        };

        await viewModel.CheckoutBranchAsync(Local(viewModel, "topic"));

        Assert.NotNull(asked);
        Assert.Equal("topic", asked!.BranchName);
        Assert.Equal("topic", viewModel.CurrentBranchName);
        // The conflicting file stays recoverable on the Shelf, and the unrelated file was restored.
        Assert.True(File.Exists(Path.Combine(repo, "unrelated.txt")));
        var git = new GitService();
        var recovery = Assert.Single(await git.GetShelvesAsync(repo));
        Assert.Contains("Smart Checkout", recovery.Name);
        Assert.Contains(await git.GetShelfChangesAsync(repo, recovery.Id), change =>
            change.File.Path == "file.txt" && change.Diff.Hunks.Count > 0);
        Assert.Empty(await git.GetStashesAsync(repo));
    }

    [Fact]
    public async Task SmartCheckout_ArchivesUntrackedOnlyWithoutAPatchSizeLimit()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        var file = Path.Combine(repo, "large binary.dat");
        var binary = new byte[17 * 1024 * 1024];
        new Random(27).NextBytes(binary);
        await File.WriteAllBytesAsync(file, binary);
        var git = new GitService();

        var entry = Assert.IsType<ShelfEntry>(await git.CreateCheckoutShelfAsync(repo, "large checkout"));
        Assert.False(File.Exists(file));
        Assert.Equal(["large binary.dat"], entry.Files);
        Assert.Empty(await git.GetStashesAsync(repo));
        Assert.Equal(entry.Id, Assert.Single(await git.GetShelvesAsync(repo)).Id);
        Assert.True(Assert.Single(await git.GetShelfChangesAsync(repo, entry.Id)).Diff.IsBinary);

        Assert.False((await git.UnshelveAsync(repo, entry.Id, remove: true)).HasConflicts);
        var restored = await File.ReadAllBytesAsync(file);
        Assert.True(binary.AsSpan().SequenceEqual(restored));
        Assert.Empty(await git.GetShelvesAsync(repo));
    }

    [Fact]
    public async Task SmartCheckout_RejectsAnUntrackedWriteThatNormalizesToTheSameGitBlob()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var notes = Path.Combine(repo, "notes.txt");
        var marker = Path.Combine(_root, "edited");
        const string newer = "new raw text written during the clean filter";
        File.WriteAllText(Path.Combine(repo, ".gitattributes"), "notes.txt filter=branches-normalized\n");
        TestGit.Run(repo, "add", ".gitattributes");
        TestGit.Run(repo, "commit", "-m", "normalize notes");
        File.WriteAllText(notes, "previous raw notes");
        TestGit.Run(repo, "config", "filter.branches-normalized.clean",
            $"cat >/dev/null; if [ ! -e {Quote(marker)} ]; then printf %s '{newer}' > {Quote(notes)}; : > {Quote(marker)}; fi; printf canonical");
        var git = new GitService();

        var error = await Record.ExceptionAsync(() => git.CreateCheckoutShelfAsync(repo, "normalized draft"));

        Assert.True(File.Exists(marker));
        Assert.True(File.Exists(notes));
        Assert.Equal(newer, File.ReadAllText(notes));
        Assert.IsType<InvalidOperationException>(error);
        var shelf = Assert.Single(await git.GetShelvesAsync(repo));
        Assert.Equal("canonical", TestGit.TryRun(repo, "show", $"refs/branches/shelves/{shelf.Id}^3:notes.txt").Stdout);

        static string Quote(string path) => GitHookScript.Literal(path.Replace('\\', '/'));
    }

    [Fact]
    public async Task SmartCheckout_ArchivesTheUntrackedPathBeginningWithAByteOrderMark()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        const string name = "\uFEFFfile.txt";
        var untracked = Path.Combine(repo, name);
        File.WriteAllText(untracked, "untracked draft");
        var git = new GitService();

        var entry = Assert.IsType<ShelfEntry>(await git.CreateCheckoutShelfAsync(repo, "BOM path"));
        Assert.Equal([name], entry.Files);
        Assert.False(File.Exists(untracked));
        Assert.Equal("initial", File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.False((await git.RestoreCheckoutShelfAsync(repo, entry, forceIndexRestore: true)).HasConflicts);
        Assert.Equal("untracked draft", File.ReadAllText(untracked));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SmartCheckout_RestoresAStagedFileDirectoryTransition(bool startsAsFile)
    {
        var repo = TestGit.CreateRepository(_root, "r");
        var path = Path.Combine(repo, "config");
        var nested = Path.Combine(path, "local");
        var original = startsAsFile ? "" : "base";
        if (!startsAsFile) Directory.CreateDirectory(path);
        File.WriteAllText(startsAsFile ? path : nested, original);
        TestGit.Run(repo, "add", "--all");
        TestGit.Run(repo, "commit", "-m", "base");
        if (startsAsFile)
        {
            File.Delete(path);
            Directory.CreateDirectory(path);
        }
        else Directory.Delete(path, recursive: true);
        var draft = startsAsFile ? nested : path;
        File.WriteAllText(draft, "staged transition");
        TestGit.Run(repo, "add", "--all");
        var notes = Path.Combine(path, "notes.txt");
        if (startsAsFile) File.WriteAllText(notes, "untracked notes inside the transition");
        var git = new GitService();

        var entry = Assert.IsType<ShelfEntry>(await git.CreateCheckoutShelfAsync(repo, "transition"));
        Assert.Equal(original, File.ReadAllText(startsAsFile ? path : nested));
        Assert.Equal("", TestGit.TryRun(repo, "status", "--porcelain").Stdout);
        if (startsAsFile)
        {
            var changes = await git.GetShelfChangesAsync(repo, entry.Id);
            Assert.Empty(changes.Single(change => change.File.Path == "config").Diff.Hunks);
            Assert.NotEmpty(changes.Single(change => change.File.Path == "config/local").Diff.Hunks);
        }
        Assert.False((await git.RestoreCheckoutShelfAsync(repo, entry, forceIndexRestore: true)).HasConflicts);
        Assert.Equal("staged transition", File.ReadAllText(draft));
        if (startsAsFile) Assert.Equal("untracked notes inside the transition", File.ReadAllText(notes));
        Assert.Equal("staged transition", TestGit.TryRun(repo, "show", startsAsFile ? ":config/local" : ":config").Stdout);
    }

    [Fact]
    public async Task SmartCheckout_DoesNotRemoveAnIgnoredFileBlockingADirectoryTransition()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        var path = Path.Combine(repo, "config");
        File.WriteAllText(path, "base file");
        File.WriteAllText(Path.Combine(repo, ".gitignore"), "config/ignored\n");
        TestGit.Run(repo, "add", "--all");
        TestGit.Run(repo, "commit", "-m", "base");
        File.Delete(path);
        Directory.CreateDirectory(path);
        var staged = Path.Combine(path, "staged");
        var ignored = Path.Combine(path, "ignored");
        File.WriteAllText(staged, "staged file");
        File.WriteAllText(ignored, "ignored file");
        TestGit.Run(repo, "add", "--all");
        var git = new GitService();

        await Assert.ThrowsAsync<InvalidOperationException>(() => git.CreateCheckoutShelfAsync(repo, "blocked transition"));

        Assert.Equal("ignored file", File.ReadAllText(ignored));
        Assert.Equal("staged file", File.ReadAllText(staged));
        Assert.Equal("staged file", TestGit.TryRun(repo, "show", ":config/staged").Stdout);
        Assert.Equal("blocked transition", Assert.Single(await git.GetShelvesAsync(repo)).Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SmartCheckout_ArchivesAnUntrackedAncestorBeforeRestoringATrackedDirectory(bool symbolic)
    {
        Assert.SkipWhen(symbolic && OperatingSystem.IsWindows(), "This test uses a native Unix symbolic link.");
        var repo = TestGit.CreateRepository(_root, "repo");
        var path = Directory.CreateDirectory(Path.Combine(repo, "config")).FullName;
        var tracked = Path.Combine(path, "local");
        File.WriteAllText(tracked, "tracked directory file");
        TestGit.Run(repo, "add", "config/local");
        TestGit.Run(repo, "commit", "-m", "tracked directory");
        TestGit.Run(repo, "rm", "config/local");
        if (Directory.Exists(path)) Directory.Delete(path);
        var outside = Path.Combine(_root, "outside.txt");
        File.WriteAllText(outside, "outside bytes");
        if (symbolic) File.CreateSymbolicLink(path, outside);
        else File.WriteAllText(path, "untracked file blocks directory");
        var git = new GitService();

        var shelf = Assert.IsType<ShelfEntry>(await git.CreateCheckoutShelfAsync(repo, "untracked ancestor"));

        Assert.Equal("tracked directory file", File.ReadAllText(tracked));
        Assert.Equal("outside bytes", File.ReadAllText(outside));
        Assert.Equal(symbolic ? outside : "untracked file blocks directory",
            TestGit.TryRun(repo, "show", $"refs/branches/shelves/{shelf.Id}^3:config").Stdout);
        Assert.Equal("", TestGit.TryRun(repo, "status", "--porcelain").Stdout);
    }


    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SmartCheckout_LeavesSubmoduleWorktreeAloneWhenArchivingAGitLink(bool editTrackedFile)
    {
        var source = TestGit.CreateRepository(_root, "source");
        var oldCommit = TestGit.TryRun(source, "rev-parse", "HEAD").Stdout.Trim();
        File.WriteAllText(Path.Combine(source, "file.txt"), "new submodule commit");
        TestGit.Run(source, "commit", "-am", "new submodule commit");
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.Run(repo, "-c", "protocol.file.allow=always", "submodule", "add", "--", source, "sub");
        TestGit.Run(repo, "commit", "-m", "base submodule");
        TestGit.Run(repo, "config", "submodule.recurse", "true");
        var submodule = Path.Combine(repo, "sub");
        TestGit.Run(submodule, "switch", "--detach", oldCommit);
        TestGit.Run(repo, "add", "sub");
        var worktreeFile = Path.Combine(submodule, "file.txt");
        File.WriteAllText(worktreeFile, "submodule draft");
        var draft = Path.Combine(repo, editTrackedFile ? "file.txt" : "untracked.txt");
        File.WriteAllText(draft, "superproject draft");
        var git = new GitService();

        var entry = Assert.IsType<ShelfEntry>(await git.CreateCheckoutShelfAsync(repo, "switch"));
        Assert.Contains("sub", entry.Files);
        Assert.Equal("submodule draft", File.ReadAllText(worktreeFile));
        Assert.Equal(oldCommit, TestGit.TryRun(submodule, "rev-parse", "HEAD").Stdout.Trim());
        Assert.False((await git.RestoreCheckoutShelfAsync(repo, entry, forceIndexRestore: true)).HasConflicts);
        Assert.Equal("superproject draft", File.ReadAllText(draft));
        Assert.Equal("submodule draft", File.ReadAllText(worktreeFile));
        Assert.StartsWith($"160000 {oldCommit} 0\t", TestGit.TryRun(repo, "ls-files", "--stage", "sub").Stdout);
    }

    [Fact]
    public async Task SmartCheckout_KeepsADirtySubmoduleThatObstructsARestoredFile()
    {
        var source = TestGit.CreateRepository(_root, "source");
        var repo = TestGit.CreateRepository(_root, "repo");
        var path = Path.Combine(repo, "sub");
        File.WriteAllText(path, "base regular file");
        TestGit.Run(repo, "add", "sub");
        TestGit.Run(repo, "commit", "-m", "base regular file");
        TestGit.Run(repo, "rm", "sub");
        TestGit.Run(repo, "-c", "protocol.file.allow=always", "submodule", "add", "--", source, "sub");
        var worktree = Path.Combine(path, "file.txt");
        File.WriteAllText(worktree, "unshelved submodule draft");
        var index = TestGit.TryRun(repo, "ls-files", "--stage").Stdout;
        var git = new GitService();

        await Assert.ThrowsAsync<InvalidOperationException>(() => git.CreateCheckoutShelfAsync(repo, "dirty submodule"));

        Assert.Equal("unshelved submodule draft", File.ReadAllText(worktree));
        Assert.True(File.Exists(Path.Combine(path, ".git")));
        Assert.Equal(index, TestGit.TryRun(repo, "ls-files", "--stage").Stdout);
        Assert.Equal("dirty submodule", Assert.Single(await git.GetShelvesAsync(repo)).Name);
    }

    [Fact]
    public async Task SmartCheckout_RestoresTheTrackedSymlinkWithoutFollowingIt()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "This test uses native Unix symbolic links.");
        var repo = TestGit.CreateRepository(_root, "repo");
        var link = Path.Combine(repo, "link");
        var target = Path.Combine(_root, "outside");
        File.WriteAllText(target, "outside the repository");
        File.CreateSymbolicLink(link, "missing base target");
        TestGit.Run(repo, "add", "link");
        TestGit.Run(repo, "commit", "-m", "base symlink");
        File.Delete(link);
        File.CreateSymbolicLink(link, target);
        var git = new GitService();

        var shelf = Assert.IsType<ShelfEntry>(await git.CreateCheckoutShelfAsync(repo, "changed symlink"));

        Assert.Equal("missing base target", new FileInfo(link).LinkTarget);
        Assert.Equal("outside the repository", File.ReadAllText(target));
        Assert.False((await git.RestoreCheckoutShelfAsync(repo, shelf, forceIndexRestore: true)).HasConflicts);
        Assert.Equal(target, new FileInfo(link).LinkTarget);
    }

    [Fact]
    public async Task SmartCheckout_RestoresTheOriginalNameAfterACaseOnlyRename()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        TestGit.Run(repo, "mv", "file.txt", "temporary.txt");
        TestGit.Run(repo, "mv", "temporary.txt", "FILE.txt");
        var git = new GitService();

        var shelf = Assert.IsType<ShelfEntry>(await git.CreateCheckoutShelfAsync(repo, "case-only rename"));

        Assert.Equal("file.txt", Path.GetFileName(Assert.Single(Directory.GetFiles(repo))));
        Assert.False((await git.RestoreCheckoutShelfAsync(repo, shelf, forceIndexRestore: true)).HasConflicts);
        Assert.Equal("FILE.txt", Path.GetFileName(Assert.Single(Directory.GetFiles(repo))));
    }

    [Fact]
    public async Task SmartCheckout_RetainsTheSnapshotWhenTheWorktreeChangesDuringCleanup()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        var tracked = Path.Combine(repo, "file.txt");
        var untracked = Path.Combine(repo, "untracked.txt");
        File.WriteAllText(tracked, "original tracked draft");
        File.WriteAllText(untracked, "original untracked draft");
        var runner = new CheckoutTestRunner(afterReadHead: () =>
        {
            if (!File.Exists(untracked)) File.WriteAllText(tracked, "external tracked write");
        });
        var git = new GitService(runnerFor: _ => runner);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => git.CreateCheckoutShelfAsync(repo, "race"));

        Assert.Contains("race", failure.Message);
        Assert.Equal("external tracked write", File.ReadAllText(tracked));
        Assert.Equal("original untracked draft", File.ReadAllText(untracked));
        var recovery = Assert.Single(await git.GetShelvesAsync(repo));
        Assert.Equal(["file.txt", "untracked.txt"], recovery.Files);
        Assert.Equal(2, (await git.GetShelfChangesAsync(repo, recovery.Id)).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SmartCheckout_RollsBackPublishedFilesWhenTheIndexCannotBeReplaced(bool externalWrite)
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var first = Path.Combine(repo, "file.txt");
        var second = Path.Combine(repo, "second.txt");
        var untracked = Path.Combine(repo, "notes.txt");
        File.WriteAllText(second, "second base");
        File.WriteAllText(Path.Combine(repo, ".gitattributes"), "notes.txt filter=branches-notes\n");
        TestGit.Run(repo, "config", "filter.branches-notes.clean", "tr a-z A-Z");
        TestGit.Run(repo, "add", "second.txt", ".gitattributes");
        TestGit.Run(repo, "commit", "-m", "second file");
        File.WriteAllText(first, "first draft");
        TestGit.Run(repo, "add", "file.txt");
        File.WriteAllText(second, "second draft");
        File.WriteAllText(untracked, "Mixed Case Notes");
        var index = Path.Combine(repo, ".git", "index");
        var originalIndex = File.ReadAllBytes(index);
        var movedIndex = index + ".test-original";
        var obstructed = false;
        var runner = new CheckoutTestRunner(afterReadHead: () =>
        {
            if (obstructed || !File.Exists(first) || !File.Exists(second) ||
                File.ReadAllText(first) != "initial" || File.ReadAllText(second) != "second base") return;
            File.Move(index, movedIndex);
            Directory.CreateDirectory(index);
            if (externalWrite) File.WriteAllText(first, "new external draft");
            obstructed = true;
        });
        var git = new GitService(runnerFor: _ => runner);

        InvalidOperationException failure;
        try { failure = await Assert.ThrowsAsync<InvalidOperationException>(() => git.CreateCheckoutShelfAsync(repo, "failed index")); }
        finally
        {
            if (Directory.Exists(index)) Directory.Delete(index);
            if (File.Exists(movedIndex)) File.Move(movedIndex, index);
        }

        Assert.True(obstructed);
        Assert.Equal("second draft", File.ReadAllText(second));
        Assert.Equal(externalWrite ? "new external draft" : "first draft", File.ReadAllText(first));
        Assert.Equal("Mixed Case Notes", File.ReadAllText(untracked));
        Assert.Equal(originalIndex, File.ReadAllBytes(index));
        Assert.False(File.Exists(index + ".lock"));
        var shelf = Assert.Single(await git.GetShelvesAsync(repo));
        Assert.Equal("first draft", TestGit.TryRun(repo, "show", $"refs/branches/shelves/{shelf.Id}:file.txt").Stdout);
        Assert.Equal("MIXED CASE NOTES", TestGit.TryRun(repo, "show", $"refs/branches/shelves/{shelf.Id}^3:notes.txt").Stdout);
        var retained = Directory.GetFiles(repo, ".branches-checkout-*");
        if (externalWrite)
        {
            Assert.Equal("first draft", File.ReadAllText(Assert.Single(retained)));
            Assert.Contains(retained[0], failure.Message);
        }
        else Assert.Empty(retained);
    }

    [Fact]
    public async Task SmartCheckout_KeepsANewerTrackedDraftWrittenWhileGitPreparesTheCheckout()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        var first = Path.Combine(repo, "a.txt");
        var second = Path.Combine(repo, "b.txt");
        var marker = Path.Combine(_root, "editor-wrote");
        const string storedDraft = "draft included in the shelf";
        const string newerDraft = "a newer draft from an external editor";
        File.WriteAllText(Path.Combine(repo, ".gitattributes"), "a.txt filter=branches-checkout-test\n");
        File.WriteAllText(first, "base a");
        File.WriteAllText(second, "base b");
        TestGit.Run(repo, "config", "filter.branches-checkout-test.clean", "cat");
        TestGit.Run(repo, "add", "--all");
        TestGit.Run(repo, "commit", "-m", "filtered base");
        File.WriteAllText(first, storedDraft);
        File.WriteAllText(second, storedDraft);
        TestGit.Run(repo, "config", "filter.branches-checkout-test.smudge",
            $"cat > /dev/null; printf %s '{newerDraft}' > {Quote(second)}; : > {Quote(marker)}; printf 'base a'");
        var index = File.ReadAllBytes(Path.Combine(repo, ".git", "index"));
        var git = new GitService();

        var error = await Record.ExceptionAsync(() => git.CreateCheckoutShelfAsync(repo, "external write"));

        Assert.True(File.Exists(marker));
        Assert.Equal(newerDraft, File.ReadAllText(second));
        Assert.Equal(storedDraft, File.ReadAllText(first));
        Assert.Equal(index, File.ReadAllBytes(Path.Combine(repo, ".git", "index")));
        Assert.Contains("external write", Assert.IsType<InvalidOperationException>(error).Message);
        var shelf = Assert.Single(await git.GetShelvesAsync(repo));
        Assert.Equal(storedDraft, TestGit.TryRun(repo, "show", $"refs/branches/shelves/{shelf.Id}:b.txt").Stdout);

        static string Quote(string path) => GitHookScript.Literal(path.Replace('\\', '/'));
    }

    [Fact]
    public async Task SmartCheckout_RejectsThePreparedFilesIfHeadChangesToABranchAtTheSameCommit()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var file = Path.Combine(repo, "file.txt");
        File.WriteAllText(Path.Combine(repo, ".gitattributes"), "file.txt filter=branches-head\n");
        TestGit.Run(repo, "add", "--all");
        TestGit.Run(repo, "commit", "-m", "filtered base");
        TestGit.Run(repo, "branch", "other");
        TestGit.Run(repo, "config", "filter.branches-head.clean", "cat");
        TestGit.Run(repo, "config", "filter.branches-head.required", "true");
        TestGit.Run(repo, "config", "filter.branches-head.smudge", "git symbolic-ref HEAD refs/heads/other && cat");
        File.WriteAllText(file, "original draft");
        var git = new GitService();

        var error = await Record.ExceptionAsync(() => git.CreateCheckoutShelfAsync(repo, "changed branch"));

        Assert.Equal("refs/heads/other", TestGit.TryRun(repo, "symbolic-ref", "HEAD").Stdout.Trim());
        Assert.Equal("original draft", File.ReadAllText(file));
        Assert.IsType<InvalidOperationException>(error);
        Assert.Equal("changed branch", Assert.Single(await git.GetShelvesAsync(repo)).Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SmartCheckout_RunsCheckoutFiltersFromTheOriginalWorktree(bool required)
    {
        var repo = TestGit.CreateRepository(_root, "repo %f !'");
        var file = Path.Combine(repo, "file.txt");
        File.WriteAllText(Path.Combine(repo, ".gitattributes"), "file.txt filter=branches-relative\n");
        File.WriteAllText(Path.Combine(repo, "filter.txt"), "converted in the original worktree");
        TestGit.Run(repo, "add", "--all");
        TestGit.Run(repo, "commit", "-m", "filtered base");
        TestGit.Run(repo, "config", "filter.branches-relative.clean", "cat");
        TestGit.Run(repo, "config", "filter.branches-relative.smudge", "cat >/dev/null; cat ./filter.txt");
        TestGit.Run(repo, "config", "filter.branches-relative.required", required ? "true" : "false");
        File.WriteAllText(file, "draft");

        await new GitService().CreateCheckoutShelfAsync(repo, "relative filter");

        Assert.Equal("converted in the original worktree", File.ReadAllText(file));
    }

    [Fact]
    public async Task SmartCheckout_KeepsAnExplicitlyDisabledFilterDisabled()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var file = Path.Combine(repo, "file.txt");
        File.WriteAllText(Path.Combine(repo, ".gitattributes"), "file.txt filter=branches-disabled\n");
        TestGit.Run(repo, "add", "--all");
        TestGit.Run(repo, "commit", "-m", "filtered base");
        TestGit.Run(repo, "config", "--add", "filter.branches-disabled.smudge", "cat >/dev/null; printf unexpected");
        TestGit.Run(repo, "config", "--add", "filter.branches-disabled.smudge", "");
        File.WriteAllText(file, "draft");

        await new GitService().CreateCheckoutShelfAsync(repo, "disabled filter");

        Assert.Equal("initial", File.ReadAllText(file));
    }

    [Fact]
    public async Task SmartCheckout_UsesTheRestoredAttributesAndKeepsIgnoredLocalAttributes()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        TestGit.Run(repo, "config", "core.autocrlf", "false");
        var attributes = Path.Combine(repo, ".gitattributes");
        var tracked = Path.Combine(repo, "file.txt");
        var local = Directory.CreateDirectory(Path.Combine(repo, "local")).FullName;
        var ignored = Path.Combine(local, ".gitattributes");
        var localFile = Path.Combine(local, "other.txt");
        File.AppendAllText(Path.Combine(repo, ".git", "info", "exclude"), "\nlocal/.gitattributes\n");
        File.WriteAllText(attributes, "/file.txt text eol=crlf\n");
        File.WriteAllText(ignored, "other.txt text eol=crlf\n");
        File.WriteAllText(tracked, "tracked base\r\n");
        File.WriteAllText(localFile, "local base\r\n");
        TestGit.Run(repo, "add", "--all");
        TestGit.Run(repo, "commit", "-m", "attributes");
        File.WriteAllText(attributes, "/file.txt text eol=lf\n");
        File.WriteAllText(tracked, "tracked draft\n");
        File.WriteAllText(localFile, "local draft\r\n");

        await new GitService().CreateCheckoutShelfAsync(repo, "attributes");

        Assert.Equal("tracked base\r\n", File.ReadAllText(tracked));
        Assert.Equal("local base\r\n", File.ReadAllText(localFile));
        Assert.Equal("other.txt text eol=crlf\n", File.ReadAllText(ignored));
        Assert.Equal("", TestGit.TryRun(repo, "status", "--porcelain").Stdout);
    }

    [Fact]
    public async Task SmartCheckout_UsesArchivedAttributesForVerificationAndRemovesThemForCheckout()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var file = Path.Combine(repo, "file.txt");
        var attributes = Path.Combine(repo, ".gitattributes");
        TestGit.Run(repo, "config", "core.autocrlf", "false");
        File.WriteAllText(file, "base\n");
        TestGit.Run(repo, "commit", "-am", "LF base");
        File.WriteAllText(attributes, "file.txt text eol=crlf\n");
        File.WriteAllText(file, "working draft\r\n");
        var git = new GitService();

        var shelf = Assert.IsType<ShelfEntry>(await git.CreateCheckoutShelfAsync(repo, "untracked attributes"));

        Assert.Equal("base\n", File.ReadAllText(file));
        Assert.False(File.Exists(attributes));
        Assert.Equal("working draft\n", TestGit.TryRun(repo, "show", $"refs/branches/shelves/{shelf.Id}:file.txt").Stdout);
        Assert.Equal("file.txt text eol=crlf\n", TestGit.TryRun(repo, "show", $"refs/branches/shelves/{shelf.Id}^3:.gitattributes").Stdout);
    }

    [Fact]
    public async Task SmartCheckout_DoesNotMaterializeAnIndexOnlyChangeOutsideTheSparseCheckout()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var excluded = Directory.CreateDirectory(Path.Combine(repo, "excluded")).FullName;
        var included = Directory.CreateDirectory(Path.Combine(repo, "included")).FullName;
        var file = Path.Combine(excluded, "file.txt");
        var visible = Path.Combine(included, "file.txt");
        File.WriteAllText(file, "excluded base");
        File.WriteAllText(visible, "included base");
        TestGit.Run(repo, "add", "--all");
        TestGit.Run(repo, "commit", "-m", "sparse base");
        TestGit.Run(repo, "sparse-checkout", "set", "included");
        File.WriteAllText(Path.Combine(repo, "blob.txt"), "index-only draft");
        var blob = TestGit.TryRun(repo, "hash-object", "-w", "blob.txt").Stdout.Trim();
        File.Delete(Path.Combine(repo, "blob.txt"));
        TestGit.Run(repo, "update-index", "--cacheinfo", $"100644,{blob},excluded/file.txt");
        TestGit.Run(repo, "update-index", "--skip-worktree", "--", "excluded/file.txt");
        Assert.False(File.Exists(file));
        File.WriteAllText(visible, "included draft");

        var entry = Assert.IsType<ShelfEntry>(await new GitService().CreateCheckoutShelfAsync(repo, "sparse"));

        Assert.Contains("excluded/file.txt", entry.Files);
        Assert.False(File.Exists(file));
        Assert.Equal("included base", File.ReadAllText(visible));
        Assert.Equal("excluded base", TestGit.TryRun(repo, "show", ":excluded/file.txt").Stdout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SmartCheckout_ProtectsPathsChangedAfterCheckingForObstructions(bool removeTracked)
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var folder = Path.Combine(repo, "config");
        File.WriteAllText(folder, "base file");
        File.WriteAllText(Path.Combine(repo, ".gitignore"), "config/new-local\n");
        TestGit.Run(repo, "add", "--all");
        TestGit.Run(repo, "commit", "-m", "base");
        File.Delete(folder);
        Directory.CreateDirectory(folder);
        var tracked = Path.Combine(folder, "tracked");
        var ignored = Path.Combine(folder, "new-local");
        File.WriteAllText(tracked, "staged file");
        TestGit.Run(repo, "add", "--all");
        var runner = new CheckoutTestRunner(afterObstructionCheck: () =>
        {
            if (removeTracked) File.Delete(tracked);
            else File.WriteAllText(ignored, "new ignored draft");
        });
        var git = new GitService(runnerFor: _ => runner);

        await Assert.ThrowsAsync<InvalidOperationException>(() => git.CreateCheckoutShelfAsync(repo, "late write"));

        Assert.True(Directory.Exists(folder));
        if (removeTracked) Assert.False(File.Exists(tracked));
        else Assert.Equal("new ignored draft", File.ReadAllText(ignored));
        Assert.Equal("staged file", TestGit.TryRun(repo, "show", ":config/tracked").Stdout);
        Assert.Equal("late write", Assert.Single(await git.GetShelvesAsync(repo)).Name);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task SmartCheckout_RestoresItsOwnChangesAndKeepsTheLinkedWorktreesStash(bool failSwitch, bool restoreIndex)
    {
        var repo = TestGit.CreateRepository(_root, "primary");
        var other = Path.Combine(_root, "linked");
        TestGit.Run(repo, "config", "core.autocrlf", "false");
        TestGit.Run(repo, "config", "stash.index", restoreIndex ? "true" : "false");
        const string original = "first\nkeep 1\nkeep 2\nkeep 3\nkeep 4\nkeep 5\nlast\n";
        File.WriteAllText(Path.Combine(repo, "file.txt"), original);
        File.WriteAllText(Path.Combine(repo, "other.txt"), "other base\n");
        TestGit.Run(repo, "add", "--all");
        TestGit.Run(repo, "commit", "-m", "base");
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(Path.Combine(repo, "file.txt"), original.Replace("last", "topic commit"));
        TestGit.Run(repo, "commit", "-am", "topic");
        TestGit.Run(repo, "switch", "main");
        TestGit.Run(repo, "worktree", "add", "-b", "linked", other);
        File.WriteAllText(Path.Combine(repo, "file.txt"), original.Replace("first", "primary draft"));
        File.WriteAllText(Path.Combine(repo, "staged.txt"), "staged draft\n");
        TestGit.Run(repo, "add", "staged.txt");
        File.WriteAllText(Path.Combine(repo, "staged.txt"), "unstaged draft\n");
        File.WriteAllText(Path.Combine(repo, "untracked.txt"), "new draft\n");
        File.WriteAllText(Path.Combine(other, "other.txt"), "linked draft\n");

        var runner = new CheckoutTestRunner(failSwitch, () => TestGit.Run(other, "stash", "push", "-m", "linked checkpoint"));
        var git = new GitService(runnerFor: _ => runner);
        var viewModel = new MainWindowViewModel(git,
            new MemorySettingsService(new AppSettings { Repositories = [repo], SelectedRepository = repo }));
        viewModel.LocalChangesPrompt = _ => Task.FromResult(LocalChangesChoice.Smart);
        await viewModel.InitializeAsync();
        await viewModel.CheckoutBranchAsync(Local(viewModel, "topic"));

        Assert.Equal(2, runner.Attempts);
        Assert.Equal(failSwitch ? "main" : "topic", viewModel.CurrentBranchName);
        Assert.Equal("other base\n", File.ReadAllText(Path.Combine(repo, "other.txt")));
        var remaining = Assert.Single(await git.GetStashesAsync(repo));
        Assert.Contains("linked checkpoint", remaining.Title);
        Assert.Equal(original.Replace("first", "primary draft").Replace("last", failSwitch ? "last" : "topic commit"),
            File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.Equal("new draft\n", File.ReadAllText(Path.Combine(repo, "untracked.txt")));
        Assert.Equal("unstaged draft\n", File.ReadAllText(Path.Combine(repo, "staged.txt")));
        if (restoreIndex) Assert.Equal("staged draft\n", TestGit.TryRun(repo, "show", ":staged.txt").Stdout);
        Assert.Empty(await git.GetShelvesAsync(repo));
    }

    private sealed class CheckoutTestRunner(bool failSwitch = false, Action? insertStash = null,
        Action? afterObstructionCheck = null, Action? afterReadHead = null) : IGitRunner
    {
        private readonly NativeGitRunner _git = new();
        public int Attempts { get; private set; }

        public async Task<GitResult> RunAsync(string? path, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken token,
            int? outputLimit = null, string? indexFile = null, IReadOnlySet<int>? outputLines = null)
        {
            if (((args[0] == "switch" && args[^1] == "topic") ||
                args.Contains("hook.post-index-change.enabled=false") && args.Contains("read-tree")) && ++Attempts == 2)
            {
                insertStash?.Invoke();
                if (failSwitch) return new GitResult(false, "", "fixture switch failure", 1);
            }
            var result = await _git.RunAsync(path, args, timeout, token, outputLimit, indexFile, outputLines);
            if (result.Success && args.SequenceEqual(["symbolic-ref", "--quiet", "HEAD"])) afterReadHead?.Invoke();
            return result;
        }

        public Task<GitResult> RunWithInputAsync(string path, IReadOnlyList<string> args, string input, TimeSpan timeout,
            CancellationToken token, int? outputLimit = null, string? indexFile = null) =>
            _git.RunWithInputAsync(path, args, input, timeout, token, outputLimit, indexFile);

        public Task<GitResult> RunPreparedReferenceTransactionAsync(string path, string updates, Func<CancellationToken, Task<bool>> canCommit,
            TimeSpan timeout, CancellationToken token, string? reflogMessage = null, bool createReflog = false) =>
            _git.RunPreparedReferenceTransactionAsync(path, updates, canCommit, timeout, token, reflogMessage, createReflog);

        public async Task<BinaryGitResult> RunBinaryAsync(string? path, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken token, int outputLimit, string? indexFile = null)
        {
            var result = await _git.RunBinaryAsync(path, args, timeout, token, outputLimit, indexFile);
            if (result.Success && indexFile is not null && args.SequenceEqual(["ls-files", "--others", "-z"]))
                afterObstructionCheck?.Invoke();
            return result;
        }
    }

    [Fact]
    public async Task Checkout_WithLocalChanges_CancelLeavesEverythingAsItWas()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "topic text");
        TestGit.Run(repo, "commit", "-am", "topic");
        TestGit.Run(repo, "switch", "main");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "dirty");

        var viewModel = await OpenAsync(repo);
        viewModel.LocalChangesPrompt = _ => Task.FromResult(LocalChangesChoice.Cancel);

        await viewModel.CheckoutBranchAsync(Local(viewModel, "topic"));

        Assert.Equal("main", viewModel.CurrentBranchName);
        Assert.Equal("dirty", File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.False(viewModel.HasError);
    }

    [Theory]
    [InlineData("local")]
    [InlineData("tracking")]
    [InlineData("revision")]
    [InlineData("new")]
    public async Task SafeCheckout_DoesNotOverwriteAnIgnoredFile(string route)
    {
        var repo = TestGit.CreateRepository(_root, "r");
        var (localFile, revision) = PrepareIgnoredCheckout(repo);
        TestGit.Run(repo, "remote", "add", "origin", ".");
        TestGit.Run(repo, "update-ref", "refs/remotes/origin/topic", revision);
        var git = new GitService();

        var error = await Assert.ThrowsAsync<GitOperationException>(() => route switch
        {
            "local" => git.CheckoutAsync(repo, new BranchInfo("topic", BranchKind.Local)),
            "tracking" => git.CheckoutAsync(repo, new BranchInfo("origin/topic", BranchKind.Remote), "tracking-topic"),
            "revision" => git.CheckoutRevisionAsync(repo, revision, force: false),
            "new" => git.CreateBranchAsync(repo, "new-topic", revision, checkout: true),
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        });

        Assert.Contains("local.env", error.Result.StandardError);
        Assert.Equal("ignored draft", File.ReadAllText(localFile));
        Assert.Equal("main", TestGit.TryRun(repo, "branch", "--show-current").Stdout.Trim());
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task SafeCheckout_PreservesAnExternalWriteWhilePreparingAnExistingBranch(string backend)
    {
        var repo = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        var init = TestGit.TryRun(repo, "init", "-b", "main", "--ref-format=" + backend);
        Assert.SkipWhen(init.Exit != 0, $"Git does not support {backend} references.");
        TestGit.Run(repo, "config", "user.name", "Fixture");
        TestGit.Run(repo, "config", "user.email", "fixture@example.invalid");
        var first = Path.Combine(repo, "a.txt");
        var second = Path.Combine(repo, "b.txt");
        var marker = Path.Combine(_root, "external-write");
        const string external = "newer external draft";
        File.WriteAllText(Path.Combine(repo, ".gitattributes"), "a.txt filter=branches-switch-test\n");
        File.WriteAllText(first, "original a");
        File.WriteAllText(second, "original b");
        TestGit.Run(repo, "add", "--all");
        TestGit.Run(repo, "commit", "-m", "source");
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(first, "target a");
        File.WriteAllText(second, "target b");
        TestGit.Run(repo, "commit", "-am", "target");
        TestGit.Run(repo, "switch", "main");
        TestGit.Run(repo, "config", "filter.branches-switch-test.smudge",
            $"content=$(cat); printf %s '{external}' > {Quote(second)}; : > {Quote(marker)}; printf %s \"$content\"");
        var originalIndex = TestGit.TryRun(repo, "ls-files", "--stage").Stdout;

        var error = await Record.ExceptionAsync(() => new GitService().CheckoutAsync(repo, new BranchInfo("topic", BranchKind.Local)));

        Assert.True(File.Exists(marker));
        Assert.Equal(external, File.ReadAllText(second));
        Assert.Equal("original a", File.ReadAllText(first));
        Assert.Equal(originalIndex, TestGit.TryRun(repo, "ls-files", "--stage").Stdout);
        Assert.Equal("main", TestGit.TryRun(repo, "branch", "--show-current").Stdout.Trim());
        Assert.NotNull(error);

        static string Quote(string path) => GitHookScript.Literal(path.Replace('\\', '/'));
    }

    [Fact]
    public async Task SafeCheckout_PublishesTargetIndexAndRunsPostCheckoutOnce()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var file = Path.Combine(repo, "file.txt");
        var note = Path.Combine(repo, "note.txt");
        File.WriteAllText(note, "base note");
        TestGit.Run(repo, "add", "note.txt");
        TestGit.Run(repo, "commit", "-m", "note");
        var source = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(file, "target file");
        TestGit.Run(repo, "commit", "-am", "target");
        var target = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        TestGit.Run(repo, "switch", "main");
        File.WriteAllText(note, "staged note");
        TestGit.Run(repo, "add", "note.txt");
        File.WriteAllText(note, "additional unstaged note");
        var observation = Path.Combine(repo, ".git", "checkout-observation");
        await GitHookScript.WriteAsync(Path.Combine(repo, ".git", "hooks", "post-checkout"), """
            #!/bin/sh
            { printf '%s\n' "$1" "$2" "$3"; git branch --show-current; git show :file.txt; printf '\n'; cat file.txt; printf '\n'; } >> .git/checkout-observation
            """, default);

        try { await new GitService().CheckoutAsync(repo, new BranchInfo("topic", BranchKind.Local)); }
        catch (GitOperationException error) { throw new InvalidOperationException(error.Result.StandardError, error); }

        Assert.Equal([source, target, "1", "topic", "target file", "target file"], File.ReadAllLines(observation));
        Assert.Equal("staged note", TestGit.TryRun(repo, "show", ":note.txt").Stdout);
        Assert.Equal("additional unstaged note", File.ReadAllText(note));
        Assert.Contains("checkout: moving from main to topic", TestGit.TryRun(repo, "reflog", "-1", "--format=%gs").Stdout);
    }

    [Fact]
    public async Task SafeCheckout_RefusesABranchReservedByARebasingLinkedWorktree()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var linked = Path.Combine(_root, "linked");
        var file = Path.Combine(repo, "file.txt");
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(file, "topic change");
        TestGit.Run(repo, "commit", "-am", "topic change");
        TestGit.Run(repo, "switch", "main");
        File.WriteAllText(file, "main change");
        TestGit.Run(repo, "commit", "-am", "main change");
        TestGit.Run(repo, "worktree", "add", linked, "topic");
        Assert.NotEqual(0, TestGit.TryRun(linked, "rebase", "main").Exit);
        Assert.Equal("", TestGit.TryRun(linked, "branch", "--show-current").Stdout.Trim());

        var error = await Record.ExceptionAsync(() => new GitService().CheckoutAsync(repo, new BranchInfo("topic", BranchKind.Local)));

        Assert.Equal("main", TestGit.TryRun(repo, "branch", "--show-current").Stdout.Trim());
        Assert.Equal("main change", File.ReadAllText(file));
        Assert.Contains("worktree", Assert.IsType<GitOperationException>(error).Result.StandardError);
    }

    [Fact]
    public async Task SafeCheckout_RefusesAnUnmergedIndexEvenWhenTheBranchesHaveTheSameTree()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var file = Path.Combine(repo, "file.txt");
        File.WriteAllText(file, "draft before stash");
        TestGit.Run(repo, "stash", "push");
        File.WriteAllText(file, "committed draft");
        TestGit.Run(repo, "commit", "-am", "competing draft");
        TestGit.Run(repo, "branch", "topic");
        Assert.NotEqual(0, TestGit.TryRun(repo, "stash", "apply").Exit);
        var conflict = TestGit.TryRun(repo, "ls-files", "--unmerged").Stdout;
        Assert.NotEmpty(conflict);

        var error = await Record.ExceptionAsync(() => new GitService().CheckoutAsync(repo, new BranchInfo("topic", BranchKind.Local)));

        Assert.Equal("main", TestGit.TryRun(repo, "branch", "--show-current").Stdout.Trim());
        Assert.Equal(conflict, TestGit.TryRun(repo, "ls-files", "--unmerged").Stdout);
        Assert.Contains("current index", Assert.IsType<GitOperationException>(error).Result.StandardError);
    }

    [Fact]
    public async Task SafeCheckout_RestoresFilesAndIndexWhenTheDestinationBranchMoves()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var file = Path.Combine(repo, "file.txt");
        File.WriteAllText(Path.Combine(repo, ".gitattributes"), "file.txt filter=branches-destination\n");
        TestGit.Run(repo, "add", ".gitattributes");
        TestGit.Run(repo, "commit", "-m", "filter");
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(file, "chosen target");
        TestGit.Run(repo, "commit", "-am", "chosen target");
        var pinned = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        TestGit.Run(repo, "switch", "-c", "moved");
        File.WriteAllText(file, "new target");
        TestGit.Run(repo, "commit", "-am", "new target");
        var moved = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        TestGit.Run(repo, "switch", "main");
        TestGit.Run(repo, "config", "filter.branches-destination.required", "true");
        TestGit.Run(repo, "config", "filter.branches-destination.clean", "cat");
        TestGit.Run(repo, "config", "filter.branches-destination.smudge", $"git update-ref refs/heads/topic {moved} {pinned} && cat");
        var originalIndex = TestGit.TryRun(repo, "ls-files", "--stage").Stdout;

        await Assert.ThrowsAsync<GitOperationException>(() => new GitService().CheckoutAsync(repo, new BranchInfo("topic", BranchKind.Local)));

        Assert.Equal(moved, TestGit.TryRun(repo, "rev-parse", "refs/heads/topic").Stdout.Trim());
        Assert.Equal("main", TestGit.TryRun(repo, "branch", "--show-current").Stdout.Trim());
        Assert.Equal("initial", File.ReadAllText(file));
        Assert.Equal(originalIndex, TestGit.TryRun(repo, "ls-files", "--stage").Stdout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SafeCheckout_RespectsGitWhenAnAffectedWorkingFileIsAlreadyMissing(bool targetIsStaged)
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var file = Path.Combine(repo, "file.txt");
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(file, "target text");
        TestGit.Run(repo, "commit", "-am", "target");
        TestGit.Run(repo, "switch", "main");
        if (targetIsStaged)
        {
            File.WriteAllText(file, "target text");
            TestGit.Run(repo, "add", "file.txt");
        }
        File.Delete(file);

        await new GitService().CheckoutAsync(repo, new BranchInfo("topic", BranchKind.Local));

        Assert.Equal("topic", TestGit.TryRun(repo, "branch", "--show-current").Stdout.Trim());
        Assert.Equal("target text", TestGit.TryRun(repo, "show", ":file.txt").Stdout);
        if (targetIsStaged) Assert.False(File.Exists(file));
        else Assert.Equal("target text", File.ReadAllText(file));
    }

    [Fact]
    public async Task SmartCheckout_RestoresTheDraftWhenAnIgnoredFileBlocksTheSwitch()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        var (localFile, _) = PrepareIgnoredCheckout(repo);
        var trackedFile = Path.Combine(repo, "file.txt");
        File.WriteAllText(trackedFile, "tracked draft");
        var viewModel = await OpenAsync(repo);
        viewModel.LocalChangesPrompt = _ => Task.FromResult(LocalChangesChoice.Smart);

        await viewModel.CheckoutBranchAsync(Local(viewModel, "topic"));

        Assert.Equal("main", viewModel.CurrentBranchName);
        Assert.True(viewModel.HasError);
        Assert.Contains("local.env", viewModel.ErrorDetails);
        Assert.Equal("ignored draft", File.ReadAllText(localFile));
        Assert.Equal("tracked draft", File.ReadAllText(trackedFile));
        Assert.Empty(await new GitService().GetShelvesAsync(repo));
    }

    private static (string File, string Revision) PrepareIgnoredCheckout(string repo)
    {
        var localFile = Path.Combine(repo, "local.env");
        File.WriteAllText(Path.Combine(repo, ".gitignore"), "local.env\n");
        TestGit.Run(repo, "add", ".gitignore");
        TestGit.Run(repo, "commit", "-m", "ignore local settings");
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "topic version");
        File.WriteAllText(localFile, "committed settings");
        TestGit.Run(repo, "add", "--force", "local.env", "file.txt");
        TestGit.Run(repo, "commit", "-m", "topic content");
        var revision = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        TestGit.Run(repo, "switch", "main");
        File.WriteAllText(localFile, "ignored draft");
        return (localFile, revision);
    }

    [Fact]
    public async Task Delete_UnmergedBranch_AsksThenForceDeletes()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(Path.Combine(repo, "t.txt"), "t");
        TestGit.Run(repo, "add", ".");
        TestGit.Run(repo, "commit", "-m", "topic work");
        TestGit.Run(repo, "switch", "main");

        var viewModel = await OpenAsync(repo);
        UnmergedDeleteRequest? asked = null;
        viewModel.UnmergedDeletePrompt = request =>
        {
            asked = request;
            return Task.FromResult(true);
        };
        viewModel.SelectedBranch = Flatten(viewModel.BranchTree).First(n => n.Branch?.Name == "topic");

        await viewModel.DeleteSelectedAsync();

        Assert.Equal(["topic work"], asked!.Commits.Select(c => c.Subject));
        Assert.DoesNotContain(Flatten(viewModel.BranchTree), n => n.Branch?.Name == "topic");
    }

    [Fact]
    public async Task Update_PullsFromUpstream_AndPushPublishesNewBranch()
    {
        var bare = Path.Combine(_root, "bare.git");
        Directory.CreateDirectory(bare);
        TestGit.Run(bare, "init", "--bare", "-b", "main");
        var a = TestGit.CreateRepository(_root, "a");
        TestGit.Run(a, "remote", "add", "origin", bare);
        TestGit.Run(a, "push", "-u", "origin", "main");

        var b = Path.Combine(_root, "b");
        TestGit.Run(_root, "clone", bare, b);
        TestGit.Run(b, "config", "user.email", "x@example.invalid");
        TestGit.Run(b, "config", "user.name", "X");
        File.WriteAllText(Path.Combine(b, "from-b.txt"), "b");
        TestGit.Run(b, "add", ".");
        TestGit.Run(b, "commit", "-m", "from b");
        TestGit.Run(b, "push");

        var viewModel = await OpenAsync(a);
        await viewModel.UpdateCommand.ExecuteAsync(null);
        Assert.False(viewModel.HasError);
        Assert.True(File.Exists(Path.Combine(a, "from-b.txt")));

        TestGit.Run(a, "switch", "-c", "feature");
        await viewModel.RefreshAsync();
        await viewModel.PushAsync(new PushRequest("origin", "feature", "feature", SetUpstream: true, ForceWithLease: false));
        Assert.False(viewModel.HasError);
        Assert.Contains("feature", TestGit.TryRun(bare, "branch").Stdout);
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(25);
        Assert.True(condition());
    }
}
