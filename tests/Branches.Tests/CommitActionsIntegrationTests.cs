using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

/// <summary>M6 commit actions with real git: cherry-pick, revert, reset, tags, patch, revision.</summary>
public sealed class CommitActionsIntegrationTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-commits");
    private readonly GitService _git = new();

    public void Dispose() => TestGit.DeleteDirectory(Path.GetDirectoryName(_root)!);

    private static string Head(string repo) => TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();

    [Fact]
    public async Task CherryPick_AppliesCommitsOldestFirst_AndStopsOnConflict()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.Run(repo, "switch", "-c", "topic");
        TestGit.Commit(repo, "one", "A", DateTime.Now.AddMinutes(-3), "one.txt", "1");
        var one = Head(repo);
        TestGit.Commit(repo, "two", "A", DateTime.Now.AddMinutes(-2), "two.txt", "2");
        var two = Head(repo);
        TestGit.Run(repo, "switch", "main");

        var outcome = await _git.CherryPickAsync(repo, [one, two], mainlineParent: false);
        Assert.False(outcome.HasConflicts);
        Assert.Equal(["two", "one"], TestGit.TryRun(repo, "log", "-2", "--format=%s").Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries));

        // A conflicting cherry-pick stops; the banner can continue or abort it.
        TestGit.PrepareConflict(repo);
        TestGit.Run(repo, "switch", "main");
        var other = TestGit.TryRun(repo, "rev-parse", "other").Stdout.Trim();
        var conflict = await _git.CherryPickAsync(repo, [other], mainlineParent: false);
        Assert.True(conflict.HasConflicts);
        Assert.Equal(RepositoryOperation.CherryPick, (await _git.GetStateAsync(repo)).Operation);
        await _git.AbortOperationAsync(repo, RepositoryOperation.CherryPick);
        Assert.Equal(RepositoryOperation.None, (await _git.GetStateAsync(repo)).Operation);
    }

    [Fact]
    public async Task Revert_Single_Multiple_AndMergeNeedsMainline()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.Commit(repo, "add a", "A", DateTime.Now.AddMinutes(-3), "a.txt", "a");
        var a = Head(repo);
        TestGit.Commit(repo, "add b", "A", DateTime.Now.AddMinutes(-2), "b.txt", "b");
        var b = Head(repo);

        var outcome = await _git.RevertAsync(repo, [b, a], mainlineParent: false);
        Assert.False(outcome.HasConflicts);
        Assert.False(File.Exists(Path.Combine(repo, "a.txt")));
        Assert.False(File.Exists(Path.Combine(repo, "b.txt")));

        TestGit.Run(repo, "switch", "-c", "side");
        TestGit.Commit(repo, "side work", "A", DateTime.Now.AddMinutes(-1), "side.txt", "s");
        TestGit.Run(repo, "switch", "main");
        TestGit.Commit(repo, "main work", "A", DateTime.Now, "m.txt", "m");
        TestGit.Run(repo, "merge", "--no-ff", "-m", "merge side", "side");
        var merge = Head(repo);
        await Assert.ThrowsAsync<GitOperationException>(() => _git.RevertAsync(repo, [merge], mainlineParent: false));
        var reverted = await _git.RevertAsync(repo, [merge], mainlineParent: true);
        Assert.False(reverted.HasConflicts);
        Assert.False(File.Exists(Path.Combine(repo, "side.txt")));
    }

    [Fact]
    public async Task Reset_Modes_AndPreviewListsWhatWillBeLost()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        var first = Head(repo);
        TestGit.Commit(repo, "second", "A", DateTime.Now.AddMinutes(-2), "second.txt", "2");
        TestGit.Commit(repo, "third", "A", DateTime.Now.AddMinutes(-1), "third.txt", "3");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "dirty");
        File.WriteAllText(Path.Combine(repo, "untracked.txt"), "u");

        var preview = await _git.GetResetPreviewAsync(repo, first);
        Assert.Equal(["third", "second"], preview.Dropped.Select(c => c.Subject));
        Assert.Equal(["M file.txt"], preview.UncommittedFiles);

        await _git.ResetAsync(repo, first, ResetMode.Soft);
        Assert.Equal(first, Head(repo));
        Assert.True(File.Exists(Path.Combine(repo, "third.txt")));

        await _git.ResetAsync(repo, first, ResetMode.Mixed);
        Assert.Contains("third.txt", TestGit.TryRun(repo, "status", "--short").Stdout);

        // After Mixed, the third commit's file is untracked, and Hard does not delete untracked files.
        await _git.ResetAsync(repo, first, ResetMode.Hard);
        Assert.Equal("initial", File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.True(File.Exists(Path.Combine(repo, "untracked.txt")));
    }

    [Fact]
    public async Task Tags_ValidateCreateLightweightAndAnnotated()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        var head = Head(repo);
        Assert.NotNull(await _git.ValidateTagNameAsync(repo, "bad name"));
        Assert.NotNull(await _git.ValidateTagNameAsync(repo, "-x"));
        Assert.Null(await _git.ValidateTagNameAsync(repo, "v1.0"));

        await _git.CreateTagAsync(repo, "v1.0", head, null);
        await _git.CreateTagAsync(repo, "v1.1", head, "release notes");
        Assert.Equal("commit", TestGit.TryRun(repo, "cat-file", "-t", "v1.0").Stdout.Trim());
        Assert.Equal("tag", TestGit.TryRun(repo, "cat-file", "-t", "v1.1").Stdout.Trim());
        Assert.Contains("уже существует", await _git.ValidateTagNameAsync(repo, "v1.0") ?? "");
        await Assert.ThrowsAsync<ArgumentException>(() => _git.CreateTagAsync(repo, "v1.0", head, null));
    }

    [Fact]
    public async Task Patch_RoundTripsThroughGitAm_AndMergeIsRejected()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.Commit(repo, "patch me", "A", DateTime.Now.AddMinutes(-1), "p.txt", "payload");
        var hash = Head(repo);

        var patch = await _git.CreatePatchAsync(repo, [hash]);
        Assert.Contains("Subject: [PATCH] patch me", patch);

        var clone = Path.Combine(_root, "clone");
        TestGit.Run(_root, "clone", repo, clone);
        TestGit.Run(clone, "config", "user.email", "x@example.invalid");
        TestGit.Run(clone, "config", "user.name", "X");
        TestGit.Run(clone, "reset", "--hard", "HEAD~1");
        var patchFile = Path.Combine(_root, "x.patch");
        File.WriteAllText(patchFile, patch, new System.Text.UTF8Encoding(false));
        TestGit.Run(clone, "am", patchFile);
        Assert.Equal("payload", File.ReadAllText(Path.Combine(clone, "p.txt")));

        TestGit.Run(repo, "switch", "-c", "side");
        TestGit.Commit(repo, "side", "A", DateTime.Now, "s.txt", "s");
        TestGit.Run(repo, "switch", "main");
        TestGit.Commit(repo, "main work", "A", DateTime.Now, "m.txt", "m");
        TestGit.Run(repo, "merge", "--no-ff", "-m", "merge", "side");
        await Assert.ThrowsAsync<InvalidOperationException>(() => _git.CreatePatchAsync(repo, [Head(repo)]));
    }

    [Fact]
    public async Task Revision_CheckoutDetached_FilesAndCompareWithLocal()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        var first = Head(repo);
        TestGit.Commit(repo, "second", "A", DateTime.Now, "second.txt", "2");

        Assert.Equal(["file.txt"], await _git.GetRevisionFilesAsync(repo, first));
        Assert.Contains("second.txt", await _git.GetRevisionFilesAsync(repo, Head(repo)));

        // A commit hash is a valid reference for comparison with the working tree.
        var (changes, hash) = await _git.GetWorkingTreeChangesAsync(repo, first);
        Assert.Equal(first, hash);
        Assert.Equal(["second.txt"], changes.Select(c => c.Path));

        // Editing a file that differs at the revision blocks checkout; force discards the edit.
        TestGit.Commit(repo, "third", "A", DateTime.Now, "file.txt", "v3");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "local edit");
        await Assert.ThrowsAsync<GitOperationException>(() => _git.CheckoutRevisionAsync(repo, first, force: false));
        await _git.CheckoutRevisionAsync(repo, first, force: true);
        var state = await _git.GetStateAsync(repo);
        Assert.True(state.IsDetached);
        Assert.Equal(first, state.HeadCommit);
        Assert.Equal("initial", File.ReadAllText(Path.Combine(repo, "file.txt")));
    }
}
