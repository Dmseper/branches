using Branches.App.Models;
using Branches.App.Platform;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.Tests;

[Collection(nameof(PlatformCollection))]
public sealed class JsonSettingsServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Branches.Settings.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task SaveAndLoad_RoundTripsRepositoriesSelectionAndFavorites()
    {
        var path = Path.Combine(_root, "settings.json");
        var service = new JsonSettingsService(path);
        var settings = new AppSettings
        {
            Repositories = [@"C:\code\one", @"C:\code\two"],
            SelectedRepository = @"C:\code\two",
            Favorites = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
            {
                [@"C:\code\two"] = ["Local:main", "Remote:origin/release"]
            }
        };

        await service.SaveAsync(settings);
        var loaded = await service.LoadAsync();

        Assert.Equal(settings.Repositories, loaded.Repositories);
        Assert.Equal(settings.SelectedRepository, loaded.SelectedRepository);
        Assert.Contains("Local:main", loaded.Favorites[@"C:\code\two"]);
    }

    /// <summary>Normalize rebuilds settings: disabling the tray must be preserved, while an older file without the field defaults to enabled.</summary>
    [Fact]
    public async Task CloseToTray_KeepsSavedValueAndDefaultsToOnForOldFiles()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "settings.json");
        var service = new JsonSettingsService(path);

        await service.SaveAsync(new AppSettings { CloseToTray = false });
        Assert.False((await service.LoadAsync()).CloseToTray);

        await File.WriteAllTextAsync(path, """{ "Repositories": [] }""");
        Assert.True((await service.LoadAsync()).CloseToTray);
    }

    [Fact]
    public async Task CorruptJson_ReturnsEmptySettings()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "settings.json");
        await File.WriteAllTextAsync(path, "{broken");

        var loaded = await new JsonSettingsService(path).LoadAsync();

        Assert.Empty(loaded.Repositories);
    }

    [Fact]
    public async Task InvalidShortcutValue_PreservesValidSettingsAcrossSave()
    {
        var service = await WriteSettingsAsync("""
            {
              "Repositories": ["C:/code/one", "C:/code/two"],
              "PinnedRepositories": ["C:/code/two"],
              "SelectedRepository": "C:/code/one",
              "Language": "de",
              "Layout": { "DetailsPanelWidth": 425 },
              "KeyBindings": { "push": 42, "fetch": "F9", "refresh": "" }
            }
            """);

        await service.SaveAsync(await service.LoadAsync());
        var loaded = await new JsonSettingsService(Path.Combine(_root, "settings.json")).LoadAsync();

        Assert.Equal(["C:/code/one", "C:/code/two"], loaded.Repositories);
        Assert.Equal(["C:/code/two"], loaded.PinnedRepositories);
        Assert.Equal("C:/code/one", loaded.SelectedRepository);
        Assert.Equal("de", loaded.Language);
        Assert.Equal(425, loaded.Layout.DetailsPanelWidth);
        Assert.Equal(KeyCommand.Primary("Ctrl+Shift+K"), loaded.KeyBindings[KeyCommand.Push]);
        Assert.Equal("F9", loaded.KeyBindings[KeyCommand.Fetch]);
        Assert.Equal("", loaded.KeyBindings[KeyCommand.Refresh]);
    }

    [Fact]
    public async Task Startup_IgnoresInvalidRepositoryPathsAndRestoresValidSelection()
    {
        var service = new JsonSettingsService(Path.Combine(_root, "settings.json"));
        var selected = Path.Combine(_root, "selected");
        var pinned = Path.Combine(_root, "pinned");
        Directory.CreateDirectory(selected);
        Directory.CreateDirectory(pinned);
        await service.SaveAsync(new AppSettings
        {
            Repositories = ["", "\0", pinned, null!, selected],
            PinnedRepositories = [" ", pinned],
            SelectedRepository = selected
        });
        var viewModel = new MainWindowViewModel(new FakeGitService(), service);

        await viewModel.InitializeAsync();

        Assert.Equal(selected, viewModel.SelectedRepository?.Path);
        Assert.Collection(viewModel.Repositories,
            repository => { Assert.Equal(pinned, repository.Path); Assert.True(repository.IsPinned); },
            repository => { Assert.Equal(selected, repository.Path); Assert.False(repository.IsPinned); });
    }

    [Fact]
    public async Task Startup_IgnoresAnInvalidSavedSelection()
    {
        var service = new JsonSettingsService(Path.Combine(_root, "settings.json"));
        Directory.CreateDirectory(_root);
        await service.SaveAsync(new AppSettings { Repositories = [_root], SelectedRepository = "" });
        var viewModel = new MainWindowViewModel(new FakeGitService(), service);

        await viewModel.InitializeAsync();

        Assert.Equal(_root, viewModel.SelectedRepository?.Path);
    }

    [Fact]
    public async Task WindowsRepositoryEditors_UseTheLastValueForEquivalentPaths()
    {
        var service = await WriteSettingsAsync("""
            { "Editor": { "RepositoryIdes": { "C:/Code/Repo": "idea", "c:/code/repo": "vscode" } } }
            """);

        try
        {
            OsPlatform.Override = OsPlatform.Kind.Windows;
            var editors = (await service.LoadAsync()).Editor.RepositoryIdes;

            Assert.Single(editors);
            Assert.Equal("vscode", editors["C:/CODE/REPO"]);
        }
        finally { OsPlatform.Override = null; }
    }

    [Fact]
    public async Task WslSettings_MergeAliasesWithoutMergingDifferentLinuxPaths()
    {
        var service = await WriteSettingsAsync("""
            {
              "Favorites": {
                "//wsl.localhost/Ubuntu/work/Repo": ["main"],
                "//wsl$/ubuntu/work/Repo": ["release"],
                "//wsl$/Ubuntu/work/repo": ["develop"]
              },
              "Editor": { "RepositoryIdes": {
                "//wsl.localhost/Ubuntu/work/Repo": "idea",
                "//wsl$/ubuntu/work/Repo": "vscode",
                "//wsl$/Ubuntu/work/repo": "fleet"
              } },
              "ProjectExclusions": {
                "//wsl.localhost/Ubuntu/work": ["//wsl.localhost/Ubuntu/work/Repo"],
                "//wsl$/ubuntu/work": ["//wsl$/Ubuntu/work/Repo", "//wsl$/Ubuntu/work/repo"]
              }
            }
            """);

        try
        {
            OsPlatform.Override = OsPlatform.Kind.Windows;
            var settings = await service.LoadAsync();
            await service.SaveAsync(settings);
            settings = await service.LoadAsync();

            Assert.Equal(2, settings.Favorites.Count);
            Assert.Equal(["main", "release"], settings.Favorites[@"\\wsl$\UBUNTU\work\Repo"].Order(StringComparer.Ordinal));
            Assert.Equal(["develop"], settings.Favorites[@"\\wsl.localhost\Ubuntu\work\repo"]);
            Assert.Equal(2, settings.Editor.RepositoryIdes.Count);
            Assert.Equal("vscode", settings.Editor.RepositoryIdes[@"\\wsl$\Ubuntu\work\Repo"]);
            Assert.Equal("fleet", settings.Editor.RepositoryIdes[@"\\wsl.localhost\Ubuntu\work\repo"]);
            var exclusions = Assert.Single(settings.ProjectExclusions).Value;
            Assert.Equal(2, exclusions.Count);
            Assert.Contains(@"\\wsl$\Ubuntu\work\Repo", exclusions);
            Assert.Contains(@"\\wsl.localhost\Ubuntu\work\repo", exclusions);
        }
        finally { OsPlatform.Override = null; }
    }

    [Theory]
    [InlineData(OsPlatform.Kind.Windows)]
    [InlineData(OsPlatform.Kind.Linux)]
    public async Task ProjectExclusions_FollowPlatformPathComparison(OsPlatform.Kind platform)
    {
        var service = await WriteSettingsAsync("""
            {
              "ProjectExclusions": {
                "C:/Code": ["C:/Code/One", "C:/Code/Shared"],
                "c:/code": ["c:/code/two", "c:/code/shared"]
              }
            }
            """);

        try
        {
            OsPlatform.Override = platform;
            var exclusions = (await service.LoadAsync()).ProjectExclusions;

            if (platform == OsPlatform.Kind.Windows)
            {
                Assert.Single(exclusions);
                Assert.Equal(3, exclusions["C:/CODE"].Count);
                Assert.Contains("C:/CODE/TWO", exclusions["C:/CODE"]);
                Assert.Contains("c:/code/one", exclusions["C:/CODE"]);
            }
            else
            {
                Assert.Equal(2, exclusions.Count);
                Assert.Equal(["C:/Code/One", "C:/Code/Shared"], exclusions["C:/Code"].Order(StringComparer.Ordinal));
                Assert.Equal(["c:/code/shared", "c:/code/two"], exclusions["c:/code"].Order(StringComparer.Ordinal));
            }
        }
        finally { OsPlatform.Override = null; }
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("42")]
    public void StartupSettings_UseDefaultsForANonObjectRoot(string json)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "settings.json");
        File.WriteAllText(path, json);

        Assert.Equal("auto", JsonSettingsService.ReadLanguage(path));
        var appearance = JsonSettingsService.ReadAppearance(path);
        Assert.Equivalent(new AppearanceSettings(), appearance);
    }

    [WindowsFact]
    public async Task Load_RestoresCaseInsensitiveFavoriteKeys()
    {
        var path = Path.Combine(_root, "settings.json");
        var service = new JsonSettingsService(path);
        await service.SaveAsync(new AppSettings
        {
            Favorites = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase) { [@"C:\Code\Repo"] = ["Local:main"] }
        });

        var loaded = await service.LoadAsync();

        Assert.Contains("Local:main", loaded.Favorites[@"c:\code\repo"]);
    }

    [Fact]
    public async Task Layout_RoundTripsAndOldSettingsFilesGetDefaults()
    {
        var path = Path.Combine(_root, "settings.json");
        var service = new JsonSettingsService(path);
        await service.SaveAsync(new AppSettings { Layout = new LayoutSettings { BranchesPanelWidth = 333, BranchesPanelVisible = false, GroupByDirectory = false } });

        var loaded = (await service.LoadAsync()).Layout;
        Assert.Equal(333, loaded.BranchesPanelWidth);
        Assert.False(loaded.BranchesPanelVisible);
        Assert.False(loaded.GroupByDirectory);

        // A file written by a version without layout support.
        await File.WriteAllTextAsync(path, "{\"Repositories\":[\"C:/code/one\"]}");
        var oldFile = await service.LoadAsync();
        Assert.Equal(["C:/code/one"], oldFile.Repositories); // The file was actually parsed rather than replaced with defaults.
        Assert.Equal(300, oldFile.Layout.BranchesPanelWidth);
        Assert.True(oldFile.Layout.BranchesPanelVisible);
        Assert.True(oldFile.Layout.GroupByDirectory);
    }

    [Theory]
    [InlineData(-50, LayoutSettings.MinPanelWidth)]
    [InlineData(0, LayoutSettings.MinPanelWidth)]
    [InlineData(99999, LayoutSettings.MaxPanelWidth)]
    public async Task Layout_WidthFromFileIsClamped(double stored, double expected)
    {
        var path = Path.Combine(_root, "settings.json");
        var service = new JsonSettingsService(path);
        await service.SaveAsync(new AppSettings { Layout = new LayoutSettings { BranchesPanelWidth = stored } });

        Assert.Equal(expected, (await service.LoadAsync()).Layout.BranchesPanelWidth);
    }

    [Fact]
    public async Task ConcurrentSaves_DoNotCollide()
    {
        var service = new JsonSettingsService(Path.Combine(_root, "settings.json"));

        await Task.WhenAll(Enumerable.Range(0, 25).Select(i =>
            service.SaveAsync(new AppSettings { Repositories = [$@"C:\code\{i}"] })));

        Assert.Single((await service.LoadAsync()).Repositories);
    }

    /// <summary>
    /// Invalid terminal layout: out-of-range height, single-child split, invalid proportions, excessive depth. Loading does not
    /// fail: a single-child split becomes its child, proportions are equalized, and an overly deep tree is discarded.
    /// </summary>
    [Fact]
    public async Task Terminal_BrokenLayoutIsRepairedOnLoad()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "settings.json");
        var tooDeep = new TerminalNodeState { ProfileId = "cmd" };
        for (var i = 0; i < 12; i++)
            tooDeep = new TerminalNodeState { Children = [tooDeep, new TerminalNodeState { ProfileId = "cmd" }], Ratios = [1, 1] };
        await new JsonSettingsService(path).SaveAsync(new AppSettings
        {
            Terminal = new TerminalSettings
            {
                Height = 99999,
                FontSize = 1,
                SelectedTab = 7,
                Tabs =
                [
                    new TerminalTabState { Root = new TerminalNodeState { Children = [new TerminalNodeState { ProfileId = "pwsh", Folder = " " }], Ratios = [3] } },
                    new TerminalTabState
                    {
                        Root = new TerminalNodeState
                        {
                            Horizontal = true,
                            Children = [new TerminalNodeState { ProfileId = "a" }, new TerminalNodeState { ProfileId = "b" }],
                            Ratios = [-1, 2]
                        }
                    },
                    new TerminalTabState { Root = tooDeep }
                ]
            }
        });

        var terminal = (await new JsonSettingsService(path).LoadAsync()).Terminal;

        Assert.Equal(TerminalSettings.MaxHeight, terminal.Height);
        Assert.Equal(TerminalSettings.MinFontSize, terminal.FontSize);
        Assert.Equal(3, terminal.Tabs.Count);
        Assert.Equal(2, terminal.SelectedTab);
        Assert.False(terminal.Tabs[0].Root.IsSplit);
        Assert.Equal("pwsh", terminal.Tabs[0].Root.ProfileId);
        Assert.Null(terminal.Tabs[0].Root.Folder);
        Assert.Equal([0.5, 0.5], terminal.Tabs[1].Root.Ratios);
        Assert.True(terminal.Tabs[1].Root.Horizontal);
        Assert.True(Depth(terminal.Tabs[2].Root) <= 9);
    }

    private static int Depth(TerminalNodeState node) => node.IsSplit ? 1 + node.Children.Max(Depth) : 0;

    private async Task<JsonSettingsService> WriteSettingsAsync(string json)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "settings.json");
        await File.WriteAllTextAsync(path, json);
        return new JsonSettingsService(path);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}

