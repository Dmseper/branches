using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

[Collection(nameof(LanguageCollection))]
public sealed class DesignMenuTests
{
    public static IEnumerable<object[]> Variants => new[] { "ru", "en", "de", "es", "zh" }
        .SelectMany(language => new[] { false, true }.Select(compact => new object[] { language, compact }));

    [AvaloniaTheory]
    [MemberData(nameof(Variants))]
    public async Task RepositoryPickerUsesTheSameSurfaceAndRowGeometryAsContextMenus(string language, bool compact)
    {
        var previousLanguage = L.Language;
        var vm = new MainWindowViewModel(new FakeGitService(), new MemorySettingsService(new AppSettings()));
        var window = new MainWindow(vm) { Width = 1024, Height = 640 };
        var referenceItem = new MenuItem { Header = "Reference" };
        var reference = new ContextMenu { ItemsSource = new Control[] { referenceItem, new Separator(), new MenuItem { Header = "Second" } } };
        try
        {
            L.SetLanguage(language);
            ThemeService.Apply(new AppearanceSettings { Compact = compact, ReduceMotion = true });
            window.Show();
            await vm.InitializeAsync();
            vm.Repositories.Add(new RepositoryItemViewModel("/preview/airlife"));
            vm.Repositories.Add(new RepositoryItemViewModel("/preview/rfs") { CurrentBranch = "master, RFS-1175" });
            vm.Repositories.Add(new RepositoryItemViewModel("/preview/branches") { CurrentBranch = "codex/strict-design-system" });
            DesignSystemTests.Settle(window);
            var button = window.FindControl<Button>("RepoButton")!;
            var list = window.FindControl<ListBox>("RepositoryList")!;
            button.Flyout!.ShowAt(button);
            DesignSystemTests.Settle(window);
            var presenter = list.GetVisualAncestors().OfType<FlyoutPresenter>().Single();
            SavePopup(list, $"repositories-{language}-{compact}.png");

            var elevated = ThemeService.ColorOf("ElevatedBrush")!.Value;
            var listColor = Assert.IsAssignableFrom<ISolidColorBrush>(list.Background).Color;
            Assert.True(listColor.A == 0 || listColor == elevated, $"Repository list adds a separate surface: {listColor}");
            Assert.Equal(elevated, Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Background).Color);

            reference.Open(button);
            DesignSystemTests.Settle(window);
            SavePopup(reference, $"context-{language}-{compact}.png");
            Assert.Equal(reference.Padding, presenter.Padding);
            var actions = window.FindControl<StackPanel>("RepoPanel")!.Children.OfType<Button>().ToArray();
            Assert.NotEmpty(actions);
            var header = referenceItem.GetVisualDescendants().OfType<ContentPresenter>().Single(c => c.Name == "PART_HeaderPresenter");
            var contextTextX = header.TranslatePoint(default, reference)!.Value.X;
            foreach (var action in actions)
            {
                // Compare identical glyphs: fallback CJK fonts can have taller metrics than Latin.
                referenceItem.Header = action.Content;
                DesignSystemTests.Settle(window);
                Assert.Equal(referenceItem.Bounds.Height, action.Bounds.Height, 1);
                var text = action.GetVisualDescendants().OfType<TextBlock>().First();
                Assert.Equal(contextTextX, text.TranslatePoint(default, presenter)!.Value.X, 1);
                Assert.True(text.DesiredSize.Width <= text.Bounds.Width + 0.1, $"Clipped menu action: {text.Text}");
            }
            var repository = list.GetVisualDescendants().OfType<ListBoxItem>().First();
            var title = repository.GetVisualDescendants().OfType<TextBlock>().First();
            Assert.Equal(contextTextX, title.TranslatePoint(default, presenter)!.Value.X, 1);
            Assert.True(repository.Bounds.Height >= title.Bounds.Height + 16 + (compact ? 4 : 8));
            reference.Close();
            button.Flyout.Hide();
        }
        finally
        {
            reference.Close(); window.Close();
            ThemeService.Apply(new AppearanceSettings { ReduceMotion = true });
            L.SetLanguage(previousLanguage);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ComboBoxDropdownUsesMenuRows(bool compact)
    {
        var combo = new ComboBox { ItemsSource = new[] { "One", "Two" }, Width = 240 };
        var window = new Window { Content = combo, Width = 400, Height = 200 };
        try
        {
            ThemeService.ApplyDensity(compact); window.Show(); DesignSystemTests.Settle(window);
            combo.IsDropDownOpen = true; DesignSystemTests.Settle(window);
            var item = Assert.IsType<ComboBoxItem>(combo.ContainerFromIndex(0));
            SavePopup(item, $"combo-{compact}.png");
            Assert.Equal(compact ? 24 : 28, item.Bounds.Height);
            Assert.Equal(new Thickness(12, compact ? 2 : 4), item.Padding);
            var popupBorder = item.GetVisualAncestors().OfType<Border>().Last();
            Assert.True(popupBorder.CornerRadius == new CornerRadius(10), string.Join(" / ",
                item.GetVisualAncestors().OfType<Border>().Select(b => $"{b.Name}: radius={b.CornerRadius}, padding={b.Padding}")));
        }
        finally { window.Close(); ThemeService.ApplyDensity(false); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletionDropdownUsesMenuSurfaceAndRows(bool compact)
    {
        var completion = new AutoCompleteBox { ItemsSource = new[] { "One", "Only" }, MinimumPrefixLength = 0,
            Text = "O", Width = 240 };
        var window = new Window { Content = completion, Width = 400, Height = 200 };
        try
        {
            ThemeService.ApplyDensity(compact); window.Show(); DesignSystemTests.Settle(window);
            completion.Focus(); completion.Text = "On";
            await Task.Delay(30); DesignSystemTests.Settle(window);
            completion.IsDropDownOpen = true; DesignSystemTests.Settle(window);
            var popup = completion.GetVisualDescendants().OfType<Popup>().Single();
            Assert.NotNull(popup.Child);
            var list = popup.Child.GetVisualDescendants().OfType<ListBox>().Prepend(popup.Child as ListBox).OfType<ListBox>().Single();
            SavePopup(list, $"completion-{compact}.png");
            var background = Assert.IsAssignableFrom<ISolidColorBrush>(list.Background).Color;
            Assert.True(background.A == 0 || background == ThemeService.ColorOf("ElevatedBrush"), $"Completion list surface: {background}");
            var surface = list.GetVisualAncestors().OfType<Border>().Last();
            Assert.True((surface.Background as ISolidColorBrush)?.Color == ThemeService.ColorOf("ElevatedBrush"),
                string.Join(" / ", list.GetVisualAncestors().OfType<Border>().Select(b => $"{b.Name}: background={b.Background}, radius={b.CornerRadius}, padding={b.Padding}")));
            var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
            Assert.Equal(new Thickness(12, compact ? 2 : 4), row.Padding);
            Assert.Equal(compact ? 24 : 28, row.Bounds.Height);
        }
        finally { window.Close(); ThemeService.ApplyDensity(false); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void BranchWidgetSharesMenuSurfaceInsetsAndDensity(bool compact)
    {
        var widget = new BranchWidget();
        var window = new Window { Content = widget, Width = 520, Height = 640 };
        try
        {
            ThemeService.ApplyDensity(compact);
            window.Show();
            var list = widget.FindControl<ListBox>("RootList")!;
            list.ItemsSource = new[] { new WidgetItem { Kind = WidgetItemKind.Action, Title = "Update Project…" },
                new WidgetItem { Kind = WidgetItemKind.Separator }, new WidgetItem { Kind = WidgetItemKind.Action, Title = "Push…" } };
            DesignSystemTests.Settle(window);
            var panel = widget.FindControl<Border>("RootPanel")!;
            Assert.Equal(ThemeService.ColorOf("ElevatedBrush"), Assert.IsAssignableFrom<ISolidColorBrush>(panel.Background).Color);
            var row = list.GetVisualDescendants().OfType<ListBoxItem>().First();
            Assert.Equal(compact ? 24 : 28, row.Bounds.Height);
            Assert.Equal(new Thickness(12, compact ? 2 : 4), row.Padding);
            var separator = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(1));
            Assert.Equal(9, separator.Bounds.Height);
        }
        finally { window.Close(); ThemeService.ApplyDensity(false); }
    }

    [AvaloniaFact]
    public void AccentChangesPreserveNeutralMenuHoverAndPressSurfaces()
    {
        try
        {
            foreach (var accent in ThemeService.Accents)
            {
                ThemeService.ApplyAccent(accent.Id);
                Assert.Equal(ThemeService.ColorOf("HoverBrush"), ThemeService.ColorOf("MenuFlyoutItemBackgroundPointerOver"));
                Assert.Equal(ThemeService.ColorOf("PressedBrush"), ThemeService.ColorOf("MenuFlyoutItemBackgroundPressed"));
            }
        }
        finally { ThemeService.ApplyAccent(ThemeService.DefaultAccent); }
    }

    private static void SavePopup(Control control, string name)
    {
        if (Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR") is not { } directory) return;
        directory = Path.Combine(directory, "menus"); Directory.CreateDirectory(directory);
#pragma warning disable CS0618
        using var frame = TopLevel.GetTopLevel(control)!.CaptureRenderedFrame();
#pragma warning restore CS0618
        Assert.NotNull(frame);
        frame.Save(Path.Combine(directory, name), new PngBitmapEncoderOptions());
    }
}
