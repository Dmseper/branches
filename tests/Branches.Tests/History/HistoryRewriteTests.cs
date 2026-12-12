using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

/// <summary>
/// History rewriting with real git: Undo Commit, Edit Commit Message, Drop, Squash, Fixup, Squash Into,
/// interactive rebase (reordering, edit, conflict), Push All up to Here, and menu eligibility checks.
/// </summary>
public sealed class HistoryRewriteTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-history");
    private readonly string _repo;
    private readonly GitService _git = new();

    public HistoryRewriteTests()
    {
        _repo = TestGit.CreateRepository(_root, "repo");
        // initial ← A ← B ← C ← D (HEAD, main); each commit changes its own file so reordering does not conflict.
        foreach (var name in new[] { "A", "B", "C", "D" })
            TestGit.Commit(_repo, $"{name}: subject\n\nbody of {name}", "Dev", DateTime.Now, $"{name}.txt", name);
    }

    public void Dispose()
    {
        try { TestGit.DeleteDirectory(_root); }
        catch (IOException) { }
    }

    private string Hash(string revision) => TestGit.TryRun(_repo, "rev-parse", revision).Stdout.Trim();

    private string[] Subjects() =>
        TestGit.TryRun(_repo, "log", "--format=%s", "main").Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private string Message(string revision) => TestGit.TryRun(_repo, "log", "-1", "--format=%B", revision).Stdout.Trim();

    private string Status() => TestGit.TryRun(_repo, "status", "--porcelain").Stdout.Trim();

    private async Task<IReadOnlyList<HistoryCommit>> HistoryFrom(string revision) => await _git.GetHistorySinceAsync(_repo, Hash(revision));

    [Fact]
    public async Task History_IsListedOldestFirst_WithFullMessages()
    {
        var history = await HistoryFrom("HEAD~2");
        Assert.Equal(["B: subject", "C: subject", "D: subject"], history.Select(c => c.Subject));
        Assert.Equal("B: subject\n\nbody of B", history[0].Message);
    }

    [Fact]
    public async Task UndoCommit_IsASoftReset_ChangesStayStaged()
    {
        var head = Hash("HEAD");
        await _git.UndoLastCommitAsync(_repo, head);

        Assert.Equal("C: subject", Subjects()[0]);
        Assert.Equal(head, Hash("ORIG_HEAD"));
        Assert.Equal("A  D.txt", Status());
        Assert.Equal("D", File.ReadAllText(Path.Combine(_repo, "D.txt")));
    }

    [Fact]
    public async Task UndoCommit_RefusesToUndoANewerHeadThanTheSelectedCommit()
    {
        var selectedHead = Hash("HEAD");
        TestGit.Commit(_repo, "concurrent commit", "Dev", DateTime.Now, "new.txt", "new");
        var currentHead = Hash("HEAD");

        await Assert.ThrowsAsync<InvalidOperationException>(() => _git.UndoLastCommitAsync(_repo, selectedHead));

        Assert.Equal(currentHead, Hash("HEAD"));
        Assert.Equal("", Status());
    }

    [Fact]
    public async Task UndoCommit_AtAShallowBoundaryPreservesTheBranch()
    {
        var clone = Path.Combine(_root, "shallow");
        TestGit.Run(_root, "clone", "--depth=1", new Uri(_repo).AbsoluteUri, clone);
        TestGit.Run(clone, "remote", "remove", "origin");
        var head = Hash("HEAD");
        Assert.Equal("true", TestGit.TryRun(clone, "rev-parse", "--is-shallow-repository").Stdout.Trim());

        var error = await Record.ExceptionAsync(() => _git.UndoLastCommitAsync(clone, head));

        Assert.Equal(head, TestGit.TryRun(clone, "rev-parse", "--verify", "refs/heads/main").Stdout.Trim());
        Assert.IsType<GitOperationException>(error);
        Assert.Equal("", TestGit.TryRun(clone, "status", "--porcelain").Stdout);
    }

    [Fact]
    public async Task UndoCommit_AtTheActualRootLeavesItsFilesStaged()
    {
        TestGit.Run(_repo, "reset", "--hard", Hash("HEAD~4"));

        await _git.UndoLastCommitAsync(_repo, Hash("HEAD"));

        Assert.NotEqual(0, TestGit.TryRun(_repo, "rev-parse", "--verify", "HEAD").Exit);
        Assert.Equal("A  file.txt", Status());
    }

    [Fact]
    public async Task UndoCommit_DetachedHeadDoesNotMoveTheBranch()
    {
        var tip = Hash("HEAD");
        var parent = Hash("HEAD~1");
        TestGit.Run(_repo, "switch", "--detach", tip);

        await _git.UndoLastCommitAsync(_repo, tip);

        Assert.Equal(parent, Hash("HEAD"));
        Assert.Equal(tip, Hash("main"));
        Assert.Equal("A  D.txt", Status());
    }

    [Fact]
    public async Task UndoCommit_AtADetachedRootPreservesHead()
    {
        var root = Hash("HEAD~4");
        TestGit.Run(_repo, "switch", "--detach", root);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _git.UndoLastCommitAsync(_repo, root));

        Assert.Equal(root, Hash("HEAD"));
        Assert.Equal("", Status());
    }

    [Fact]
    public async Task EditMessage_OfHead_KeepsStagedChangesOutOfTheCommit()
    {
        File.WriteAllText(Path.Combine(_repo, "A.txt"), "staged edit");
        TestGit.Run(_repo, "add", "A.txt");

        await _git.RewordHeadAsync(_repo, Hash("HEAD"), "D: new subject\n\n# not a comment");

        Assert.Equal("D: new subject\n\n# not a comment", Message("HEAD"));
        Assert.Equal("M  A.txt", Status());
    }

    [Fact]
    public async Task EditMessage_RefusesToAmendANewerHeadThanTheSelectedCommit()
    {
        var selectedHead = Hash("HEAD");
        TestGit.Commit(_repo, "concurrent commit", "Dev", DateTime.Now, "new.txt", "new");
        var currentHead = Hash("HEAD");

        await Assert.ThrowsAsync<InvalidOperationException>(() => _git.RewordHeadAsync(_repo, selectedHead, "rename selected commit"));

        Assert.Equal(currentHead, Hash("HEAD"));
        Assert.Equal("concurrent commit", Message("HEAD"));
    }

    [Fact]
    public async Task EditMessage_RefusesToAmendTheSameCommitOnADifferentBranch()
    {
        var head = Hash("HEAD");
        var context = await _git.GetHistoryContextAsync(_repo, head);
        TestGit.Run(_repo, "switch", "-c", "other");

        await Assert.ThrowsAsync<InvalidOperationException>(() => _git.RewordHeadAsync(_repo, head, "rename selected commit",
            expectedReference: context.HeadReference));

        Assert.Equal(head, Hash("other"));
    }

    [Fact]
    public async Task EditMessage_OfOlderCommit_RewritesOnlyItsMessage()
    {
        var history = await HistoryFrom("HEAD~2");
        var outcome = await _git.RewriteHistoryAsync(_repo, history[0].Hash, HistoryPlans.Reword(history, history[0].Hash, "B: reworded"));

        Assert.False(outcome.HasConflicts);
        Assert.Equal(["D: subject", "C: subject", "B: reworded", "A: subject", "initial"], Subjects());
        Assert.Equal("body of D", Message("HEAD").Split("\n\n")[1]);
        Assert.False(Directory.Exists(Path.Combine(_repo, ".git", "branches-rewrite")));
    }

    [Fact]
    public async Task Drop_RemovesTheCommitsAndTheirChanges()
    {
        var history = await HistoryFrom("HEAD~2");
        await _git.RewriteHistoryAsync(_repo, history[0].Hash, HistoryPlans.Drop(history, [history[0].Hash, history[2].Hash]));

        Assert.Equal(["C: subject", "A: subject", "initial"], Subjects());
        Assert.False(File.Exists(Path.Combine(_repo, "B.txt")));
        Assert.False(File.Exists(Path.Combine(_repo, "D.txt")));
    }

    [Fact]
    public async Task Squash_NonAdjacentCommits_IntoTheOldest_WithTheGivenMessage()
    {
        var history = await HistoryFrom("HEAD~3");
        var hashes = new[] { history[1].Hash, history[3].Hash };
        Assert.Equal("B: subject\n\nbody of B\n\nD: subject\n\nbody of D", HistoryPlans.CombinedMessage(history, hashes));

        await _git.RewriteHistoryAsync(_repo, history[0].Hash, HistoryPlans.Squash(history, hashes, "B+D together"));

        Assert.Equal(["C: subject", "B+D together", "A: subject", "initial"], Subjects());
        var squashed = TestGit.TryRun(_repo, "show", "--name-only", "--format=", "HEAD~1").Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(["B.txt", "D.txt"], squashed.OrderBy(f => f));
    }

    [Fact]
    public async Task Fixup_PutsLocalChangesIntoTheCommit_KeepingItsMessage()
    {
        File.WriteAllText(Path.Combine(_repo, "B.txt"), "B fixed");
        var target = Hash("HEAD~2");

        Assert.Equal(["B.txt"], await _git.GetTrackedChangesAsync(_repo));
        var created = await _git.CommitTrackedChangesAsync(_repo, "fixup! B: subject");
        var history = await _git.GetHistorySinceAsync(_repo, target);
        await _git.RewriteHistoryAsync(_repo, target, HistoryPlans.Fixup(history, target, created, null));

        Assert.Equal(["D: subject", "C: subject", "B: subject", "A: subject", "initial"], Subjects());
        Assert.Equal("B fixed", TestGit.TryRun(_repo, "show", "HEAD~2:B.txt").Stdout);
        Assert.Equal("", Status());
    }

    [Fact]
    public async Task SquashInto_AlsoChangesTheMessage()
    {
        File.WriteAllText(Path.Combine(_repo, "C.txt"), "C better");
        var target = Hash("HEAD~1");
        var created = await _git.CommitTrackedChangesAsync(_repo, "squash! C: subject");
        var history = await _git.GetHistorySinceAsync(_repo, target);
        await _git.RewriteHistoryAsync(_repo, target, HistoryPlans.Fixup(history, target, created, "C: improved"));

        Assert.Equal(["D: subject", "C: improved", "B: subject", "A: subject", "initial"], Subjects());
        Assert.Equal("C better", TestGit.TryRun(_repo, "show", "HEAD~1:C.txt").Stdout);
    }

    [Fact]
    public async Task InteractiveRebase_Reorders_AndRewordsAfterAFixupGroup()
    {
        var history = await HistoryFrom("HEAD~3");
        // D moves to the start (oldest), and C is squashed into B with a new message.
        var steps = new[]
        {
            new RewriteStep(history[3].Hash, RewriteAction.Pick),
            new RewriteStep(history[0].Hash, RewriteAction.Pick),
            new RewriteStep(history[1].Hash, RewriteAction.Reword, "B: first"),
            new RewriteStep(history[2].Hash, RewriteAction.Squash, "B and C")
        };
        await _git.RewriteHistoryAsync(_repo, history[0].Hash, steps);

        Assert.Equal(["B and C", "A: subject", "D: subject", "initial"], Subjects());
    }

    [Fact]
    public async Task InteractiveRebase_RejectsAPlanThatOmitsANewerCommit()
    {
        var plan = (await HistoryFrom("HEAD~1")).Select(c => new RewriteStep(c.Hash, RewriteAction.Pick)).ToArray();
        TestGit.Commit(_repo, "new external commit", "Dev", DateTime.Now, "new.txt", "preserve it");
        var head = Hash("HEAD");

        var error = await Record.ExceptionAsync(() => _git.RewriteHistoryAsync(_repo, plan[0].Hash, plan));

        Assert.Equal(head, Hash("HEAD"));
        Assert.Equal("preserve it", File.ReadAllText(Path.Combine(_repo, "new.txt")));
        Assert.Equal("main", TestGit.TryRun(_repo, "symbolic-ref", "--short", "HEAD").Stdout.Trim());
        Assert.Equal(RepositoryOperation.None, (await _git.GetStateAsync(_repo)).Operation);
        Assert.IsType<InvalidOperationException>(error);
    }

    [Fact]
    public async Task InteractiveRebase_EditStep_StopsForAmending()
    {
        var history = await HistoryFrom("HEAD~1");
        var outcome = await _git.RewriteHistoryAsync(_repo, history[0].Hash,
            [new RewriteStep(history[0].Hash, RewriteAction.Edit), new RewriteStep(history[1].Hash, RewriteAction.Pick)]);

        Assert.False(outcome.HasConflicts);
        Assert.Equal(RepositoryOperation.Rebase, (await _git.GetStateAsync(_repo)).Operation);
        var continued = await _git.ContinueOperationAsync(_repo, RepositoryOperation.Rebase);
        Assert.False(continued.HasConflicts);
        Assert.Equal(RepositoryOperation.None, (await _git.GetStateAsync(_repo)).Operation);
        Assert.Equal("D: subject", Subjects()[0]);
    }

    [Fact]
    public async Task Reordering_ThatConflicts_StopsWithConflicts()
    {
        // E and F modify the same file: applying F before E causes a conflict.
        TestGit.Commit(_repo, "E", "Dev", DateTime.Now, "same.txt", "one\n");
        TestGit.Commit(_repo, "F", "Dev", DateTime.Now, "same.txt", "two\n");
        var history = await HistoryFrom("HEAD~1");

        var outcome = await _git.RewriteHistoryAsync(_repo, history[0].Hash,
            [new RewriteStep(history[1].Hash, RewriteAction.Pick), new RewriteStep(history[0].Hash, RewriteAction.Pick)]);

        Assert.True(outcome.HasConflicts);
        await _git.AbortOperationAsync(_repo, RepositoryOperation.Rebase);
        Assert.Equal(["F", "E"], Subjects().Take(2));
    }

    [Fact]
    public async Task LocalChanges_SurviveTheRewrite()
    {
        File.WriteAllText(Path.Combine(_repo, "A.txt"), "work in progress");
        var history = await HistoryFrom("HEAD~1");
        await _git.RewriteHistoryAsync(_repo, history[0].Hash, HistoryPlans.Drop(history, [history[0].Hash]));

        Assert.Equal("work in progress", File.ReadAllText(Path.Combine(_repo, "A.txt")));
        Assert.Equal(["D: subject", "B: subject", "A: subject", "initial"], Subjects());
    }

    [Fact]
    public async Task Context_KnowsBranch_Merges_AndPushedCommits()
    {
        var context = await _git.GetHistoryContextAsync(_repo, Hash("HEAD"));
        Assert.True(context is { OnBranch: true, InCurrentBranch: true, IsHead: true, HasMerges: false, IsPushed: false, Upstream: null });
        Assert.True(context.CanRewrite);

        // A commit from another branch does not rewrite the current branch's history.
        TestGit.Run(_repo, "switch", "-c", "side", "HEAD~1");
        TestGit.Commit(_repo, "side work", "Dev", DateTime.Now, "side.txt", "s");
        var side = Hash("HEAD");
        TestGit.Run(_repo, "switch", "main");
        Assert.False((await _git.GetHistoryContextAsync(_repo, side)).InCurrentBranch);

        // History before a merge cannot be rewritten.
        TestGit.Run(_repo, "merge", "--no-ff", "-m", "merge side", "side");
        Assert.True((await _git.GetHistoryContextAsync(_repo, Hash("HEAD~3"))).HasMerges);
    }

    [Fact]
    public async Task PushUpToHere_SendsOnlyTheCommitsUpToTheSelectedOne()
    {
        var remote = Path.Combine(_root, "remote.git");
        TestGit.Run(null, "init", "--bare", "-b", "main", remote);
        TestGit.Run(_repo, "remote", "add", "origin", remote);
        TestGit.Run(_repo, "push", "-u", "origin", "HEAD~2:refs/heads/main");
        TestGit.Run(_repo, "branch", "--set-upstream-to=origin/main");

        var context = await _git.GetHistoryContextAsync(_repo, Hash("HEAD~1"));
        Assert.True(context is { Upstream: "origin/main", IsInUpstream: false });
        Assert.True((await _git.GetHistoryContextAsync(_repo, Hash("HEAD~2"))).IsPushed);

        await _git.PushUpToAsync(_repo, Hash("HEAD~1"));

        Assert.Equal(Hash("HEAD~1"), TestGit.TryRun(remote, "rev-parse", "main").Stdout.Trim());
        Assert.Equal("https://github.com/owner/repo/commit/abc1234", CommitWebUrl.Build("git@github.com:owner/repo.git", "abc1234"));
    }
}
