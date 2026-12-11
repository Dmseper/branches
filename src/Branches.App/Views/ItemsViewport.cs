using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;

namespace Branches.App.Views;

/// <summary>Keeps a surviving row at its original screen position across a list or tree refresh.</summary>
internal sealed record ItemsViewport(Vector Offset, string? Anchor, double AnchorY)
{
    internal static ItemsViewport? Capture(Control list, IEnumerable<Control> rows, Func<Control, string?> keyOf)
    {
        if (!list.IsEffectivelyVisible || FindScroll(list) is not { } scroll) return null;
        var offset = scroll.Offset;
        if (offset.Y <= 0 || scroll.Presenter is not ScrollContentPresenter viewport) return new(offset, null, 0);

        // The top row may be partly clipped. Keep the signed offset inside that row.
        var bestY = double.NegativeInfinity;
        string? anchor = null;
        foreach (var row in rows)
        {
            if (!row.IsEffectivelyVisible || keyOf(row) is not { } key ||
                row.TranslatePoint(default, viewport) is not { Y: <= 0 } point || point.Y <= bestY) continue;
            bestY = point.Y;
            anchor = key;
        }
        return new(offset, anchor, anchor is null ? 0 : bestY);
    }

    internal void Restore(Control list, Func<string, Control?> findAnchor)
    {
        if (!list.IsEffectivelyVisible) return;
        list.UpdateLayout();
        if (FindScroll(list) is not { } scroll) return;
        scroll.Offset = Offset;
        if (Anchor is null || scroll.Presenter is not ScrollContentPresenter viewport) return;
        list.UpdateLayout();
        if (findAnchor(Anchor)?.TranslatePoint(default, viewport) is { } point)
            scroll.Offset = new Vector(Offset.X, scroll.Offset.Y + point.Y - AnchorY);
    }

    private static ScrollViewer? FindScroll(Control list) => list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
}
