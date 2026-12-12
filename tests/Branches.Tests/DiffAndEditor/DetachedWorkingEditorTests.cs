using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;
using Branches.App.Views.Controls;

namespace Branches.Tests;

public sealed class DetachedWorkingEditorTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-detached-editor");

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ProjectSwitchAllowsKeepingDiscardingOrRetryingADetachedDraft(bool diff, bool retrySave)
    {
        var repository = TestGit.CreateRepository(_root, "repository");
        var other = TestGit.CreateRepository(_root, "other");
        var file = Path.Combine(repository, "file.txt");
        await File.WriteAllTextAsync(file, "working\n");
        var (owner, model) = Show(repository, other);
        FileViewViewModel? preview = null;
        DiffViewModel? comparison = null;
        try
        {
            await UntilAsync(() => model.Log.Rows.Count > 0);
            Window editor;
            if (diff)
            {
                model.ShowCommitPanel();
                await UntilAsync(() => model.CommitPanel.AllFiles.Any());
                owner.OpenWorkingDiff(Assert.Single(model.CommitPanel.AllFiles));
                editor = Assert.Single(owner.OwnedWindows.OfType<DiffWindow>());
                comparison = Assert.IsType<DiffViewModel>(editor.DataContext);
                await UntilAsync(() => comparison.CanEditWorkingFile);
                comparison.WorkingText = "draft\n";
            }
            else
            {
                model.ToggleLeftPanel(LeftPanelMode.Files);
                await UntilAsync(() => model.ProjectFiles.Rows.Any(row => row.Name == "file.txt"));
                await model.OpenProjectFileAsync(Assert.Single(model.ProjectFiles.Rows, row => row.Name == "file.txt"));
                var viewer = owner.FindControl<FileContentView>("InlineFilePreview")!;
                viewer.FindControl<Button>("OpenInNewWindowButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                editor = Assert.Single(owner.OwnedWindows.OfType<FileViewWindow>());
                preview = Assert.IsType<FileViewViewModel>(editor.DataContext);
                await UntilAsync(() => preview.CanEditWorkingFile);
                preview.WorkingText = "draft\n";
            }
            await File.WriteAllTextAsync(file, "external update\n");

            SelectOther();
            var choice = await NavigationChoice();
            DesignSystemTests.Settle(choice);
            Assert.Equal(TextWrapping.Wrap, choice.FindControl<TextBox>("DetailsBox")!.TextWrapping);
            if (!retrySave) DesignSnapshots.Save(choice, "files", diff ? "detached-diff-navigation.png" : "detached-file-navigation.png");
            Click(choice, L.T("common.cancel"));
            await UntilAsync(() => !choice.IsVisible && ReferenceEquals(RepositoryList().SelectedItem, model.SelectedRepository));
            Assert.Equal(repository, model.SelectedRepository?.Path);
            Assert.Equal("draft\n", diff ? comparison?.WorkingText : preview?.WorkingText);
            Assert.True(editor.IsVisible);

            SelectOther();
            var nextChoice = await NavigationChoice();
            if (retrySave) await File.WriteAllTextAsync(file, "working\n");
            Click(nextChoice, L.T(retrySave ? "diff.saveWorkingFile" : "diff.discardWorkingEditsButton"));
            await UntilAsync(() => model.SelectedRepository?.Path == other);
            Assert.False(diff ? comparison!.HasUnsavedEdits : preview!.HasUnsavedEdits);
            Assert.Equal(retrySave ? "draft\n" : "external update\n", await File.ReadAllTextAsync(file));

            ListBox RepositoryList() => owner.FindControl<ListBox>("RepositoryList")!;

            void SelectOther()
            {
                var button = owner.FindControl<Button>("RepoButton")!;
                button.Flyout!.ShowAt(button);
                RepositoryList().SelectedItem = Assert.Single(model.Repositories, item => item.Path == other);
            }

            async Task<Window> NavigationChoice()
            {
                await UntilAsync(() => editor.OwnedWindows.Any() || model.SelectedRepository?.Path == other);
                Assert.Equal(repository, model.SelectedRepository?.Path);
                return Assert.Single(editor.OwnedWindows, window => window.IsVisible);
            }
        }
        finally
        {
            preview?.EndWorkingEdit();
            if (comparison is { HasUnsavedEdits: true }) await comparison.DiscardWorkingEditAsync();
            owner.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task WorkingComparisonFromBranchOrCommitEditsTheWorkingSide(bool fromCommit, bool split)
    {
        var repository = TestGit.CreateRepository(_root, "repository");
        var path = Path.Combine(repository, "file.txt");
        await File.WriteAllTextAsync(path, "working\n");
        var (owner, model) = Show(repository);
        try
        {
            await UntilAsync(() => model.Log.Rows.Count > 0 && model.BranchTree.Count > 0);
            if (fromCommit)
            {
                var head = model.Log.Rows.First();
                model.Log.SelectedRow = head;
                model.Log.SetSelection([head]);
                owner.LogCompareLocal_Click(owner, new RoutedEventArgs());
            }
            else
            {
                var branch = Branches(model.BranchTree).First(node => node.Branch is { IsCurrent: true });
                await owner.RunBranchActionAsync("WorkingTreeDiff", branch);
            }
            await UntilAsync(() => owner.OwnedWindows.OfType<CompareWindow>().Any());
            var compare = Assert.Single(owner.OwnedWindows.OfType<CompareWindow>());
            var comparison = Assert.IsType<CompareViewModel>(compare.DataContext);
            var changed = Assert.Single(Files(comparison.Files));
            var tree = compare.FindControl<TreeView>("FilesTree")!;
            DesignSystemTests.Settle(compare);
            var row = Assert.Single(tree.GetVisualDescendants().OfType<TreeViewItem>(), item => ReferenceEquals(item.DataContext, changed));
            var rowPoint = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), compare)!.Value;
            compare.MouseDown(rowPoint, MouseButton.Left);
            compare.MouseUp(rowPoint, MouseButton.Left);
            Assert.Same(changed, comparison.SelectedFile);
            compare.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await UntilAsync(() => owner.OwnedWindows.OfType<DiffWindow>().Any() || compare.OwnedWindows.OfType<DiffWindow>().Any());
            var editor = Assert.Single(owner.OwnedWindows.Concat(compare.OwnedWindows).OfType<DiffWindow>());
            var diff = Assert.IsType<DiffViewModel>(editor.DataContext);
            diff.SideBySide = split;
            if (split)
            {
                editor.Width = editor.MinWidth;
                editor.Height = editor.MinHeight;
            }
            await UntilAsync(() => diff is { IsLoading: false, Document: not null });

            Assert.True(diff.CanEditWorkingFile, diff.ActionError);
            Assert.Null(diff.Selection);
            Assert.True(diff.HasProjectFile);
            DesignSystemTests.Settle(editor);
            var list = editor.FindControl<ListBox>(split ? "SplitList" : "UnifiedList")!;
            var textBox = editor.FindControl<TextBox>("WorkingEditor")!;
            ClickCode("initial");
            Assert.False(textBox.IsFocused);
            ClickCode("working");
            Assert.True(textBox.IsFocused);
            editor.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
            editor.KeyTextInput(" edited");
            await UntilAsync(() => TestGit.HasFileText(path, "working edited\n"));
            Assert.Equal("", TestGit.TryRun(repository, "diff", "--cached", "--", "file.txt").Stdout);
            DesignSnapshots.Save(editor, "files", fromCommit ? "working-edit-from-history.png" : "working-edit-from-branch.png");

            editor.FindControl<Button>("GoToProjectFileButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => !editor.IsVisible && model.WorkingFile is { IsLoading: false, Content: not null });
            Assert.Equal("file.txt", model.ProjectFiles.SelectedRow?.Entry.RelativePath);
            Assert.Equal(["working edited"], model.WorkingFile!.Content!.Lines);

            void ClickCode(string value)
            {
                var code = Assert.Single(list.GetVisualDescendants().OfType<CodeText>(), item =>
                    item.IsEffectivelyVisible && item.Runs?.Any(run => run.Text == value) == true);
                var point = code.TranslatePoint(new Point(1, code.Bounds.Height / 2), editor)!.Value;
                editor.MouseDown(point, MouseButton.Left);
                editor.MouseUp(point, MouseButton.Left);
            }
        }
        finally { owner.Close(); }
    }

    private static IEnumerable<BranchNodeViewModel> Branches(IEnumerable<BranchNodeViewModel> nodes) =>
        nodes.SelectMany(node => node.Branch is not null ? [node] : Branches(node.Children));

    private static IEnumerable<FileNodeViewModel> Files(IEnumerable<FileNodeViewModel> nodes) =>
        nodes.SelectMany(node => node.IsFile ? [node] : Files(node.Children));

    private static (MainWindow Window, MainWindowViewModel Model) Show(string selected, params string[] others)
    {
        var model = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
        {
            Repositories = [selected, .. others], SelectedRepository = selected, CloseToTray = false
        }), watchers: new FakeWatcherFactory());
        var window = new MainWindow(model) { Width = 1024, Height = 700 };
        window.Show();
        return (window, model);
    }

    private static void Click(Window window, string label) => Assert.Single(window.GetVisualDescendants().OfType<Button>(),
        button => Equals(button.Content, label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task UntilAsync(Func<bool> ready)
    {
        for (var i = 0; i < 400 && !ready(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Assert.True(ready());
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);
}
