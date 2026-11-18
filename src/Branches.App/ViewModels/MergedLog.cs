using Branches.App.Git.Graph;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.App.ViewModels;

/// <summary>
/// Merged log for multiple repositories. Each repository is read in its own pages (preserving git log order within it);
/// the next row is the newest commit among all repository heads. Graph layout is calculated separately for each repository;
/// lane blocks sit side by side, and open lanes continue through rows belonging to other repositories.
/// </summary>
internal sealed class MergedLog(IGitHistoryReader git, IReadOnlyList<LogSource> sources, LogQuery query, int pageSize)
{
    public sealed class Cursor(LogSource source, int index)
    {
        public LogSource Source { get; } = source;
        public int Index { get; } = index;
        public int Skip { get; set; }
        public List<CommitInfo> Buffer { get; } = [];
        public bool HasMore { get; set; } = true;
        public GraphLayoutBuilder Layout { get; } = new();
        public (int Column, int Color)[] Bottom { get; set; } = [];
        public int Width { get; set; } = 1;
    }

    /// <param name="StartsRun">First row in a run of commits from its repository: the repository column displays its name here.</param>
    public sealed record Raw(CommitInfo Commit, Cursor Cursor, GraphRow Graph, (int Column, int Color)[][] Foreign, bool StartsRun);

    public sealed record Row(CommitInfo Commit, LogSource Source, GraphRow Graph, bool StartsRun);

    private readonly List<Cursor> _cursors = sources.Select((s, i) => new Cursor(s, i)).ToList();
    private readonly List<Raw> _raw = [];

    public bool HasMore => _cursors.Any(c => c.Buffer.Count > 0 || c.HasMore);

    public int[] Widths() => _cursors.Select(c => c.Width).ToArray();

    public int TotalColumns => Math.Max(1, _cursors.Sum(c => c.Width));

    public async Task<List<Raw>> TakeAsync(int count, CancellationToken token)
    {
        var taken = new List<Raw>();
        while (taken.Count < count)
        {
            var empty = _cursors.Where(c => c.Buffer.Count == 0 && c.HasMore).ToList();
            if (empty.Count > 0) await Task.WhenAll(empty.Select(c => FillAsync(c, token)));

            Cursor? next = null;
            foreach (var cursor in _cursors)
                if (cursor.Buffer.Count > 0 && (next is null || cursor.Buffer[0].AuthorDate > next.Buffer[0].AuthorDate)) next = cursor;
            if (next is null) break;

            var commit = next.Buffer[0];
            next.Buffer.RemoveAt(0);
            var graph = next.Layout.Add([new GraphCommit(commit.Hash, commit.Parents)])[0];
            var foreign = _cursors.Select(c => c == next ? [] : c.Bottom).ToArray();
            next.Bottom = Continuing(graph);
            next.Width = Math.Max(next.Width, graph.ColumnCount);
            var raw = new Raw(commit, next, graph, foreign, StartsRun: _raw.Count == 0 || _raw[^1].Cursor != next);
            _raw.Add(raw);
            taken.Add(raw);
        }
        return taken;
    }

    private async Task FillAsync(Cursor cursor, CancellationToken token)
    {
        var page = await git.GetLogAsync(cursor.Source.Path, query, cursor.Skip, pageSize, token);
        cursor.Buffer.AddRange(page.Commits);
        cursor.Skip += page.Commits.Count;
        cursor.HasMore = page.HasMore;
    }

    /// <summary>Lanes continuing below the row: used to draw through-lines in rows belonging to other repositories.</summary>
    private static (int Column, int Color)[] Continuing(GraphRow row) =>
        row.Segments
            .Where(s => s.Kind is SegmentKind.PassThrough or SegmentKind.FromNode or SegmentKind.Shift)
            .Select(s => (s.ToColumn, s.Color))
            .DistinctBy(l => l.ToColumn)
            .ToArray();

    public IEnumerable<Row> Compose(IEnumerable<Raw> rows)
    {
        var offsets = Offsets();
        var total = TotalColumns;
        return rows.Select(r => new Row(r.Commit, r.Cursor.Source, Shift(r, offsets, total), r.StartsRun));
    }

    public IEnumerable<Row> ComposeAll() => Compose(_raw);

    private int[] Offsets()
    {
        var offsets = new int[_cursors.Count];
        for (var i = 1; i < _cursors.Count; i++) offsets[i] = offsets[i - 1] + _cursors[i - 1].Width;
        return offsets;
    }

    private GraphRow Shift(Raw raw, int[] offsets, int total)
    {
        var own = offsets[raw.Cursor.Index];
        // Offset lane colors between repositories so neighboring blocks remain distinct.
        var colorShift = raw.Cursor.Index * 3;
        var segments = new List<GraphSegment>(raw.Graph.Segments.Count + 4);
        foreach (var s in raw.Graph.Segments)
            segments.Add(s with { FromColumn = s.FromColumn + own, ToColumn = s.ToColumn + own, Color = s.Color + colorShift });
        for (var other = 0; other < raw.Foreign.Length; other++)
        {
            foreach (var (column, color) in raw.Foreign[other])
                segments.Add(new GraphSegment(SegmentKind.PassThrough, column + offsets[other], column + offsets[other], color + other * 3));
        }
        return new GraphRow(raw.Graph.Hash, raw.Graph.NodeColumn + own, raw.Graph.NodeColor + colorShift, segments, total);
    }
}
