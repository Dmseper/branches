using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

[Collection(nameof(LanguageCollection))]
public sealed class DesignSystemTests
{
    internal static void Settle(Window window)
    {
        for (var i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
    }

    [AvaloniaTheory]
    [InlineData(false, 32, 28, 40, 12, 24)]
    [InlineData(true, 28, 24, 36, 8, 20)]
    public void DensityDefinesACompleteConsistentScale(bool compact, double control, double row, double editable, double panel, double dialog)
    {
        try
        {
            ThemeService.ApplyDensity(compact);
            var app = Application.Current!;
            Assert.Equal(control, app.FindResource("IconButtonSize"));
            Assert.Equal(control, app.FindResource("SegmentHeight"));
            Assert.Equal(row, app.FindResource("RowHeight"));
            Assert.Equal(editable, app.FindResource("EditableRowHeight"));
            Assert.Equal(new Thickness(panel), app.FindResource("PanelPadding"));
            Assert.Equal(new Thickness(dialog), app.FindResource("DialogPadding"));
        }
        finally { ThemeService.ApplyDensity(false); }
    }

    [AvaloniaTheory]
    [InlineData(false, 32)]
    [InlineData(true, 28)]
    public void IconButtonPaddingFitsTheDeclaredSquare(bool compact, double size)
    {
        var icon = new Viewbox { Width = 16, Height = 16, Child = new Canvas { Width = 24, Height = 24 } };
        var button = new Button { Content = icon, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        button.Classes.Add("icon");
        var window = new Window { Content = button };
        try
        {
            ThemeService.ApplyDensity(compact); window.Show(); Settle(window);
            Assert.Equal(size, button.Bounds.Width); Assert.Equal(size, button.Bounds.Height);
        }
        finally { window.Close(); ThemeService.ApplyDensity(false); }
    }

    [AvaloniaFact]
    public void AllAccentAndDangerButtonLabelsMeetSmallTextContrast()
    {
        try
        {
            foreach (var accent in ThemeService.Accents)
            {
                ThemeService.ApplyAccent(accent.Id);
                foreach (var background in new[] { "AccentFillBrush", "AccentHoverBrush" })
                    Assert.True(ThemeService.Contrast(ThemeService.ColorOf("AccentForegroundBrush")!.Value,
                        ThemeService.ColorOf(background)!.Value) >= 4.5, $"{accent.Id}: {background}");
            }
            foreach (var background in new[] { "DangerBrush", "ErrorTextBrush" })
                Assert.True(ThemeService.Contrast(ThemeService.ColorOf("DangerForegroundBrush")!.Value,
                    ThemeService.ColorOf(background)!.Value) >= 4.5);
            foreach (var background in new[] { "BaseBrush", "SurfaceBrush", "ElevatedBrush", "InsetBrush" })
                Assert.True(ThemeService.Contrast(ThemeService.ColorOf("TertiaryTextBrush")!.Value,
                    ThemeService.ColorOf(background)!.Value) >= 4.5, background);
        }
        finally { ThemeService.ApplyAccent(ThemeService.DefaultAccent); }
    }

    [AvaloniaFact]
    public void EnterDefaultDoesNotChooseVisualVariant()
    {
        var button = new Button { Content = "Enter", IsDefault = true };
        var window = new Window { Content = button };
        try
        {
            ThemeService.ApplyAccent("green");
            window.Show(); Settle(window);
            Assert.NotEqual(ThemeService.ColorOf("AccentFillBrush"), (button.Background as ISolidColorBrush)?.Color);
            var confirmation = new ConfirmDialog("Title", "Message");
            Assert.Contains("primary", confirmation.FindControl<Button>("ConfirmButton")!.Classes);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void RebaseEditorsFitTheirRowsAndUpdateDensity(bool compact)
    {
        var model = new InteractiveRebaseViewModel([
            new HistoryCommit("12345678", "Message", "Message", "Author", DateTimeOffset.UnixEpoch, 1),
            new HistoryCommit("23456789", "Message 2", "Message 2", "Author", DateTimeOffset.UnixEpoch, 1)]);
        var window = new InteractiveRebaseDialog(model, "Prompt", "");
        try
        {
            ThemeService.ApplyDensity(compact);
            window.Show(); Settle(window);
            var editors = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            Assert.NotEmpty(editors);
            foreach (var editor in editors)
            {
                var row = editor.GetVisualAncestors().OfType<Grid>().First();
                Assert.True(editor.Bounds.Bottom <= row.Bounds.Height + 0.1, $"editor={editor.Bounds}, row={row.Bounds}");
                Assert.True(row.Bounds.Height >= (compact ? 36 : 40), row.Bounds.ToString());
                Assert.Equal(compact ? 36 : 40, editor.GetVisualAncestors().OfType<ListBoxItem>().First().Bounds.Height);
            }
            ThemeService.ApplyDensity(!compact); Settle(window);
            Assert.Equal(compact ? 32 : 28, editors[0].MinHeight);
            Assert.Equal(compact ? 40 : 36, editors[0].GetVisualAncestors().OfType<ListBoxItem>().First().Bounds.Height);
        }
        finally { window.Close(); ThemeService.ApplyDensity(false); }
    }

    [AvaloniaTheory]
    [InlineData(false, 32)]
    [InlineData(true, 28)]
    public void PreviewModeButtonUsesTheSameControlHeight(bool compact, double expected)
    {
        var selector = new PreviewWindowSelector { DataContext = new FileViewingSettings() };
        var window = new Window { Width = 360, Height = 100, Content = selector };
        try
        {
            ThemeService.ApplyDensity(compact); window.Show(); Settle(window);
            Assert.Equal(expected, selector.Bounds.Height);
            foreach (var button in selector.GetVisualDescendants().OfType<Button>())
                Assert.Equal(expected, button.Bounds.Height);
        }
        finally { window.Close(); ThemeService.ApplyDensity(false); }
    }

    [AvaloniaTheory]
    [InlineData("ru")]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("zh")]
    public void NarrowCommitPanelKeepsAllFooterActionsInsideThePanel(string language)
    {
        var previous = Branches.App.Localization.L.Language;
        Branches.App.Localization.L.SetLanguage(language);
        var panel = new CommitPanelView();
        var window = new Window { Width = 180, Height = 460, Content = panel };
        try
        {
            window.Show(); Settle(window);
            foreach (var name in new[] { "CommitButton", "CommitPushButton" })
            {
                var button = panel.FindControl<Button>(name)!;
                var point = button.TranslatePoint(default, panel)!.Value;
                Assert.True(point.X >= 0 && point.X + button.Bounds.Width <= panel.Bounds.Width + 0.1,
                    $"{language}/{name}: {point}, {button.Bounds}; panel {panel.Bounds}");
            }
        }
        finally { window.Close(); Branches.App.Localization.L.SetLanguage(previous); }
    }

    [AvaloniaFact]
    public void DialogFootersPlaceCancelBeforeTheExplicitPrimaryAction()
    {
        foreach (var name in DesignSurfaceTests.Names.Where(n => n.EndsWith("Dialog", StringComparison.Ordinal)))
        {
            var window = (Window)Activator.CreateInstance(typeof(MainWindow).Assembly.GetType("Branches.App.Views." + name)!)!;
            try
            {
                window.Show(); Settle(window);
                var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
                var cancel = buttons.FirstOrDefault(b => b.IsCancel);
                var primary = buttons.FirstOrDefault(b => b.Classes.Contains("primary"));
                Assert.NotNull(cancel); Assert.NotNull(primary);
                var c = cancel.TranslatePoint(default, window)!.Value;
                var p = primary.TranslatePoint(default, window)!.Value;
                Assert.True(c.Y < p.Y || c.X < p.X, name);
            }
            finally { window.Close(); }
        }
    }

    [AvaloniaFact]
    public void RepositoryAndAvatarLabelsKeepContrastForEveryPaletteColor()
    {
        foreach (var color in Branches.App.Styles.ThemePalette.Repositories)
        {
            var label = new TextBlock { Text = "AB" };
            var avatar = new Border { Child = label, Background = new SolidColorBrush(color) };
            avatar.Classes.Add("avatar");
            var window = new Window { Content = avatar };
            try
            {
                window.Show(); Settle(window);
                Assert.True(ThemeService.Contrast(((ISolidColorBrush)label.Foreground!).Color, color) >= 4.5, color.ToString());
            }
            finally { window.Close(); }
        }
    }

    [AvaloniaFact]
    public void MultiPushWrapsLongRepositoryAndBranchNames()
    {
        var name = new string('R', 100);
        var entry = new PushEntry("/repo", name, new SolidColorBrush(ThemeService.Accent("green").Color),
            new BranchInfo(new string('b', 100), BranchKind.Local), new PushPreview(["origin"], null, null, [], false));
        var window = new MultiPushDialog([entry]) { Width = 520, Height = 380 };
        try
        {
            window.Show(); Settle(window);
            var text = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text?.StartsWith(name, StringComparison.Ordinal) == true);
            Assert.True(text.Bounds.Width <= window.ClientSize.Width - 80, text.Bounds.ToString());
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("ru")]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("zh")]
    public void PreviewModeMenuLabelsFitWithoutClipping(string language)
    {
        var previous = Branches.App.Localization.L.Language;
        Branches.App.Localization.L.SetLanguage(language);
        var selector = new PreviewWindowSelector { DataContext = new FileViewingSettings() };
        var window = new Window { Width = 146, Height = 80, Content = selector };
        try
        {
            window.Show(); Settle(window);
            var button = selector.FindControl<Button>("ModeButton")!;
            button.Flyout!.ShowAt(button);
            Settle(window);
            var menu = Assert.IsType<MenuFlyout>(button.Flyout);
            foreach (var item in menu.Items.OfType<MenuItem>())
            {
                var text = item.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == item.Header?.ToString());
                Assert.True(text.DesiredSize.Width <= text.Bounds.Width + 0.1,
                    $"{language}: {text.Text}, intrinsic {text.DesiredSize.Width}, available {text.Bounds.Width}");
            }
            if (Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR") is { } directory)
            {
                System.IO.Directory.CreateDirectory(directory);
#pragma warning disable CS0618
                using var frame = TopLevel.GetTopLevel(menu.Items.OfType<MenuItem>().First())!.CaptureRenderedFrame();
#pragma warning restore CS0618
                Assert.NotNull(frame);
                frame.Save(Path.Combine(directory, $"preview-mode-menu-{language}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
            button.Flyout.Hide();
        }
        finally { window.Close(); Branches.App.Localization.L.SetLanguage(previous); }
    }

    [AvaloniaFact]
    public void SyntaxTextMeetsContrastOnDiffMergeAndChangedWordBackgrounds()
    {
        var palette = typeof(Branches.App.Styles.ThemePalette);
        var foregrounds = palette.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.Name.StartsWith("Syntax", StringComparison.Ordinal)).Select(f => (f.Name, Color: (Color)f.GetValue(null)!)).ToArray();
        var backgrounds = new[] { "SurfaceBrush", "DiffAddedBrush", "DiffRemovedBrush", "MergeOursBrush", "MergeTheirsBrush", "MergeUnresolvedBrush" }
            .Select(key => (Name: key, Color: ThemeService.ColorOf(key)!.Value)).ToList();
        backgrounds.Add(("WordAdded", Branches.App.Styles.ThemePalette.WordAdded));
        backgrounds.Add(("WordRemoved", Branches.App.Styles.ThemePalette.WordRemoved));
        foreach (var foreground in foregrounds)
        foreach (var background in backgrounds)
            Assert.True(ThemeService.Contrast(foreground.Color, background.Color) >= 4.5, $"{foreground.Name} on {background.Name}");
    }

    [AvaloniaFact]
    public void CheckedAndIndeterminateGlyphsKeepContrastOnEveryAccent()
    {
        try
        {
            foreach (var accent in ThemeService.Accents)
            {
                ThemeService.ApplyAccent(accent.Id);
                foreach (var state in new[] { "Checked", "Indeterminate" })
                foreach (var interaction in new[] { "", "PointerOver", "Pressed" })
                {
                    var foreground = ThemeService.ColorOf("CheckBoxCheckGlyphForeground" + state + interaction)!.Value;
                    var background = ThemeService.ColorOf("CheckBoxCheckBackgroundFill" + state + interaction)!.Value;
                    Assert.True(ThemeService.Contrast(foreground, background) >= 3, $"{accent.Id}/{state}/{interaction}");
                }
            }
        }
        finally { ThemeService.ApplyAccent(ThemeService.DefaultAccent); }
    }
}
