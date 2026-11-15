using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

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

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}

