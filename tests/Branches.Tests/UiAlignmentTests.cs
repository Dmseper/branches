using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

[Collection(nameof(LanguageCollection))]
public sealed class UiAlignmentTests
{
    private static void Close(double expected, double actual, string detail) =>
        Assert.True(Math.Abs(expected - actual) <= .1, $"{detail}: expected {expected}, actual {actual}");

    [AvaloniaTheory]
    [InlineData(false, 760, 480, 1)]
    [InlineData(true, 760, 480, 1)]
    [InlineData(false, 1360, 780, 1.25)]
    [InlineData(true, 1360, 780, 1.25)]
    [InlineData(false, 1024, 640, 1.5)]
    [InlineData(true, 1024, 640, 1.5)]
    [InlineData(false, 1360, 780, 2)]
    [InlineData(true, 1360, 780, 2)]
    public async Task RepositoryAndRailShareLeadingEdgeAndIconAxis(bool compact, int width, int height, double scale)
    {
        ThemeService.Apply(new AppearanceSettings { Compact = compact, ReduceMotion = true });
        var vm = new MainWindowViewModel(new FakeGitService(), new MemorySettingsService(new AppSettings
        { Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath }));
        var window = new MainWindow(vm) { Width = width, Height = height };
        window.SetRenderScaling(scale);
        try
        {
            window.Show(); await vm.InitializeAsync(); DesignSystemTests.Settle(window);
            var repo = window.FindControl<Button>("RepoButton")!;
            var rail = window.FindControl<ToggleButton>("CommitToolButton")!;
            var title = window.FindControl<Border>("TitleBar")!;
            // macOS reserves space for native caption controls on the left.
            var captionInset = Math.Max(0, title.Padding.Left - ((Thickness)Application.Current!.FindResource("InputPadding")!).Left);
            Close(repo.TranslatePoint(default, window)!.Value.X - captionInset,
                rail.TranslatePoint(default, window)!.Value.X, "navigation leading edge");
            var repoIcon = ((StackPanel)repo.Content!).Children.OfType<Viewbox>().First();
            var railIcon = (Viewbox)rail.Content!;
            Close(repoIcon.TranslatePoint(new Point(repoIcon.Bounds.Width / 2, 0), window)!.Value.X - captionInset,
                railIcon.TranslatePoint(new Point(railIcon.Bounds.Width / 2, 0), window)!.Value.X, "navigation icon axis");
            var cards = window.FindControl<Grid>("ContentGrid")!;
            var branches = window.FindControl<Border>("BranchesPanel")!;
            var details = window.FindControl<Border>("DetailsPanel")!;
            var log = window.FindControl<Grid>("LogPanel")!;
            Close(branches.TranslatePoint(default, cards)!.Value.Y, ((Control)log.Parent!).TranslatePoint(default, cards)!.Value.Y, "card top");
            Close(branches.Bounds.Bottom, details.Bounds.Bottom, "card bottom");
            var logCard = (Control)log.Parent!;
            Assert.True(logCard.Bounds.Width >= (width == 760 ? 328 : 330) - 1 / scale, $"log width: {logCard.Bounds.Width}");
            Assert.True(details.TranslatePoint(new Point(details.Bounds.Width, 0), cards)!.Value.X <= cards.Bounds.Width + 1 / scale,
                "details card extends beyond client area");
            DesignSnapshots.Save(window, "alignment", FormattableString.Invariant($"shell-{compact}-{width}-{scale}.png"));
        }
        finally { window.Close(); ThemeService.Apply(new AppearanceSettings { ReduceMotion = true }); }
    }

    [AvaloniaTheory]
    [InlineData(false, 180)]
    [InlineData(true, 180)]
    [InlineData(false, 400)]
    [InlineData(true, 400)]
    public void MessageHistoryLivesInsideTheEditorAndRestoresMultilineText(bool compact, int width)
    {
        ThemeService.Apply(new AppearanceSettings { Compact = compact, ReduceMotion = true });
        var model = new CommitPanelViewModel(new FakeGitService(), () => []);
        var panel = new CommitPanelView { DataContext = model };
        var window = new Window { Width = width, Height = 400, Content = panel };
        try
        {
            window.Show(); DesignSystemTests.Settle(window);
            var button = panel.FindControl<Button>("HistoryButton")!;
            var editor = panel.FindControl<TextBox>("MessageBox")!;
            Assert.False(button.IsVisible);
            var editorWidth = editor.Bounds.Width;
            DesignSnapshots.Save(window, "alignment", $"history-empty-{compact}-{width}.png");
            const string message = "feat: catalog filters\n\nFilter by price and availability.";
            model.Message = message; model.Committed();
            DesignSystemTests.Settle(window);
            Assert.True(button.IsEffectivelyVisible);
            Close(editorWidth, editor.Bounds.Width, "editor width after adding history");
            var p = button.TranslatePoint(default, editor)!.Value;
            Assert.True(p.X > editor.Bounds.Width / 2 && p.Y >= 0 && p.Y < editor.Bounds.Height / 2);
            Assert.True(p.X + button.Bounds.Width <= editor.Bounds.Width && p.Y + button.Bounds.Height <= editor.Bounds.Height);
            var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().Single();
            var textRight = presenter.TranslatePoint(new Point(presenter.Bounds.Width, 0), editor)!.Value.X;
            Assert.True(textRight <= p.X, $"text overlaps history: {textRight} > {p.X}");
            DesignSnapshots.Save(window, "alignment", $"history-populated-{compact}-{width}.png");
            var menu = Assert.IsType<MenuFlyout>(button.Flyout);
            menu.ShowAt(button); DesignSystemTests.Settle(window);
            var item = Assert.IsType<MenuItem>(Assert.Single(menu.Items));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(message, model.Message);
            menu.Hide(); model.RecentMessages.Clear(); DesignSystemTests.Settle(window);
            Assert.False(button.IsVisible);
        }
        finally { window.Close(); ThemeService.Apply(new AppearanceSettings { ReduceMotion = true }); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void BranchDialogFieldsAndFooterShareTheContentEdges(bool compact)
    {
        ThemeService.Apply(new AppearanceSettings { Compact = compact, ReduceMotion = true });
        var dialog = new BranchInputDialog("Branch", "Branch name", "Create", showCheckout: true);
        try
        {
            dialog.Show(); DesignSystemTests.Settle(dialog);
            var prompt = dialog.FindControl<TextBlock>("PromptText")!;
            var input = dialog.FindControl<TextBox>("InputBox")!;
            var check = dialog.FindControl<CheckBox>("CheckoutBox")!;
            var accept = dialog.FindControl<Button>("AcceptButton")!;
            Close(prompt.TranslatePoint(default, dialog)!.Value.X, input.TranslatePoint(default, dialog)!.Value.X, "field left edge");
            Close(input.TranslatePoint(default, dialog)!.Value.X, check.TranslatePoint(default, dialog)!.Value.X, "checkbox left edge");
            Close(input.TranslatePoint(new Point(input.Bounds.Width, 0), dialog)!.Value.X,
                accept.TranslatePoint(new Point(accept.Bounds.Width, 0), dialog)!.Value.X, "footer right edge");
            DesignSnapshots.Save(dialog, "alignment", $"branch-dialog-{compact}.png");
        }
        finally { dialog.Close(); ThemeService.Apply(new AppearanceSettings { ReduceMotion = true }); }
    }

    [AvaloniaFact]
    public void ComparisonSplittersUseTheSameHitAreaAsOtherPanels()
    {
        var window = new CompareWindow();
        try
        {
            window.Show(); DesignSystemTests.Settle(window);
            var splitters = window.GetVisualDescendants().OfType<GridSplitter>().ToList();
            Assert.Equal(2, splitters.Count);
            var size = (double)Application.Current!.FindResource("SplitterSize")!;
            foreach (var splitter in splitters)
            {
                Close(size, splitter.ResizeDirection == GridResizeDirection.Rows ? splitter.Bounds.Height : splitter.Bounds.Width,
                    "splitter hit area");
                var grid = (Grid)splitter.Parent!;
                Close(size, splitter.ResizeDirection == GridResizeDirection.Rows
                    ? grid.RowDefinitions[Grid.GetRow(splitter)].ActualHeight
                    : grid.ColumnDefinitions[Grid.GetColumn(splitter)].ActualWidth, "splitter track");
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false, "")]
    [InlineData(true, "")]
    [InlineData(false, "primary")]
    [InlineData(true, "primary")]
    [InlineData(false, "danger")]
    [InlineData(true, "danger")]
    public void KeyboardFocusDoesNotMoveButtonsOrTheirNeighbours(bool compact, string variant)
    {
        ThemeService.Apply(new AppearanceSettings { Compact = compact, ReduceMotion = true });
        var button = new Button { Content = "Commit and Push" };
        if (variant.Length > 0) button.Classes.Add(variant);
        var next = new Button { Content = "Cancel" };
        var window = new Window { Content = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Children = { button, next } } };
        try
        {
            window.Show(); DesignSystemTests.Settle(window);
            next.Focus(NavigationMethod.Tab); DesignSystemTests.Settle(window);
            var before = button.Bounds;
            var neighbour = next.Bounds;
            button.Focus(NavigationMethod.Tab); DesignSystemTests.Settle(window);
            Close(before.Width, button.Bounds.Width, "focused button width");
            Close(before.Height, button.Bounds.Height, "focused button height");
            Close(neighbour.X, next.Bounds.X, "neighbour x");
            DesignSnapshots.Save(window, "alignment", $"focus-{compact}-{variant}.png");
        }
        finally { window.Close(); ThemeService.Apply(new AppearanceSettings { ReduceMotion = true }); }
    }
}
