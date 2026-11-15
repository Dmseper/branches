using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

/// <summary>Design system: token-only colors, live accent and density changes, and persisted appearance settings.</summary>
public sealed class DesignTokenTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Branches.Design.Tests", Guid.NewGuid().ToString("N"));

    private static string AppSource()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Branches.sln"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("Branches.sln not found"), "src", "Branches.App");
    }

    // Color literal: quoted #RGB…#AARRGGBB or Color.Parse/FromRgb in code; named colors in brush attributes.
    private static readonly Regex ColorLiteral = new(
        @"""#[0-9A-Fa-f]{3,8}""|Color\.(Parse|FromRgb|FromArgb|FromUInt32)\(|(Foreground|Background|Stroke|Fill|BorderBrush)=""(White|Black|Red|Gray|Grey)""",
        RegexOptions.Compiled);

    [Fact]
    public void Views_UseOnlyDesignTokens_NoColorLiterals()
    {
        var root = AppSource();
        // Tokens live only here: Tokens.axaml, ThemePalette.cs, and accent presets in ThemeService.
        var allowed = new[] { Path.Combine("Styles", "Tokens.axaml"), Path.Combine("Styles", "ThemePalette.cs"), Path.Combine("Services", "ThemeService.cs") };
        var offenders = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".axaml", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) &&
                        !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .Where(f => !allowed.Any(a => f.EndsWith(a, StringComparison.Ordinal)))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (File: Path.GetRelativePath(root, f), Line: i + 1, Text: line)))
            .Where(l => ColorLiteral.IsMatch(l.Text))
            .Select(l => $"{l.File}:{l.Line}: {l.Text.Trim()}")
            .ToList();

        Assert.True(offenders.Count == 0, "Цвета вне токенов:\n" + string.Join('\n', offenders));
    }

    [Fact]
    public void Views_UseTypographyScale_NoRawFontSizes()
    {
        var root = AppSource();
        var raw = new Regex(@"FontSize=""\d", RegexOptions.Compiled);
        var offenders = Directory.EnumerateFiles(Path.Combine(root, "Views"), "*.axaml", SearchOption.AllDirectories)
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (File: Path.GetFileName(f), Line: i + 1, Text: line)))
            .Where(l => raw.IsMatch(l.Text))
            .Select(l => $"{l.File}:{l.Line}: {l.Text.Trim()}")
            .ToList();

        Assert.True(offenders.Count == 0, "Размер шрифта мимо шкалы (FontCaption…FontHeading):\n" + string.Join('\n', offenders));
    }

    [AvaloniaFact]
    public void Accent_RecolorsSharedBrushesInPlace()
    {
        try
        {
            ThemeService.ApplyAccent("teal");
            var teal = ThemeService.Accent("teal").Color;
            Assert.Equal(teal, ThemeService.ColorOf("AccentBrush"));
            Assert.Equal(teal, ThemeService.ColorOf("AccentFillBrush"));
            var selection = ThemeService.ColorOf("SelectionBrush")!.Value;
            Assert.Equal((teal.R, teal.G, teal.B), (selection.R, selection.G, selection.B));
            Assert.True(selection.A < 0x80, "выделение — полупрозрачный акцент");

            // An unknown accent falls back to the default.
            ThemeService.ApplyAccent("no-such-color");
            Assert.Equal("green", ThemeService.CurrentAccent);
        }
        finally
        {
            ThemeService.ApplyAccent(ThemeService.DefaultAccent);
        }
    }

    [AvaloniaFact]
    public void Density_AndMotion_ReplaceDynamicResources()
    {
        var app = Avalonia.Application.Current!;
        var motionBefore = ThemeService.MotionEnabled;
        try
        {
            ThemeService.ApplyMotion(reduce: false);
            Assert.True(ThemeService.MotionEnabled);
            ThemeService.ApplyDensity(compact: true);
            ThemeService.ApplyMotion(reduce: true);
            Assert.Equal(24d, app.Resources["RowHeight"]);
            Assert.Equal(28d, app.Resources["ControlHeight"]);
            Assert.Equal(TimeSpan.Zero, app.Resources["MotionBase"]);
            Assert.False(ThemeService.MotionEnabled);

            // The button picks up the compact height through DynamicResource.
            var window = new Avalonia.Controls.Window { Content = new Avalonia.Controls.Button { Content = "x" } };
            window.Show();
            Assert.Equal(28d, ((Avalonia.Controls.Button)window.Content!).MinHeight);
            ThemeService.ApplyDensity(compact: false);
            Assert.Equal(32d, ((Avalonia.Controls.Button)window.Content!).MinHeight);
            window.Close();
        }
        finally
        {
            ThemeService.ApplyDensity(compact: false);
            ThemeService.ApplyMotion(reduce: !motionBefore);
        }
    }

    private static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    private static double Contrast(Color a, Color b)
    {
        var (l1, l2) = (Luminance(a), Luminance(b));
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    /// <summary>WCAG: normal text ≥ 4.5:1, hints and section headings (heavier weight) ≥ 3:1 on all surfaces.</summary>
    [AvaloniaFact]
    public void TextTokens_HaveReadableContrast_OnAllSurfaces()
    {
        foreach (var surface in new[] { "BaseBrush", "SurfaceBrush", "ElevatedBrush", "InsetBrush" })
        {
            var background = ThemeService.ColorOf(surface)!.Value;
            Assert.True(Contrast(ThemeService.ColorOf("TextBrush")!.Value, background) >= 7, $"основной текст на {surface}");
            Assert.True(Contrast(ThemeService.ColorOf("SecondaryTextBrush")!.Value, background) >= 4.5, $"второстепенный текст на {surface}");
            Assert.True(Contrast(ThemeService.ColorOf("TertiaryTextBrush")!.Value, background) >= 3, $"подсказки на {surface}");
            Assert.True(Contrast(ThemeService.ColorOf("ErrorTextBrush")!.Value, background) >= 4.5, $"текст ошибки на {surface}");
        }
        // Text on an accent-filled button remains readable for every accent (light accents get dark text).
        foreach (var accent in ThemeService.Accents)
            Assert.True(Contrast(ThemeService.ForegroundOn(accent.Color), accent.Color) >= 3, $"текст на акценте {accent.Id}");
        try
        {
            ThemeService.ApplyAccent("orange");
            Assert.Equal(ThemeService.ForegroundOn(ThemeService.Accent("orange").Color), ThemeService.ColorOf("AccentForegroundBrush"));
            Assert.NotEqual(Colors.White, ThemeService.ColorOf("AccentForegroundBrush"));
        }
        finally
        {
            ThemeService.ApplyAccent(ThemeService.DefaultAccent);
        }
    }

    [AvaloniaFact]
    public void DangerConfirmation_HasRedButton_AndEnterDoesNotConfirm()
    {
        var safe = new Branches.App.Views.ConfirmDialog("t", "m", "OK");
        Assert.True(safe.FindControl<Avalonia.Controls.Button>("ConfirmButton")!.IsDefault);

        var danger = new Branches.App.Views.ConfirmDialog("Hard reset", "m", "Reset", danger: true);
        var confirm = danger.FindControl<Avalonia.Controls.Button>("ConfirmButton")!;
        Assert.True(danger.IsDanger);
        Assert.Contains("danger", confirm.Classes);
        Assert.False(confirm.IsDefault);
        Assert.True(danger.FindControl<Avalonia.Controls.Border>("DangerIcon")!.IsVisible);
    }

    [AvaloniaFact]
    public void Settings_ApplyAppearanceImmediately_AndSave()
    {
        var appearance = new AppearanceSettings();
        var saves = 0;
        var settings = new Branches.App.ViewModels.SettingsViewModel(
            new Branches.App.Ide.EditorService(() => new EditorSettings(), () => { }), new EditorSettings(), null);
        settings.AttachAppearance(appearance, () => saves++);
        Assert.Equal(0, saves);
        Assert.Equal("green", settings.SelectedAccent!.Id);
        try
        {
            settings.SelectedAccent = settings.Accents.Single(a => a.Id == "pink");
            settings.Compact = true;

            Assert.Equal("pink", appearance.Accent);
            Assert.True(appearance.Compact);
            Assert.Equal(ThemeService.Accent("pink").Color, ThemeService.ColorOf("AccentBrush"));
            Assert.Equal(24d, Avalonia.Application.Current!.Resources["RowHeight"]);
            Assert.Equal(2, saves);
        }
        finally
        {
            ThemeService.Apply(new AppearanceSettings());
        }
    }

    [Theory]
    [InlineData("Дмитрий Перепёлкин", "ДП")]
    [InlineData("Dmitry", "Dm")]
    [InlineData("boris.neasko", "BN")]
    [InlineData("", "?")]
    public void Avatar_Initials(string name, string expected) => Assert.Equal(expected, Branches.App.ViewModels.Avatars.Initials(name));

    [Fact]
    public async Task Appearance_AndLanguage_SurviveSaveAndLoad()
    {
        var path = Path.Combine(_root, "settings.json");
        var service = new JsonSettingsService(path);
        await service.SaveAsync(new AppSettings
        {
            Language = "de",
            Appearance = new AppearanceSettings { Accent = "orange", Compact = true, ReduceMotion = true }
        });

        var loaded = await service.LoadAsync();
        Assert.Equal("de", loaded.Language);
        Assert.Equal("orange", loaded.Appearance.Accent);
        Assert.True(loaded.Appearance.Compact);
        Assert.True(loaded.Appearance.ReduceMotion);

        var early = JsonSettingsService.ReadAppearance(path);
        Assert.Equal("orange", early.Accent);
        Assert.Equal("green", JsonSettingsService.ReadAppearance(Path.Combine(_root, "missing.json")).Accent);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
