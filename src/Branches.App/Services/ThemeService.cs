using Avalonia;
using Avalonia.Media;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Branches.App.Models;

namespace Branches.App.Services;

/// <summary>An accent color available in Settings.</summary>
public sealed record AccentPreset(string Id, Color Color);

/// <summary>
/// Applies appearance settings immediately. Recolors accent brushes from Tokens.axaml in place because
/// StaticResource references across windows hold them; replaces density sizes and animation durations in application resources,
/// which are referenced through DynamicResource.
/// </summary>
public static class ThemeService
{
    public const string DefaultAccent = "green";

    public static IReadOnlyList<AccentPreset> Accents { get; } =
    [
        new("green", Color.Parse("#00DC82")),
        new("blue", Color.Parse("#3794FF")),
        new("teal", Color.Parse("#22B3A6")),
        new("indigo", Color.Parse("#7C6CF2")),
        new("orange", Color.Parse("#F2994A")),
        new("pink", Color.Parse("#E85D9E"))
    ];

    // Brushes matching the accent itself, its light variant, muted background, and text color.
    private static readonly string[] SolidKeys = ["AccentBrush", "AccentFillBrush", "FocusBrush", "TextControlBorderBrushFocused", "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundFillCheckedPressed", "CheckBoxCheckBackgroundFillIndeterminate", "CheckBoxCheckBackgroundFillIndeterminatePressed"];
    private static readonly string[] HoverKeys = ["AccentHoverBrush", "CheckBoxCheckBackgroundFillCheckedPointerOver", "CheckBoxCheckBackgroundFillIndeterminatePointerOver"];
    private static readonly string[] MutedKeys =
    [
        "AccentMutedBrush", "SelectionBrush",
        "ComboBoxItemBackgroundSelected", "ComboBoxItemBackgroundSelectedPointerOver", "TextControlSelectionHighlightColor"
    ];
    private static readonly string[] TextKeys = ["AccentTextBrush"];

    public static string CurrentAccent { get; private set; } = DefaultAccent;
    public static bool Compact { get; private set; }
    public static bool ReduceMotion { get; private set; }

    private static IStyle? _motion;

    /// <summary>Initializes the theme once at startup; loads animation styles as a separate object so they can be disabled.</summary>
    public static void Prepare(Application app)
    {
        // Load animations from code rather than App.axaml so they can be removed and restored as one object.
        _motion = (IStyle)AvaloniaXamlLoader.Load(new Uri("avares://Branches.App/Styles/Motion.axaml"));
        app.Styles.Add(_motion);
    }

    public static void Apply(AppearanceSettings appearance)
    {
        ApplyAccent(appearance.Accent);
        ApplyDensity(appearance.Compact);
        ApplyMotion(appearance.ReduceMotion);
    }

    public static AccentPreset Accent(string? id) => Accents.FirstOrDefault(a => a.Id == id) ?? Accents[0];

    public static void ApplyAccent(string? id)
    {
        var preset = Accent(id);
        CurrentAccent = preset.Id;
        var accent = preset.Color;
        var hover = Mix(accent, Colors.White, 0.14);
        var muted = Color.FromArgb(0x2E, accent.R, accent.G, accent.B);
        var text = Mix(accent, Colors.White, 0.38);

        Recolor(SolidKeys, accent);
        Recolor(HoverKeys, hover);
        Recolor(MutedKeys, muted);
        Recolor(TextKeys, text);
        Recolor(["AccentForegroundBrush", "CheckBoxCheckGlyphForegroundChecked", "CheckBoxCheckGlyphForegroundCheckedPointerOver",
            "CheckBoxCheckGlyphForegroundCheckedPressed", "CheckBoxCheckGlyphForegroundIndeterminate",
            "CheckBoxCheckGlyphForegroundIndeterminatePointerOver", "CheckBoxCheckGlyphForegroundIndeterminatePressed"], ForegroundOn(accent));

        // Fluent accent: checkboxes, toggles, and selection.
        if (Application.Current is { } app)
        {
            app.Resources["SystemAccentColor"] = accent;
            app.Resources["SystemAccentColorLight1"] = hover;
            app.Resources["SystemAccentColorLight2"] = text;
            app.Resources["SystemAccentColorLight3"] = Mix(accent, Colors.White, 0.6);
            app.Resources["SystemAccentColorDark1"] = Mix(accent, Colors.Black, 0.12);
            app.Resources["SystemAccentColorDark2"] = Mix(accent, Colors.Black, 0.25);
            app.Resources["SystemAccentColorDark3"] = Mix(accent, Colors.Black, 0.4);
        }
    }

    public static void ApplyDensity(bool compact)
    {
        Compact = compact;
        if (Application.Current is not { } app) return;
        app.Resources["RowHeight"] = compact ? 24d : 28d;
        app.Resources["ControlHeight"] = compact ? 28d : 32d;
        app.Resources["IconButtonSize"] = compact ? 28d : 32d;
        app.Resources["SegmentHeight"] = compact ? 28d : 32d;
        app.Resources["EditableRowHeight"] = compact ? 36d : 40d;
        app.Resources["PanelPadding"] = new Thickness(compact ? 8 : 12);
        var questionSidebarInset = compact ? 8 : 12;
        app.Resources["QuestionSidebarHeadingMargin"] = new Thickness(questionSidebarInset, questionSidebarInset, questionSidebarInset, 0);
        app.Resources["QuestionSidebarItemPadding"] = new Thickness(questionSidebarInset - 4, 0);
        app.Resources["DialogPadding"] = new Thickness(compact ? 20 : 24);
        app.Resources["ListItemPadding"] = compact ? new Thickness(8, 2) : new Thickness(8, 4);
        app.Resources["MenuItemPadding"] = compact ? new Thickness(12, 2) : new Thickness(12, 4);
        app.Resources["ButtonPadding"] = compact ? new Thickness(8, 2) : new Thickness(12, 4);
        app.Resources["InputPadding"] = compact ? new Thickness(8, 2) : new Thickness(8, 4);
        app.Resources["GhostPadding"] = compact ? new Thickness(8, 2) : new Thickness(8, 4);
    }

    public static void ApplyMotion(bool reduce)
    {
        ReduceMotion = reduce;
        if (Application.Current is not { } app) return;
        app.Resources["MotionFast"] = reduce ? TimeSpan.Zero : TimeSpan.FromMilliseconds(120);
        app.Resources["MotionBase"] = reduce ? TimeSpan.Zero : TimeSpan.FromMilliseconds(180);
        app.Resources["MotionSlow"] = reduce ? TimeSpan.Zero : TimeSpan.FromMilliseconds(260);

        // All animations reside in Motion.axaml; without them, UI changes are immediate.
        if (_motion is null) return;
        var present = app.Styles.Contains(_motion);
        if (reduce && present) app.Styles.Remove(_motion);
        else if (!reduce && !present) app.Styles.Add(_motion);
    }

    /// <summary>Whether animation styles are currently loaded.</summary>
    public static bool MotionEnabled => _motion is not null && Application.Current?.Styles.Contains(_motion) == true;

    /// <summary>The current theme brush color, for checks and code-rendered content.</summary>
    public static Color? ColorOf(string key) =>
        Application.Current?.TryGetResource(key, ThemeVariant.Dark, out var value) == true && value is ISolidColorBrush brush ? brush.Color : null;

    private static void Recolor(IEnumerable<string> keys, Color color)
    {
        if (Application.Current is not { } app) return;
        foreach (var key in keys)
        {
            if (!app.TryGetResource(key, ThemeVariant.Dark, out var value)) continue;
            // Change the brush in place: StaticResource references in windows hold this same object.
            if (value is SolidColorBrush brush) brush.Color = color;
            else app.Resources[key] = new SolidColorBrush(color);
        }
    }

    /// <summary>Text on a fill: regular button labels require a contrast ratio of at least 4.5:1.</summary>
    public static Color ForegroundOn(Color accent)
    {
        if (Contrast(Colors.White, accent) >= 4.5) return Colors.White;
        var ink = Color.FromRgb(0x10, 0x12, 0x16);
        return Contrast(ink, accent) >= 4.5 ? ink : Colors.Black;
    }

    public static double Contrast(Color a, Color b)
    {
        var (l1, l2) = (Luminance(a), Luminance(b));
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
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

    private static Color Mix(Color a, Color b, double amount) => Color.FromArgb(
        a.A,
        (byte)Math.Round(a.R + (b.R - a.R) * amount),
        (byte)Math.Round(a.G + (b.G - a.G) * amount),
        (byte)Math.Round(a.B + (b.B - a.B) * amount));
}
