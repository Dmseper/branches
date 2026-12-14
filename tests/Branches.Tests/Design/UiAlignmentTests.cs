using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Branches.App.Localization;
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
        var git = new FakeGitService
        {
            StateFor = path => FakeGitService.DefaultState(path) with
            {
                Branches = [new("main", BranchKind.Local, true, "origin/main", Behind: 12),
                    new("topic", BranchKind.Local, false, "origin/topic", Behind: 7)]
            }
        };
        var vm = new MainWindowViewModel(git, new MemorySettingsService(new AppSettings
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
            var logCard = window.FindControl<Border>("LogCard")!;
            Close(branches.TranslatePoint(default, cards)!.Value.Y, logCard.TranslatePoint(default, cards)!.Value.Y, "card top");
            Close(branches.Bounds.Bottom, details.Bounds.Bottom, "card bottom");
            Assert.True(logCard.Bounds.Width >= (width == 760 ? 328 : 330) - 1 / scale, $"log width: {logCard.Bounds.Width}");
            Assert.True(details.TranslatePoint(new Point(details.Bounds.Width, 0), cards)!.Value.X <= cards.Bounds.Width + 1 / scale,
                "details card extends beyond client area");
            DesignSnapshots.Save(window, "alignment", FormattableString.Invariant($"shell-{compact}-{width}-{scale}.png"));
            var update = window.FindControl<Button>("UpdateButton")!;
            var push = window.FindControl<Button>("PushButton")!;
            Assert.Contains(push.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Push" && text.IsEffectivelyVisible);
            var count = Assert.Single(update.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "12");
            Assert.True(count.IsEffectivelyVisible);
            Assert.True(update.TranslatePoint(default, title)!.Value.X > title.Bounds.Width / 2);
            Close(repo.TranslatePoint(default, title)!.Value.Y, push.TranslatePoint(default, title)!.Value.Y, "one toolbar row");
            git.StateFor = path => FakeGitService.DefaultState(path);
            await vm.RefreshSilentAsync();
            DesignSystemTests.Settle(window);
            Assert.False(count.IsEffectivelyVisible);
        }
        finally { window.Close(); ThemeService.Apply(new AppearanceSettings { ReduceMotion = true }); }
    }

    [AvaloniaTheory]
    [InlineData(false, 760, 480, 1)]
    [InlineData(true, 760, 480, 1)]
    [InlineData(false, 1360, 780, 1.25)]
    [InlineData(true, 1024, 640, 1.5)]
    [InlineData(false, 1360, 780, 2)]
    [InlineData(true, 1360, 780, 2)]
    public async Task QuestionWorkspaceAlignsItsHeadingTabsRowsAndTerminal(bool compact, int width, int height, double scale)
    {
        ThemeService.Apply(new AppearanceSettings { Compact = compact, ReduceMotion = true });
        var history = new QuestionHistoryViewModel();
        var location = new QuestionLocation("src/config.txt", L.T("image.workingCopy"), "12-15");
        history.Add(new QuestionItem("project", [location], "first line\nsecond line") { Question = "Где задаётся это значение?" }, createNew: true);
        history.Current!.Name = "Список вопросов с длинным названием для проверки узкой панели";
        history.Add(new QuestionItem("project", [location], "archived"), createNew: true);
        Assert.True(history.SetArchived(history.Current!, archived: true));
        history.ListTab = 0;
        var vm = new MainWindowViewModel(new FakeGitService(), new MemorySettingsService(new AppSettings
        { Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath }));
        var window = new MainWindow(vm, history) { Width = width, Height = height };
        window.SetRenderScaling(scale);
        try
        {
            window.Show();
            await vm.InitializeAsync();
            vm.ToggleLeftPanel(LeftPanelMode.Questions);
            vm.Terminal.NewTab(folder: Path.GetTempPath());
            DesignSystemTests.Settle(window);

            var navigation = window.FindControl<Grid>("QuestionsNavigation")!;
            var heading = navigation.Children.OfType<TextBlock>().Single();
            var tabs = window.FindControl<TabStrip>("QuestionListTabs")!;
            var firstTab = tabs.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == L.T("questions.active"));
            var lists = window.FindControl<ListBox>("QuestionLists")!;
            var row = Assert.IsType<ListBoxItem>(lists.ContainerFromIndex(0));
            var rowIcon = row.GetVisualDescendants().OfType<Viewbox>().First();
            var editor = window.FindControl<QuestionsPanel>("QuestionsEditor")!;
            var editorTitle = editor.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => text.IsEffectivelyVisible && text.Text == L.T("questions.title"));
            var sidebar = window.FindControl<Border>("BranchesPanel")!;
            var workspace = window.FindControl<Border>("QuestionsWorkspace")!;
            var terminal = window.FindControl<TerminalPanel>("TerminalPanelView")!;
            var tolerance = 1 / scale;
            Aligned(At(heading).X, At(firstTab).X, "heading and tab leading edge");
            Aligned(At(heading).X, At(rowIcon).X, "heading and row icon box leading edge");
            Aligned(At(heading).Y, At(editorTitle).Y, "sidebar and editor headings");
            Aligned(4, At(tabs).Y - Bottom(heading), "heading to tabs gap");
            Aligned(4, At(row).Y - Bottom(tabs), "tabs to first row gap");
            Aligned(Bottom(sidebar), Bottom(workspace), "top cards bottom edge");
            Aligned(At(sidebar).X, At(terminal).X, "sidebar and terminal leading edge");
            Aligned(Right(workspace), Right(terminal), "workspace and terminal trailing edge");
            DesignSnapshots.Save(window, "questions", FormattableString.Invariant($"aligned-empty-{compact}-{width}-{scale}.png"));

            lists.SelectedItem = Assert.Single(history.Lists);
            DesignSystemTests.Settle(window);
            var copy = editor.FindControl<Button>("CopyMarkdownButton")!;
            Assert.True(copy.IsEffectivelyVisible);
            var scroll = editor.FindControl<ScrollViewer>("QuestionScroll")!;
            var title = editor.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => text.IsEffectivelyVisible && text.Text == history.Current!.Name);
            Aligned(At(title).X, At(scroll).X, "editor title and question cards leading edge");
            Aligned(8, At(scroll).Y - Bottom(title), "title to question cards gap");
            Assert.True(scroll.Bounds.Height >= 150, "the terminal leaves too little room for question cards");
            Assert.True(At(copy).Y >= Bottom(scroll) && Bottom(copy) < Bottom(workspace), "export overlaps the cards or leaves the editor");
            DesignSnapshots.Save(window, "questions", FormattableString.Invariant($"aligned-list-{compact}-{width}-{scale}.png"));

            vm.ToggleLeftPanel(LeftPanelMode.Branches);
            window.FindControl<Button>("QuestionsToolButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            DesignSystemTests.Settle(window);
            var preview = window.FindControl<QuestionsPanel>("MainQuestions")!;
            var picker = preview.FindControl<ComboBox>("QuestionListPicker")!;
            var previewTabs = preview.FindControl<TabStrip>("QuestionPickerTabs")!;
            var previewTab = previewTabs.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == L.T("questions.active"));
            var previewName = picker.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => text.IsEffectivelyVisible && text.Text == history.Current!.Name);
            var previewScroll = preview.FindControl<ScrollViewer>("QuestionScroll")!;
            Aligned(At(previewName).X, At(previewTab).X, "picker and tab leading edge");
            Aligned(4, At(previewTabs).Y - Bottom(picker), "picker to tabs gap");
            Aligned(8, At(previewScroll).Y - Bottom(previewTabs), "tabs to preview cards gap");
            var log = window.FindControl<Border>("LogCard")!;
            var details = window.FindControl<Border>("DetailsPanel")!;
            Assert.True(log.Bounds.Width >= 240, "the preview squeezes the commit log");
            var search = window.CommitLogContent.FindControl<TextBox>("LogSearchBox")!;
            var filter = window.CommitLogContent.FindControl<Button>("FiltersButton")!;
            Assert.True(At(search).X >= At(log).X && Right(search) <= At(filter).X && Right(filter) <= Right(log), "log toolbar controls overflow or overlap");
            Assert.Equal(width == 1360, details.IsEffectivelyVisible);
            Assert.True(vm.DetailsPanelVisible);
            DesignSnapshots.Save(window, "questions", FormattableString.Invariant($"aligned-preview-{compact}-{width}-{scale}.png"));
            preview.Hide();
            DesignSystemTests.Settle(window);
            Assert.True(details.IsEffectivelyVisible);

            Point At(Control control) => control.TranslatePoint(default, window)!.Value;
            double Bottom(Control control) => At(control).Y + control.Bounds.Height;
            double Right(Control control) => At(control).X + control.Bounds.Width;
            void Aligned(double a, double b, string detail) =>
                Assert.True(Math.Abs(a - b) <= tolerance, $"{detail}: expected {a}, actual {b}");
        }
        finally
        {
            vm.Terminal.CloseAll();
            window.Close();
            ThemeService.Apply(new AppearanceSettings { ReduceMotion = true });
        }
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
