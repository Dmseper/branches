using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class GuardedCheckoutRoutesTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot(nameof(GuardedCheckoutRoutesTests));

    [Theory]
    [InlineData("files", "revision")]
    [InlineData("reftable", "revision")]
    [InlineData("files", "force-revision")]
    [InlineData("files", "force-branch")]
    [InlineData("files", "new-branch")]
    [InlineData("files", "tracking")]
    [InlineData("reftable", "new-branch")]
    [InlineData("reftable", "tracking")]
    [InlineData("files", "sparse-revision")]
    [InlineData("files", "sparse-force")]
    [InlineData("files", "sparse-reset")]
    public async Task CheckoutPreservesAnExternalWriteDuringSmudge(string backend, string route)
    {
        var (repo, source, target) = PrepareCheckout(backend);
        var marker = Path.Combine(_root, "external-write");
        var first = Path.Combine(repo, "a.txt");
        var second = Path.Combine(repo, "b.txt");
        if (route.StartsWith("sparse-", StringComparison.Ordinal))
            TestGit.Run(repo, "sparse-checkout", "set", "--cone", "--sparse-index", "visible");
        var directory = TestGit.TryRun(repo, "rev-parse", "--absolute-git-dir").Stdout.Trim();
        var index = Path.Combine(directory, "index");
        var originalIndex = File.ReadAllBytes(index);
        const string external = "newer external draft";
        TestGit.Run(repo, "config", "filter.checkout-route.smudge",
            $"content=$(cat); printf %s '{external}' > {Quote(second)}; : > {Quote(marker)}; printf %s \"$content\"");
        TestGit.Run(repo, "remote", "add", "origin", ".");
        TestGit.Run(repo, "update-ref", "refs/remotes/origin/topic", target);
        var git = new GitService();

        var error = await Record.ExceptionAsync(() => route switch
        {
            "revision" => git.CheckoutRevisionAsync(repo, target, force: false),
            "force-revision" => git.CheckoutRevisionAsync(repo, target, force: true),
            "force-branch" => git.ForceCheckoutAsync(repo, new BranchInfo("topic", BranchKind.Local)),
            "new-branch" => git.CreateBranchAsync(repo, "new-topic", target, checkout: true),
            "tracking" => git.CheckoutAsync(repo, new BranchInfo("origin/topic", BranchKind.Remote), "new-topic"),
            "sparse-revision" => git.CheckoutRevisionAsync(repo, target, force: false),
            "sparse-force" => git.ForceCheckoutAsync(repo, new BranchInfo("topic", BranchKind.Local)),
            "sparse-reset" => git.ResetAsync(repo, target, ResetMode.Hard),
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        });

        Assert.True(File.Exists(marker));
        Assert.Equal(external, File.ReadAllText(second));
        Assert.Equal("original a", File.ReadAllText(first));
        Assert.Equal(originalIndex, File.ReadAllBytes(index));
        Assert.Equal("refs/heads/main", Output(repo, "symbolic-ref", "HEAD"));
        Assert.Equal(source, Output(repo, "rev-parse", "HEAD"));
        Assert.NotEqual(0, TestGit.TryRun(repo, "show-ref", "--verify", "refs/heads/new-topic").Exit);
        Assert.NotEqual(0, TestGit.TryRun(repo, "config", "--get", "branch.new-topic.remote").Exit);
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("checkout", "sparse-index")]
    [InlineData("checkout", "full-index")]
    [InlineData("checkout", "non-cone")]
    [InlineData("force", "sparse-index")]
    [InlineData("reset", "sparse-index")]
    [InlineData("reset", "full-index")]
    [InlineData("reset", "non-cone")]
    public async Task SparseOperationsPreserveExcludedFilesAndMatchGitIndexFlags(string operation, string mode)
    {
        var (repo, source, _) = PrepareCheckout("files");
        TestGit.Run(repo, "switch", "topic");
        var hidden = Directory.CreateDirectory(Path.Combine(repo, "hidden"));
        File.WriteAllText(Path.Combine(hidden.FullName, "excluded"), "excluded contents");
        TestGit.Run(repo, "add", "hidden");
        TestGit.Run(repo, "commit", "-m", "change outside the cone");
        var target = Output(repo, "rev-parse", "HEAD");
        TestGit.Run(repo, "switch", "main");
        var native = Path.Combine(_root, "native");
        TestGit.Run(repo, "worktree", "add", "--detach", native, source);
        foreach (var path in new[] { repo, native })
        {
            if (mode == "non-cone") TestGit.Run(path, "sparse-checkout", "set", "--no-cone", "/*", "!/hidden/");
            else TestGit.Run(path, "sparse-checkout", "set", "--cone", "--" + (mode == "sparse-index" ? "sparse-index" : "no-sparse-index"), "visible");
            Directory.CreateDirectory(Path.Combine(path, "hidden"));
            File.WriteAllText(Path.Combine(path, "hidden", "untracked"), "local untracked file");
        }

        var git = new GitService();
        if (operation == "reset")
        {
            TestGit.Run(native, "reset", "--hard", target);
            await git.ResetAsync(repo, target, ResetMode.Hard);
        }
        else
        {
            var policy = operation == "force" ? "--discard-changes" : "--no-overwrite-ignore";
            TestGit.Run(native, "switch", policy, "--detach", target);
            await git.CheckoutRevisionAsync(repo, target, force: operation == "force");
        }

        Assert.Equal(target, Output(repo, "rev-parse", "HEAD"));
        Assert.Equal("target a", File.ReadAllText(Path.Combine(repo, "a.txt")));
        Assert.Equal("local untracked file", File.ReadAllText(Path.Combine(repo, "hidden", "untracked")));
        Assert.False(File.Exists(Path.Combine(repo, "hidden", "excluded")));
        Assert.Equal(Output(native, "ls-files", "-t", "--sparse", "--stage"), Output(repo, "ls-files", "-t", "--sparse", "--stage"));
        Assert.Equal(Output(native, "status", "--porcelain"), Output(repo, "status", "--porcelain"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AChangedSparseSpecificationPreventsPublication(bool reset)
    {
        var (repo, source, target) = PrepareCheckout("files");
        TestGit.Run(repo, "sparse-checkout", "set", "--cone", "--sparse-index", "visible");
        var index = Path.Combine(repo, ".git", "index");
        var before = File.ReadAllBytes(index);
        var patterns = Path.Combine(repo, ".git", "info", "sparse-checkout");
        TestGit.Run(repo, "config", "filter.checkout-route.smudge",
            $"content=$(cat); printf '%s\\n' '/*' > {Quote(patterns)}; printf %s \"$content\"");
        var git = new GitService();

        await Assert.ThrowsAsync<InvalidOperationException>(() => reset
            ? git.ResetAsync(repo, target, ResetMode.Hard)
            : git.CheckoutRevisionAsync(repo, target, force: false));

        Assert.Equal("/*\n", File.ReadAllText(patterns));
        Assert.Equal("original a", File.ReadAllText(Path.Combine(repo, "a.txt")));
        Assert.Equal("original b", File.ReadAllText(Path.Combine(repo, "b.txt")));
        Assert.Equal(source, Output(repo, "rev-parse", "HEAD"));
        Assert.Equal(before, File.ReadAllBytes(index));
    }

    [Fact]
    public async Task CheckoutRetainsDisplacedFileWhileAnExternalWriterCanStillWriteIt()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The file lifetime guard uses Linux file leases.");
        var (repo, _, target) = PrepareCheckout("files");
        var live = Path.Combine(repo, "b.txt");
        await using var writer = new FileStream(live, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        await GitHookScript.WriteAsync(Path.Combine(repo, ".git", "hooks", "post-checkout"), """
            #!/bin/sh
            printf '%s\n' "$3" >> observation
            """, default);

        var error = await Assert.ThrowsAsync<IOException>(() => new GitService().CheckoutRevisionAsync(repo, target, force: false));
        writer.SetLength(0);
        await writer.WriteAsync("later write"u8.ToArray());
        await writer.FlushAsync();

        var retained = Assert.Single(Directory.GetFiles(repo, ".branches-checkout-*"));
        Assert.Contains(retained, error.Message);
        Assert.Equal("later write", File.ReadAllText(retained));
        Assert.Equal("target b", File.ReadAllText(live));
        Assert.Equal(target, Output(repo, "rev-parse", "HEAD"));
        Assert.Equal(["1"], File.ReadAllLines(Path.Combine(repo, "observation")));
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task RevisionCheckoutPublishesDetachedHeadAndRunsPostCheckoutOnce(string backend)
    {
        var (repo, source, target) = PrepareCheckout(backend);
        var hook = Path.Combine(repo, ".git", "hooks", "post-checkout");
        var observation = Path.Combine(repo, "observation");
        await GitHookScript.WriteAsync(hook, """
            #!/bin/sh
            { printf '%s\n' "$@"; git rev-parse HEAD; git symbolic-ref -q HEAD || printf '%s\n' detached; git show :a.txt; printf '\n'; cat a.txt; printf '\n'; } >> observation
            """, default);

        await new GitService().CheckoutRevisionAsync(repo, target, force: false);

        Assert.Equal([source, target, "1", target, "detached", "target a", "target a"], File.ReadAllLines(observation));
        Assert.Equal(source, Output(repo, "rev-parse", "refs/heads/main"));
        Assert.Equal($"checkout: moving from main to {target}", Output(repo, "reflog", "-1", "--format=%gs"));
    }

    [Fact]
    public async Task ForceCheckoutDiscardsTrackedChangesAndUntrackedObstructions()
    {
        var (repo, _, target) = PrepareCheckout("files");
        var unchanged = Path.Combine(repo, "unchanged");
        var blocker = Path.Combine(repo, "new-dir");
        var keep = Path.Combine(repo, "keep");
        File.WriteAllText(unchanged, "base");
        TestGit.Run(repo, "add", "unchanged");
        TestGit.Run(repo, "commit", "-m", "common path", "--", "unchanged");
        TestGit.Run(repo, "switch", "topic");
        File.WriteAllText(unchanged, "base");
        Directory.CreateDirectory(blocker);
        File.WriteAllText(Path.Combine(blocker, "target"), "target");
        TestGit.Run(repo, "add", "unchanged", "new-dir");
        TestGit.Run(repo, "commit", "-m", "tracked paths");
        target = Output(repo, "rev-parse", "HEAD");
        TestGit.Run(repo, "switch", "main");
        File.WriteAllText(unchanged, "staged");
        TestGit.Run(repo, "add", "unchanged");
        File.WriteAllText(unchanged, "unstaged");
        File.WriteAllText(blocker, "obstruction");
        File.WriteAllText(keep, "unrelated untracked file");

        await new GitService().ForceCheckoutAsync(repo, new BranchInfo("topic", BranchKind.Local));

        Assert.Equal(target, Output(repo, "rev-parse", "HEAD"));
        Assert.Equal("base", File.ReadAllText(unchanged));
        Assert.Equal("target", File.ReadAllText(Path.Combine(blocker, "target")));
        Assert.Equal("unrelated untracked file", File.ReadAllText(keep));
        Assert.Equal("?? keep", Output(repo, "status", "--short"));
    }

    [Theory]
    [InlineData("files", false, "b.txt")]
    [InlineData("reftable", false, "conflict-only")]
    [InlineData("files", true, "conflict-only")]
    public async Task ForceCheckoutPreservesAnExternalWriteToAnUnmergedPath(string backend, bool sparse, string changedPath)
    {
        var (repo, source, target) = PrepareStashConflict(backend, sparse);
        var index = Path.Combine(repo, ".git", "index");
        var priorIndex = File.ReadAllBytes(index);
        var priorAutoMerge = Output(repo, "show-ref", "--verify", "--hash", "AUTO_MERGE");
        var path = Path.Combine(repo, changedPath);
        const string edit = "newer draft in a conflicted file";
        TestGit.Run(repo, "config", "filter.checkout-route.smudge",
            $"content=$(cat); printf %s '{edit}' > {Quote(path)}; printf %s \"$content\"");

        var error = await Record.ExceptionAsync(() => new GitService().CheckoutRevisionAsync(repo, target, force: true));

        Assert.Equal(edit, File.ReadAllText(path));
        Assert.IsType<InvalidOperationException>(error);
        Assert.Equal("original a", File.ReadAllText(Path.Combine(repo, "a.txt")));
        Assert.Equal(priorIndex, File.ReadAllBytes(index));
        Assert.Equal(priorAutoMerge, Output(repo, "show-ref", "--verify", "--hash", "AUTO_MERGE"));
        Assert.Equal(source, Output(repo, "rev-parse", "HEAD"));
        Assert.Equal("refs/heads/main", Output(repo, "symbolic-ref", "HEAD"));
    }

    [Theory]
    [InlineData("files", false)]
    [InlineData("reftable", true)]
    public async Task ForceCheckoutKeepsOperationStateCreatedDuringPreparation(string backend, bool replaceAutoMerge)
    {
        var (repo, source, target) = PrepareStashConflict(backend, sparse: false);
        var mergeHead = Path.Combine(repo, ".git", "MERGE_HEAD");
        var index = Path.Combine(repo, ".git", "index");
        var priorIndex = File.ReadAllBytes(index);
        var autoMerge = Output(repo, "rev-parse", "AUTO_MERGE");
        var destinationTree = Output(repo, "rev-parse", target + "^{tree}");
        var command = replaceAutoMerge ? $"git update-ref AUTO_MERGE {destinationTree}" : $"printf '%s\\n' '{target}' > {Quote(mergeHead)}";
        TestGit.Run(repo, "config", "filter.checkout-route.smudge", $"content=$(cat); {command} && printf %s \"$content\"");
        var conflict = Path.Combine(repo, "b.txt");
        var priorConflict = File.ReadAllText(conflict);

        var error = await Record.ExceptionAsync(() => new GitService().ForceCheckoutAsync(repo, new BranchInfo("topic", BranchKind.Local)));

        Assert.NotNull(error);
        if (!replaceAutoMerge) Assert.Equal(target, File.ReadAllText(mergeHead).Trim());
        Assert.Equal(replaceAutoMerge ? destinationTree : autoMerge, Output(repo, "rev-parse", "AUTO_MERGE"));
        Assert.Equal(priorConflict, File.ReadAllText(conflict));
        Assert.Equal(priorIndex, File.ReadAllBytes(index));
        Assert.Equal(source, Output(repo, "rev-parse", "HEAD"));
    }

    [Theory]
    [InlineData("files", false, false)]
    [InlineData("reftable", false, false)]
    [InlineData("files", true, false)]
    [InlineData("files", false, true)]
    [InlineData("reftable", false, true)]
    public async Task ForceCheckoutDiscardsConflictStagesAndRunsPostCheckoutAfterCleanup(string backend, bool sparse, bool linked)
    {
        var (repo, source, target) = PrepareStashConflict(backend, sparse, linked);
        var sourceRef = Output(repo, "symbolic-ref", "HEAD");
        var stash = Output(repo, "rev-parse", "refs/stash");
        var origHead = Output(repo, "rev-parse", "ORIG_HEAD");
        var hook = Output(repo, "rev-parse", "--path-format=absolute", "--git-path", "hooks/post-checkout");
        await GitHookScript.WriteAsync(hook, """
            #!/bin/sh
            { printf '%s\n' "$@"; git symbolic-ref HEAD; git show :b.txt; printf '\n'; git show-ref --exists AUTO_MERGE; printf '%s\n' "$?"; } >> observation
            """, default);

        await new GitService().ForceCheckoutAsync(repo, new BranchInfo("topic", BranchKind.Local));

        Assert.Equal(target, Output(repo, "rev-parse", "HEAD"));
        Assert.Equal(source, Output(repo, "rev-parse", sourceRef));
        Assert.Equal(stash, Output(repo, "rev-parse", "refs/stash"));
        Assert.Equal(origHead, Output(repo, "rev-parse", "ORIG_HEAD"));
        Assert.Equal("target b", File.ReadAllText(Path.Combine(repo, "b.txt")));
        Assert.False(File.Exists(Path.Combine(repo, "conflict-only")));
        Assert.Empty(Output(repo, "ls-files", "--unmerged"));
        Assert.Equal("?? observation", Output(repo, "status", "--short"));
        Assert.Equal([source, target, "1", "refs/heads/topic", "target b", "2"], File.ReadAllLines(Path.Combine(repo, "observation")));
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task ForceCheckoutDuringAnActiveMergeKeepsGitNativeRefusal(string backend)
    {
        var (repo, _, target) = PrepareCheckout(backend);
        File.WriteAllText(Path.Combine(repo, "b.txt"), "different contents on main");
        TestGit.Run(repo, "commit", "-am", "diverge from topic");
        var source = Output(repo, "rev-parse", "HEAD");
        Assert.Equal(1, TestGit.TryRun(repo, "merge", "topic").Exit);
        var mergeHead = Path.Combine(repo, ".git", "MERGE_HEAD");
        var priorIndex = File.ReadAllBytes(Path.Combine(repo, ".git", "index"));
        var priorConflict = File.ReadAllText(Path.Combine(repo, "b.txt"));

        var error = await Assert.ThrowsAsync<GitOperationException>(() => new GitService().CheckoutRevisionAsync(repo, target, force: true));

        Assert.Contains("cannot switch branch while merging", error.Result.StandardError);
        Assert.Equal(target, File.ReadAllText(mergeHead).Trim());
        Assert.Equal(priorIndex, File.ReadAllBytes(Path.Combine(repo, ".git", "index")));
        Assert.Equal(priorConflict, File.ReadAllText(Path.Combine(repo, "b.txt")));
        Assert.Equal(source, Output(repo, "rev-parse", "HEAD"));
    }

    [Theory]
    [InlineData("files", "hash")]
    [InlineData("files", "HEAD")]
    [InlineData("files", "topic")]
    [InlineData("files", "tracking")]
    [InlineData("reftable", "hash")]
    [InlineData("reftable", "HEAD")]
    [InlineData("reftable", "topic")]
    [InlineData("reftable", "tracking")]
    public async Task CreatingABranchPublishesItsRefAndRunsPostCheckoutOnce(string backend, string selector)
    {
        var (repo, source, target) = PrepareCheckout(backend);
        TestGit.Run(repo, "remote", "add", "origin", ".");
        TestGit.Run(repo, "update-ref", "refs/remotes/origin/topic", target);
        var hook = Path.Combine(repo, ".git", "hooks", "post-checkout");
        await GitHookScript.WriteAsync(hook, """
            #!/bin/sh
            { printf '%s\n' "$@"; git symbolic-ref HEAD; git show :a.txt; printf '\n'; cat a.txt; printf '\n'; } >> observation
            """, default);
        var git = new GitService();

        var start = selector switch { "tracking" => "refs/remotes/origin/topic", "hash" => target, _ => selector };
        if (selector == "tracking") await git.CheckoutAsync(repo, new BranchInfo("origin/topic", BranchKind.Remote), "new-topic");
        else await git.CreateBranchAsync(repo, "new-topic", start, checkout: true);

        var commit = selector == "HEAD" ? source : target;
        var contents = selector == "HEAD" ? "original a" : "target a";
        Assert.Equal([source, commit, "1", "refs/heads/new-topic", contents, contents],
            File.ReadAllLines(Path.Combine(repo, "observation")));
        Assert.Equal(commit, Output(repo, "rev-parse", "refs/heads/new-topic"));
        Assert.Equal("checkout: moving from main to new-topic", Output(repo, "reflog", "-1", "--format=%gs", "HEAD"));
        Assert.Equal($"branch: Created from {start}", Output(repo, "reflog", "-1", "--format=%gs", "refs/heads/new-topic"));
        if (selector == "tracking") Assert.Equal("refs/remotes/origin/topic", Output(repo, "rev-parse", "--symbolic-full-name", "@{upstream}"));
        else Assert.NotEqual(0, TestGit.TryRun(repo, "config", "--get", "branch.new-topic.remote").Exit);
    }

    [Theory]
    [InlineData("files", false)]
    [InlineData("reftable", true)]
    public async Task HardResetClearsTheWorktreeAutoMergeAfterAStashConflict(string backend, bool linked)
    {
        var (repo, _, target) = PrepareStashConflict(backend, sparse: false, linked: linked);
        Assert.NotEmpty(Output(repo, "show-ref", "--verify", "--hash", "AUTO_MERGE"));

        await new GitService().ResetAsync(repo, target, ResetMode.Hard);

        Assert.Equal(target, Output(repo, "rev-parse", "HEAD"));
        Assert.Empty(Output(repo, "ls-files", "--unmerged"));
        Assert.Equal("target b", File.ReadAllText(Path.Combine(repo, "b.txt")));
        Assert.Equal(2, TestGit.TryRun(repo, "show-ref", "--exists", "AUTO_MERGE").Exit);
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task HardResetKeepsAnAutoMergeReplacedDuringPreparation(string backend)
    {
        var (repo, source, target) = PrepareStashConflict(backend, sparse: false);
        var replacement = Output(repo, "rev-parse", target + "^{tree}");
        var index = Path.Combine(repo, ".git", "index");
        var originalIndex = File.ReadAllBytes(index);
        var originalConflict = File.ReadAllText(Path.Combine(repo, "b.txt"));
        TestGit.Run(repo, "config", "filter.checkout-route.smudge", $"git update-ref AUTO_MERGE {replacement} && cat");

        await Assert.ThrowsAsync<GitOperationException>(() => new GitService().ResetAsync(repo, target, ResetMode.Hard));

        Assert.Equal(replacement, Output(repo, "rev-parse", "AUTO_MERGE"));
        Assert.Equal(originalIndex, File.ReadAllBytes(index));
        Assert.Equal(originalConflict, File.ReadAllText(Path.Combine(repo, "b.txt")));
        Assert.Equal(source, Output(repo, "rev-parse", "HEAD"));
    }

    private (string Repo, string Source, string Target) PrepareCheckout(string backend)
    {
        var repo = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        var init = TestGit.TryRun(repo, "init", "-b", "main", "--ref-format=" + backend);
        Assert.SkipWhen(init.Exit != 0, $"Git does not support {backend} references.");
        var capability = TestGit.TryRun(repo, "rev-parse", "--show-ref-format");
        Assert.SkipWhen(capability.Stdout.Trim() != backend, "Git does not expose the repository reference format.");
        TestGit.Run(repo, "config", "user.name", "Fixture");
        TestGit.Run(repo, "config", "user.email", "fixture@example.invalid");
        var first = Path.Combine(repo, "a.txt");
        var second = Path.Combine(repo, "b.txt");
        File.WriteAllText(Path.Combine(repo, ".gitattributes"), "a.txt filter=checkout-route\n");
        File.WriteAllText(first, "original a");
        File.WriteAllText(second, "original b");
        TestGit.Run(repo, "add", "--all");
        TestGit.Run(repo, "commit", "-m", "source");
        var source = Output(repo, "rev-parse", "HEAD");
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(first, "target a");
        File.WriteAllText(second, "target b");
        TestGit.Run(repo, "commit", "-am", "target");
        var target = Output(repo, "rev-parse", "HEAD");
        TestGit.Run(repo, "switch", "main");
        return (repo, source, target);
    }

    private (string Repo, string Source, string Target) PrepareStashConflict(string backend, bool sparse, bool linked = false)
    {
        var (repo, source, target) = PrepareCheckout(backend);
        if (linked)
        {
            var worktree = Path.Combine(_root, "linked");
            TestGit.Run(repo, "worktree", "add", "-b", "conflicted", worktree, source);
            repo = worktree;
        }
        if (sparse) TestGit.Run(repo, "sparse-checkout", "set", "--cone", "--sparse-index", "visible");
        foreach (var file in new[] { "b.txt", "conflict-only" }) File.WriteAllText(Path.Combine(repo, file), "stash draft");
        TestGit.Run(repo, "add", "b.txt", "conflict-only");
        TestGit.Run(repo, "stash", "push");
        foreach (var file in new[] { "b.txt", "conflict-only" }) File.WriteAllText(Path.Combine(repo, file), "main draft");
        TestGit.Run(repo, "add", "b.txt", "conflict-only");
        TestGit.Run(repo, "commit", "-m", "diverge from saved draft");
        Assert.Equal(1, TestGit.TryRun(repo, "stash", "apply").Exit);
        Assert.False(File.Exists(Output(repo, "rev-parse", "--path-format=absolute", "--git-path", "MERGE_HEAD")));
        Assert.Contains("\tconflict-only", Output(repo, "ls-files", "--unmerged"));
        return (repo, Output(repo, "rev-parse", "HEAD"), target);
    }

    private static string Quote(string path) => GitHookScript.Literal(path.Replace('\\', '/'));

    private static string Output(string repo, params string[] args)
    {
        var result = TestGit.TryRun(repo, args);
        Assert.True(result.Exit == 0, result.Stderr);
        return result.Stdout.Trim();
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);
}
