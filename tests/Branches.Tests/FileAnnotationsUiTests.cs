using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

public sealed class FileAnnotationsUiTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("file-annotations");
    public void Dispose() => TestGit.DeleteDirectory(_root);

    [AvaloniaTheory]
    [InlineData(1024, 700)]
    [InlineData(760, 480)]
    public async Task WorkingPreviewShowsPreviousTextAndOpensTheCommitForAnAnnotatedLine(int width, int height)
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var path = Path.Combine(repo, "file.txt");
        File.WriteAllText(path, "root line\nold text\nremoved text\n");
        TestGit.Run(repo, "commit", "-am", "baseline");
        File.WriteAllText(path, "second author line\nold text\nremoved text\n");
        TestGit.Run(repo, "-c", "user.name=Line Author", "commit", "-am", "Change first line", "-m", "Commit body for the first line.");
        File.WriteAllText(path, "second author line\nworking text\n");

        var settings = new MemorySettingsService(new AppSettings { Repositories = [repo], SelectedRepository = repo });
        var vm = new MainWindowViewModel(new GitService(), settings, watchers: new FakeWatcherFactory());
        var window = new MainWindow(vm) { Width = width, Height = height };
        window.Show();
        try
        {
            await Until(() => vm.Log.Rows.Count > 0);
            vm.ToggleLeftPanel(LeftPanelMode.Files);
            await Until(() => vm.ProjectFiles.Rows.Any(row => row.Name == "file.txt"));
            vm.ProjectFiles.SelectedRow = vm.ProjectFiles.Rows.Single(row => row.Name == "file.txt");
            var tree = window.FindControl<ProjectFilesView>("ProjectFilesView")!.FindControl<ListBox>("ProjectFilesList")!;
            tree.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Until(() => vm.WorkingFile is { IsLoading: false, Content: not null });
            window.UpdateLayout();
            var preview = window.FindControl<FileContentView>("InlineFilePreview")!;
            var list = preview.FindControl<ListBox>("LinesList")!;
            var marker = Assert.Single(list.GetVisualDescendants().OfType<Border>(), border => border.Classes.Contains("git-modified"));
            var markerButton = Assert.Single(marker.GetVisualAncestors().OfType<Button>());
            Click(window, markerButton);
            var change = Assert.IsType<Flyout>(markerButton.Flyout);
            Assert.True(change.IsOpen);
            var changeTexts = PopupText(markerButton);
            Assert.Contains("old text\nremoved text", changeTexts);
            Assert.Contains("working text", changeTexts);
            SavePopup(change, $"line-change-{width}.png");
            change.Hide();

            var point = list.TranslatePoint(new Point(30, 10), window)!.Value;
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            Assert.True(list.ContextMenu?.IsOpen);
            var annotate = Assert.Single(list.ContextMenu!.Items.OfType<MenuItem>());
            annotate.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            list.ContextMenu.Close();
            await Until(() => VisibleButtons(list).Any(button => button.Classes.Contains("blame-author") && button.IsEnabled));

            var authors = VisibleButtons(list).Where(button => button.Classes.Contains("blame-author")).ToArray();
            Assert.Equal(2, authors.Length);
            Assert.Contains("Line Author", Assert.IsType<TextBlock>(authors[0].Content).Text);
            Assert.False(authors[1].IsEnabled);
            DesignSnapshots.Save(window, "files", $"blame-gutter-{width}.png");
            Click(window, authors[0]);
            var commit = Assert.IsType<Flyout>(authors[0].Flyout);
            Assert.True(commit.IsOpen);
            await Until(() => PopupText(authors[0]).Contains("Commit body for the first line."));
            Assert.Contains("Change first line", PopupText(authors[0]));
            SavePopup(commit, $"blame-commit-{width}.png");
            var showDiff = Assert.Single(PopupChildren(authors[0]).OfType<Button>(), button => button.Name == "ShowBlameDiff");
            showDiff.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var diff = Assert.Single(window.OwnedWindows.OfType<DiffWindow>());
            await Until(() => diff.DataContext is DiffViewModel { Document: not null });
            var diffModel = Assert.IsType<DiffViewModel>(diff.DataContext);
            Assert.Equal("Change first line", diffModel.CommitTitle);
            Assert.Equal(1, diffModel.CurrentRow?.Right?.Number ?? diffModel.CurrentRow?.Line?.NewNumber);
            diff.Close();

            list.ContextMenu.Open(list);
            annotate.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            list.ContextMenu.Close();
            Assert.False(vm.WorkingFile!.ShowBlame);
            Assert.DoesNotContain(VisibleButtons(list), button => button.Classes.Contains("blame-author"));

            vm.ProjectFiles.SelectedRow = vm.ProjectFiles.Rows.First();
            var fileRow = Assert.Single(tree.GetVisualDescendants().OfType<ListBoxItem>(),
                item => item.DataContext is ProjectFileNodeViewModel { Name: "file.txt" });
            var filePoint = fileRow.TranslatePoint(new Point(fileRow.Bounds.Width / 2, fileRow.Bounds.Height / 2), window)!.Value;
            window.MouseDown(filePoint, MouseButton.Right);
            window.MouseUp(filePoint, MouseButton.Right);
            Assert.True(tree.ContextMenu?.IsOpen);
            Assert.Equal("file.txt", vm.ProjectFiles.SelectedRow?.Name);
            var annotateFile = Assert.Single(tree.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, L.T("fileView.blameShow")));
            annotateFile.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            tree.ContextMenu.Close();
            await Until(() => vm.WorkingFile is { ShowBlame: true });
        }
        finally { window.Close(); }
    }

    private static IEnumerable<Button> VisibleButtons(Visual view) =>
        view.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible);

    private static void Click(Window window, Button button)
    {
        Assert.True(button.Bounds.Width > 0 && button.Bounds.Height > 0);
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static void SavePopup(Flyout popup, string fileName)
    {
        if (Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR") is not { } directory) return;
        var root = TopLevel.GetTopLevel((Control)popup.Content!)!;
        root.UpdateLayout();
        var output = Path.Combine(directory, "files");
        Directory.CreateDirectory(output);
#pragma warning disable CS0618
        using var frame = root.CaptureRenderedFrame();
#pragma warning restore CS0618
        Assert.NotNull(frame);
        frame.Save(Path.Combine(output, fileName), new PngBitmapEncoderOptions());
    }

    private static IEnumerable<Visual> PopupChildren(Button anchor) =>
        ((Control)((Flyout)anchor.Flyout!).Content!).GetVisualDescendants();

    private static string[] PopupText(Button anchor) => PopupChildren(anchor).OfType<Control>()
        .Select(control => control switch { TextBlock text => text.Text, TextBox text => text.Text, _ => null })
        .OfType<string>().ToArray();

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
        Dispatcher.UIThread.RunJobs();
        Assert.True(condition());
    }
}
