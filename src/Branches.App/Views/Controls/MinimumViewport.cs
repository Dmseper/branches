using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Branches.App.Views.Controls;

/// <summary>
/// Gives split grids a finite layout area and scrolls the whole tree when its measured minimum exceeds the viewport.
/// Keeping a finite size preserves star ratios and terminal buffers rather than measuring terminals at infinity.
/// </summary>
public sealed class MinimumViewport : ScrollViewer
{
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ViewportProperty) InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Content is Control content)
        {
            var scrollbar = Bounds.Width > 0 ? Math.Max(0, Bounds.Width - Viewport.Width) : 0;
            if (double.IsFinite(availableSize.Width)) content.Width = Math.Max(content.MinWidth, Math.Max(0, availableSize.Width - scrollbar));
            if (double.IsFinite(availableSize.Height)) content.Height = Math.Max(content.MinHeight, availableSize.Height);
        }
        return base.MeasureOverride(availableSize);
    }
}
