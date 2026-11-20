using Avalonia;
using Branches.App.Styles;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Branches.App.Git.Graph;
using Branches.App.ViewModels;

namespace Branches.App.Views.Controls;

/// <summary>
/// One commit graph row. Drawn directly into <see cref="DrawingContext"/>: separate elements for every line
/// would be too expensive for 50,000 commits; this approach needs only a few drawing calls per row.
/// </summary>
public sealed class GraphCell : Control
{
    public static readonly StyledProperty<GraphRow?> RowProperty =
        AvaloniaProperty.Register<GraphCell, GraphRow?>(nameof(Row));

    private const double LinePadding = 5;
    private const double NodeRadius = 4;

    // Branch colors come from the theme palette.
    private static readonly IImmutableBrush[] Brushes = ThemePalette.GraphLanes
        .Select(color => (IImmutableBrush)new ImmutableSolidColorBrush(color)).ToArray();

    private static readonly ImmutableDashStyle UnpushedDash = new([1.7, 2.4], 2.9);
    private static readonly IPen[] Pens = Brushes.Select(brush => CreatePen(brush)).ToArray();
    private static readonly IPen[] UnpushedPens = Brushes.Select(brush => CreatePen(brush, UnpushedDash)).ToArray();

    private static IPen CreatePen(IImmutableBrush brush, ImmutableDashStyle? dash = null) =>
        new ImmutablePen(brush, 1.7, dash, PenLineCap.Round, PenLineJoin.Round);

    static GraphCell()
    {
        AffectsRender<GraphCell>(RowProperty);
        ClipToBoundsProperty.OverrideDefaultValue<GraphCell>(true);
    }

    public GraphRow? Row
    {
        get => GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    internal static IPen PenFor(GraphSegment segment)
    {
        var pens = segment.IsUnpushed ? UnpushedPens : Pens;
        return pens[segment.Color % pens.Length];
    }

    /// <summary>Line or circle color by layout index (modulo the palette size).</summary>
    public static Color ColorOf(int index) => ThemePalette.GraphLanes[index % ThemePalette.GraphLanes.Length];

    public static double ColumnX(int column) => LinePadding + column * GraphMetrics.LaneWidth + GraphMetrics.LaneWidth / 2;

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Row is not { } row) return;

        var height = Bounds.Height;
        var middle = height / 2;
        var nodeX = ColumnX(row.NodeColumn);
        foreach (var segment in row.Segments)
        {
            var pen = PenFor(segment);
            switch (segment.Kind)
            {
                case SegmentKind.PassThrough:
                    context.DrawLine(pen, new Point(ColumnX(segment.FromColumn), 0), new Point(ColumnX(segment.FromColumn), height));
                    break;
                case SegmentKind.ToNode:
                    Connect(context, pen, ColumnX(segment.FromColumn), 0, nodeX, middle);
                    break;
                case SegmentKind.FromNode:
                    Connect(context, pen, nodeX, middle, ColumnX(segment.ToColumn), height);
                    break;
                case SegmentKind.Shift:
                    Connect(context, pen, ColumnX(segment.FromColumn), 0, ColumnX(segment.ToColumn), height);
                    break;
            }
        }

        context.DrawEllipse(Brushes[row.NodeColor % Brushes.Length], null, new Point(nodeX, middle), NodeRadius, NodeRadius);
    }

    /// <summary>A straight line for vertical segments and a smooth S-curve for transitions between columns.</summary>
    private static void Connect(DrawingContext context, IPen pen, double x1, double y1, double x2, double y2)
    {
        if (Math.Abs(x1 - x2) < 0.01)
        {
            context.DrawLine(pen, new Point(x1, y1), new Point(x2, y2));
            return;
        }

        var middle = (y1 + y2) / 2;
        var geometry = new StreamGeometry();
        using (var figure = geometry.Open())
        {
            figure.BeginFigure(new Point(x1, y1), false);
            figure.CubicBezierTo(new Point(x1, middle), new Point(x2, middle), new Point(x2, y2));
            figure.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geometry);
    }
}
