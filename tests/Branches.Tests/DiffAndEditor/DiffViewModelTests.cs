using Branches.App.Models;
using Branches.App.ViewModels;

namespace Branches.Tests;

public sealed class DiffRowBuilderTests
{
    private static DiffLine Ctx(int o, int n, string t) => new(DiffLineKind.Context, o, n, t);
    private static DiffLine Del(int o, string t) => new(DiffLineKind.Removed, o, null, t);
    private static DiffLine Add(int n, string t) => new(DiffLineKind.Added, null, n, t);

    private static DiffDocument Doc(params DiffLine[] lines) => new(false, [new DiffHunk("@@ -1 +1 @@", 1, 1, lines)]);

    [Fact]
    public void Unified_HasAHeaderRowPerHunkAndOneRowPerLine()
    {
        var document = new DiffDocument(false,
        [
            new DiffHunk("@@ A", 1, 1, [Ctx(1, 1, "a"), Del(2, "b"), Add(2, "B")]),
            new DiffHunk("@@ B", 40, 40, [Ctx(40, 40, "x")])
        ]);

        var rows = DiffRowBuilder.Unified(document);

        Assert.Equal(6, rows.Count);
        Assert.True(rows[0].IsHunk);
        Assert.Equal("@@ A", rows[0].HunkText);
        Assert.True(rows[3].IsAdded);
        Assert.True(rows[4].IsHunk);
        Assert.Equal("2", rows[2].OldNumberText);
        Assert.Equal("", rows[2].NewNumberText);
    }

    [Fact]
    public void SideBySide_ContextRowsShowOldNumbersOnTheLeftAndNewOnTheRight()
    {
        // Line 5 in the old version becomes line 7 in the new one: left and right line numbers must differ.
        var rows = DiffRowBuilder.SideBySide(Doc(Ctx(5, 7, "same")));

        var row = rows[1];
        Assert.Equal("5", row.LeftNumberText);
        Assert.Equal("7", row.RightNumberText);
        Assert.Equal("same", row.LeftText);
        Assert.Equal("same", row.RightText);
        Assert.False(row.IsChange);
    }

    [Fact]
    public void SideBySide_PairsRemovedWithAddedInOrder()
    {
        var rows = DiffRowBuilder.SideBySide(Doc(Del(1, "old1"), Del(2, "old2"), Add(1, "new1"), Add(2, "new2")));

        Assert.Equal(3, rows.Count);
        Assert.Equal(("old1", "new1"), (rows[1].LeftText, rows[1].RightText));
        Assert.Equal(("old2", "new2"), (rows[2].LeftText, rows[2].RightText));
        Assert.True(rows[1].LeftRemoved);
        Assert.True(rows[1].RightAdded);
    }

    [Fact]
    public void SideBySide_ExtraRemovedLines_LeaveTheRightSideEmpty()
    {
        var rows = DiffRowBuilder.SideBySide(Doc(Del(1, "a"), Del(2, "b"), Add(1, "A")));

        Assert.Equal(3, rows.Count);
        Assert.False(rows[1].RightEmpty);
        Assert.True(rows[2].RightEmpty);
        Assert.Equal("b", rows[2].LeftText);
    }

    [Fact]
    public void SideBySide_ExtraAddedLines_LeaveTheLeftSideEmpty()
    {
        var rows = DiffRowBuilder.SideBySide(Doc(Del(1, "a"), Add(1, "A"), Add(2, "B"), Add(3, "C")));

        Assert.Equal(4, rows.Count);
        Assert.All(rows.Skip(2), r => Assert.True(r.LeftEmpty));
        Assert.Equal(["A", "B", "C"], rows.Skip(1).Select(r => r.RightText));
    }

    [Fact]
    public void SideBySide_PureAddition_HasNoLeftCells()
    {
        var rows = DiffRowBuilder.SideBySide(Doc(Add(1, "one"), Add(2, "two")));

        Assert.All(rows.Skip(1), r => Assert.True(r.LeftEmpty));
        Assert.Equal(["1", "2"], rows.Skip(1).Select(r => r.RightNumberText));
    }

    [Fact]
    public void SideBySide_RemovalAfterAnAddition_StartsANewBlock()
    {
        // + followed by - forms two independent hunks rather than one: lines must not be paired.
        var rows = DiffRowBuilder.SideBySide(Doc(Add(1, "added"), Del(1, "removed")));

        Assert.Equal(3, rows.Count);
        Assert.True(rows[1].LeftEmpty);
        Assert.Equal("added", rows[1].RightText);
        Assert.Equal("removed", rows[2].LeftText);
        Assert.True(rows[2].RightEmpty);
    }

    [Fact]
    public void SideBySide_ContextBetweenBlocks_SeparatesThem()
    {
        var rows = DiffRowBuilder.SideBySide(Doc(Del(1, "a"), Add(1, "A"), Ctx(2, 2, "keep"), Del(3, "b"), Add(3, "B")));

        // Header, a/A pair, context, b/B pair: each pair occupies one row.
        Assert.Equal(4, rows.Count);
        Assert.Equal(["a", "keep", "b"], rows.Skip(1).Select(r => r.LeftText));
        Assert.Equal(["A", "keep", "B"], rows.Skip(1).Select(r => r.RightText));
    }

    [Fact]
    public void NoNewlineMarker_TravelsToTheCell()
    {
        var rows = DiffRowBuilder.SideBySide(Doc(Del(1, "a") with { NoNewlineAtEnd = true }, Add(1, "A")));

        Assert.True(rows[1].HasNoNewlineMarkerLeft);
        Assert.False(rows[1].HasNoNewlineMarkerRight);
    }

    [Fact]
    public void ChangeStarts_AreTheFirstRowsOfEachBlockOfChanges()
    {
        var rows = DiffRowBuilder.Unified(new DiffDocument(false,
        [
            new DiffHunk("@@", 1, 1, [Ctx(1, 1, "a"), Del(2, "b"), Add(2, "B"), Ctx(3, 3, "c"), Add(4, "d"), Add(5, "e"), Ctx(6, 6, "f")])
        ]));

        Assert.Equal([2, 5], DiffRowBuilder.ChangeStarts(rows));
    }

    [Fact]
    public void ChangeStarts_AreEmptyForContextOnlyAndForAnEmptyDocument()
    {
        Assert.Empty(DiffRowBuilder.ChangeStarts(DiffRowBuilder.Unified(Doc(Ctx(1, 1, "a")))));
        Assert.Empty(DiffRowBuilder.ChangeStarts(DiffRowBuilder.Unified(DiffDocument.Empty)));
    }

    [Fact]
    public void ChangeStarts_TreatHunkHeadersAsASeparatorBetweenBlocks()
    {
        var rows = DiffRowBuilder.Unified(new DiffDocument(false,
        [
            new DiffHunk("@@ A", 1, 1, [Add(1, "x")]),
            new DiffHunk("@@ B", 9, 9, [Add(9, "y")])
        ]));

        Assert.Equal([1, 3], DiffRowBuilder.ChangeStarts(rows));
    }
}

public sealed class DiffViewModelTests
{
    private static readonly string Repo = FakeGitService.RepoPath;

    private static DiffRequest Request(ChangeKind kind = ChangeKind.Modified, string? old = null) =>
        new("abc1234", new ChangedFile(kind, "src/a.cs", old));

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition(), "Условие не выполнилось вовремя");
    }

    private static DiffDocument TwoChanges() => new(false,
    [
        new DiffHunk("@@ -1,6 +1,6 @@", 1, 1,
        [
            new DiffLine(DiffLineKind.Removed, 1, null, "a"), new DiffLine(DiffLineKind.Added, null, 1, "A"),
            new DiffLine(DiffLineKind.Context, 2, 2, "b"), new DiffLine(DiffLineKind.Context, 3, 3, "c"),
            new DiffLine(DiffLineKind.Removed, 4, null, "d"), new DiffLine(DiffLineKind.Added, null, 4, "D")
        ])
    ]);

    [Fact]
    public async Task Load_BuildsBothModesAndASummary()
    {
        var git = new FakeGitService { DiffFor = _ => TwoChanges() };
        var viewModel = new DiffViewModel(git, Repo, Request(), "abc · тема");

        await viewModel.LoadAsync();

        Assert.True(viewModel.ShowContent);
        Assert.Equal("+2 −2", viewModel.Summary);
        Assert.Equal(7, viewModel.UnifiedRows.Count);   // Header + 6 lines.
        Assert.Equal(5, viewModel.SplitRows.Count);     // Header + 2 pairs + 2 context lines.
        Assert.Equal(2, viewModel.ChangeCount);
        Assert.Equal("src/a.cs", viewModel.Title);
        Assert.Null(viewModel.Message);
    }

    [Fact]
    public async Task SideBySide_IsTheDefaultViewAndSwitchingShowsTheOtherList()
    {
        var viewModel = new DiffViewModel(new FakeGitService { DiffFor = _ => TwoChanges() }, Repo, Request(), "t");
        await viewModel.LoadAsync();
        Assert.True(viewModel.ShowSplit);
        Assert.False(viewModel.ShowUnified);

        viewModel.SideBySide = false;

        Assert.True(viewModel.ShowUnified);
        Assert.False(viewModel.ShowSplit);
    }

    [Fact]
    public async Task BinaryFile_ExplainsInsteadOfShowingNothing()
    {
        var git = new FakeGitService { DiffFor = _ => new DiffDocument(true, []) };
        var viewModel = new DiffViewModel(git, Repo, Request(), "t");

        await viewModel.LoadAsync();

        Assert.False(viewModel.ShowContent);
        Assert.Contains("Бинарный", viewModel.Message);
        Assert.Equal("", viewModel.Summary);
    }

    [Fact]
    public async Task TooLargeDiff_ExplainsAndPointsToAnExternalEditor()
    {
        var git = new FakeGitService { DiffFor = _ => new DiffDocument(false, [], IsTooLarge: true) };
        var viewModel = new DiffViewModel(git, Repo, Request(), "t");

        await viewModel.LoadAsync();

        Assert.False(viewModel.ShowContent);
        Assert.Contains("слишком велики", viewModel.Message);
    }

    [Fact]
    public async Task PureRename_SaysTheContentIsUnchanged()
    {
        var git = new FakeGitService { DiffFor = _ => DiffDocument.Empty };
        var viewModel = new DiffViewModel(git, Repo, Request(ChangeKind.Renamed, "old.cs"), "t");

        await viewModel.LoadAsync();

        Assert.Contains("переименован", viewModel.Message);
    }

    [Fact]
    public async Task EmptyDiffWithIgnoredWhitespace_ExplainsWhy()
    {
        var git = new FakeGitService { DiffFor = _ => DiffDocument.Empty };
        var viewModel = new DiffViewModel(git, Repo, Request(), "t");
        await viewModel.LoadAsync();
        Assert.Contains("режим", viewModel.Message!, StringComparison.OrdinalIgnoreCase);

        viewModel.IgnoreWhitespace = true;
        await WaitUntil(() => viewModel.Message?.Contains("пробел") == true);
    }

    [Fact]
    public async Task IgnoreWhitespace_AndFullFile_ReloadWithTheMatchingRequest()
    {
        var git = new FakeGitService { DiffFor = _ => TwoChanges() };
        var viewModel = new DiffViewModel(git, Repo, Request(), "t");
        await viewModel.LoadAsync();

        viewModel.IgnoreWhitespace = true;
        await WaitUntil(() => git.Calls.Any(c => c.EndsWith(":0:True:False")));
        viewModel.FullFile = true;
        await WaitUntil(() => git.Calls.Any(c => c.EndsWith(":0:True:True")));

        Assert.True(viewModel.Request.IgnoreWhitespace);
        Assert.True(viewModel.Request.FullFile);
    }

    [Fact]
    public async Task GitFailure_IsShownAsAnErrorAndClearsTheRows()
    {
        var git = new FakeGitService { DiffFor = _ => TwoChanges() };
        var viewModel = new DiffViewModel(git, Repo, Request(), "t");
        await viewModel.LoadAsync();

        git.DiffException = new GitOperationException("Не удалось получить изменения файла.", new GitResult(false, "", "fatal", 128));
        await viewModel.LoadAsync();

        Assert.True(viewModel.HasError);
        Assert.Equal("Не удалось получить изменения файла.", viewModel.Error);
        Assert.False(viewModel.ShowContent);
        Assert.Empty(viewModel.UnifiedRows);
        Assert.Empty(viewModel.SplitRows);
    }

    [Fact]
    public async Task ChangeNavigation_WalksTheBlocksAndWrapsAround()
    {
        var viewModel = new DiffViewModel(new FakeGitService { DiffFor = _ => TwoChanges() }, Repo, Request(), "t");
        await viewModel.LoadAsync();
        var first = viewModel.SplitRows[1];
        var second = viewModel.SplitRows[4];

        viewModel.NextChange();
        Assert.Same(first, viewModel.CurrentRow);
        viewModel.NextChange();
        Assert.Same(second, viewModel.CurrentRow);
        viewModel.NextChange();
        Assert.Same(first, viewModel.CurrentRow);   // Wrap around.

        viewModel.PreviousChange();
        Assert.Same(second, viewModel.CurrentRow);
    }

    [Fact]
    public async Task PreviousChange_FromTheStart_GoesToTheLastBlock()
    {
        var viewModel = new DiffViewModel(new FakeGitService { DiffFor = _ => TwoChanges() }, Repo, Request(), "t");
        await viewModel.LoadAsync();

        viewModel.PreviousChange();

        Assert.Same(viewModel.SplitRows[4], viewModel.CurrentRow);
    }

    [Fact]
    public async Task ChangeNavigation_FollowsTheCurrentMode()
    {
        var viewModel = new DiffViewModel(new FakeGitService { DiffFor = _ => TwoChanges() }, Repo, Request(), "t");
        await viewModel.LoadAsync();

        viewModel.SideBySide = false;
        viewModel.NextChange();

        Assert.Same(viewModel.UnifiedRows[1], viewModel.CurrentRow);
        Assert.Contains(viewModel.CurrentRow!, viewModel.UnifiedRows);
    }

    [Fact]
    public async Task Navigation_WithoutChanges_DoesNothing()
    {
        var git = new FakeGitService { DiffFor = _ => new DiffDocument(true, []) };
        var viewModel = new DiffViewModel(git, Repo, Request(), "t");
        await viewModel.LoadAsync();

        viewModel.NextChange();
        viewModel.PreviousChange();

        Assert.Null(viewModel.CurrentRow);
        Assert.Equal(0, viewModel.ChangeCount);
    }

    [Fact]
    public async Task StaleResponse_DoesNotReplaceTheFresherOne()
    {
        var gate = new TaskCompletionSource();
        var git = new FakeGitService
        {
            DiffGate = gate,
            DiffFor = r => r.IgnoreWhitespace
                ? new DiffDocument(false, [new DiffHunk("@@", 1, 1, [new DiffLine(DiffLineKind.Added, null, 1, "fresh")])])
                : TwoChanges()
        };
        var viewModel = new DiffViewModel(git, Repo, Request(), "t");

        var first = viewModel.LoadAsync();        // Blocked on gate.
        git.DiffGate = null;
        viewModel.IgnoreWhitespace = true;
        await WaitUntil(() => viewModel.UnifiedRows.Count == 2);
        gate.SetResult();
        await first;

        Assert.Equal("fresh", viewModel.UnifiedRows[1].LineText);
    }
}
