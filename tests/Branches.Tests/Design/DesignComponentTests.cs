using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class DesignComponentTests
{
    public static IEnumerable<object[]> Variants => ThemeService.Accents.SelectMany(a => new[] { false, true }
        .SelectMany(compact => new[] { 1d, 1.25, 1.5, 2 }.Select(scale => new object[] { a.Id, compact, scale })));

    [AvaloniaTheory]
    [Trait("TestTier", "UiAudit")]
    [MemberData(nameof(Variants))]
    public void ComponentsKeepGeometryContrastAndFocusAcrossAllVariants(string accent, bool compact, double scale)
    {
        var primary = new Button { Content = "Primary action" }; primary.Classes.Add("primary");
        var danger = new Button { Content = "Danger action" }; danger.Classes.Add("danger");
        var ghost = new ToggleButton { Content = "Toggle", IsChecked = true }; ghost.Classes.Add("flat");
        Control[] controls = [primary, danger, ghost, new TextBox { Text = "Text" },
            new AutoCompleteBox { Text = "Autocomplete" }, new ComboBox { ItemsSource = new[] { "Selected" }, SelectedIndex = 0 },
            new CheckBox { Content = "Checkbox", IsChecked = true }, new RadioButton { Content = "Radio" }];
        var panel = new StackPanel(); foreach (var c in controls) panel.Children.Add(c);
        var window = new Window { Width = 360, Height = 420, Content = panel };
        try
        {
            ThemeService.Apply(new AppearanceSettings { Accent = accent, Compact = compact, ReduceMotion = true });
            window.SetRenderScaling(scale); window.Show(); DesignSystemTests.Settle(window);
            foreach (var control in controls.Take(6))
                Assert.True(control.Bounds.Height >= (compact ? 28 : 32), $"{control}: {control.Bounds}");
            CheckContrast(primary); CheckContrast(danger);
            var point = primary.TranslatePoint(new Point(primary.Bounds.Width / 2, primary.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point); DesignSystemTests.Settle(window); CheckContrast(primary);
            window.MouseDown(point, MouseButton.Left); DesignSystemTests.Settle(window); CheckContrast(primary);
            window.MouseUp(point, MouseButton.Left);
            var dangerPoint = danger.TranslatePoint(new Point(danger.Bounds.Width / 2, danger.Bounds.Height / 2), window)!.Value;
            window.MouseMove(dangerPoint); DesignSystemTests.Settle(window); CheckContrast(danger);
            window.MouseDown(dangerPoint, MouseButton.Left); DesignSystemTests.Settle(window); CheckContrast(danger);
            window.MouseUp(dangerPoint, MouseButton.Left);
            danger.Focus();
            primary.Focus(NavigationMethod.Tab); DesignSystemTests.Settle(window);
            var presenter = primary.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
            Assert.True(ThemeService.Contrast(((ISolidColorBrush)presenter.BorderBrush!).Color,
                ((ISolidColorBrush)presenter.Background!).Color) >= 3, "visible focus ring on primary fill");
            primary.IsEnabled = false; DesignSystemTests.Settle(window); Assert.False(primary.IsEffectivelyEnabled);
            DesignSnapshots.Save(window, "components", FormattableString.Invariant($"{accent}-{(compact ? "compact" : "normal")}-{scale}.png"));
        }
        finally { window.Close(); ThemeService.Apply(new AppearanceSettings { ReduceMotion = true }); }
    }

    private static void CheckContrast(Button button)
    {
        var presenter = button.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
        var foreground = presenter.GetValue(Avalonia.Controls.Documents.TextElement.ForegroundProperty);
        Assert.True(ThemeService.Contrast(((ISolidColorBrush)foreground!).Color,
            ((ISolidColorBrush)presenter.Background!).Color) >= 4.5, button.Content?.ToString());
    }
}
