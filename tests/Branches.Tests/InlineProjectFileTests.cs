using System.Text;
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

public sealed class InlineProjectFileTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("inline-files");
    public void Dispose() => TestGit.DeleteDirectory(_root);
    private static async Task Until(Func<bool> ready)
    {
        for (var i = 0; i < 500; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (ready()) return;
            await Task.Delay(10);
        }
        Assert.True(ready());
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkingCopyKeepsHighlightedRowsWhileTypingAndAutosaves(bool detached)
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var file = Path.Combine(repo, "edit.cs");
        File.WriteAllText(file, "int a;\n", new UTF8Encoding(true));
        var vm = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
        {
            Repositories = [repo], SelectedRepository = repo, CloseToTray = false
        }));
        var owner = new MainWindow(vm) { Width = 1024, Height = 700 };
        owner.Show();
        Window target = owner;
        try
        {
            var view = await OpenInlineFileAsync(owner, vm, "edit.cs");
            if (detached)
            {
                view.FindControl<Button>("OpenInNewWindowButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                target = Assert.Single(owner.OwnedWindows.OfType<FileViewWindow>());
                view = target.FindControl<FileContentView>("Viewer")!;
            }

            var model = Assert.IsType<FileViewViewModel>(view.DataContext);
            var list = Assert.IsType<ListBox>(view.FindControl<ListBox>("LinesList"));
            await Until(() => model is { IsLoading: false, Content: not null } && list.GetRealizedContainers().Any());
            Assert.Null(view.FindControl<Button>("EditWorkingFileButton"));
            var first = Assert.Single(list.ContainerFromIndex(0)!.GetVisualDescendants().OfType<CodeText>());
            var point = first.TranslatePoint(new Avalonia.Point(1, first.Bounds.Height / 2), target)!.Value;
            target.MouseDown(point, MouseButton.Left);
            target.MouseUp(point, MouseButton.Left);
            await Until(() => view.FindControl<TextBox>("WorkingEditor") is { IsFocused: true });
            target.KeyTextInput("static ");
            await Until(() => model.Rows[0].Text == "static int a;");
            Assert.True(list.IsEffectivelyVisible);
            Assert.Equal("1", model.Rows[0].NumberText);
            Assert.Contains(model.Rows[0].Runs, run => run.Text == "static" && run.Kind == Branches.App.Highlight.SpanKind.Keyword);
            await Until(() => TestGit.HasFileText(file, "static int a;\n"));
            Assert.Equal(new UTF8Encoding(true).GetPreamble(), File.ReadAllBytes(file)[..3]);
            DesignSnapshots.Save(target, "files", detached ? "direct-editor-detached.png" : "direct-editor-inline.png");
            if (detached)
            {
                target.KeyTextInput("readonly ");
                target.Close();
                await Until(() => !target.IsVisible);
                Assert.Equal("static readonly int a;\n", File.ReadAllText(file));
            }
        }
        finally
        {
            if (!ReferenceEquals(owner, target) && target.IsVisible) target.Close();
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task NavigationFlushesEditsAndOffersToKeepOrDiscardAfterAConflict()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var other = TestGit.CreateRepository(_root, "other");
        var first = Path.Combine(repo, "first.txt");
        File.WriteAllText(first, "original\n");
        File.WriteAllText(Path.Combine(repo, "second.txt"), "next\n");
        var vm = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
        {
            Repositories = [repo, other], SelectedRepository = repo, CloseToTray = false
        }));
        var window = new MainWindow(vm) { Width = 1024, Height = 700 };
        window.Show();
        try
        {
            await Until(() => vm.Log.Rows.Count > 0);
            vm.ToggleLeftPanel(LeftPanelMode.Files);
            await Until(() => vm.ProjectFiles.Rows.Any(row => row.Name == "second.txt"));
            var a = vm.ProjectFiles.Rows.Single(row => row.Name == "first.txt");
            var b = vm.ProjectFiles.Rows.Single(row => row.Name == "second.txt");
            var fileList = window.FindControl<ProjectFilesView>("ProjectFilesView")!.FindControl<ListBox>("ProjectFilesList")!;
            Open(a);
            await Until(() => vm.WorkingFile is { Title: "first.txt", IsLoading: false, Content: not null });
            WriteDraft("draft\n");
            vm.ToggleLeftPanel(LeftPanelMode.Branches);
            vm.ToggleLeftPanel(LeftPanelMode.Files);
            Assert.Equal("draft\n", vm.WorkingFile!.WorkingText);
            var selectedProject = vm.SelectedRepository;
            window.Hide();
            window.ShowFromTray();
            DesignSystemTests.Settle(window);
            Assert.Same(selectedProject, vm.Repositories.Single(project => project.Path == repo));
            Assert.Equal("draft\n", vm.WorkingFile!.WorkingText);

            Open(b);
            await Until(() => vm.WorkingFile is { Title: "second.txt", IsLoading: false });
            Assert.Equal("draft\n", File.ReadAllText(first));

            Open(a);
            await Until(() => vm.WorkingFile is { Title: "first.txt", IsLoading: false });
            WriteDraft("keep unsaved\n");
            File.WriteAllText(first, "external first\n");
            Open(b);
            await Choose(L.T("common.cancel"));
            Assert.Equal("first.txt", vm.WorkingFile?.Title);
            Assert.Equal("keep unsaved\n", vm.WorkingFile?.WorkingText);
            Open(b);
            await Choose(L.T("diff.discardWorkingEditsButton"));
            await Until(() => vm.WorkingFile is { Title: "second.txt", IsLoading: false });
            Assert.Equal("external first\n", File.ReadAllText(first));

            WriteDraft("stay open\n");
            File.WriteAllText(Path.Combine(repo, "second.txt"), "changed externally\n");
            var repoButton = window.FindControl<Button>("RepoButton")!;
            repoButton.Flyout!.ShowAt(repoButton);
            var repoList = window.FindControl<ListBox>("RepositoryList")!;
            repoList.SelectedItem = vm.Repositories.Single(project => project.Path == other);
            await Choose(L.T("common.cancel"));
            await Until(() => ReferenceEquals(repoList.SelectedItem, vm.SelectedRepository));
            Assert.Equal(repo, vm.SelectedRepository?.Path);
            Assert.Equal("stay open\n", vm.WorkingFile?.WorkingText);

            vm.ToggleLeftPanel(LeftPanelMode.Branches);
            repoButton.Flyout.ShowAt(repoButton);
            repoList.SelectedItem = vm.Repositories.Single(project => project.Path == other);
            await Choose(L.T("diff.saveWorkingFile"));
            await Until(() => vm.IsFilesShown && vm.WorkingFile is { HasActionError: true, IsSaving: false });
            await Until(() => ReferenceEquals(repoList.SelectedItem, vm.SelectedRepository));
            Assert.Equal("stay open\n", vm.WorkingFile?.WorkingText);
            Assert.Equal("changed externally\n", File.ReadAllText(Path.Combine(repo, "second.txt")));

            window.Close();
            await Choose(L.T("common.cancel"));
            Assert.True(window.IsVisible);
            Assert.Equal("stay open\n", vm.WorkingFile?.WorkingText);
            window.Close();
            await Choose(L.T("diff.discardWorkingEditsButton"));
            await Until(() => !window.IsVisible);

            void Open(ProjectFileNodeViewModel node)
            {
                vm.ProjectFiles.SelectedRow = node;
                fileList.Focus();
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            }

            void WriteDraft(string text) => vm.WorkingFile!.WorkingText = text;

            async Task Choose(string label)
            {
                await Until(() => window.OwnedWindows.OfType<ChoiceDialog>().Any());
                var dialog = Assert.Single(window.OwnedWindows.OfType<ChoiceDialog>());
                var choice = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, label));
                choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => !dialog.IsVisible);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(1024, 700, true)]
    [InlineData(760, 480, false)]
    public async Task InlineEditSavesWorkingFileWithItsEncodingAndLineEndings(int width, int height, bool tracked)
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var path = Path.Combine(repo, "edit.txt");
        var encoding = new UTF8Encoding(true);
        File.WriteAllText(path, "first\r\nsecond", encoding);
        if (tracked)
        {
            TestGit.Run(repo, "config", "core.autocrlf", "false");
            TestGit.Run(repo, "add", "--", "edit.txt");
            TestGit.Run(repo, "commit", "-m", "Track test file");
        }
        var vm = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
        {
            Repositories = [repo], SelectedRepository = repo
        }), watchers: new FakeWatcherFactory());
        var window = new MainWindow(vm) { Width = width, Height = height };
        window.Show();
        TextBox? editor = null;
        try
        {
            var inline = await OpenInlineFileAsync(window, vm, "edit.txt");
            vm.WorkingFile!.SelectedRow = vm.WorkingFile.Rows[1];
            editor = await FocusEditorAsync(window, inline, 2);
            Assert.Equal("first\r\nsecond", editor.Text);
            Assert.Equal("\r\n", editor.NewLine);
            Assert.Equal("first\r\n".Length, editor.CaretIndex);
            Assert.Empty(window.OwnedWindows);

            window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyTextInput("изменено");
            vm.ToggleLeftPanel(LeftPanelMode.Branches);
            Assert.False(editor.IsEffectivelyVisible);
            vm.ToggleLeftPanel(LeftPanelMode.Files);
            Assert.True(editor.IsEffectivelyVisible);
            Assert.Equal("first\r\nsecond\r\nизменено", editor.Text);
            await Until(() => !vm.ProjectFiles.IsRefreshing);
            Assert.True(editor.Focus());
            DesignSnapshots.Save(window, "files", $"inline-editor-{width}.png");

            var expectedStatus = tracked ? ProjectFileStatus.Modified : ProjectFileStatus.Untracked;
            await Until(() => vm.WorkingFile is { HasUnsavedEdits: false, IsSaving: false }
                && vm.WorkingFile.Content?.Lines.LastOrDefault() == "изменено"
                && vm.ProjectFiles.Rows.Single(node => node.Name == "edit.txt").GitStatus == expectedStatus);

            Assert.Equal(encoding.GetPreamble().Concat(encoding.GetBytes("first\r\nsecond\r\nизменено")), File.ReadAllBytes(path));
            Assert.Equal(tracked ? "M edit.txt" : "?? edit.txt", TestGit.TryRun(repo, "status", "--short", "--", "edit.txt").Stdout.Trim());
            Assert.Empty(TestGit.TryRun(repo, "diff", "--cached", "--", "edit.txt").Stdout);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task InlineEditKeepsDraftWhenTheFileChangesOnDisk()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var path = Path.Combine(repo, "edit.txt");
        File.WriteAllText(path, "original");
        var vm = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
        {
            Repositories = [repo], SelectedRepository = repo
        }));
        var window = new MainWindow(vm) { Width = 1024, Height = 700 };
        window.Show();
        TextBox? editor = null;
        try
        {
            var inline = await OpenInlineFileAsync(window, vm, "edit.txt");
            editor = await FocusEditorAsync(window, inline, 1);
            File.WriteAllText(path, "external edit");
            editor.Text = "draft";
            await Until(() => vm.WorkingFile is { HasActionError: true, HasUnsavedEdits: true, IsSaving: false });

            Assert.True(editor.IsEffectivelyVisible);
            Assert.Equal("draft", editor.Text);
            Assert.Equal("external edit", File.ReadAllText(path));
            DesignSnapshots.Save(window, "files", "inline-editor-conflict.png");
        }
        finally
        {
            vm.WorkingFile?.EndWorkingEdit();
            window.Close();
        }
    }

    private static async Task<FileContentView> OpenInlineFileAsync(MainWindow window, MainWindowViewModel vm, string file)
    {
        await Until(() => vm.Log.Rows.Count > 0);
        vm.ToggleLeftPanel(LeftPanelMode.Files);
        await Until(() => vm.ProjectFiles.Rows.Any(node => node.Name == file) && !vm.ProjectFiles.IsRefreshing);
        vm.ProjectFiles.SelectedRow = vm.ProjectFiles.Rows.Single(node => node.Name == file);
        var list = window.FindControl<ProjectFilesView>("ProjectFilesView")!.FindControl<ListBox>("ProjectFilesList")!;
        list.Focus();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await Until(() => vm.WorkingFile?.Content is not null && !vm.WorkingFile.IsLoading);
        return Assert.IsType<FileContentView>(window.FindControl<FileContentView>("InlineFilePreview"));
    }

    private static async Task<TextBox> FocusEditorAsync(Window window, FileContentView inline, int line)
    {
        var list = inline.FindControl<ListBox>("LinesList")!;
        list.ScrollIntoView(line - 1);
        await Until(() => list.ContainerFromIndex(line - 1) is not null);
        var code = Assert.Single(list.ContainerFromIndex(line - 1)!.GetVisualDescendants().OfType<CodeText>());
        var point = code.TranslatePoint(new Point(1, code.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        var editor = Assert.IsType<TextBox>(inline.FindControl<TextBox>("WorkingEditor"));
        await Until(() => editor.IsEffectivelyVisible && editor.IsFocused);
        return editor;
    }

    [AvaloniaFact]
    public async Task FilesReplaceHistory_PreviewStaysInline_AndNewWindowsAreExplicit()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        File.WriteAllText(Path.Combine(repo, "preview.cs"), "// inline preview\n");
        var settings = new AppSettings
        {
            Repositories = [repo], SelectedRepository = repo,
            FileViewing = new FileViewingSettings { OpenFilesInNewWindow = true }
        };
        var vm = new MainWindowViewModel(new GitService(), new MemorySettingsService(settings));
        var window = new MainWindow(vm) { Width = 1200, Height = 780 };
        window.Show();
        try
        {
            await Until(() => vm.Log.Rows.Count > 0);
            var log = window.CommitLogContent.FindControl<Grid>("LogPanel")!;
            var details = window.FindControl<Border>("DetailsPanel")!;
            Assert.True(log.IsEffectivelyVisible);
            vm.ToggleLeftPanel(LeftPanelMode.Files);
            await Until(() => vm.ProjectFiles.Rows.Count > 1 && !vm.ProjectFiles.IsRefreshing);
            Assert.False(log.IsEffectivelyVisible);
            Assert.False(details.IsEffectivelyVisible);
            Assert.True(vm.DetailsPanelVisible); // Remember the user's history layout.
            Assert.True(window.FindControl<Control>("ChooseProjectFileHint")!.IsEffectivelyVisible);
            vm.ProjectFiles.SelectedRow = vm.ProjectFiles.Rows.Single(n => n.Name == "preview.cs");
            var list = window.FindControl<ProjectFilesView>("ProjectFilesView")!.FindControl<ListBox>("ProjectFilesList")!;
            list.Focus(); window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Until(() => vm.WorkingFile?.Content is not null);
            Assert.Equal(["// inline preview"], vm.WorkingFile!.Content!.Lines);
            Assert.Empty(window.OwnedWindows);
            var inline = window.FindControl<FileContentView>("InlineFilePreview")!;
            Assert.True(inline.IsEffectivelyVisible);
            Assert.Same(vm.WorkingFile, inline.DataContext);
            vm.FileViewing.OpenFilesInNewWindow = false;
            var popout = inline.FindControl<Button>("OpenInNewWindowButton")!;
            popout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => window.OwnedWindows.OfType<FileViewWindow>().Count() == 1);
            popout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => window.OwnedWindows.OfType<FileViewWindow>().Count() == 2);
            foreach (var preview in window.OwnedWindows.ToArray()) preview.Close();
            Assert.Equal(["// inline preview"], vm.WorkingFile.Content!.Lines);
            DesignSnapshots.Save(window, "files", "inline-workspace.png");
            vm.ToggleLeftPanel(LeftPanelMode.Branches);
            Assert.True(log.IsEffectivelyVisible);
            Assert.True(details.IsEffectivelyVisible);
            Assert.False(inline.IsEffectivelyVisible);
            vm.ToggleLeftPanel(LeftPanelMode.Files);
            Assert.True(inline.IsEffectivelyVisible);
            Assert.Equal(["// inline preview"], vm.WorkingFile.Content!.Lines);
            var second = TestGit.CreateRepository(_root, "other");
            await vm.AddRepositoryAsync(second);
            Assert.Null(vm.WorkingFile);
            Assert.True(window.FindControl<Control>("ChooseProjectFileHint")!.IsEffectivelyVisible);
        }
        finally { window.Close(); }
    }
}
