using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace Branches.App.Localization;

/// <summary>A UI language: its settings code and native name.</summary>
public sealed record UiLanguage(string Code, string NativeName)
{
    public override string ToString() => NativeName;
}

/// <summary>
/// Key-based UI translation, as in i18n: <c>L.T("branchActions.mergeInto", source, target)</c>.
/// Dictionaries are <c>Localization/Locales/{language}.json</c> (nested objects with dot-separated keys); placeholders are {0}, {1}…
/// Plural forms use the CLDR suffixes <c>_one</c>, <c>_few</c>, <c>_many</c>, and <c>_other</c>.
/// Missing translations fall back to English; keys missing there are displayed as-is.
/// The language is selected at startup; settings changes take effect after restarting.
/// </summary>
public static class L
{
    public const string Auto = "auto";
    public const string Fallback = "en";

    public static IReadOnlyList<UiLanguage> Languages { get; } =
    [
        new("ru", "Русский"),
        new("en", "English"),
        new("de", "Deutsch"),
        new("es", "Español"),
        new("zh", "中文（简体）")
    ];

    private static readonly Dictionary<string, IReadOnlyDictionary<string, string>> Loaded = new(StringComparer.Ordinal);
    private static IReadOnlyDictionary<string, string> _current = Dictionary(Fallback);

    /// <summary>The current language code from <see cref="Languages"/>.</summary>
    public static string Language { get; private set; } = Fallback;

    /// <summary>
    /// Selects the language: "auto" uses the Windows language if supported, otherwise English.
    /// Unknown codes also fall back to English.
    /// </summary>
    public static void SetLanguage(string? code)
    {
        Language = Resolve(code);
        _current = Dictionary(Language);
        var culture = CultureInfo.GetCultureInfo(Language == "zh" ? "zh-Hans" : Language);
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    public static string Resolve(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code == Auto) code = CultureInfo.InstalledUICulture.TwoLetterISOLanguageName;
        return Languages.Any(l => l.Code == code) ? code! : Fallback;
    }

    /// <summary>Text for a key; with arguments, a format template using {0}, {1}… (translations may reorder words).</summary>
    public static string T(string key, params object?[] args)
    {
        var text = Lookup(key) ?? key;
        return args.Length == 0 ? text : string.Format(CultureInfo.InvariantCulture, text, args);
    }

    /// <summary>The word form for a count: <c>Plural("plural.file", 3)</c> → "файла" / "files" / "个文件".</summary>
    public static string Plural(string key, long count) =>
        Lookup(key + "_" + PluralCategory(Language, count)) ?? Lookup(key + "_other") ?? key;

    /// <summary>A formatted count: "3 файла" / "3 files".</summary>
    public static string Files(long count) => $"{count} {Plural("plural.file", count)}";

    /// <summary>The CLDR plural category for supported languages.</summary>
    public static string PluralCategory(string language, long count)
    {
        var n = Math.Abs(count);
        switch (language)
        {
            case "ru":
                if (n % 10 == 1 && n % 100 != 11) return "one";
                if (n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14) return "few";
                return "many";
            case "zh":
                return "other";
            default:
                return n == 1 ? "one" : "other";
        }
    }

    private static string? Lookup(string key) =>
        _current.TryGetValue(key, out var text) || Dictionary(Fallback).TryGetValue(key, out text) ? text : null;

    /// <summary>A language dictionary: flat "section.key" keys mapped to text.</summary>
    public static IReadOnlyDictionary<string, string> Dictionary(string language)
    {
        lock (Loaded)
        {
            if (Loaded.TryGetValue(language, out var cached)) return cached;
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Branches.App.Localization.Locales.{language}.json");
            if (stream is not null)
            {
                using var document = JsonDocument.Parse(stream);
                Flatten(document.RootElement, "", result);
            }
            Loaded[language] = result;
            return result;
        }
    }

    private static void Flatten(JsonElement element, string prefix, Dictionary<string, string> into)
    {
        foreach (var property in element.EnumerateObject())
        {
            var key = prefix.Length == 0 ? property.Name : prefix + "." + property.Name;
            if (property.Value.ValueKind == JsonValueKind.Object) Flatten(property.Value, key, into);
            else into[key] = property.Value.GetString() ?? "";
        }
    }
}
