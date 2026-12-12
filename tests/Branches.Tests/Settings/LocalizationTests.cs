using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

internal static class TestLanguage
{
    /// <summary>Tests check Russian UI text: select the language before the first test.</summary>
    [ModuleInitializer]
    internal static void UseRussian() => L.SetLanguage("ru");
}

/// <summary>Tests that switch the UI language: language is process-wide, so they do not run in parallel with other tests.</summary>
[CollectionDefinition(nameof(LanguageCollection), DisableParallelization = true)]
public sealed class LanguageCollection;

/// <summary>Dictionaries: every key in code and markup exists in every language, key sets match, and placeholders are present.</summary>
public sealed partial class TranslationTableTests
{
    private static readonly string[] Languages = L.Languages.Select(l => l.Code).ToArray();

    internal static string SourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Branches.sln"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("Branches.sln not found"), "src", "Branches.App");
    }

    private static IEnumerable<string> SourceFiles(string extension) =>
        Directory.EnumerateFiles(SourceRoot(), "*" + extension, SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                        !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    [GeneratedRegex(@"L\.T\(""([A-Za-z0-9_.]+)""")]
    private static partial Regex TextKey();

    [GeneratedRegex(@"Plural\(""([A-Za-z0-9_.]+)""")]
    private static partial Regex PluralKey();

    [GeneratedRegex(@"\{l:T ([A-Za-z0-9_.]+)\}")]
    private static partial Regex XamlKey();

    [GeneratedRegex(@"\{(\d+)[^}]*\}|\{([a-zA-Z]+)\}")]
    private static partial Regex PlaceholderPattern();

    [GeneratedRegex("[Ѐ-ӿ]")]
    private static partial Regex Cyrillic();

    [GeneratedRegex("_(one|few|many|other)$")]
    private static partial Regex PluralSuffix();

    private static (HashSet<string> Texts, HashSet<string> Plurals) UsedKeys()
    {
        var texts = new HashSet<string>(StringComparer.Ordinal);
        var plurals = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in SourceFiles(".cs"))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in TextKey().Matches(text)) texts.Add(m.Groups[1].Value);
            foreach (Match m in PluralKey().Matches(text)) plurals.Add(m.Groups[1].Value);
        }
        foreach (var file in SourceFiles(".axaml"))
            foreach (Match m in XamlKey().Matches(File.ReadAllText(file))) texts.Add(m.Groups[1].Value);
        return (texts, plurals);
    }

    /// <summary>Plural forms required by the language according to CLDR.</summary>
    private static string[] PluralForms(string language) => language switch
    {
        "ru" => ["one", "few", "many", "other"],
        "zh" => ["other"],
        _ => ["one", "other"]
    };

    [Fact]
    public void EveryKeyUsedInCode_IsInEveryLanguage()
    {
        var (texts, plurals) = UsedKeys();
        Assert.NotEmpty(texts);
        var missing = new List<string>();
        foreach (var language in Languages)
        {
            var dictionary = L.Dictionary(language);
            missing.AddRange(texts.Where(k => !dictionary.ContainsKey(k)).Select(k => $"{language}: {k}"));
            foreach (var key in plurals)
                missing.AddRange(PluralForms(language).Where(f => !dictionary.ContainsKey($"{key}_{f}")).Select(f => $"{language}: {key}_{f}"));
        }
        Assert.True(missing.Count == 0, "Нет перевода:\n" + string.Join('\n', missing));
    }

    [Fact]
    public void AllLanguages_HaveTheSameKeys_AndNoUnusedOnes()
    {
        static string Base(string key) => PluralSuffix().Replace(key, "");
        var (texts, plurals) = UsedKeys();
        var reference = L.Dictionary("en").Keys.Select(Base).ToHashSet();
        var problems = new List<string>();
        foreach (var language in Languages)
        {
            var keys = L.Dictionary(language).Keys.Select(Base).ToHashSet();
            problems.AddRange(keys.Except(reference).Select(k => $"{language}: лишний {k}"));
            problems.AddRange(reference.Except(keys).Select(k => $"{language}: нет {k}"));
        }
        problems.AddRange(reference.Except(texts).Except(plurals).Select(k => $"не используется: {k}"));
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Fact]
    public void Translations_KeepThePlaceholders_AndOnlyRussianIsInCyrillic()
    {
        var russian = L.Dictionary("ru");
        var problems = new List<string>();
        foreach (var language in Languages.Where(l => l != "ru"))
        {
            foreach (var (key, text) in L.Dictionary(language))
            {
                var ruKey = PluralSuffix().IsMatch(key) ? PluralSuffix().Replace(key, "_other") : key;
                if (russian.TryGetValue(ruKey, out var source) && !Placeholders(text).SetEquals(Placeholders(source)))
                    problems.Add($"{language}: {key} — «{text}» и «{source}»");
                if (Cyrillic().IsMatch(text)) problems.Add($"{language}: кириллица в {key}");
            }
        }
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    /// <summary>UI text comes only from dictionaries: code and markup contain no Russian strings (except comments).</summary>
    [Fact]
    public void Sources_ContainNoHardcodedRussianText()
    {
        var literal = new Regex("\"(?:[^\"\\\\]|\\\\.)*\"");
        var leaks = new List<string>();
        foreach (var file in SourceFiles(".cs").Where(f => Path.GetFileName(f) != "L.cs"))
        {
            var lines = File.ReadAllLines(file);
            for (var n = 0; n < lines.Length; n++)
            {
                if (lines[n].TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                if (literal.Matches(lines[n]).Any(m => Cyrillic().IsMatch(m.Value))) leaks.Add($"{Path.GetFileName(file)}:{n + 1}: {lines[n].Trim()}");
            }
        }
        foreach (var file in SourceFiles(".axaml"))
        {
            var text = Regex.Replace(File.ReadAllText(file), "<!--.*?-->", "", RegexOptions.Singleline);
            if (Cyrillic().IsMatch(text)) leaks.Add(Path.GetFileName(file));
        }
        Assert.True(leaks.Count == 0, "Русский текст мимо словарей:\n" + string.Join('\n', leaks));
    }

    private static HashSet<string> Placeholders(string text) =>
        PlaceholderPattern().Matches(text).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).ToHashSet();
}

/// <summary>Language switching: translations, plural forms, English fallback, and a window in another language.</summary>
[Collection(nameof(LanguageCollection))]
public sealed class LanguageSwitchTests : IDisposable
{
    public void Dispose() => L.SetLanguage("ru");

    [Theory]
    [InlineData("ru", 0, "0 файлов")]
    [InlineData("ru", 1, "1 файл")]
    [InlineData("ru", 2, "2 файла")]
    [InlineData("ru", 3, "3 файла")]
    [InlineData("ru", 4, "4 файла")]
    [InlineData("ru", 5, "5 файлов")]
    [InlineData("ru", 11, "11 файлов")]
    [InlineData("ru", 12, "12 файлов")]
    [InlineData("ru", 14, "14 файлов")]
    [InlineData("ru", 21, "21 файл")]
    [InlineData("ru", 22, "22 файла")]
    [InlineData("ru", 25, "25 файлов")]
    [InlineData("ru", 101, "101 файл")]
    [InlineData("ru", 111, "111 файлов")]
    [InlineData("ru", 112, "112 файлов")]
    [InlineData("en", 1, "1 file")]
    [InlineData("en", 3, "3 files")]
    [InlineData("de", 2, "2 Dateien")]
    [InlineData("es", 1, "1 archivo")]
    [InlineData("zh", 5, "5 个文件")]
    public void Plurals_FollowTheLanguage(string language, int count, string expected)
    {
        L.SetLanguage(language);
        Assert.Equal(expected, L.Files(count));
    }

    [Fact]
    public void Templates_AreTranslated_WithArguments()
    {
        L.SetLanguage("en");
        Assert.Equal("Branch main created", L.T("main.branchCreated", "main"));
        L.SetLanguage("de");
        Assert.Equal("Branch main erstellt", L.T("main.branchCreated", "main"));
        L.SetLanguage("zh");
        Assert.Equal("已创建分支 main", L.T("main.branchCreated", "main"));
        L.SetLanguage("ru");
        Assert.Equal("Ветка main создана", L.T("main.branchCreated", "main"));
    }

    [Fact]
    public void UnknownKey_IsShownAsIs_AndUnknownLanguage_FallsBackToEnglish()
    {
        L.SetLanguage("en");
        Assert.Equal("no.such.key", L.T("no.such.key"));
        Assert.Equal("en", L.Resolve("fr"));
        Assert.Equal("ru", L.Resolve("ru"));
    }

    [Fact]
    public void LanguageSetting_IsReadBeforeTheWindowOpens()
    {
        var file = Path.Combine(Path.GetTempPath(), "branches-lang-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            Assert.Equal("auto", JsonSettingsService.ReadLanguage(file));
            File.WriteAllText(file, """{ "Language": "de", "Repositories": [] }""");
            Assert.Equal("de", JsonSettingsService.ReadLanguage(file));
            File.WriteAllText(file, "{ broken");
            Assert.Equal("auto", JsonSettingsService.ReadLanguage(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [AvaloniaFact]
    public void MainWindow_ShowsEnglishTexts()
    {
        L.SetLanguage("en");
        var viewModel = new MainWindowViewModel(new FakeGitService(), new MemorySettingsService(new AppSettings()));
        var window = new MainWindow(viewModel) { Width = 1200, Height = 700 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Ready", viewModel.StatusText);
        Assert.Equal("Copy Revision Number", window.CommitLogContent.FindControl<MenuItem>("LogCopyHashItem")!.Header);
        Assert.Equal("Checkout", window.BranchTreeContent.FindControl<MenuItem>("CheckoutItem")!.Header);
        window.Close();
    }

    [AvaloniaFact]
    public void SettingsWindow_OffersTheLanguages_AndAsksForRestart()
    {
        var saved = new List<string>();
        var viewModel = new SettingsViewModel(new Branches.App.Ide.EditorService(() => new EditorSettings(), () => { }), new EditorSettings(), null);
        viewModel.AttachLanguage("ru", code => { saved.Add(code); return Task.FromResult<string?>(null); }, () => Task.CompletedTask);

        Assert.Equal(["auto", "ru", "en", "de", "es", "zh"], viewModel.LanguageChoices.Select(l => l.Code));
        Assert.False(viewModel.NeedsRestart);
        viewModel.SelectedLanguage = viewModel.LanguageChoices.First(l => l.Code == "zh");
        Assert.True(viewModel.NeedsRestart);
        Assert.Equal(["zh"], saved);
    }
}
