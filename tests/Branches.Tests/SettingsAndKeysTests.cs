using Avalonia.Input;
using Branches.App.Models;
using Branches.App.Platform;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.Tests;

// KeyEventArgs registers Avalonia events: do not initialize them concurrently with the headless application.
[Collection(nameof(PlatformCollection))]
public sealed class KeyBindingMapTests
{
    private static KeyEventArgs Press(Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        new() { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers };

    [Fact]
    public void Defaults_CoverEveryCommand_AndMatchTheirKeys()
    {
        var map = new KeyBindingMap();

        Assert.Empty(map.Problems);
        Assert.Equal(KeyBindingMap.Pretty(KeyCommand.Primary("Ctrl+Shift+K")), map.Describe(KeyCommand.Push));
        Assert.Equal(KeyBindingMap.Pretty(KeyCommand.Primary("Ctrl+Shift+`")), map.Describe(KeyCommand.BranchPopup));
        Assert.Equal(KeyBindingMap.Pretty(KeyCommand.Primary("Ctrl+,")), map.Describe(KeyCommand.Settings));
        Assert.Equal(KeyCommand.Refresh, map.Match(Press(Key.F5)));
        Assert.Equal(KeyCommand.Push, map.Match(Press(Key.K, OsPlatform.CommandModifier | KeyModifiers.Shift)));
        Assert.Equal(KeyCommand.BranchPopup, map.Match(Press(Key.OemTilde, OsPlatform.CommandModifier | KeyModifiers.Shift)));
        Assert.Null(map.Match(Press(Key.K)));
        Assert.Equal(KeyCommand.Commit, map.Match(Press(Key.K, OsPlatform.CommandModifier)));
    }

    [Fact]
    public void FetchHasNoDefault_AndShowsAsUnassigned()
    {
        var map = new KeyBindingMap();
        Assert.Equal("", map.Describe(KeyCommand.Fetch));
        Assert.Contains(map.DescribeAll(), c => c.Gesture == "не назначено");
        Assert.Equal(KeyCommand.All.Count, map.DescribeAll().Count);
    }

    [Fact]
    public void ConfiguredGesture_ReplacesTheDefault_AndIsCaseInsensitive()
    {
        var map = new KeyBindingMap(new Dictionary<string, string> { [KeyCommand.Push] = "ctrl+alt+p", [KeyCommand.Fetch] = "F9" });

        Assert.Empty(map.Problems);
        Assert.Equal(KeyCommand.Push, map.Match(Press(Key.P, KeyModifiers.Control | KeyModifiers.Alt)));
        Assert.Null(map.Match(Press(Key.K, KeyModifiers.Control | KeyModifiers.Shift)));
        Assert.Equal(KeyCommand.Fetch, map.Match(Press(Key.F9)));
    }

    [Fact]
    public void UnparsableGesture_FallsBackToTheDefault_AndIsReported()
    {
        var map = new KeyBindingMap(new Dictionary<string, string> { [KeyCommand.Push] = "Ctrl+Shift+Banana" });

        var expected = KeyBindingMap.Pretty(KeyCommand.Primary("Ctrl+Shift+K"));
        Assert.Equal(expected, map.Describe(KeyCommand.Push));
        var problem = Assert.Single(map.Problems);
        Assert.Contains("Banana", problem);
        Assert.Contains(expected, problem);
    }

    [Fact]
    public void UnparsableGestureForACommandWithoutDefault_DisablesIt()
    {
        var map = new KeyBindingMap(new Dictionary<string, string> { [KeyCommand.Fetch] = "???" });
        Assert.Equal("", map.Describe(KeyCommand.Fetch));
        Assert.Contains("отключена", Assert.Single(map.Problems));
    }

    [Fact]
    public void SameGestureOnTwoCommands_KeepsTheFirstAndDisablesTheSecond()
    {
        var shortcut = KeyCommand.Primary("Ctrl+F");
        var map = new KeyBindingMap(new Dictionary<string, string> { [KeyCommand.Update] = shortcut });

        Assert.Equal(KeyCommand.Find, map.Match(Press(Key.F, OsPlatform.CommandModifier)));
        Assert.Equal("", map.Describe(KeyCommand.Update));
        var problem = Assert.Single(map.Problems);
        Assert.Contains(KeyBindingMap.Pretty(shortcut), problem);
        Assert.Contains("Поиск", problem);
    }

    [Fact]
    public void EmptyString_DisablesACommand_WithoutAProblem()
    {
        var map = new KeyBindingMap(new Dictionary<string, string> { [KeyCommand.Refresh] = "" });
        Assert.Empty(map.Problems);
        Assert.Null(map.Match(Press(Key.F5)));
        Assert.Null(map.Gesture(KeyCommand.Refresh));
    }

    [Fact]
    public void UnknownCommandIds_AreIgnored()
    {
        var map = new KeyBindingMap(new Dictionary<string, string> { ["selfDestruct"] = "Ctrl+Q" });
        Assert.Empty(map.Problems);
        Assert.Null(map.Match(Press(Key.Q, KeyModifiers.Control)));
    }
}

public sealed class SettingsNormalizationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Branches.Settings.Normalize", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private async Task<AppSettings> LoadAsync(string json)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "settings.json");
        await File.WriteAllTextAsync(path, json);
        return await new JsonSettingsService(path).LoadAsync();
    }

    [Fact]
    public async Task OldFileWithoutNewSections_GetsDefaults()
    {
        var settings = await LoadAsync("""{ "Repositories": ["C:\\code\\one"] }""");

        Assert.Equal(PullMode.Merge, settings.Operations.UpdateMode);
        Assert.True(settings.Operations.AutoStash);
        Assert.Equal("{file}", settings.Editor.CustomArguments);
        Assert.Equal(KeyCommand.All.Count, settings.KeyBindings.Count);
        Assert.Equal(KeyCommand.Primary("Ctrl+Shift+K"), settings.KeyBindings[KeyCommand.Push]);
    }

    [Fact]
    public async Task KeyBindings_KeepUserValues_AddMissingDefaults_AndDropNulls()
    {
        var settings = await LoadAsync("""{ "KeyBindings": { "push": "Ctrl+P", "refresh": "", "update": null } }""");

        Assert.Equal("Ctrl+P", settings.KeyBindings["push"]);
        Assert.Equal("", settings.KeyBindings["refresh"]);
        // null is replaced with the default rather than preserved as disabled.
        Assert.Equal(KeyCommand.Primary("Ctrl+T"), settings.KeyBindings["update"]);
        Assert.Equal(KeyCommand.Primary("Ctrl+F"), settings.KeyBindings["FIND"]);
    }

    [Fact]
    public async Task InvalidUpdateMode_BecomesMerge()
    {
        var settings = await LoadAsync("""{ "Operations": { "UpdateMode": 42, "AutoStash": false } }""");
        Assert.Equal(PullMode.Merge, settings.Operations.UpdateMode);
        Assert.False(settings.Operations.AutoStash);
    }

    [Fact]
    public async Task RebaseMode_SurvivesARoundTrip()
    {
        Directory.CreateDirectory(_root);
        var service = new JsonSettingsService(Path.Combine(_root, "settings.json"));
        await service.SaveAsync(new AppSettings { Operations = new OperationSettings { UpdateMode = PullMode.Rebase, AutoStash = false } });

        var loaded = await service.LoadAsync();

        Assert.Equal(PullMode.Rebase, loaded.Operations.UpdateMode);
        Assert.False(loaded.Operations.AutoStash);
    }

    [WindowsFact]
    public async Task EditorSettings_BlankArgumentsFallBack_AndRepositoryKeysIgnoreCase()
    {
        var settings = await LoadAsync("""{ "Editor": { "CustomArguments": "  ", "RepositoryIdes": { "C:\\Code\\Repo": "vscode" } } }""");

        Assert.Equal("{file}", settings.Editor.CustomArguments);
        Assert.Equal("vscode", settings.Editor.RepositoryIdes[@"c:\code\repo"]);
    }
}

public sealed class SettingsViewModelOperationsTests
{
    private static SettingsViewModel Create(OperationSettings operations, Action changed, KeyBindingMap? keys = null, Action? open = null)
    {
        var editorSettings = new EditorSettings();
        var editor = new Branches.App.Ide.EditorService(() => editorSettings, () => { },
            new Branches.App.Ide.IdeDetector(new FakeIdeEnvironment()));
        return new SettingsViewModel(editor, editorSettings, @"C:\code\repo", operations, changed, keys, open);
    }

    [Fact]
    public void UpdateModeAndAutoStash_WriteThroughAndNotify()
    {
        var operations = new OperationSettings();
        var changes = 0;
        var viewModel = Create(operations, () => changes++);
        Assert.Equal(viewModel.UpdateModes[0], viewModel.SelectedUpdateMode);

        viewModel.SelectedUpdateMode = viewModel.UpdateModes[1];
        viewModel.AutoStash = false;

        Assert.Equal(PullMode.Rebase, operations.UpdateMode);
        Assert.False(operations.AutoStash);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void ExistingRebaseSetting_ShowsAsSelected()
    {
        var viewModel = Create(new OperationSettings { UpdateMode = PullMode.Rebase }, () => { });
        Assert.Equal(viewModel.UpdateModes[1], viewModel.SelectedUpdateMode);
    }

    [Fact]
    public void KeyProblemsAndHints_AreExposed_AndOpenSettingsFileIsOptional()
    {
        var keys = new KeyBindingMap(new Dictionary<string, string> { [KeyCommand.Push] = "Ctrl+Shift+Banana" });
        var opened = 0;
        var viewModel = Create(new OperationSettings(), () => { }, keys, () => opened++);

        Assert.True(viewModel.HasKeyProblems);
        Assert.Equal(KeyCommand.All.Count, viewModel.KeyHints.Count);
        Assert.True(viewModel.CanOpenSettingsFile);
        viewModel.OpenSettingsFileCommand.Execute(null);
        Assert.Equal(1, opened);

        Assert.False(Create(new OperationSettings(), () => { }).CanOpenSettingsFile);
        Assert.False(Create(new OperationSettings(), () => { }).HasKeyProblems);
    }
}

public sealed class GitErrorFormatterOperationTests
{
    private static GitOperationException Error(string stderr, bool timedOut = false) =>
        new("Общий заголовок", new GitResult(false, "", stderr, timedOut ? -1 : 1, timedOut));

    [Theory]
    [InlineData("error: Your local changes to the following files would be overwritten by merge:\n\ta.cs")]
    [InlineData("error: cannot pull with rebase: You have unstaged changes.")]
    [InlineData("error: cannot rebase: You have unstaged changes.")]
    [InlineData("error: The following untracked working tree files would be overwritten by checkout:\n\tx.txt")]
    public void LocalChangeBlocks_AreRecognised(string stderr)
    {
        Assert.True(GitErrorFormatter.IsLocalChangesBlock(Error(stderr)));
        Assert.Equal("Локальные изменения мешают операции", GitErrorFormatter.Describe(Error(stderr)).Title);
    }

    [Fact]
    public void ATimeout_IsNeverALocalChangesBlock()
    {
        Assert.False(GitErrorFormatter.IsLocalChangesBlock(Error("would be overwritten", timedOut: true)));
        Assert.False(GitErrorFormatter.IsNotFullyMerged(Error("not fully merged", timedOut: true)));
    }

    [Fact]
    public void LocalChangeFiles_AreTheTabIndentedLines()
    {
        var files = GitErrorFormatter.LocalChangeFiles(Error("error: would be overwritten:\n\tsrc/a.cs\n\tb.txt\nPlease commit"));
        Assert.Equal(["src/a.cs", "b.txt"], files);
        Assert.Empty(GitErrorFormatter.LocalChangeFiles(Error("fatal: nothing tabbed")));
    }

    [Fact]
    public void NotFullyMerged_IsRecognisedAndExplainedWithoutForbiddingForce()
    {
        var error = Error("error: The branch 'x' is not fully merged.");
        Assert.True(GitErrorFormatter.IsNotFullyMerged(error));
        var description = GitErrorFormatter.Describe(error);
        Assert.Equal("Ветка не слита", description.Title);
        Assert.DoesNotContain("намеренно отключено", description.Details);
    }

    [Theory]
    [InlineData("There is no tracking information for the current branch.", "У ветки нет upstream")]
    [InlineData("fatal: The current branch feature has no upstream branch.", "У ветки нет upstream")]
    [InlineData(" ! [rejected]        main -> main (non-fast-forward)", "Push отклонён")]
    [InlineData(" ! [rejected]        main -> main (fetch first)", "Push отклонён")]
    [InlineData(" ! [rejected]        main -> main (stale info)", "Push отклонён")]
    [InlineData("fatal: refusing to merge unrelated histories", "Истории не связаны")]
    public void NewOperationFailures_GetTheirOwnExplanation(string stderr, string title)
    {
        var description = GitErrorFormatter.Describe(Error(stderr));
        Assert.Equal(title, description.Title);
        Assert.Contains(stderr.Trim(), description.Details);
    }
}

public sealed class RemoteNamesTests
{
    [Fact]
    public void Split_TakesTheLongestMatchingRemote()
    {
        Assert.Equal(("origin", "feature/x"), RemoteNames.Split("origin/feature/x", ["origin", "up"]));
        Assert.Equal(("team/fork", "main"), RemoteNames.Split("team/fork/main", ["team", "team/fork"]));
        Assert.Equal(("team", "fork/main"), RemoteNames.Split("team/fork/main", ["team"]));
    }

    [Fact]
    public void Split_ReturnsNullWithoutAMatchingRemote_AndDoesNotMatchPartialNames()
    {
        Assert.Null(RemoteNames.Split("origin2/x", ["origin"]));
        Assert.Null(RemoteNames.Split("main", ["origin"]));
        Assert.Null(RemoteNames.Split("origin", ["origin"]));
        Assert.Null(RemoteNames.Split("origin/x", []));
    }
}

public sealed class GraphMetricsColumnsTests
{
    [Theory]
    [InlineData(900, 170, 120)]
    [InlineData(700, 170, 120)]
    [InlineData(699, 130, 120)]
    [InlineData(540, 130, 120)]
    [InlineData(539, 0, 120)]
    [InlineData(420, 0, 120)]
    [InlineData(419, 0, 0)]
    [InlineData(100, 0, 0)]
    public void UpdateForWidth_HidesAuthorThenDate_AsTheLogGetsNarrower(double width, double author, double date)
    {
        var metrics = new GraphMetrics();
        metrics.UpdateForWidth(width);
        Assert.Equal(author, metrics.AuthorWidth);
        Assert.Equal(date, metrics.DateWidth);
        Assert.Equal(author > 0, metrics.ShowAuthor);
        Assert.Equal(date > 0, metrics.ShowDate);
    }

    [Fact]
    public void WidthChanges_NotifyTheColumns()
    {
        var metrics = new GraphMetrics();
        var changed = new List<string?>();
        metrics.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        metrics.UpdateForWidth(300);
        Assert.Contains(nameof(GraphMetrics.ShowAuthor), changed);
        Assert.Contains(nameof(GraphMetrics.ShowDate), changed);
    }
}
