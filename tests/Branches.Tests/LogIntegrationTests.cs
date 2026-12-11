using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.Tests;

public sealed class LogIntegrationTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("Branches.Log.Tests");
    private readonly GitService _git = new();

    /// <summary>
    /// main:    c1 ── c2 ── M (merge)      tag v1 on c1
    /// feature:        └─ f1 ──┘
    /// </summary>
    private string CreateHistory()
    {
        var repo = Path.Combine(_root, "history");
        Directory.CreateDirectory(repo);
        TestGit.Run(repo, "init", "-b", "main", "--object-format=sha1");
        TestGit.Run(repo, "config", "user.email", "t@example.invalid");
        TestGit.Run(repo, "config", "user.name", "T");
        TestGit.Commit(repo, "c1: первый", "Dmitry", new DateTime(2026, 1, 10, 12, 0, 0), "a.txt", "1");
        TestGit.Run(repo, "tag", "v1");
        TestGit.Run(repo, "switch", "-c", "feature");
        TestGit.Commit(repo, "f1: фича (RFS-1) [x]", "Борис", new DateTime(2026, 2, 10, 12, 0, 0), "f.txt", "f");
        TestGit.Run(repo, "switch", "main");
        TestGit.Commit(repo, "c2: второй", "Dmitry", new DateTime(2026, 3, 10, 12, 0, 0), "b.txt", "2");
        TestGit.Run(repo, "merge", "--no-ff", "feature", "-m", "M: merge feature");
        return repo;
    }

    [Fact]
    public async Task AllRefs_AreReturnedChildrenBeforeParents()
    {
        var repo = CreateHistory();

        var page = await _git.GetLogAsync(repo, LogQuery.All, 0, 100);

        Assert.False(page.HasMore);
        Assert.Equal(4, page.Commits.Count);
        var order = page.Commits.Select((c, i) => (c.Hash, i)).ToDictionary(x => x.Hash, x => x.i);
        foreach (var commit in page.Commits)
            foreach (var parent in commit.Parents)
                Assert.True(order[parent] > order[commit.Hash], $"{commit.Subject} должен идти раньше родителя");
        Assert.Equal("M: merge feature", page.Commits[0].Subject);
        Assert.Equal(2, page.Commits[0].Parents.Count);
    }

    [Fact]
    public async Task PublicationFollowsRemoteAncestryAndRefreshesAlreadyLoadedPagesAfterPush()
    {
        var repo = CreateHistory();
        var remote = Path.Combine(_root, "origin.git");
        TestGit.Run(repo, "init", "--bare", remote);
        TestGit.Run(repo, "remote", "add", "origin", remote);
        TestGit.Run(repo, "push", "origin", "main^1:refs/heads/main");

        var log = new LogViewModel(_git, pageSize: 1);
        log.SetRepository(repo);
        await log.ReloadAsync();
        for (var i = 0; i < 3; i++) await log.LoadMoreAsync();

        Assert.Equal(4, log.Rows.Count);
        Assert.False(log.HasMore);
        Assert.Equal(CommitPublication.LocalOnly, log.Rows.Single(row => row.Subject.StartsWith("M:")).Commit.Publication);
        var feature = log.Rows.Single(row => row.Subject.StartsWith("f1:"));
        Assert.Contains(feature.Graph.Segments, segment => segment.IsUnpushed);
        var ancestor = log.Rows.Single(row => row.Subject.StartsWith("c1:"));
        Assert.Equal(CommitPublication.Published, ancestor.Commit.Publication);
        Assert.DoesNotContain(ancestor.Commit.Refs, reference => reference.Kind == RefKind.RemoteBranch);
        var filtered = await _git.GetLogAsync(repo, new LogQuery([], Text: "(RFS-1)"), 0, 1);
        Assert.Equal(CommitPublication.LocalOnly, Assert.Single(filtered.Commits).Publication);

        log.SelectedRow = feature;
        TestGit.Run(repo, "push", "origin", "main");
        await log.ReloadAsync(preserve: true);

        Assert.Equal(4, log.Rows.Count);
        Assert.All(log.Rows, row => Assert.Equal(CommitPublication.Published, row.Commit.Publication));
        Assert.DoesNotContain(log.Rows.SelectMany(row => row.Graph.Segments), segment => segment.IsUnpushed);
        Assert.Equal(feature.Key, log.SelectedRow?.Key);
    }

    [Fact]
    public async Task RefsAndTags_AreDecorated()
    {
        var repo = CreateHistory();

        var commits = (await _git.GetLogAsync(repo, LogQuery.All, 0, 100)).Commits;

        var tip = commits[0];
        Assert.Contains(new CommitRef(RefKind.Head, "HEAD"), tip.Refs);
        Assert.Contains(new CommitRef(RefKind.LocalBranch, "main", IsCurrent: true), tip.Refs);
        Assert.Contains(new CommitRef(RefKind.Tag, "v1"), commits.Single(c => c.Subject.StartsWith("c1")).Refs);
        Assert.Contains(new CommitRef(RefKind.LocalBranch, "feature"), commits.Single(c => c.Subject.StartsWith("f1")).Refs);
    }

    [Fact]
    public async Task State_KeepsExactNamesAndUpstreamWhenBranchTagAndRemoteNamesCollide()
    {
        var repo = CreateHistory();
        TestGit.Run(repo, "tag", "main");
        TestGit.Run(repo, "branch", "origin/main", "HEAD");
        TestGit.Run(repo, "remote", "add", "origin", ".");
        TestGit.Run(repo, "update-ref", "refs/remotes/origin/main", "HEAD");
        TestGit.Run(repo, "config", "branch.main.remote", "origin");
        TestGit.Run(repo, "config", "branch.main.merge", "refs/heads/main");

        var state = await _git.GetStateAsync(repo);

        var branch = Assert.Single(state.Branches, b => b is { Kind: BranchKind.Local, IsCurrent: true });
        Assert.Equal("main", branch.Name);
        Assert.Equal("origin/main", branch.Upstream);
        Assert.Contains(state.Branches, b => b is { Name: "main", Kind: BranchKind.Tag, FullRef: "refs/tags/main" });
        Assert.Contains(state.Branches, b => b is { Name: "origin/main", Kind: BranchKind.Remote, FullRef: "refs/remotes/origin/main" });
        Assert.Contains(state.Branches, b => b is { Name: "origin/main", Kind: BranchKind.Local, FullRef: "refs/heads/origin/main" });
    }

    [Fact]
    public async Task PushPreview_DoesNotTreatAnUpstreamLocalBranchAsARemote()
    {
        var repo = CreateHistory();
        TestGit.Run(repo, "branch", "origin/main", "HEAD");
        TestGit.Run(repo, "remote", "add", "origin", ".");
        TestGit.Run(repo, "update-ref", "refs/remotes/origin/main", "HEAD~1");
        TestGit.Run(repo, "config", "branch.main.remote", ".");
        TestGit.Run(repo, "config", "branch.main.merge", "refs/heads/origin/main");
        var state = await _git.GetStateAsync(repo);
        var branch = Assert.Single(state.Branches, b => b.IsCurrent);

        var preview = await _git.GetPushPreviewAsync(repo, branch);

        Assert.Equal("origin/main", branch.Upstream);
        Assert.Null(preview.UpstreamRemote);
        Assert.Null(preview.UpstreamBranch);
    }

    [Fact]
    public async Task Queries_KeepRealHeadSuffixedRefsAndHideTheRemoteAlias()
    {
        var repo = CreateHistory();
        TestGit.Run(repo, "branch", "topic/HEAD");
        TestGit.Run(repo, "tag", "release/HEAD");
        TestGit.Run(repo, "update-ref", "refs/remotes/team/origin/main", "HEAD");
        TestGit.Run(repo, "update-ref", "refs/remotes/team/origin/topic/HEAD", "HEAD");
        TestGit.Run(repo, "symbolic-ref", "refs/remotes/team/origin/HEAD", "refs/remotes/team/origin/main");
        var head = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();

        var state = await _git.GetStateAsync(repo);
        var containing = await _git.GetContainingRefsAsync(repo, head);
        var tip = Assert.Single((await _git.GetLogAsync(repo, LogQuery.All, 0, 1)).Commits);

        Assert.Contains(state.Branches, b => b is { Name: "topic/HEAD", Kind: BranchKind.Local });
        Assert.Contains(state.Branches, b => b is { Name: "release/HEAD", Kind: BranchKind.Tag });
        Assert.Contains(state.Branches, b => b is { Name: "team/origin/topic/HEAD", Kind: BranchKind.Remote });
        Assert.DoesNotContain(state.Branches, b => b.Name == "team/origin/HEAD");
        Assert.Contains("topic/HEAD", containing);
        Assert.Contains("team/origin/topic/HEAD", containing);
        Assert.DoesNotContain("team/origin/HEAD", containing);
        Assert.Contains(new CommitRef(RefKind.LocalBranch, "topic/HEAD"), tip.Refs);
        Assert.Contains(new CommitRef(RefKind.Tag, "release/HEAD"), tip.Refs);
        Assert.Contains(new CommitRef(RefKind.RemoteBranch, "team/origin/topic/HEAD"), tip.Refs);
        Assert.DoesNotContain(new CommitRef(RefKind.RemoteBranch, "team/origin/HEAD"), tip.Refs);
    }

    [Fact]
    public async Task Log_DecoratesTheCompleteBranchAndTagNamesContainingCommas()
    {
        var repo = CreateHistory();
        TestGit.Run(repo, "switch", "-c", "feature,one");
        TestGit.Run(repo, "tag", "release,one");

        var tip = Assert.Single((await _git.GetLogAsync(repo, LogQuery.All, 0, 1)).Commits);

        Assert.Contains(new CommitRef(RefKind.LocalBranch, "feature,one", IsCurrent: true), tip.Refs);
        Assert.Contains(new CommitRef(RefKind.Tag, "release,one"), tip.Refs);
    }

    [Fact]
    public async Task ResolveRevision_AcceptsGitBranchNamesWithPunctuationAndUnicode()
    {
        var repo = CreateHistory();
        const string branch = "release,ветка";
        TestGit.Run(repo, "branch", branch);
        var head = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();

        Assert.Equal(head, await _git.ResolveRevisionAsync(repo, branch));
        Assert.Equal(head, await _git.ResolveRevisionAsync(repo, "refs/heads/" + branch));
    }

    [Theory]
    [InlineData("log search")]
    [InlineData("recent branches")]
    public async Task Sha256CommitId_IsRecognizedInReferenceQueries(string query)
    {
        Directory.CreateDirectory(_root);
        TestGit.Run(_root, "init", "-b", "main", "--object-format=sha256");
        TestGit.Run(_root, "config", "user.email", "t@example.invalid");
        TestGit.Run(_root, "config", "user.name", "T");
        TestGit.Commit(_root, "first", "Dev", new DateTime(2026, 1, 1));
        var first = TestGit.TryRun(_root, "rev-parse", "HEAD").Stdout.Trim();
        TestGit.Commit(_root, "second", "Dev", new DateTime(2026, 1, 2));

        Assert.Equal(64, first.Length);
        if (query == "log search")
        {
            var log = new LogViewModel(_git);
            log.SetRepository(_root);
            await log.ReloadAsync();
            log.TextFilter = first;

            Assert.Null(log.BuildQuery().Text);
            Assert.Equal(first, log.SelectedRow?.Commit.Hash);
        }
        else
        {
            TestGit.Run(_root, "checkout", "--detach", first);

            Assert.Equal(["main"], await _git.GetRecentBranchesAsync(_root, count: 1));
        }
    }

    [Fact]
    public async Task RecentBranches_KeepsA64HexBranchNameInASha1Repository()
    {
        var repo = CreateHistory();
        var branch = new string('b', 64);
        TestGit.Run(repo, "switch", "-c", branch);

        Assert.Equal([branch], await _git.GetRecentBranchesAsync(repo, count: 1));
    }

    [Theory]
    [InlineData("log")]
    [InlineData("details")]
    [InlineData("compare")]
    [InlineData("rewrite plan")]
    public async Task CommitQueries_PreserveControlCharactersInOrdinaryMetadata(string query)
    {
        var repo = CreateHistory();
        const string author = "Dev\u001fTeam";
        const string subject = "part one\u001epart two\u001fpart three";
        const string message = subject + "\n\nbody\u001ftext\u001eend";
        var before = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        TestGit.Commit(repo, message, author, new DateTime(2026, 6, 1));
        var head = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();

        switch (query)
        {
            case "log":
                var page = await _git.GetLogAsync(repo, LogQuery.All, 0, 1);
                var tip = Assert.Single(page.Commits);
                Assert.True(page.HasMore);
                Assert.Equal(author, tip.Author);
                Assert.Equal(subject, tip.Subject);
                break;
            case "details":
                var details = await _git.GetCommitDetailsAsync(repo, head);
                Assert.Equal(author, details.Author);
                Assert.Equal(subject, details.Subject);
                Assert.Equal("body\u001ftext\u001eend", details.Body);
                break;
            case "compare":
                var compare = await _git.CompareAsync(repo, before, head);
                var summary = Assert.Single(compare.OnlyRight);
                Assert.Equal(author, summary.Author);
                Assert.Equal(subject, summary.Subject);
                break;
            case "rewrite plan":
                var commit = Assert.Single(await _git.GetHistorySinceAsync(repo, head));
                Assert.Equal(author, commit.Author);
                Assert.Equal(message, commit.Message);
                break;
        }
    }

    [Fact]
    public async Task Pages_AddUpToTheFullLogWithoutGapsOrDuplicates()
    {
        var repo = CreateHistory();
        var full = (await _git.GetLogAsync(repo, LogQuery.All, 0, 100)).Commits.Select(c => c.Hash).ToList();

        var first = await _git.GetLogAsync(repo, LogQuery.All, 0, 3);
        var second = await _git.GetLogAsync(repo, LogQuery.All, 3, 3);

        Assert.True(first.HasMore);
        Assert.Equal(3, first.Commits.Count);
        Assert.False(second.HasMore);
        Assert.Equal(full, first.Commits.Concat(second.Commits).Select(c => c.Hash).ToList());
    }

    [Fact]
    public async Task ExactlyFullPage_DoesNotClaimThereIsMore()
    {
        var repo = CreateHistory();

        var page = await _git.GetLogAsync(repo, LogQuery.All, 0, 4);

        Assert.Equal(4, page.Commits.Count);
        Assert.False(page.HasMore);
    }

    [Fact]
    public async Task BranchFilter_LimitsHistoryToThatRef()
    {
        var repo = CreateHistory();

        var page = await _git.GetLogAsync(repo, new LogQuery(["refs/heads/feature"]), 0, 100);

        Assert.Equal(["f1: фича (RFS-1) [x]", "c1: первый"], page.Commits.Select(c => c.Subject));
    }

    [Fact]
    public async Task TagFilter_AndHeadFilter_Work()
    {
        var repo = CreateHistory();

        Assert.Single((await _git.GetLogAsync(repo, new LogQuery(["refs/tags/v1"]), 0, 100)).Commits);
        Assert.Equal(4, (await _git.GetLogAsync(repo, new LogQuery(["HEAD"]), 0, 100)).Commits.Count);
    }

    [Fact]
    public async Task TextFilter_IsPlainCaseInsensitiveTextNotARegex()
    {
        var repo = CreateHistory();

        var byText = await _git.GetLogAsync(repo, new LogQuery([], Text: "(rfs-1) [X]"), 0, 100);
        var regexLike = await _git.GetLogAsync(repo, new LogQuery([], Text: "c.*"), 0, 100);

        Assert.Equal("f1: фича (RFS-1) [x]", byText.Commits.Single().Subject);
        Assert.Empty(regexLike.Commits);
    }

    [Fact]
    public async Task AuthorFilter_MatchesNameFragment_IgnoringCase()
    {
        var repo = CreateHistory();

        var page = await _git.GetLogAsync(repo, new LogQuery([], Author: "бор"), 0, 100);

        Assert.Equal("f1: фича (RFS-1) [x]", page.Commits.Single().Subject);
    }

    [Fact]
    public async Task DateFilter_CombinesSinceAndUntil()
    {
        var repo = CreateHistory();

        var february = await _git.GetLogAsync(repo, new LogQuery([], Since: new DateTime(2026, 2, 1), Until: new DateTime(2026, 2, 28, 23, 59, 59)), 0, 100);
        var fromMarch = await _git.GetLogAsync(repo, new LogQuery([], Since: new DateTime(2026, 3, 1)), 0, 100);

        Assert.Equal("f1: фича (RFS-1) [x]", february.Commits.Single().Subject);
        Assert.Equal(2, fromMarch.Commits.Count); // c2 and merge (the merge date is today).
    }

    [Fact]
    public async Task PathFilter_KeepsOnlyCommitsTouchingThePath_WithConsistentParents()
    {
        var repo = CreateHistory();

        var page = await _git.GetLogAsync(repo, new LogQuery([], Paths: ["f.txt"]), 0, 100);

        Assert.Equal(["f1: фича (RFS-1) [x]"], page.Commits.Select(c => c.Subject));
        Assert.DoesNotContain(page.Commits[0].Parents, p => page.Commits.All(c => c.Hash != p));
    }

    [Fact]
    public async Task OptionLikeInput_IsTreatedAsDataNotAsGitOptions()
    {
        var repo = CreateHistory();
        var marker = Path.Combine(repo, "pwned.txt");

        await _git.GetLogAsync(repo, new LogQuery([], Text: "--output=" + marker), 0, 10);
        await _git.GetLogAsync(repo, new LogQuery([], Author: "--output=" + marker), 0, 10);
        await _git.GetLogAsync(repo, new LogQuery([], Paths: ["--output=" + marker]), 0, 10);

        Assert.False(File.Exists(marker));
    }

    [Theory]
    [InlineData("--output=x")]
    [InlineData("main")]
    [InlineData("-n1")]
    public async Task NonFullRefNames_AreRejected(string reference)
    {
        var repo = CreateHistory();

        await Assert.ThrowsAsync<ArgumentException>(() => _git.GetLogAsync(repo, new LogQuery([reference]), 0, 10));
    }

    [Fact]
    public async Task DetachedHead_ShowsHeadMarkerWithoutCurrentBranch()
    {
        var repo = CreateHistory();
        TestGit.Run(repo, "switch", "--detach", "feature");

        var commits = (await _git.GetLogAsync(repo, LogQuery.All, 0, 100)).Commits;

        var head = commits.Single(c => c.Refs.Any(r => r.Kind == RefKind.Head));
        Assert.Equal("f1: фича (RFS-1) [x]", head.Subject);
        Assert.DoesNotContain(head.Refs, r => r.IsCurrent);
    }

    [Fact]
    public async Task State_ListsTagsAsTagKindWithFullRef()
    {
        var repo = CreateHistory();

        var state = await _git.GetStateAsync(repo);

        var tag = state.Branches.Single(b => b.Kind == BranchKind.Tag);
        Assert.Equal("v1", tag.Name);
        Assert.Equal("refs/tags/v1", tag.FullRef);
        Assert.Equal("refs/heads/main", state.Branches.Single(b => b is { Kind: BranchKind.Local, IsCurrent: true }).FullRef);
    }

    [Fact]
    public async Task Unicode_SurvivesTheRoundTrip()
    {
        var repo = CreateHistory();

        var commit = (await _git.GetLogAsync(repo, new LogQuery(["refs/heads/feature"]), 0, 1)).Commits.Single();

        Assert.Equal("Борис", commit.Author);
        Assert.Equal("f1: фича (RFS-1) [x]", commit.Subject);
    }

    [Fact]
    public async Task InvalidPaging_IsRejected()
    {
        var repo = CreateHistory();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _git.GetLogAsync(repo, LogQuery.All, -1, 10));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _git.GetLogAsync(repo, LogQuery.All, 0, 0));
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);
}
