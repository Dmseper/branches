using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Branches.App.ViewModels;

namespace Branches.App.Views.Controls;

public partial class ImagePreviewView : UserControl
{
    public static readonly DirectProperty<ImagePreviewView, double> BeforeWidthProperty =
        AvaloniaProperty.RegisterDirect<ImagePreviewView, double>(nameof(BeforeWidth), view => view.BeforeWidth);
    private double _beforeWidth;
    public double BeforeWidth { get => _beforeWidth; private set => SetAndRaise(BeforeWidthProperty, ref _beforeWidth, value); }

    public ImagePreviewView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => BeforeWidth = Math.Max(0, Bounds.Width / 2);
        AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
    }

    private void Fit_Click(object? sender, RoutedEventArgs e) { if (DataContext is ImagePreviewViewModel model) model.Zoom = 0; }
    private void ActualSize_Click(object? sender, RoutedEventArgs e) { if (DataContext is ImagePreviewViewModel model) model.Zoom = 1; }
    private void ZoomIn_Click(object? sender, RoutedEventArgs e) => ChangeZoom(1.25);
    private void ZoomOut_Click(object? sender, RoutedEventArgs e) => ChangeZoom(.8);
    private void ChangeZoom(double factor)
    {
        if (DataContext is not ImagePreviewViewModel model) return;
        var pane = AfterPane.Source?.Bitmap is not null ? AfterPane : BeforePane;
        var current = model.Zoom > 0 ? model.Zoom : pane.ActualScale;
        model.Zoom = Math.Clamp(current * factor, .01, 16);
    }
    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Delta.Y == 0) return;
        ChangeZoom(e.Delta.Y > 0 ? 1.25 : .8); e.Handled = true;
    }
}
