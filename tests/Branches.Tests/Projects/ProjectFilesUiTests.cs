using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;
using Branches.App.Views.Controls;

namespace Branches.Tests;

public sealed class ProjectFilesUiTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("files-ui");
    public void Dispose() => TestGit.DeleteDirectory(_root);
    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
        Dispatcher.UIThread.RunJobs();
        Assert.True(condition());
    }

    [AvaloniaFact]
    public async Task FilesPanelPicksUpNewFilesOnItsRefreshTimer()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var settings = new MemorySettingsService(new AppSettings { Repositories = [repo], SelectedRepository = repo });
        var vm = new MainWindowViewModel(new GitService(), settings, watchers: new FakeWatcherFactory());
        var window = new MainWindow(vm) { Width = 1000, Height = 700 };
        window.Show();
        window.Activate();
        try
        {
            await Until(() => vm.Log.Rows.Count > 0);
            Assert.True(window.IsActive);
            vm.ToggleLeftPanel(LeftPanelMode.Files);
            await Until(() => vm.ProjectFiles.Rows.Any(row => row.Name == "file.txt"));
            await vm.ProjectFiles.RefreshGitStatusAsync();
            File.WriteAllText(Path.Combine(repo, "External.cs"), "class External {}");

            await Until(() => vm.ProjectFiles.Rows.Any(row =>
                row.Name == "External.cs" && row.GitStatus == ProjectFileStatus.Untracked));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ProjectSearchSwitchesScopeAndOpensMatchingFile()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var folder = Directory.CreateDirectory(Path.Combine(repo, "needle-folder"));
        File.WriteAllText(Path.Combine(folder.FullName, "needle.txt"), "working copy");
        var settings = new MemorySettingsService(new AppSettings { Repositories = [repo], SelectedRepository = repo });
        var vm = new MainWindowViewModel(new GitService(), settings);
        var window = new MainWindow(vm);
        window.Show();
        try
        {
            await Until(() => vm.Log.Rows.Count > 0);
            window.KeyPress(Key.F, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control, PhysicalKey.F, "f");
            var dialog = Assert.Single(window.OwnedWindows.OfType<ProjectSearchDialog>());
            var query = dialog.FindControl<TextBox>("Query")!;
            var results = dialog.FindControl<ListBox>("Results")!;
            query.Text = "NEEDLE";
            await Until(() => results.SelectedItem is ProjectFileEntry { Name: "needle.txt" });
            dialog.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            await Until(() => results.Items.Count == 2);
            Assert.Contains(results.Items.OfType<ProjectFileEntry>(), entry => entry.IsDirectory && entry.Name == "needle-folder");
            dialog.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, null);
            await Until(() => results.SelectedItem is ProjectFileEntry { Name: "needle.txt" });
            dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Until(() => vm.WorkingFile?.Content is not null);
            Assert.True(vm.IsFilesShown);
            Assert.Equal(["working copy"], vm.WorkingFile!.Content!.Lines);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ProjectSearchFooterOpensTheSelectedResultAndCanCancel()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        Directory.CreateDirectory(Path.Combine(repo, "needle-folder"));
        var owner = new Window();
        owner.Show();
        try
        {
            var dialog = new ProjectSearchDialog(repo, false);
            var result = dialog.ShowDialog<ProjectFileEntry?>(owner);
            var query = dialog.FindControl<TextBox>("Query")!;
            var open = dialog.FindControl<Button>("OpenButton")!;
            Assert.False(open.IsEnabled);
            Assert.Equal(L.T("projectFiles.search"), query.PlaceholderText);

            dialog.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.Equal(L.T("projectFiles.entryHint"), query.PlaceholderText);
            query.Text = "needle";
            await Until(() => open.IsEnabled);
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(result.IsCompleted);
            Assert.Equal("needle-folder", (await result)?.Name);

            var cancelledDialog = new ProjectSearchDialog(repo, false);
            var cancelled = cancelledDialog.ShowDialog<ProjectFileEntry?>(owner);
            cancelledDialog.FindControl<Button>("CancelButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(cancelled.IsCompleted);
            Assert.Null(await cancelled);
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task OpeningWorkingFilesFromTreeMarksGitChangesBesideTheirLineNumbers()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var path = Path.Combine(repo, "file.txt");
        File.WriteAllText(path, "heading\nbefore\nanchor one\nremove me\nanchor two\nend\nremove last\n");
        File.WriteAllText(Path.Combine(repo, "clean.txt"), "unchanged\n");
        File.WriteAllText(Path.Combine(repo, "empty.txt"), "will be deleted\n");
        TestGit.Run(repo, "add", "--", "file.txt", "clean.txt", "empty.txt");
        TestGit.Run(repo, "commit", "-m", "prepare line changes");
        File.WriteAllText(path, "heading\nafter\nanchor one\nremove me\nanchor two\nend\nremove last\n");
        TestGit.Run(repo, "add", "--", "file.txt");
        File.WriteAllText(path, "heading\nafter\nanchor one\nanchor two\nnew line\nend\n");
        File.WriteAllText(Path.Combine(repo, "new.txt"), "untracked\nsecond line\n");
        File.WriteAllText(Path.Combine(repo, "empty.txt"), "");
        File.WriteAllText(Path.Combine(repo, ".gitignore"), ".env\n");
        File.WriteAllText(Path.Combine(repo, ".env"), "MODE=local\n");

        var settings = new MemorySettingsService(new AppSettings { Repositories = [repo], SelectedRepository = repo });
        var vm = new MainWindowViewModel(new GitService(), settings, watchers: new FakeWatcherFactory());
        var window = new MainWindow(vm) { Width = 1000, Height = 700 };
        window.Show();
        try
        {
            await Until(() => vm.Log.Rows.Count > 0);
            vm.ToggleLeftPanel(LeftPanelMode.Files);
            await Until(() => vm.ProjectFiles.Rows.Any(row => row.Name == "file.txt"));
            var tree = window.FindControl<ProjectFilesView>("ProjectFilesView")!.FindControl<ListBox>("ProjectFilesList")!;
            var preview = window.FindControl<FileContentView>("InlineFilePreview")!;

            async Task OpenFromTree(string file)
            {
                vm.ProjectFiles.SelectedRow = vm.ProjectFiles.Rows.Single(row => row.Name == file);
                tree.Focus();
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                await Until(() => vm.WorkingFile is { IsLoading: false, Content: not null } view && view.Title == file);
                window.UpdateLayout();
            }

            static IEnumerable<Border> Markers(Control view, string marker) => view.GetVisualDescendants().OfType<Border>()
                .Where(border => border.IsEffectivelyVisible && border.Background is not null && border.Classes.Contains(marker));
            int[] MarkedLines(string marker) => Markers(preview, marker)
                .Select(border => Assert.IsType<CodeLineRow>(border.DataContext).Number).ToArray();

            await OpenFromTree("file.txt");
            Assert.Equal([2], MarkedLines("git-modified"));
            Assert.Equal([5], MarkedLines("git-added"));
            Assert.Equal([4], MarkedLines("git-deleted-before"));
            Assert.Equal([6], MarkedLines("git-deleted-after"));
            DesignSnapshots.Save(window, "files", "project-file-line-changes.png");

            preview.FindControl<Button>("OpenInNewWindowButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var detached = Assert.Single(window.OwnedWindows.OfType<FileViewWindow>());
            await Until(() => detached.DataContext is FileViewViewModel { IsLoading: false, Content: not null });
            detached.UpdateLayout();
            Assert.Equal(2, Assert.IsType<CodeLineRow>(Assert.Single(Markers(detached, "git-modified")).DataContext).Number);
            detached.Close();

            await OpenFromTree(".env");
            Assert.Equal(["MODE=local"], vm.WorkingFile!.Content!.Lines);
            Assert.Empty(MarkedLines("git-added"));

            await OpenFromTree("new.txt");
            Assert.Equal([1, 2], MarkedLines("git-added"));
            Assert.Empty(MarkedLines("git-modified"));

            await OpenFromTree("clean.txt");
            Assert.Empty(MarkedLines("git-modified"));
            Assert.Empty(MarkedLines("git-added"));
            Assert.Empty(MarkedLines("git-deleted-before"));
            Assert.Empty(MarkedLines("git-deleted-after"));

            await OpenFromTree("empty.txt");
            var blank = Assert.Single(vm.WorkingFile!.Rows);
            Assert.Equal((1, ""), (blank.Number, blank.Text));
            Assert.Single(Markers(preview, "git-deletion-marker"));

            var code = Assert.Single(preview.GetVisualDescendants().OfType<CodeText>(), item => item.IsEffectivelyVisible);
            var point = code.TranslatePoint(new Point(4, code.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            window.KeyTextInput("first line");
            var emptyFilePath = Path.Combine(repo, "empty.txt");
            await Until(() => TestGit.HasFileText(emptyFilePath, "first line"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FilesToolWindowIsLazyAndVirtualized_AndKeyboardOpensWorkingPreview()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        Directory.CreateDirectory(Path.Combine(repo, "src"));
        File.WriteAllText(Path.Combine(repo, "src", "current.cs"), "// working copy");
        for (var i = 0; i < 1000; i++) File.WriteAllText(Path.Combine(repo, $"f{i:D4}.txt"), "text");
        var settings = new MemorySettingsService(new AppSettings { Repositories = [repo], SelectedRepository = repo });
        var vm = new MainWindowViewModel(new GitService(), settings);
        var window = new MainWindow(vm) { Width = 1200, Height = 780 };
        window.Show();
        try
        {
            await Until(() => vm.Log.Rows.Count > 0);
            Assert.Empty(vm.ProjectFiles.Rows);
            var button = window.FindControl<ToggleButton>("FilesToolButton")!;
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Until(() => vm.ProjectFiles.Rows.Count > 1000 && !vm.ProjectFiles.IsRefreshing);
            Assert.True(vm.IsFilesShown);
            var view = window.FindControl<ProjectFilesView>("ProjectFilesView")!;
            var list = view.FindControl<ListBox>("ProjectFilesList")!;
            window.UpdateLayout();
            Assert.InRange(list.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 100);
            vm.ProjectFiles.SelectedRow = vm.ProjectFiles.Rows.Single(n => n.Name == "src");
            list.Focus();
            Assert.Equal("src", vm.ProjectFiles.SelectedRow?.Name);
            Assert.True(list.IsKeyboardFocusWithin);
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            Assert.True(vm.ProjectFiles.Rows.Single(n => n.Name == "src").IsExpanded);
            await Until(() => vm.ProjectFiles.Rows.Any(n => n.Name == "current.cs"));
            var treeFile = vm.ProjectFiles.Rows.Single(n => n.Name == "current.cs");
            Assert.NotNull(treeFile.FileIcon);
            vm.ProjectFiles.SelectedRow = treeFile;
            list.Focus();
            vm.ProjectFiles.SearchText = "current";
            await vm.ProjectFiles.SearchTask;
            var searchFile = Assert.Single(vm.ProjectFiles.Rows);
            Assert.Same(treeFile.FileIcon, searchFile.FileIcon);
            vm.ProjectFiles.SelectedRow = searchFile;
            list.Focus();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Equal("", vm.ProjectFiles.SearchText);
            if (Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR") is { } screenshots)
            {
                Directory.CreateDirectory(screenshots);
                window.UpdateLayout();
#pragma warning disable CS0618
                window.CaptureRenderedFrame()!.Save(Path.Combine(screenshots, "project-files.png"));
#pragma warning restore CS0618
            }
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Until(() => vm.WorkingFile?.Content is not null);
            Assert.Empty(window.OwnedWindows);
            Assert.Equal(["// working copy"], vm.WorkingFile!.Content!.Lines);
            vm.ProjectFiles.ShowIgnored = true;
            Assert.True(settings.Value.Layout.ShowIgnoredProjectFiles);
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.False(vm.IsFilesShown);
            Assert.False(vm.BranchesPanelVisible);
        }
        finally { window.Close(); }
    }
}
