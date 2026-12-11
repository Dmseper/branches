using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Branches.App.ViewModels;
using Branches.App.Views.Controls;

namespace Branches.App.Views;

/// <summary>Shared file preview with an inline editor for the working copy in the main workspace.</summary>
public partial class FileContentView : UserControl
{
    public static readonly StyledProperty<bool> CanOpenNewWindowProperty =
        AvaloniaProperty.Register<FileContentView, bool>(nameof(CanOpenNewWindow));
    public bool CanOpenNewWindow { get => GetValue(CanOpenNewWindowProperty); set => SetValue(CanOpenNewWindowProperty, value); }
    public event Action? OpenInNewWindowRequested;
    public HorizontalScroll HScroll { get; } = new();
    private FileViewViewModel? _model;

    public FileContentView()
    {
        InitializeComponent();
        InitializeTextSelection();
        InitializeWorkingEditor();
        DataContextChanged += (_, _) =>
        {
            _annotationFlyout?.Hide();
            _editorInput.Reset();
            if (_model is not null) _model.Rows.CollectionChanged -= RowsChanged;
            _model = DataContext as FileViewViewModel;
            if (_model is not null) _model.Rows.CollectionChanged += RowsChanged;
            ResetScroll();
        };
        AddHandler(PointerWheelChangedEvent, (_, e) => e.Handled |= _model is { IsImage: false } && HScroll.HandleWheel(e),
            Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void OpenInIde_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => _model?.OpenInIde();
    private void OpenInNewWindow_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => OpenInNewWindowRequested?.Invoke();
    private void RowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Reset) return;
        _annotationFlyout?.Hide();
        if (_model?.IsEditing != true) HScroll.Reset();
    }
    public void ResetScroll()
    {
        HScroll.Reset();
        foreach (var scroll in this.GetVisualDescendants().OfType<ScrollViewer>()) scroll.Offset = default;
    }

    internal void ScrollToSelectedLine()
    {
        if (_model?.SelectedRow is not { } row) return;
        LinesList.ScrollIntoView(row);
        if (_model.CanEditWorkingFile) _editorInput.MoveToLine(row.Number);
    }
}
