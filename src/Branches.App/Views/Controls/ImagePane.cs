using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Branches.App.Services;
using Branches.App.Styles;

namespace Branches.App.Views.Controls;

/// <summary>Image viewport with a checkerboard painted at viewport resolution, independent of image zoom.</summary>
public sealed class ImagePane : UserControl
{
    public static readonly StyledProperty<ImagePreview?> SourceProperty = AvaloniaProperty.Register<ImagePane, ImagePreview?>(nameof(Source));
    public static readonly StyledProperty<double> ZoomProperty = AvaloniaProperty.Register<ImagePane, double>(nameof(Zoom));
    public ImagePreview? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    /// <summary>Zero means fit; one means one image pixel per device-independent unit.</summary>
    public double Zoom { get => GetValue(ZoomProperty); set => SetValue(ZoomProperty, value); }
    public double ActualScale { get; private set; } = 1;
    public double DisplayWidth => _image.Width;
    private readonly TextBlock _path = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _metadata = new() { TextTrimming = TextTrimming.CharacterEllipsis, Opacity = .7 };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        Margin = DesignResources.Get<Thickness>("InsetPage"), MaxWidth = DesignResources.Get<double>("ImageMessageMaxWidth") };
    private readonly Image _image = new() { Stretch = Stretch.Fill,
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

    static ImagePane()
    {
        SourceProperty.Changed.AddClassHandler<ImagePane>((view, _) => view.UpdateSource());
        ZoomProperty.Changed.AddClassHandler<ImagePane>((view, _) => view.UpdateScale());
    }

    public ImagePane()
    {
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        var header = new StackPanel { Margin = DesignResources.Get<Thickness>("ImageMetadataPadding"), Spacing = DesignResources.Get<double>("GapSmall"), Children = { _path, _metadata } };
        root.Children.Add(header);
        var viewport = new Grid { ClipToBounds = true };
        Grid.SetRow(viewport, 1); root.Children.Add(viewport);
        viewport.Children.Add(new Checkerboard());
        _scroll.Content = _image; viewport.Children.Add(_scroll); viewport.Children.Add(_message);
        _scroll.SizeChanged += (_, _) => UpdateScale();
        Content = root;
        UpdateSource();
    }

    private void UpdateSource()
    {
        _image.Source = Source?.Bitmap;
        _path.Text = Source?.Path ?? "";
        _metadata.Text = Source is { } source ? string.Join(" · ", new[] { source.Revision, source.Metadata }.Where(x => x.Length > 0)) : "";
        _message.Text = Source?.Message;
        _image.IsVisible = Source?.Bitmap is not null;
        _message.IsVisible = Source?.Message is not null;
        _scroll.Offset = default;
        UpdateScale();
    }

    private void UpdateScale()
    {
        if (Source is not { Width: > 0, Height: > 0 } image) return;
        // Reserve scroll-bar space to avoid fit/overflow layout oscillation.
        var availableWidth = Math.Max(1, _scroll.Bounds.Width - 20);
        var availableHeight = Math.Max(1, _scroll.Bounds.Height - 20);
        ActualScale = Zoom > 0 ? Zoom : Math.Min(1, Math.Min(availableWidth / image.Width, availableHeight / image.Height));
        _image.Width = image.Width * ActualScale;
        _image.Height = image.Height * ActualScale;
        if (Zoom == 0) _scroll.Offset = default;
    }

    private sealed class Checkerboard : Control
    {
        private readonly IBrush _light = DesignResources.Get<IBrush>("ImageCheckerLightBrush");
        private readonly IBrush _dark = DesignResources.Get<IBrush>("ImageCheckerDarkBrush");
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            context.FillRectangle(_light, new Rect(Bounds.Size));
            var tile = (int)DesignResources.Get<double>("ImageCheckerSize");
            for (var y = 0; y < Bounds.Height; y += tile)
                for (var x = 0; x < Bounds.Width; x += tile)
                    if ((x / tile + y / tile) % 2 == 0)
                        context.FillRectangle(_dark, new Rect(x, y, Math.Min(tile, Bounds.Width - x), Math.Min(tile, Bounds.Height - y)));
        }
    }
}
