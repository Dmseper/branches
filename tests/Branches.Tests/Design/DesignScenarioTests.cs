using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

[Collection(nameof(LanguageCollection))]
public sealed class DesignScenarioTests
{
    private static readonly HashSet<(int Width, int Height, bool Compact, string Language, LeftPanelMode Mode)> CoreScenarios =
    [
        (760, 480, false, "zh", LeftPanelMode.Branches),
        (760, 480, true, "ru", LeftPanelMode.Branches),
        (760, 480, false, "de", LeftPanelMode.Commit),
        (760, 480, true, "es", LeftPanelMode.Commit),
        (760, 480, false, "ru", LeftPanelMode.Stash),
        (760, 480, true, "en", LeftPanelMode.Stash)
    ];

    public static IEnumerable<TheoryDataRow<int, int, bool, string, LeftPanelMode>> MainScenarios =>
        from size in new[] { (760, 480), (780, 500), (1024, 640), (1280, 720), (1360, 780) }
        from compact in new[] { false, true }
        from language in new[] { "ru", "en", "de", "es", "zh" }
        from mode in new[] { LeftPanelMode.Branches, LeftPanelMode.Commit, LeftPanelMode.Stash }
        let row = new TheoryDataRow<int, int, bool, string, LeftPanelMode>(size.Item1, size.Item2, compact, language, mode)
        select CoreScenarios.Contains((size.Item1, size.Item2, compact, language, mode)) ? row : row.WithTrait("TestTier", "UiAudit");

    [AvaloniaTheory]
    [MemberData(nameof(MainScenarios))]
    public async Task PopulatedPanelsKeepActionsInsideTheirCards(int width, int height, bool compact, string language, LeftPanelMode mode)
    {
        var previousLanguage = Branches.App.Localization.L.Language;
        Branches.App.Localization.L.SetLanguage(language);
        ThemeService.Apply(new AppearanceSettings { Compact = compact, ReduceMotion = true });
        var git = new FakeGitService
        {
            StateFor = path => FakeGitService.DefaultState(path) with { Operation = RepositoryOperation.Merge },
            ConflictedFiles = ["src/long/path/to/conflicted-file.cs", "README.md"],
            WorkingChangesFor = _ => [new WorkingChange("src/long/path/to/changed-file.cs", ' ', 'M')]
        };
        var settings = new AppSettings { Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath };
        var vm = new MainWindowViewModel(git, new MemorySettingsService(settings));
        var window = new MainWindow(vm) { Width = width, Height = height };
        try
        {
            window.Show(); await vm.InitializeAsync();
            if (mode != LeftPanelMode.Branches) vm.ToggleLeftPanel(mode);
            if (mode == LeftPanelMode.Commit) { await vm.CommitPanel.RefreshAsync(); vm.CommitPanel.Message = "A deterministic commit message"; }
            await vm.Details.ShowAsync(FakeGitService.RepoPath, git.LogCommits[0]);
            DesignSystemTests.Settle(window);
            DesignSnapshots.Save(window, "scenarios", $"main-{language}-{(compact ? "compact" : "normal")}-{width}x{height}-{mode}.png");
            foreach (var button in window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
            {
                var card = button.GetVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("card"));
                if (card is null) continue;
                if (button.GetVisualAncestors().TakeWhile(v => v != card).OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
                { DesignGeometry.AssertScrollableActionIsReachable(button, scroll); continue; }
                var point = button.TranslatePoint(default, card)!.Value;
                Assert.True(point.X >= 0 && point.Y >= 0 && point.X + button.Bounds.Width <= card.Bounds.Width + 0.1 &&
                    point.Y + button.Bounds.Height <= card.Bounds.Height + 0.1,
                    $"{mode}/{button.Name ?? button.Content?.ToString()}: {point} {button.Bounds}; card {card.Bounds}");
            }
        }
        finally { window.Close(); Branches.App.Localization.L.SetLanguage(previousLanguage); ThemeService.Apply(new AppearanceSettings { ReduceMotion = true }); }
    }
}
