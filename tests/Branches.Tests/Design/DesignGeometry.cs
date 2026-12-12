using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace Branches.Tests;

internal static class DesignGeometry
{
    public static void AssertScrollableActionIsReachable(Button button, ScrollViewer scroll)
    {
        var p = button.TranslatePoint(default, scroll)!.Value;
        if (scroll.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled)
            Assert.True(p.X >= -.1 && p.X + button.Bounds.Width <= scroll.Viewport.Width + .1,
                $"horizontal overflow: {button.Name ?? button.Content?.ToString()} {p} {button.Bounds}, viewport {scroll.Viewport}");
        else
            Assert.True(p.X + scroll.Offset.X + button.Bounds.Width <= scroll.Extent.Width + .1);
        if (scroll.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled)
            Assert.True(p.Y >= -.1 && p.Y + button.Bounds.Height <= scroll.Viewport.Height + .1);
        else
            Assert.True(p.Y + scroll.Offset.Y + button.Bounds.Height <= scroll.Extent.Height + .1,
                $"vertical reachability: {button.Name} {p} {button.Bounds}, extent {scroll.Extent}");
    }
}
