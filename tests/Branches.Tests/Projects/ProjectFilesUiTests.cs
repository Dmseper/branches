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
    public async Task FileTreeCreatesRenamesMovesAndCopiesWithoutOverwritingTheOriginal()
    {
        var repo = TestGit.CreateRepository(_root, "tree");
        var vm = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
            { Repositories = [repo], SelectedRepository = repo }), watchers: new FakeWatcherFactory());
        var window = new MainWindow(vm) { Width = 1100, Height = 760 };
        window.Show();
        var files = vm.ProjectFiles;
        var list = window.ProjectFilesView.FindControl<ListBox>("ProjectFilesList")!;
        var command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            list.Focus();
            window.KeyPress(key, modifiers, default, null);
        }
        async Task NameAsync(string name)
        {
            await Until(() => window.OwnedWindows.OfType<BranchInputDialog>().Any());
            var dialog = window.OwnedWindows.OfType<BranchInputDialog>().Single();
            dialog.FindControl<TextBox>("InputBox")!.Text = name;
            dialog.FindControl<Button>("AcceptButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        try
        {
            await Until(() => vm.Log.Rows.Count > 0);
            vm.ToggleLeftPanel(LeftPanelMode.Files);
            await Until(() => files.Rows.Any(r => r.Name == "file.txt"));
            files.SelectedRow = files.Rows.Single(r => r.Name == "file.txt");
            const string original = "Edited before rename\n";
            await vm.OpenProjectFileAsync(files.SelectedRow);
            vm.WorkingFile!.WorkingText = original;
            Press(Key.F2);
            await NameAsync("renamed.txt");
            await Until(() => files.SelectedRow?.Name == "renamed.txt" && vm.WorkingFile is { Title: "renamed.txt", IsLoading: false });
            Assert.Equal(original, File.ReadAllText(Path.Combine(repo, "renamed.txt")));
            Press(Key.N, command | RawInputModifiers.Shift);
            await NameAsync("folder");
            await Until(() => files.SelectedRow?.Name == "folder");
            var folder = files.SelectedRow;
            files.SelectedRow = files.Rows.Single(r => r.Name == "renamed.txt");
            Press(Key.X, command);
            files.SelectedRow = folder;
            Press(Key.V, command);
            var move = await MoveDialogAsync(window, "renamed.txt", "folder/renamed.txt");
            move.FindControl<Button>("CancelButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(original, File.ReadAllText(Path.Combine(repo, "renamed.txt")));
            Assert.False(File.Exists(Path.Combine(repo, "folder", "renamed.txt")));
            Assert.Equal("renamed.txt", vm.WorkingFile?.Title);
            Press(Key.V, command);
            move = await MoveDialogAsync(window, "renamed.txt", "folder/renamed.txt");
            move.FindControl<Button>("ConfirmButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => files.SelectedRow?.Entry.RelativePath == "folder/renamed.txt" &&
                vm.WorkingFile is { Title: "folder/renamed.txt", IsLoading: false });
            Assert.False(File.Exists(Path.Combine(repo, "renamed.txt")));
            Press(Key.C, command);
            Press(Key.V, command);
            await NameAsync("second.txt");
            await Until(() => files.SelectedRow?.Name == "second.txt");
            Assert.Equal(original, File.ReadAllText(Path.Combine(repo, "folder", "second.txt")));
            Press(Key.Delete);
            await Until(() => window.OwnedWindows.OfType<ConfirmDialog>().Any());
            var confirm = window.OwnedWindows.OfType<ConfirmDialog>().Single();
            Assert.True(confirm.IsDanger);
            confirm.FindControl<Button>("CancelButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(original, File.ReadAllText(Path.Combine(repo, "folder", "second.txt")));
            Press(Key.N, command);
            await NameAsync("blank.txt");
            await Until(() => vm.WorkingFile is { Title: "folder/blank.txt", IsLoading: false });
            Assert.Empty(File.ReadAllText(Path.Combine(repo, "folder", "blank.txt")));
            TestGit.Run(repo, "diff", "--cached", "--exit-code");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DraggingAFileOntoAFolderRequiresConfirmationBeforeMovingButNotCopying()
    {
        var repo = TestGit.CreateRepository(_root, "drag");
        Directory.CreateDirectory(Path.Combine(repo, "dest"));
        var vm = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
            { Repositories = [repo], SelectedRepository = repo }), watchers: new FakeWatcherFactory());
        var window = new MainWindow(vm) { Width = 1024, Height = 680 };
        window.Show();
        var list = window.ProjectFilesView.FindControl<ListBox>("ProjectFilesList")!;
        Point At(string name)
        {
            var row = vm.ProjectFiles.Rows.Single(r => r.Name == name);
            var item = list.ContainerFromIndex(vm.ProjectFiles.Rows.IndexOf(row))!;
            return item.TranslatePoint(new Point(90, item.Bounds.Height / 2), window)!.Value;
        }
        try
        {
            await Until(() => vm.Log.Rows.Count > 0);
            vm.ToggleLeftPanel(LeftPanelMode.Files);
            await Until(() => vm.ProjectFiles.Rows.Any(r => r.Name == "file.txt"));
            DesignSystemTests.Settle(window);
            var target = At("dest");
            window.MouseDown(At("file.txt"), MouseButton.Left);
            window.MouseMove(target, RawInputModifiers.LeftMouseButton);
            Assert.Contains("dropTarget", list.ContainerFromIndex(1)!.Classes);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.MouseUp(target, MouseButton.Left);
            Assert.DoesNotContain("dropTarget", list.ContainerFromIndex(1)!.Classes);
            Assert.True(File.Exists(Path.Combine(repo, "file.txt")));
            window.MouseDown(At("file.txt"), MouseButton.Left);
            window.MouseMove(target, RawInputModifiers.LeftMouseButton);
            window.MouseUp(target, MouseButton.Left);
            var dialog = await MoveDialogAsync(window, "file.txt", "dest/file.txt");
            Assert.True(File.Exists(Path.Combine(repo, "file.txt")));
            Assert.False(File.Exists(Path.Combine(repo, "dest", "file.txt")));
            DesignSnapshots.Save(dialog, "files", "confirm-move.png");
            dialog.FindControl<Button>("ConfirmButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => vm.ProjectFiles.SelectedRow?.Entry.RelativePath == "dest/file.txt");
            Assert.Equal("initial", File.ReadAllText(Path.Combine(repo, "dest", "file.txt")));
            Assert.False(File.Exists(Path.Combine(repo, "file.txt")));
            DesignSystemTests.Settle(window);
            var root = At("drag");
            var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Alt : RawInputModifiers.Control;
            window.MouseDown(At("file.txt"), MouseButton.Left);
            window.MouseMove(root, RawInputModifiers.LeftMouseButton | modifier);
            window.MouseUp(root, MouseButton.Left, modifier);
            await Until(() => vm.ProjectFiles.SelectedRow?.Entry.RelativePath == "file.txt");
            Assert.Equal("initial", File.ReadAllText(Path.Combine(repo, "dest", "file.txt")));
            Assert.Equal("initial", File.ReadAllText(Path.Combine(repo, "file.txt")));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FolderMoveConfirmsTheResolvedNameAndEscapeKeepsBothFolders()
    {
        var repo = TestGit.CreateRepository(_root, "move");
        Directory.CreateDirectory(Path.Combine(repo, "dest", "src"));
        Directory.CreateDirectory(Path.Combine(repo, "src"));
        File.WriteAllText(Path.Combine(repo, "src", "work.txt"), "draft");
        var vm = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
            { Repositories = [repo], SelectedRepository = repo }), watchers: new FakeWatcherFactory());
        var window = new MainWindow(vm);
        window.Show();
        try
        {
            await Until(() => vm.Log.Rows.Count > 0);
            vm.ToggleLeftPanel(LeftPanelMode.Files);
            var files = vm.ProjectFiles;
            await Until(() => files.Rows.Any(r => r.Name == "src"));
            var command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.ProjectFilesView.FindControl<ListBox>("ProjectFilesList")!.Focus();
            files.SelectedRow = files.Rows.Single(r => r.Name == "src");
            window.KeyPress(Key.X, command, PhysicalKey.X, null);
            files.SelectedRow = files.Rows.Single(r => r.Name == "dest");
            window.KeyPress(Key.V, command, PhysicalKey.V, null);
            await Until(() => window.OwnedWindows.OfType<BranchInputDialog>().Any());
            var rename = Assert.Single(window.OwnedWindows.OfType<BranchInputDialog>());
            rename.FindControl<TextBox>("InputBox")!.Text = "new-src";
            rename.FindControl<Button>("AcceptButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var dialog = await MoveDialogAsync(window, "src", "dest/new-src");
            Assert.Equal(L.T("projectFiles.moveFolder"), dialog.Title);
            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await Until(() => !dialog.IsVisible);
            Assert.Equal("draft", File.ReadAllText(Path.Combine(repo, "src", "work.txt")));
            Assert.True(Directory.Exists(Path.Combine(repo, "dest", "src")));
            Assert.False(Directory.Exists(Path.Combine(repo, "dest", "new-src")));
        }
        finally { window.Close(); }
    }

    private static async Task<ConfirmDialog> MoveDialogAsync(Window window, string from, string to)
    {
        await Until(() => window.OwnedWindows.OfType<ConfirmDialog>().Any());
        var dialog = Assert.Single(window.OwnedWindows.OfType<ConfirmDialog>());
        DesignSystemTests.Settle(dialog);
        var message = dialog.FindControl<TextBlock>("MessageText")!.Text!;
        Assert.Equal(L.T("projectFiles.movePaths", from, to), message);
        Assert.True(dialog.FindControl<Button>("CancelButton")!.IsFocused);
        Assert.False(dialog.FindControl<Button>("ConfirmButton")!.IsDefault);
        return dialog;
    }

    [AvaloniaFact]
    public async Task FileMenuTargetsTheRightClickedRowAndProtectsTheProjectRoot()
    {
        var repo = TestGit.CreateRepository(_root, "menu");
        var vm = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
            { Repositories = [repo], SelectedRepository = repo }), watchers: new FakeWatcherFactory());
        var window = new MainWindow(vm) { Width = 1024, Height = 680 };
        window.Show();
        var list = window.ProjectFilesView.FindControl<ListBox>("ProjectFilesList")!;
        var menu = list.ContextMenu!;
        var trash = menu.Items.OfType<MenuItem>().Single(i => i.Name == "TrashItem");
        void RightClick(int index)
        {
            DesignSystemTests.Settle(window);
            var row = list.ContainerFromIndex(index)!;
            var p = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;
            window.MouseDown(p, MouseButton.Right);
            window.MouseUp(p, MouseButton.Right);
            DesignSystemTests.Settle(window);
            Assert.True(menu.IsOpen);
        }
        try
        {
            await Until(() => vm.Log.Rows.Count > 0);
            vm.ToggleLeftPanel(LeftPanelMode.Files);
            await Until(() => vm.ProjectFiles.Rows.Any(r => r.Name == "file.txt"));
            RightClick(0);
            Assert.False(trash.IsEnabled);
            menu.Close();
            RightClick(1);
            Assert.Equal("file.txt", vm.ProjectFiles.SelectedRow?.Name);
            Assert.True(trash.IsEnabled);
            DesignSnapshots.Save(TopLevel.GetTopLevel(menu)!, "files", "file-actions.png");
            trash.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
            var dialog = Assert.Single(window.OwnedWindows.OfType<ConfirmDialog>());
            Assert.Contains("file.txt", dialog.FindControl<TextBlock>("MessageText")!.Text);
            dialog.FindControl<Button>("CancelButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(File.Exists(Path.Combine(repo, "file.txt")));
        }
        finally { window.Close(); }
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
