using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

public sealed class FilePreviewWindowTests
{
    private static DiffViewModel Diff(FakeGitService git, string path, string hash = "h01") =>
        new(git, FakeGitService.RepoPath, new DiffRequest(hash, new ChangedFile(ChangeKind.Modified, path)), hash);

    private static FileViewViewModel FileView(FakeGitService git, string path, string hash = "h01") =>
        new(git, FakeGitService.RepoPath, hash, new ChangedFile(ChangeKind.Modified, path), false, 0, hash);

    private static Window Owner()
    {
        var window = new Window { Width = 700, Height = 500 };
        window.Show();
        return window;
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(done());
    }

    [AvaloniaFact]
    public async Task DiffFiles_ReuseTheWindowAndKeepItsGeometryAndDisplayOptions()
    {
        var owner = Owner();
        try
        {
            var git = new FakeGitService();
            var previews = new FilePreviewWindows(owner, new FileViewingSettings());
            var first = Diff(git, "first.cs");
            var window = previews.OpenDiff(first);
            await Until(() => first.Document is not null);
            first.SideBySide = false;
            first.ShowWhitespace = true;
            first.SyntaxHighlighting = false;
            first.IgnoreWhitespace = true;
            first.FullFile = true;
            window.Width = 950;
            window.Height = 480;
            window.Position = new PixelPoint(90, 70);
            window.HScroll.Report(2000, 600);
            window.HScroll.Offset = 150;

            var second = Diff(git, "second.cs", "h02");
            Assert.Same(window, previews.OpenDiff(second));
            await Until(() => second.Document is not null);
            Assert.Single(owner.OwnedWindows);
            Assert.Same(second, window.DataContext);
            Assert.Contains("second.cs", window.Title);
            Assert.Equal("h02", second.Request.CommitHash);
            Assert.Equal(950, window.Width);
            Assert.Equal(480, window.Height);
            Assert.Equal(new PixelPoint(90, 70), window.Position);
            Assert.Equal(0, window.HScroll.Offset);
            Assert.False(second.SideBySide);
            Assert.True(second.ShowWhitespace);
            Assert.False(second.SyntaxHighlighting);
            Assert.True(second.IgnoreWhitespace);
            Assert.True(second.FullFile);
            Assert.Single(git.Calls, c => c.StartsWith("diff:h02:second.cs:"));
            window.HScroll.Report(2000, 600);
            window.HScroll.Offset = 100;
            first.SideBySide = true;
            Assert.Equal(100, window.HScroll.Offset);
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task ReplacingAnUnfinishedDiff_CancelsTheOldReadAndKeepsTheLatestFile()
    {
        var owner = Owner();
        try
        {
            var gate = new TaskCompletionSource();
            var git = new FakeGitService { DiffGate = gate };
            var previews = new FilePreviewWindows(owner, new FileViewingSettings());
            var first = Diff(git, "slow.cs");
            var window = previews.OpenDiff(first);
            await Until(() => first.IsLoading);
            git.DiffGate = null;
            var second = Diff(git, "latest.cs", "h02");
            Assert.Same(window, previews.OpenDiff(second));
            await Until(() => second.Document is not null && !first.IsLoading);
            gate.SetResult();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(first.Document);
            Assert.Same(second, window.DataContext);
            Assert.Contains("latest.cs", window.Title);
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task SettingCanChangeAtRuntime_AndClosedWindowsAreRecreated()
    {
        var owner = Owner();
        try
        {
            var git = new FakeGitService();
            var preference = new FileViewingSettings { OpenFilesInNewWindow = true };
            var previews = new FilePreviewWindows(owner, () => preference);
            var first = previews.OpenDiff(Diff(git, "first.cs"));
            var second = previews.OpenDiff(Diff(git, "second.cs"));
            Assert.NotSame(first, second);
            Assert.Equal(2, owner.OwnedWindows.Count);
            preference.OpenFilesInNewWindow = false;
            first.Close();
            Assert.Same(second, previews.OpenDiff(Diff(git, "third.cs")));
            await Until(() => ((DiffViewModel)second.DataContext!).Document is not null);
            second.Close();
            var reopened = previews.OpenDiff(Diff(git, "fourth.cs"));
            Assert.NotSame(second, reopened);
            Assert.Single(owner.OwnedWindows);
            await Until(() => ((DiffViewModel)reopened.DataContext!).Document is not null);
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task RevisionFiles_ReuseTheWindowAndReplaceContentAndTitle()
    {
        var owner = Owner();
        try
        {
            var git = new FakeGitService { FileContentFor = (path, _) => new FileContent(false, false, [path]) };
            var previews = new FilePreviewWindows(owner, new FileViewingSettings());
            var first = FileView(git, "first.cs");
            var window = previews.OpenFile(first);
            await Until(() => first.Content is not null);
            first.ShowWhitespace = true;
            first.SyntaxHighlighting = false;
            var second = FileView(git, "second.cs", "h02");
            Assert.Same(window, previews.OpenFile(second));
            await Until(() => second.Content is not null);
            Assert.Single(owner.OwnedWindows);
            Assert.Same(second, window.DataContext);
            Assert.Contains("second.cs", window.Title);
            Assert.Equal("second.cs", Assert.Single(second.Content!.Lines));
            Assert.True(second.ShowWhitespace);
            Assert.False(second.SyntaxHighlighting);
            window.Close();
            Assert.NotSame(window, previews.OpenFile(FileView(git, "third.cs")));
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task RevisionFiles_NewWindowPreferenceCreatesIndependentViews()
    {
        var owner = Owner();
        try
        {
            var git = new FakeGitService();
            var previews = new FilePreviewWindows(owner, new FileViewingSettings { OpenFilesInNewWindow = true });
            var first = previews.OpenFile(FileView(git, "first.cs"));
            var second = previews.OpenFile(FileView(git, "second.cs"));
            Assert.NotSame(first, second);
            Assert.Equal(2, owner.OwnedWindows.Count);
            Assert.Contains("first.cs", first.Title);
            Assert.Contains("second.cs", second.Title);
        }
        finally { owner.Close(); }
        await Task.CompletedTask;
    }

    private static void Invoke(object target, string method, params object?[] args) =>
        target.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, args);

    private static IEnumerable<FileNodeViewModel> Files(IEnumerable<FileNodeViewModel> nodes) =>
        nodes.SelectMany(n => n.IsFile ? new[] { n } : Files(n.Children));

    [AvaloniaFact]
    public async Task MainWindowAndComparison_ShareThePreviewAndRespectSettingsImmediately()
    {
        var git = new FakeGitService();
        var settings = new AppSettings { Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath };
        var vm = new MainWindowViewModel(git, new MemorySettingsService(settings));
        var owner = new MainWindow(vm);
        owner.Show();
        try
        {
            await Until(() => vm.Log.Rows.Count > 0);
            await vm.Details.ShowAsync(FakeGitService.RepoPath, git.LogCommits[0]);
            var file = Files(vm.Details.Files).First();
            vm.Details.SelectedFile = file;
            var showDiff = owner.CommitDetailsContent.FindControl<MenuItem>("ShowDiffItem")!;
            void OpenSelectedDiff() => showDiff.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            OpenSelectedDiff();
            var window = Assert.Single(owner.OwnedWindows.OfType<DiffWindow>());
            OpenSelectedDiff();
            Assert.Same(window, Assert.Single(owner.OwnedWindows.OfType<DiffWindow>()));
            var previews = (FilePreviewWindows)typeof(MainWindow).GetField("_filePreviews", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner)!;
            var comparison = new CompareViewModel("compare", "", [], "left", [], "right",
                [new ChangedFile(ChangeKind.Modified, "compared.cs")], "Files", false,
                f => Diff(git, f.Path), showCommits: false);
            var compareWindow = new CompareWindow(comparison, previews);
            compareWindow.Show(owner);
            Invoke(compareWindow, "OpenDiff", Files(comparison.Files).Single());
            Assert.Same(window, Assert.Single(owner.OwnedWindows.OfType<DiffWindow>()));
            Assert.Equal("compared.cs", ((DiffViewModel)window.DataContext!).Title);
            compareWindow.Close();
            Assert.True(window.IsVisible);
            vm.FileViewing.OpenFilesInNewWindow = true;
            OpenSelectedDiff();
            Assert.Equal(2, owner.OwnedWindows.OfType<DiffWindow>().Count());
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task RevisionBrowser_UsesTheSharedFilePreview()
    {
        var owner = Owner();
        try
        {
            var git = new FakeGitService();
            var previews = new FilePreviewWindows(owner, new FileViewingSettings());
            var browser = new RevisionFilesWindow("commit", "", ["first.cs", "second.cs"],
                path => FileView(git, path), previews);
            browser.Show(owner);
            var files = browser.FindControl<ListBox>("FilesList")!;
            files.SelectedIndex = 0;
            Invoke(browser, "OpenSelected");
            var window = Assert.Single(owner.OwnedWindows.OfType<FileViewWindow>());
            files.SelectedIndex = 1;
            Invoke(browser, "OpenSelected");
            Assert.Same(window, Assert.Single(owner.OwnedWindows.OfType<FileViewWindow>()));
            await Until(() => ((FileViewViewModel)window.DataContext!).Content is not null);
            Assert.Contains("second.cs", window.Title);
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task PreloadedDiff_ResetsUnavailableGitOptionsOnReplacement()
    {
        var owner = Owner();
        try
        {
            var git = new FakeGitService();
            var previews = new FilePreviewWindows(owner, new FileViewingSettings());
            var first = Diff(git, "first.cs");
            var window = previews.OpenDiff(first);
            await Until(() => first.Document is not null);
            first.IgnoreWhitespace = true;
            first.FullFile = true;
            var preloaded = new DiffViewModel(git, FakeGitService.RepoPath,
                new DiffRequest("shelf", new ChangedFile(ChangeKind.Modified, "shelved.cs")), "shelf") { Preloaded = first.Document };
            Assert.Same(window, previews.OpenDiff(preloaded));
            await Until(() => preloaded.Document is not null);
            Assert.False(preloaded.FullFile);
            Assert.False(preloaded.IgnoreWhitespace);
            Assert.DoesNotContain(git.Calls, c => c.StartsWith("diff:shelf:"));
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task FileListSelectors_SynchronizeAndControlTheNextPreview()
    {
        var preference = new FileViewingSettings();
        var firstSelector = new PreviewWindowSelector { DataContext = preference };
        var secondSelector = new PreviewWindowSelector { DataContext = preference };
        var owner = new Window { Content = new StackPanel { Children = { firstSelector, secondSelector } } };
        owner.Show();
        try
        {
            var git = new FakeGitService();
            var previews = new FilePreviewWindows(owner, preference);
            var first = previews.OpenDiff(Diff(git, "first.cs"));
            firstSelector.FindControl<MenuItem>("NewWindowItem")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Assert.True(preference.OpenFilesInNewWindow);
            Assert.True(secondSelector.FindControl<MenuItem>("NewWindowItem")!.IsChecked);
            var second = previews.OpenDiff(Diff(git, "second.cs"));
            Assert.NotSame(first, second);
            secondSelector.FindControl<MenuItem>("SameWindowItem")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Assert.False(preference.OpenFilesInNewWindow);
            Assert.True(firstSelector.FindControl<MenuItem>("SameWindowItem")!.IsChecked);
            Assert.Same(second, previews.OpenDiff(Diff(git, "third.cs")));
            await Until(() => ((DiffViewModel)second.DataContext!).Document is not null);
            Assert.Null(second.FindControl<CheckBox>("OpenFilesInNewWindowBox"));
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public void SettingsCheckbox_UpdatesThePreferenceWithoutRestart()
    {
        var editorSettings = new EditorSettings();
        var editor = new Branches.App.Ide.EditorService(() => editorSettings, () => { },
            new Branches.App.Ide.IdeDetector(new FakeIdeEnvironment()));
        var vm = new SettingsViewModel(editor, editorSettings, null);
        var settings = new FileViewingSettings();
        var saves = 0;
        settings.PropertyChanged += (_, _) => saves++;
        vm.AttachFileViewing(settings);
        var window = new SettingsWindow(vm);
        window.Show();
        try
        {
            var box = window.FindControl<CheckBox>("OpenFilesInNewWindowBox")!;
            Assert.False(box.IsChecked);
            box.IsChecked = true;
            Assert.True(settings.OpenFilesInNewWindow);
            Assert.Equal(1, saves);
            box.IsChecked = false;
            Assert.False(settings.OpenFilesInNewWindow);
            Assert.Equal(2, saves);
            if (Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR") is { } directory)
            {
                Directory.CreateDirectory(directory);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
#pragma warning disable CS0618
                window.CaptureRenderedFrame()!.Save(Path.Combine(directory, "settings-file-viewing.png"));
#pragma warning restore CS0618
            }
        }
        finally { window.Close(); }
    }
}

public sealed class FileViewingSettingsTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("file-view-settings");
    public void Dispose() => TestGit.DeleteDirectory(_root);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreferenceSurvivesSaveAndLoad(bool separate)
    {
        var service = new JsonSettingsService(Path.Combine(_root, "settings.json"));
        await service.SaveAsync(new AppSettings { FileViewing = new FileViewingSettings { OpenFilesInNewWindow = separate } });
        Assert.Equal(separate, (await service.LoadAsync()).FileViewing.OpenFilesInNewWindow);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{ \"FileViewing\": null }")]
    public async Task OldOrNullSettings_DefaultToReusingWindows(string json)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "settings.json");
        await File.WriteAllTextAsync(path, json);
        Assert.False((await new JsonSettingsService(path).LoadAsync()).FileViewing.OpenFilesInNewWindow);
    }
}
