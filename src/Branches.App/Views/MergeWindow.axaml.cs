using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Branches.App.Localization;
using Branches.App.ViewModels;
using Branches.App.Views.Controls;

namespace Branches.App.Views;

/// <summary>
/// Three-way merge of a conflicted file: yours | result | theirs. F7 / Shift+F7 moves to the next or previous
/// unresolved conflict; Esc closes the window. Saving writes the file and marks it resolved.
/// </summary>
public partial class MergeWindow : Window
{
    private readonly MergeViewModel _viewModel = null!;

    public MergeWindow() : this(null!) { }

    public MergeWindow(MergeViewModel viewModel)
    {
        InitializeComponent();
        if (viewModel is null) return;
        _viewModel = viewModel;
        DataContext = viewModel;
        Title = L.T("merge.titleFor", viewModel.File);
        Opened += async (_, _) =>
        {
            await viewModel.LoadAsync();
            HScroll.Reset();
            GoTo(viewModel.NextConflict(-1));
        };
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerWheelChangedEvent, (_, e) => e.Handled |= HScroll.HandleWheel(e), RoutingStrategies.Tunnel);
    }

    /// <summary>Horizontal scrolling shared by all three columns.</summary>
    public HorizontalScroll HScroll { get; } = new();

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F7)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Previous_Click(this, e);
            else Next_Click(this, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && e.Source is not TextBox)
        {
            Close();
            e.Handled = true;
        }
    }

    private int CurrentIndex => RowsList.SelectedIndex;

    private void GoTo(MergeConflictViewModel? conflict)
    {
        if (conflict is null) return;
        RowsList.SelectedItem = conflict;
        RowsList.ScrollIntoView(conflict);
    }

    private void Next_Click(object? sender, RoutedEventArgs e) => GoTo(_viewModel.NextConflict(CurrentIndex));

    private void Previous_Click(object? sender, RoutedEventArgs e) => GoTo(_viewModel.PreviousConflict(CurrentIndex < 0 ? _viewModel.Rows.Count : CurrentIndex));

    private async void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (await _viewModel.SaveAsync()) Close(true);
    }

    private async void KeepOurs_Click(object? sender, RoutedEventArgs e)
    {
        if (await _viewModel.ResolveWithSideAsync(ours: true)) Close(true);
    }

    private async void TakeTheirs_Click(object? sender, RoutedEventArgs e)
    {
        if (await _viewModel.ResolveWithSideAsync(ours: false)) Close(true);
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close(false);
}
