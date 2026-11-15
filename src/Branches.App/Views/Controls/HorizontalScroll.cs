using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Branches.App.Views.Controls;

/// <summary>
/// Shared horizontal scrolling for code lines. List rows are virtualized, each with its own <see cref="ScrollClip"/>,
/// so the offset is stored here once per window: both sides of a side-by-side comparison move together, as in IDEA.
/// Content width is the longest line displayed so far (growing as the list scrolls).
/// </summary>
public sealed partial class HorizontalScroll : ObservableObject
{
    public const double WheelStep = 48;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Maximum), nameof(IsNeeded))]
    private double extent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Maximum), nameof(IsNeeded))]
    private double viewport;

    [ObservableProperty]
    private double offset;

    /// <summary>Maximum offset: align the longest line's right edge with the viewport's right edge.</summary>
    public double Maximum => Math.Max(0, Extent - Viewport);

    public bool IsNeeded => Maximum > 0.5;

    partial void OnOffsetChanged(double value)
    {
        var clamped = Math.Clamp(value, 0, Maximum);
        if (clamped != value) Offset = clamped;
    }

    partial void OnExtentChanged(double value) => Offset = Math.Min(Offset, Maximum);

    partial void OnViewportChanged(double value) => Offset = Math.Min(Offset, Maximum);

    /// <summary>A line reports its width and viewport width.</summary>
    public void Report(double contentWidth, double viewportWidth)
    {
        if (contentWidth > Extent) Extent = contentWidth;
        if (viewportWidth > 0 && Math.Abs(viewportWidth - Viewport) > 0.5) Viewport = viewportWidth;
    }

    /// <summary>New content (different file or mode): recalculate width and reset scrolling to the start.</summary>
    public void Reset()
    {
        Extent = 0;
        Offset = 0;
    }

    /// <summary>
    /// Horizontal wheel scrolling: a horizontal touchpad gesture or Shift + wheel. Returns true if the event was handled
    /// (leaving the list's vertical scrolling untouched).
    /// </summary>
    public bool HandleWheel(PointerWheelEventArgs e)
    {
        var delta = Math.Abs(e.Delta.X) > 0.01 ? e.Delta.X : e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? e.Delta.Y : 0;
        if (delta == 0 || !IsNeeded) return false;
        Offset -= delta * WheelStep;
        return true;
    }
}

/// <summary>
/// Code line wrapper: gives the text its required width, shifts it by <see cref="HorizontalScroll.Offset"/>, and clips it at the edge.
/// </summary>
public sealed class ScrollClip : Decorator
{
    public static readonly StyledProperty<HorizontalScroll?> ScrollProperty =
        AvaloniaProperty.Register<ScrollClip, HorizontalScroll?>(nameof(Scroll));

    public static readonly StyledProperty<double> OffsetProperty =
        AvaloniaProperty.Register<ScrollClip, double>(nameof(Offset));

    static ScrollClip()
    {
        ClipToBoundsProperty.OverrideDefaultValue<ScrollClip>(true);
        AffectsArrange<ScrollClip>(OffsetProperty);
    }

    public HorizontalScroll? Scroll
    {
        get => GetValue(ScrollProperty);
        set => SetValue(ScrollProperty, value);
    }

    public double Offset
    {
        get => GetValue(OffsetProperty);
        set => SetValue(OffsetProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is null) return default;
        Child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        var width = double.IsInfinity(availableSize.Width) ? Child.DesiredSize.Width : Math.Min(Child.DesiredSize.Width, availableSize.Width);
        return new Size(width, Child.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child is null) return finalSize;
        var content = Child.DesiredSize.Width;
        Scroll?.Report(content, finalSize.Width);
        Child.Arrange(new Rect(-Offset, 0, Math.Max(content, finalSize.Width), finalSize.Height));
        return finalSize;
    }
}
