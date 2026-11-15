using Branches.App.Git.Graph;

namespace Branches.Tests;

internal static class GraphAssertions
{
    public static string Describe(GraphRow row) =>
        $"{row.Hash}@{row.NodeColumn}[" + string.Join(' ', row.Segments.Select(s => s.Kind switch
        {
            SegmentKind.PassThrough => $"|{s.FromColumn}",
            SegmentKind.ToNode => $"v{s.FromColumn}",
            SegmentKind.Shift => $"~{s.FromColumn}>{s.ToColumn}",
            _ => $"^{s.ToColumn}"
        })) + "]";

    /// <summary>
    /// Main invariant: everything leaving the bottom of a row must enter the next row from above in the same columns.
    /// Otherwise the graph would have broken lines or lines appearing from nowhere. Compare sets: two lines can meet at one point.
    /// </summary>
    public static void Continuity(IReadOnlyList<GraphRow> rows)
    {
        for (var i = 0; i + 1 < rows.Count; i++)
        {
            var bottom = rows[i].Segments.Where(s => s.Kind != SegmentKind.ToNode).Select(s => s.ToColumn).Distinct().Order().ToList();
            var top = rows[i + 1].Segments.Where(s => s.Kind != SegmentKind.FromNode).Select(s => s.FromColumn).Distinct().Order().ToList();
            Assert.True(bottom.SequenceEqual(top),
                $"Разрыв между строками {i} ({Describe(rows[i])}) и {i + 1} ({Describe(rows[i + 1])}): вниз [{string.Join(',', bottom)}], вверх [{string.Join(',', top)}]");
        }

        foreach (var row in rows)
        {
            var used = row.Segments.SelectMany(s => new[] { s.FromColumn, s.ToColumn }).Append(row.NodeColumn).Max();
            Assert.Equal(used + 1, row.ColumnCount);
            Assert.All(row.Segments.Where(s => s.Kind == SegmentKind.ToNode), s => Assert.Equal(row.NodeColumn, s.ToColumn));
            Assert.All(row.Segments.Where(s => s.Kind == SegmentKind.FromNode), s => Assert.Equal(row.NodeColumn, s.FromColumn));
            Assert.All(row.Segments.Where(s => s.Kind == SegmentKind.Shift), s => Assert.Equal(row.NodeColumn, s.ToColumn));
        }
    }
}
