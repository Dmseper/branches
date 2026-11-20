namespace Branches.App.Git.Graph;

/// <summary>A commit containing only the data required for graph layout.</summary>
public readonly record struct GraphCommit(string Hash, IReadOnlyList<string> Parents, bool IsUnpushed = false);

public enum SegmentKind
{
    /// <summary>A line crosses the entire row, from top to bottom in column <see cref="GraphSegment.FromColumn"/>.</summary>
    PassThrough,

    /// <summary>A line enters the commit node from column <see cref="GraphSegment.FromColumn"/> above (an edge from a child).</summary>
    ToNode,

    /// <summary>A line leaves the commit node for column <see cref="GraphSegment.ToColumn"/> below (an edge to a parent).</summary>
    FromNode,

    /// <summary>
    /// A line crossing the row shifts from column <see cref="GraphSegment.FromColumn"/> at the top to column <see cref="GraphSegment.ToColumn"/> at the bottom
    /// and joins the node's lane: the right lane folds left while the main line stays in the left column, as in git log --graph.
    /// </summary>
    Shift
}

/// <param name="FromColumn">For PassThrough and ToNode, the column at the top edge of the row.</param>
/// <param name="ToColumn">For PassThrough, the same column; for FromNode, the column at the bottom edge of the row.</param>
/// <param name="Color">Color index; rendering code takes it modulo the palette size.</param>
/// <param name="IsUnpushed">Whether this part of the edge is carried by a local-only child commit.</param>
public readonly record struct GraphSegment(SegmentKind Kind, int FromColumn, int ToColumn, int Color, bool IsUnpushed = false);

/// <param name="NodeColumn">The column containing the commit circle.</param>
/// <param name="ColumnCount">The number of columns occupied in this row (maximum index + 1).</param>
public sealed record GraphRow(string Hash, int NodeColumn, int NodeColor, IReadOnlyList<GraphSegment> Segments, int ColumnCount);

/// <summary>
/// Incremental commit graph layout using lanes. Commits arrive in child-before-parent order
/// (<c>git log --date-order</c>) in arbitrary batches: lane state persists between <see cref="Add"/> calls, so
/// batch size does not affect the result.
///
/// Each lane waits for a specific commit. A commit occupies the leftmost lane waiting for it (or a new lane for a
/// branch tip); other waiting lanes merge into it in this row and are released. The first parent continues
/// its lane; other parents use an existing lane waiting for them or a new lane.
/// </summary>
public sealed class GraphLayoutBuilder
{
    private readonly record struct Lane(string Expected, int Color, bool IsUnpushed);

    private readonly List<Lane?> _lanes = [];
    private int _nextColor;

    /// <summary>The number of currently open lanes, including those waiting for commits that may be outside the selected history.</summary>
    public int OpenLanes => _lanes.Count(l => l is not null);

    internal (int Column, int Color, bool IsUnpushed)[] ContinuingLanes()
    {
        var result = new List<(int, int, bool)>();
        for (var column = 0; column < _lanes.Count; column++)
            if (_lanes[column] is { } lane) result.Add((column, lane.Color, lane.IsUnpushed));
        return result.ToArray();
    }

    public IReadOnlyList<GraphRow> Add(IEnumerable<GraphCommit> commits)
    {
        var rows = new List<GraphRow>();
        foreach (var commit in commits) rows.Add(AddOne(commit));
        return rows;
    }

    private GraphRow AddOne(GraphCommit commit)
    {
        var waiting = new List<int>();
        for (var i = 0; i < _lanes.Count; i++)
            if (_lanes[i] is { } lane && lane.Expected == commit.Hash) waiting.Add(i);

        int node, color;
        if (waiting.Count > 0)
        {
            node = waiting[0];
            color = _lanes[node]!.Value.Color;
        }
        else
        {
            node = FirstFreeLane();
            color = _nextColor++;
        }

        var segments = new List<GraphSegment>();
        var passIndex = new Dictionary<int, int>();
        var columns = node + 1;

        // Top half of the row: incoming lines.
        for (var i = 0; i < _lanes.Count; i++)
        {
            if (_lanes[i] is not { } lane) continue;
            if (waiting.Contains(i))
            {
                segments.Add(new GraphSegment(SegmentKind.ToNode, i, node, lane.Color, lane.IsUnpushed));
            }
            else
            {
                passIndex[i] = segments.Count;
                segments.Add(new GraphSegment(SegmentKind.PassThrough, i, i, lane.Color, lane.IsUnpushed));
            }
            columns = Math.Max(columns, i + 1);
        }

        // All waiting lanes have merged into the node; only the node's own lane remains. (Duplicate lanes for a commit are unusual:
        // a parent already awaited elsewhere gets an edge immediately, but this loop guards against duplicates.)
        foreach (var i in waiting)
            if (i != node) _lanes[i] = null;

        // Bottom half of the row: outgoing lines to parents.
        if (commit.Parents.Count == 0)
        {
            if (node < _lanes.Count) _lanes[node] = null;
        }
        else
        {
            for (var p = 0; p < commit.Parents.Count; p++)
            {
                var parent = commit.Parents[p];
                var existing = FindLane(parent, except: p == 0 ? -1 : node);

                if (p == 0 && existing < 0)
                {
                    SetLane(node, new Lane(parent, color, commit.IsUnpushed));
                    segments.Add(new GraphSegment(SegmentKind.FromNode, node, node, color, commit.IsUnpushed));
                    continue;
                }

                if (p == 0 && existing > node && passIndex.TryGetValue(existing, out var passing))
                {
                    // The first parent is already waiting in a lane to the right: fold it left into the node's lane, keeping the main line on the left.
                    segments[passing] = new GraphSegment(SegmentKind.Shift, existing, node, color, segments[passing].IsUnpushed);
                    _lanes[existing] = null;
                    SetLane(node, new Lane(parent, color, commit.IsUnpushed));
                    segments.Add(new GraphSegment(SegmentKind.FromNode, node, node, color, commit.IsUnpushed));
                    continue;
                }

                if (p == 0)
                {
                    // The first parent is already waiting in a lane to the left: end the node's lane and connect the line to that lane.
                    ReleaseLane(node);
                    segments.Add(new GraphSegment(SegmentKind.FromNode, node, existing, _lanes[existing]!.Value.Color, commit.IsUnpushed));
                    columns = Math.Max(columns, existing + 1);
                    continue;
                }

                if (existing >= 0)
                {
                    segments.Add(new GraphSegment(SegmentKind.FromNode, node, existing, _lanes[existing]!.Value.Color, commit.IsUnpushed));
                    columns = Math.Max(columns, existing + 1);
                    continue;
                }

                var slot = FirstFreeLane();
                var newColor = _nextColor++;
                SetLane(slot, new Lane(parent, newColor, commit.IsUnpushed));
                segments.Add(new GraphSegment(SegmentKind.FromNode, node, slot, newColor, commit.IsUnpushed));
                columns = Math.Max(columns, slot + 1);
            }
        }

        while (_lanes.Count > 0 && _lanes[^1] is null) _lanes.RemoveAt(_lanes.Count - 1);
        return new GraphRow(commit.Hash, node, color, segments, columns);
    }

    private int FindLane(string expected, int except)
    {
        for (var i = 0; i < _lanes.Count; i++)
            if (i != except && _lanes[i] is { } lane && lane.Expected == expected) return i;
        return -1;
    }

    private int FirstFreeLane()
    {
        for (var i = 0; i < _lanes.Count; i++)
            if (_lanes[i] is null) return i;
        _lanes.Add(null);
        return _lanes.Count - 1;
    }

    private void SetLane(int index, Lane lane)
    {
        while (_lanes.Count <= index) _lanes.Add(null);
        _lanes[index] = lane;
    }

    private void ReleaseLane(int index)
    {
        if (index < _lanes.Count) _lanes[index] = null;
    }
}
