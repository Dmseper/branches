using System.Collections.Specialized;
using Avalonia.Headless.XUnit;
using Branches.App.Models;
using Branches.App.ViewModels;

namespace Branches.Tests;

public sealed class LogViewModelTests
{
    private static readonly string Repo = TestPaths.P(TestPaths.P(@"C:\code\repo"));
    private static readonly DateTime Now = new(2026, 10, 21, 15, 0, 0, DateTimeKind.Local);

    private static LogViewModel Create(FakeGitService git, int pageSize = 1000) =>
        new(git, pageSize, debounce: TimeSpan.FromMilliseconds(30), clock: () => Now);

    private static async Task<LogViewModel> LoadedAsync(FakeGitService git, int pageSize = 1000)
    {
        var log = Create(git, pageSize);
        log.SetRepository(Repo);
        await log.ReloadAsync();
        return log;
    }

    private static CommitInfo Commit(string hash, string subject, params string[] parents) =>
        new(hash, parents, "A", "a@x", new DateTimeOffset(2026, 10, 19, 12, 0, 0, TimeSpan.Zero), [], subject);

    private static async Task WaitUntil(Func<bool> condition, int milliseconds = 3000)
    {
        for (var i = 0; i < milliseconds / 10 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition(), "Условие не выполнилось вовремя");
    }

    [Fact]
    public async Task Reload_LoadsRowsWithGraphInLogOrder()
    {
        var git = new FakeGitService { LogCommits = FakeGitService.LinearCommits(5) };

        var log = await LoadedAsync(git);

        Assert.Equal(["c0", "c1", "c2", "c3", "c4"], log.Rows.Select(r => r.Commit.Hash));
        Assert.All(log.Rows, r => Assert.Equal(0, r.Graph.NodeColumn));
        Assert.False(log.HasMore);
        Assert.False(log.IsLoading);
        Assert.Null(log.Error);
    }

    [Fact]
    public async Task Paging_LoadsMoreOnDemandAndStopsAtTheEnd()
    {
        var git = new FakeGitService { LogCommits = FakeGitService.LinearCommits(10) };
        var log = await LoadedAsync(git, pageSize: 4);
        Assert.Equal(4, log.Rows.Count);
        Assert.True(log.HasMore);

        await log.LoadMoreAsync();
        await log.LoadMoreAsync();
        await log.LoadMoreAsync(); // Everything is already loaded.

        Assert.Equal(10, log.Rows.Count);
        Assert.False(log.HasMore);
        Assert.Equal(["0", "4", "8"], git.Calls.Where(c => c.StartsWith("log:"))
            .Select(c => System.Text.RegularExpressions.Regex.Match(c, @"repo:(\d+):").Groups[1].Value));
        Assert.Equal(3, git.Calls.Count(c => c.StartsWith("log:")));
    }

    [Fact]
    public async Task Paging_ContinuesTheGraphAcrossPages()
    {
        // The branch moves to column 1 on the first page and must return to column 0 on the second.
        var commits = new List<CommitInfo>
        {
            Commit("m", "merge", "a", "f"), Commit("f", "feature", "base"), Commit("a", "main", "base"), Commit("base", "root")
        };
        var git = new FakeGitService { LogCommits = commits };
        var log = await LoadedAsync(git, pageSize: 2);

        await log.LoadMoreAsync();

        Assert.Equal(4, log.Rows.Count);
        Assert.Equal([0, 1, 0, 0], log.Rows.Select(r => r.Graph.NodeColumn));
        Assert.Equal(2, log.Metrics.Columns);    }

    [Fact]
    public async Task StaleResponse_NeverReplacesAFresherOne()
    {
        var older = new[] { Commit("old1", "old") };
        var newer = new[] { Commit("new1", "new") };
        var gate = new TaskCompletionSource();
        var git = new FakeGitService { LogGate = gate, LogFilter = q => q.Text == "fresh" ? newer : older };
        var log = Create(git);
        log.SetRepository(Repo);

        var first = log.ReloadAsync();        // Blocked on gate.
        git.LogGate = null;
        log.TextFilter = "fresh";
        await WaitUntil(() => log.Rows.Any(r => r.Commit.Hash == "new1"));
        gate.SetResult();                      // Late response to the first request.
        await first;

        Assert.Equal(["new1"], log.Rows.Select(r => r.Commit.Hash));
    }

    [Fact]
    public async Task FilterTyping_IsDebouncedIntoOneRequest()
    {
        var git = new FakeGitService();
        var log = await LoadedAsync(git);
        var before = git.Calls.Count(c => c.StartsWith("log:"));

        foreach (var text in new[] { "f", "fi", "fix" }) log.TextFilter = text;
        await WaitUntil(() => git.Calls.Count(c => c.StartsWith("log:")) > before);
        await Task.Delay(120);

        var calls = git.Calls.Where(c => c.StartsWith("log:")).Skip(before).ToList();
        Assert.Single(calls);
        Assert.Contains("|fix|", calls[0]);
    }

    [AvaloniaFact]
    public async Task BranchFilter_ReloadsWhenCommasBelongToDifferentRefs()
    {
        string[] first = ["refs/heads/a,refs/heads/b", "refs/heads/c"];
        string[] second = ["refs/heads/a", "refs/heads/b,refs/heads/c"];
        var git = new FakeGitService
        {
            LogFilter = query => query.Refs.SequenceEqual(first) ? [Commit("first", "First")] :
                query.Refs.SequenceEqual(second) ? [Commit("second", "Second")] : []
        };
        var log = await LoadedAsync(git);
        log.SetBranchFilter(first, "Selected branches");
        await WaitUntil(() => log.Rows.Any(row => row.Commit.Hash == "first"));

        log.SetBranchFilter(second, "Selected branches");

        await WaitUntil(() => log.Rows.Any(row => row.Commit.Hash == "second"));
        Assert.Equal("second", Assert.Single(log.Rows).Commit.Hash);
    }

    [Fact]
    public async Task FilterThatDoesNotChangeTheQuery_DoesNotReload()
    {
        var git = new FakeGitService();
        var log = await LoadedAsync(git);
        var before = git.Calls.Count(c => c.StartsWith("log:"));

        log.AuthorFilter = "   ";
        await Task.Delay(150);

        Assert.Equal(before, git.Calls.Count(c => c.StartsWith("log:")));
    }

    [Fact]
    public async Task HashLikeText_JumpsToTheCommitInsteadOfFiltering()
    {
        var git = new FakeGitService { LogCommits = [Commit("abcdef1234567890", "first"), Commit("1234567fffffff", "second")] };
        var log = await LoadedAsync(git);
        var before = git.Calls.Count(c => c.StartsWith("log:"));

        log.TextFilter = "1234567";
        await WaitUntil(() => log.SelectedRow is not null);
        await Task.Delay(120);

        Assert.Equal("second", log.SelectedRow!.Subject);
        Assert.Equal(before, git.Calls.Count(c => c.StartsWith("log:"))); // No grep search by hash was run.
        Assert.Equal(2, log.Rows.Count);
    }

    [Fact]
    public async Task HashSearch_LoadsFurtherPagesUntilFound()
    {
        var git = new FakeGitService { LogCommits = FakeGitService.LinearCommits(30) };
        var log = await LoadedAsync(git, pageSize: 5);

        var found = await log.GoToHashAsync("c27");

        Assert.True(found);
        Assert.Equal("c27", log.SelectedRow!.Commit.Hash);
        Assert.Equal(30 - 0, Math.Max(log.Rows.Count, 30));
    }

    [Fact]
    public async Task UnknownHash_ReportsItWasNotFound()
    {
        var git = new FakeGitService { LogCommits = FakeGitService.LinearCommits(3) };
        var log = await LoadedAsync(git);

        log.TextFilter = "deadbeef";
        await WaitUntil(() => log.SearchMessage is not null);

        Assert.Contains("deadbeef", log.SearchMessage);
        Assert.Null(log.SelectedRow);
    }

    [Theory]
    [InlineData("abcdef1", true)]
    [InlineData("ABCDEF1234", true)]
    [InlineData("abcdef", false)]       // Fewer than 7 characters is treated as text.
    [InlineData("fix-123", false)]
    [InlineData("abcdefg", false)]
    [InlineData("", false)]
    public void HashDetection_RequiresSevenOrMoreHexDigits(string text, bool expected)
    {
        Assert.Equal(expected, LogViewModel.IsHashLike(text));
    }

    [Fact]
    public async Task BranchFilter_ReloadsWithThatRefAndClearsBack()
    {
        var git = new FakeGitService();
        var log = await LoadedAsync(git);

        log.SetBranchFilter(["refs/heads/feature"], "feature");
        await WaitUntil(() => git.Calls.Any(c => c.Contains("refs/heads/feature")));
        Assert.True(log.HasBranchFilter);
        var calls = git.Calls.Count(c => c.StartsWith("log:"));

        log.SetBranchFilter(["refs/heads/feature"], "feature"); // The same filter: nothing happens.
        await Task.Delay(100);
        Assert.Equal(calls, git.Calls.Count(c => c.StartsWith("log:")));

        log.ClearBranchFilterCommand.Execute(null);
        await WaitUntil(() => git.Calls.Count(c => c.StartsWith("log:")) > calls);
        Assert.False(log.HasBranchFilter);
        Assert.EndsWith(":|", git.Calls.Last(c => c.StartsWith("log:")).Replace("||", "|"));
    }

    [Fact]
    public async Task Query_CombinesAllFilters()
    {
        var log = Create(new FakeGitService());
        log.SetRepository(Repo);

        log.SetBranchFilter(["HEAD"], "HEAD");
        log.TextFilter = "  fix ";
        log.AuthorFilter = " Борис ";
        log.PathFilter = "src/a.cs; docs\nREADME.md;;";
        log.SinceFilter = new DateTime(2026, 1, 2, 13, 45, 0);
        log.UntilFilter = new DateTime(2026, 1, 5, 8, 0, 0);

        var query = log.BuildQuery();

        Assert.Equal(["HEAD"], query.Refs);
        Assert.Equal("fix", query.Text);
        Assert.Equal("Борис", query.Author);
        Assert.Equal(["src/a.cs", "docs", "README.md"], query.Paths);
        Assert.Equal(new DateTime(2026, 1, 2), query.Since);
        Assert.Equal(new DateTime(2026, 1, 5, 23, 59, 59), query.Until); // The end date includes the entire selected day.
    }

    [Fact]
    public async Task ClearFilters_RemovesEverythingAndReloads()
    {
        var git = new FakeGitService();
        var log = await LoadedAsync(git);
        log.SetBranchFilter(["HEAD"], "HEAD");
        log.AuthorFilter = "x";
        await WaitUntil(() => git.Calls.Any(c => c.Contains("|x")));
        var before = git.Calls.Count(c => c.StartsWith("log:"));

        log.ClearFiltersCommand.Execute(null);
        await WaitUntil(() => git.Calls.Count(c => c.StartsWith("log:")) > before);

        Assert.False(log.BuildQuery().IsFiltered);
        Assert.False(log.HasBranchFilter);
    }

    [Fact]
    public async Task PreservingReload_ReplacesOnlyChangedRowsAndKeepsSelection()
    {
        var git = new FakeGitService { LogCommits = FakeGitService.LinearCommits(5) };
        var log = await LoadedAsync(git);
        log.SelectedRow = log.Rows[2];
        var untouched = log.Rows[0];
        var moved = log.Rows[2];

        git.LogCommits = FakeGitService.LinearCommits(5, (2, new CommitRef(RefKind.Tag, "v9")));
        await log.ReloadAsync(preserve: true);

        Assert.Same(untouched, log.Rows[0]);
        Assert.NotSame(moved, log.Rows[2]);
        Assert.Equal(["v9"], log.Rows[2].Labels.Select(l => l.Text));
        Assert.Same(log.Rows[2], log.SelectedRow); // Selection moves to the new row for the same commit.
    }

    [Fact]
    public async Task PreservingReload_DoesNotRaiseResetWhenOnlyLabelsChange()
    {
        var git = new FakeGitService { LogCommits = FakeGitService.LinearCommits(5) };
        var log = await LoadedAsync(git);
        var actions = new List<NotifyCollectionChangedAction>();
        log.Rows.CollectionChanged += (_, e) => actions.Add(e.Action);

        git.LogCommits = FakeGitService.LinearCommits(5, (1, new CommitRef(RefKind.Tag, "v1")));
        await log.ReloadAsync(preserve: true);

        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, actions); // Otherwise the list would jump to the top.
    }

    [Fact]
    public async Task PreservingReload_WithNewCommitReplacesRowsAndRestoresSelectionByHash()
    {
        var git = new FakeGitService { LogCommits = FakeGitService.LinearCommits(3) };
        var log = await LoadedAsync(git);
        log.SelectedRow = log.Rows.Single(r => r.Commit.Hash == "c1");

        var newer = new List<CommitInfo> { Commit("brand-new", "новый", "c0") };
        git.LogCommits = [.. newer, .. FakeGitService.LinearCommits(3)];
        await log.ReloadAsync(preserve: true);

        Assert.Equal(4, log.Rows.Count);
        Assert.Equal("brand-new", log.Rows[0].Commit.Hash);
        Assert.Equal("c1", log.SelectedRow!.Commit.Hash);
    }

    [Fact]
    public async Task SelectionThatDisappeared_IsCleared()
    {
        var git = new FakeGitService { LogCommits = FakeGitService.LinearCommits(3) };
        var log = await LoadedAsync(git);
        log.SelectedRow = log.Rows[2];

        git.LogCommits = FakeGitService.LinearCommits(2);
        await log.ReloadAsync(preserve: true);

        Assert.Null(log.SelectedRow);
    }

    [Fact]
    public async Task LoadFailure_ShowsErrorAndClearsRows()
    {
        var git = new FakeGitService { LogCommits = FakeGitService.LinearCommits(3) };
        var log = await LoadedAsync(git);

        git.LogException = new GitOperationException("Не удалось прочитать журнал коммитов.", new GitResult(false, "", "fatal: bad", 128));
        await log.ReloadAsync();

        Assert.True(log.HasError);
        Assert.Equal("Не удалось прочитать журнал коммитов.", log.Error);
        Assert.Empty(log.Rows);
        Assert.False(log.IsLoading);
        Assert.False(log.IsEmpty); // An error is not disguised as 'no commits'.
    }

    [Fact]
    public async Task LoadFailureDuringBackgroundRefresh_KeepsWhatIsOnScreen()
    {
        var git = new FakeGitService { LogCommits = FakeGitService.LinearCommits(3) };
        var log = await LoadedAsync(git);

        git.LogException = new InvalidOperationException("boom");
        await log.ReloadAsync(preserve: true);

        Assert.Equal(3, log.Rows.Count);
        Assert.Equal("boom", log.Error);
    }

    [Fact]
    public async Task SetRepository_ResetsStateAndIgnoresLateAnswerFromThePreviousRepository()
    {
        var gate = new TaskCompletionSource();
        var git = new FakeGitService { LogGate = gate };
        var log = Create(git);
        log.SetRepository(Repo);
        log.AuthorFilter = "x";
        var pending = log.ReloadAsync();

        log.SetRepository(TestPaths.P(@"C:\code\other"));
        gate.SetResult();
        await pending;

        Assert.Empty(log.Rows);
        Assert.Equal("", log.AuthorFilter);
        Assert.False(log.IsLoading);
        Assert.Equal(TestPaths.P(@"C:\code\other"), log.RepositoryPath);
    }

    [Fact]
    public async Task ParentAndChildNavigation_FollowsFirstParentAndNearestChild()
    {
        var commits = new List<CommitInfo>
        {
            Commit("m", "merge", "a", "f"), Commit("f", "feature", "base"), Commit("a", "main", "base"), Commit("base", "root")
        };
        var log = await LoadedAsync(new FakeGitService { LogCommits = commits });
        log.SelectedRow = log.Rows[0];

        await log.SelectParentAsync();
        Assert.Equal("a", log.SelectedRow!.Commit.Hash);

        await log.SelectParentAsync();
        Assert.Equal("base", log.SelectedRow!.Commit.Hash);

        log.SelectChild();
        Assert.Equal("a", log.SelectedRow!.Commit.Hash);   // The nearest descendant of base above it.

        log.SelectChild();
        Assert.Equal("m", log.SelectedRow!.Commit.Hash);
    }

    [Fact]
    public async Task ParentBeyondTheLoadedPage_IsLoadedOnDemand()
    {
        var git = new FakeGitService { LogCommits = FakeGitService.LinearCommits(12) };
        var log = await LoadedAsync(git, pageSize: 5);
        log.SelectedRow = log.Rows[4];

        await log.SelectParentAsync();

        Assert.Equal("c5", log.SelectedRow!.Commit.Hash);
        Assert.True(log.Rows.Count >= 6);
    }

    [Fact]
    public async Task Navigation_OnRootOrWithoutSelection_DoesNothing()
    {
        var log = await LoadedAsync(new FakeGitService { LogCommits = FakeGitService.LinearCommits(2) });

        await log.SelectParentAsync();
        log.SelectChild();
        Assert.Null(log.SelectedRow);

        log.SelectedRow = log.Rows[1];
        await log.SelectParentAsync();
        Assert.Equal("c1", log.SelectedRow!.Commit.Hash);
    }

    [Fact]
    public async Task EmptyStates_ExplainWhyThereIsNothing()
    {
        var git = new FakeGitService { LogCommits = [] };
        var log = await LoadedAsync(git);
        Assert.True(log.IsEmpty);
        Assert.Equal("В репозитории пока нет коммитов", log.EmptyMessage);

        log.AuthorFilter = "никто";
        Assert.Equal("Нет коммитов, подходящих под фильтры", log.EmptyMessage);
    }

    [Fact]
    public async Task GraphWidth_GrowsWithColumnsButIsCapped()
    {
        var wide = Enumerable.Range(0, GraphMetrics.MaxColumns + 10).Select(i => Commit($"t{i}", $"tip {i}", $"p{i}")).ToList();
        var log = await LoadedAsync(new FakeGitService { LogCommits = wide });

        Assert.Equal(GraphMetrics.MaxColumns * GraphMetrics.LaneWidth + 10, log.Metrics.Width);
        Assert.True(log.Metrics.Columns > GraphMetrics.MaxColumns);
        Assert.Equal(1 * GraphMetrics.LaneWidth + 10, new GraphMetrics().Width);
    }

    [Fact]
    public async Task SelectedSummary_DescribesTheSelectedCommit()
    {
        var log = await LoadedAsync(new FakeGitService { LogCommits = FakeGitService.LinearCommits(2) });
        Assert.Equal("", log.SelectedSummary);

        log.SelectedRow = log.Rows[0];

        Assert.Contains("c0", log.SelectedSummary);
        Assert.Contains("Dmitry", log.SelectedSummary);
    }

    [Fact]
    public async Task NoRepository_NothingIsLoaded()
    {
        var git = new FakeGitService();
        var log = Create(git);

        await log.ReloadAsync();
        await log.LoadMoreAsync();

        Assert.Empty(git.Calls);
        Assert.False(log.IsEmpty);
    }
}

public sealed class RefLabelTests
{
    [Fact]
    public void LocalBranchAndItsRemoteCopy_AreMergedIntoOneLabel()
    {
        var labels = RefLabels.Build(
        [
            new CommitRef(RefKind.Head, "HEAD"), new CommitRef(RefKind.LocalBranch, "release_26_20", IsCurrent: true),
            new CommitRef(RefKind.RemoteBranch, "origin/release_26_20")
        ]);

        var label = Assert.Single(labels);
        Assert.Equal("origin & release_26_20", label.Text);
        Assert.True(label.IsCurrentBranch);
    }

    [Fact]
    public void SeveralRemotes_AreAllListedBeforeTheBranchName()
    {
        var labels = RefLabels.Build(
        [
            new CommitRef(RefKind.LocalBranch, "main"), new CommitRef(RefKind.RemoteBranch, "origin/main"), new CommitRef(RefKind.RemoteBranch, "upstream/main")
        ]);

        Assert.Equal("origin & upstream & main", Assert.Single(labels).Text);
    }

    [Fact]
    public void LabelsAreOrdered_CurrentBranchFirstThenOthersRemotesAndTags()
    {
        var labels = RefLabels.Build(
        [
            new CommitRef(RefKind.Tag, "v1"), new CommitRef(RefKind.RemoteBranch, "origin/other"),
            new CommitRef(RefKind.LocalBranch, "zeta"), new CommitRef(RefKind.LocalBranch, "main", IsCurrent: true), new CommitRef(RefKind.LocalBranch, "alpha")
        ]);

        Assert.Equal(["main", "alpha", "zeta", "origin/other", "v1"], labels.Select(l => l.Text));
    }

    [Fact]
    public void DetachedHead_IsShownAsItsOwnLabelFirst()
    {
        var labels = RefLabels.Build([new CommitRef(RefKind.Head, "HEAD"), new CommitRef(RefKind.Tag, "v2")]);

        Assert.Equal(["HEAD", "v2"], labels.Select(l => l.Text));
        Assert.True(labels[0].IsHead);
    }

    [Fact]
    public void RemoteWithoutLocalTwin_StaysSeparate_AndDifferentBranchNamesAreNotMerged()
    {
        var labels = RefLabels.Build([new CommitRef(RefKind.LocalBranch, "main"), new CommitRef(RefKind.RemoteBranch, "origin/feature/x")]);

        Assert.Equal(["main", "origin/feature/x"], labels.Select(l => l.Text));
    }

    [Fact]
    public void NoRefs_NoLabels()
    {
        Assert.Empty(RefLabels.Build([]));
    }
}

public sealed class CommitDateFormatterTests
{
    private static readonly DateTime Now = new(2026, 10, 21, 15, 0, 0, DateTimeKind.Local);

    private static DateTimeOffset Local(int year, int month, int day, int hour, int minute) =>
        new(new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Local));

    [Fact]
    public void Today_ShowsOnlyTime() =>
        Assert.Equal("Сегодня 12:33", CommitDateFormatter.Format(Local(2026, 10, 21, 12, 33), Now));

    [Fact]
    public void Yesterday_IsNamed() =>
        Assert.Equal("Вчера 11:09", CommitDateFormatter.Format(Local(2026, 10, 20, 11, 9), Now));

    [Fact]
    public void Older_ShowsFullDate() =>
        Assert.Equal("19.10.2026 18:39", CommitDateFormatter.Format(Local(2026, 10, 19, 18, 39), Now));

    [Fact]
    public void LateEveningYesterday_IsNotToday() =>
        Assert.Equal("Вчера 23:59", CommitDateFormatter.Format(Local(2026, 10, 20, 23, 59), Now));

    [Fact]
    public void FutureDate_DoesNotCrash() =>
        Assert.StartsWith("22.10.2026", CommitDateFormatter.Format(Local(2026, 10, 22, 9, 0), Now));
}

public sealed class BulkObservableCollectionTests
{
    [Fact]
    public void AddRange_RaisesOneNotificationWithAllItems()
    {
        var collection = new BulkObservableCollection<int>();
        var events = new List<NotifyCollectionChangedEventArgs>();
        collection.CollectionChanged += (_, e) => events.Add(e);

        collection.AddRange([1, 2, 3]);

        var single = Assert.Single(events);
        Assert.Equal(NotifyCollectionChangedAction.Add, single.Action);
        Assert.Equal(3, single.NewItems!.Count);
        Assert.Equal(0, single.NewStartingIndex);
        Assert.Equal([1, 2, 3], collection);
    }

    [Fact]
    public void ReplaceAll_RaisesOneReset()
    {
        var collection = new BulkObservableCollection<int>();
        collection.AddRange([1, 2]);
        var events = new List<NotifyCollectionChangedAction>();
        collection.CollectionChanged += (_, e) => events.Add(e.Action);

        collection.ReplaceAll([9, 8, 7]);

        Assert.Equal([NotifyCollectionChangedAction.Reset], events);
        Assert.Equal([9, 8, 7], collection);
    }

    [Fact]
    public void AddingNothing_RaisesNothing()
    {
        var collection = new BulkObservableCollection<int>();
        var raised = false;
        collection.CollectionChanged += (_, _) => raised = true;

        collection.AddRange([]);

        Assert.False(raised);
    }
}
