using Branches.App.Git.Graph;

namespace Branches.Tests;

public sealed class GraphLayoutTests
{
    private static GraphCommit C(string hash, params string[] parents) => new(hash, parents);

    private static IReadOnlyList<GraphRow> Layout(params GraphCommit[] commits) => new GraphLayoutBuilder().Add(commits);

    private static string Describe(GraphRow row) => GraphAssertions.Describe(row);

    private static void AssertContinuity(IReadOnlyList<GraphRow> rows) => GraphAssertions.Continuity(rows);

    [Fact]
    public void LinearHistory_StaysInOneColumnWithOneColor()
    {
        var rows = Layout(C("c3", "c2"), C("c2", "c1"), C("c1"));

        Assert.Equal(["c3@0[^0]", "c2@0[v0 ^0]", "c1@0[v0]"], rows.Select(Describe));
        Assert.Single(rows.Select(r => r.NodeColor).Distinct());
        AssertContinuity(rows);
    }

    [Fact]
    public void LocalEdgeKeepsItsHighlightAcrossPagesAndEndsAtThePublishedNode()
    {
        var layout = new GraphLayoutBuilder();
        var first = Assert.Single(layout.Add([new GraphCommit("local", ["shared"], IsUnpushed: true)]));
        Assert.True(Assert.Single(first.Segments).IsUnpushed);

        var rest = layout.Add([C("other", "upstream"), C("shared", "root"), C("upstream", "root"), C("root")]);
        Assert.Contains(rest[0].Segments, s => s is { Kind: SegmentKind.PassThrough, IsUnpushed: true });
        Assert.Contains(rest[0].Segments, s => s is { Kind: SegmentKind.FromNode, IsUnpushed: false });
        Assert.Contains(rest[1].Segments, s => s is { Kind: SegmentKind.ToNode, IsUnpushed: true });
        Assert.Contains(rest[1].Segments, s => s is { Kind: SegmentKind.FromNode, IsUnpushed: false });
        Assert.DoesNotContain(rest.Skip(2).SelectMany(row => row.Segments), s => s.IsUnpushed);
        AssertContinuity([first, .. rest]);
    }

    [Fact]
    public void MergedBranch_UsesSecondColumnAndGetsItsOwnColor()
    {
        var rows = Layout(C("M", "c2", "f1"), C("f1", "c1"), C("c2", "c1"), C("c1"));

        // In row c2, the right branch lane bends left (~1>0): the trunk stays in column 0, as in git log --graph.
        Assert.Equal(["M@0[^0 ^1]", "f1@1[|0 v1 ^1]", "c2@0[v0 ~1>0 ^0]", "c1@0[v0]"], rows.Select(Describe));
        Assert.NotEqual(rows[0].NodeColor, rows[1].NodeColor);
        Assert.Equal(rows[0].NodeColor, rows[3].NodeColor); // The trunk color continues below.
        AssertContinuity(rows);
    }

    [Fact]
    public void FirstParentLine_KeepsTheColorOfItsLane()
    {
        var rows = Layout(C("M", "c2", "f1"), C("c2", "c1"), C("f1", "c1"), C("c1"));

        Assert.Equal(rows[0].NodeColor, rows[1].NodeColor);
        Assert.Equal(rows[0].NodeColor, rows[3].NodeColor);
    }

    [Fact]
    public void OctopusMerge_FansOutIntoThreeColumns()
    {
        var rows = Layout(C("O", "a", "b", "c"), C("a", "r"), C("b", "r"), C("c", "r"), C("r"));

        Assert.Equal(3, rows[0].ColumnCount);
        Assert.Equal(3, rows[0].Segments.Count(s => s.Kind == SegmentKind.FromNode));
        Assert.Equal([0, 1, 2], rows[0].Segments.Select(s => s.ToColumn));
        AssertContinuity(rows);
    }

    [Fact]
    public void TwoBranchesForkedFromTheSameCommit_BothJoinItsRow()
    {
        var rows = Layout(C("x", "base"), C("y", "base"), C("base"));

        // The parent is already waiting in lane 0, so line y immediately bends into it, as in git log --graph.
        Assert.Equal(["x@0[^0]", "y@1[|0 ^0]", "base@0[v0]"], rows.Select(Describe));
        AssertContinuity(rows);
    }

    [Fact]
    public void CrissCrossMerges_KeepEveryLineConnected()
    {
        // a and b are two parallel merges of each other; both reference the pair x, y.
        var rows = Layout(C("a", "x", "y"), C("b", "y", "x"), C("x", "r"), C("y", "r"), C("r"));

        AssertContinuity(rows);
        Assert.True(rows.All(r => r.ColumnCount <= 3));
    }

    [Fact]
    public void ManyTipsOfTheSameParent_CollapseIntoOneLaneInsteadOfWideningTheGraph()
    {
        var tips = Enumerable.Range(0, 20).Select(i => C($"t{i}", "root"));
        var rows = Layout([.. tips, C("root")]);

        Assert.True(rows.Max(r => r.ColumnCount) <= 2);
        Assert.Equal("root@0[v0]", Describe(rows[^1]));
        AssertContinuity(rows);
    }

    [Fact]
    public void ParentMissingFromTheLog_KeepsItsLaneOpenInsteadOfBreakingTheGraph()
    {
        // As with a path filter or incomplete page: parent 'ghost' is absent from the result.
        var builder = new GraphLayoutBuilder();
        var rows = builder.Add([C("b", "ghost"), C("a", "ghost")]);

        Assert.Equal(["b@0[^0]", "a@1[|0 ^0]"], rows.Select(Describe));
        Assert.Equal(1, builder.OpenLanes);
    }

    [Fact]
    public void TrunkStaysInTheLeftColumn_WhenTheFeatureLaneIsOnTheRight()
    {
        // Order m, f, a, base: by row a, parent base is already waiting in the branch's right lane.
        var rows = Layout(C("m", "a", "f"), C("f", "base"), C("a", "base"), C("base"));

        Assert.Equal([0, 1, 0, 0], rows.Select(r => r.NodeColumn));
        Assert.Contains(rows[2].Segments, s => s.Kind == SegmentKind.Shift && s is { FromColumn: 1, ToColumn: 0 });
        AssertContinuity(rows);
    }

    [Fact]
    public void ShiftingLane_TakesTheColorOfTheTrunk()
    {
        var rows = Layout(C("m", "a", "f"), C("f", "base"), C("a", "base"), C("base"));

        var shift = rows[2].Segments.Single(s => s.Kind == SegmentKind.Shift);
        Assert.Equal(rows[2].NodeColor, shift.Color);
    }

    [Fact]
    public void RootCommit_ClosesItsLane()
    {
        var builder = new GraphLayoutBuilder();

        builder.Add([C("b", "a"), C("a")]);

        Assert.Equal(0, builder.OpenLanes);
    }

    [Fact]
    public void IndependentRoots_ReuseTheFreedColumn()
    {
        var rows = Layout(C("b", "a"), C("a"), C("d", "c"), C("c"));

        Assert.All(rows, r => Assert.Equal(0, r.NodeColumn));
    }

    [Fact]
    public void LayoutDoesNotDependOnHowTheLogIsCutIntoPages()
    {
        var commits = RandomHistory(seed: 7, count: 400);
        var whole = Layout([.. commits]);

        var builder = new GraphLayoutBuilder();
        var pieces = new List<GraphRow>();
        for (var i = 0; i < commits.Count; i += 37) pieces.AddRange(builder.Add(commits.Skip(i).Take(37)));

        Assert.Equal(whole.Select(Describe), pieces.Select(Describe));
        Assert.Equal(whole.Select(r => r.NodeColor), pieces.Select(r => r.NodeColor));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(13)]
    [InlineData(21)]
    [InlineData(34)]
    public void RandomHistories_NeverHaveBrokenOrOrphanLines(int seed)
    {
        var rows = Layout([.. RandomHistory(seed, count: 500)]);

        AssertContinuity(rows);
    }

    [Fact]
    public void RandomHistories_FormerlyOpenLanesAreAlwaysClosedByTheirCommit()
    {
        var builder = new GraphLayoutBuilder();
        var commits = RandomHistory(seed: 99, count: 300, danglingParents: false);

        builder.Add(commits);

        Assert.Equal(0, builder.OpenLanes);
    }

    [Fact]
    public void WideHistory_ColumnCountMatchesWhatWasUsed()
    {
        var rows = Layout([.. RandomHistory(seed: 4, count: 300)]);

        Assert.True(rows.Max(r => r.ColumnCount) > 1);
        Assert.All(rows, r => Assert.True(r.NodeColumn < r.ColumnCount));
    }

    /// <summary>Random DAG in children-before-parents order: parents are selected only from older commits.</summary>
    private static List<GraphCommit> RandomHistory(int seed, int count, bool danglingParents = true)
    {
        var random = new Random(seed);
        var commits = new List<GraphCommit>();
        for (var i = 0; i < count; i++)
        {
            var parents = new List<string>();
            var wanted = random.Next(100) switch { < 12 => 0, < 75 => 1, < 95 => 2, _ => 3 };
            for (var k = 0; k < wanted; k++)
            {
                var index = i + 1 + random.Next(Math.Min(25, count - i));
                if (index >= count)
                {
                    if (!danglingParents) continue;
                    index = count + random.Next(3); // Commit outside the result set.
                }
                var hash = $"h{index}";
                if (!parents.Contains(hash)) parents.Add(hash);
            }

            // Without dangling parents, the last commit must be a root.
            commits.Add(new GraphCommit($"h{i}", parents));
        }
        return commits;
    }
}
