using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using System.Text;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

public sealed class WorkingFilePreviewTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("working-preview");
    public void Dispose() => TestGit.DeleteDirectory(_root);

    [Fact]
    public async Task PreviewReadsWorkingCopy_AndReportsMissingFile()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "live.cs"), "// current\n");
        var vm = new FileViewViewModel(new ProjectFilesService(), _root, "live.cs");
        await vm.LoadAsync();
        Assert.Equal(["// current"], vm.Content!.Lines);
        Assert.True(vm.ShowContent);
        Assert.Single(vm.Rows);
        File.Delete(Path.Combine(_root, "live.cs"));
        await vm.LoadAsync();
        Assert.True(vm.HasError);
        Assert.False(vm.ShowContent);
        Assert.Empty(vm.Rows);
    }

    [AvaloniaFact]
    public async Task WorkingDiffEditsRightSide_AndSavesToDiskWithoutStaging()
    {
        Directory.CreateDirectory(_root);
        TestGit.Run(_root, "init", "-b", "main");
        TestGit.Run(_root, "config", "user.email", "edit@example.invalid");
        TestGit.Run(_root, "config", "user.name", "Working edit test");
        TestGit.Run(_root, "config", "core.autocrlf", "false");
        var path = Path.Combine(_root, "live.txt");
        var encoding = new UTF8Encoding(true);
        File.WriteAllText(path, "old\r\nlast", encoding);
        TestGit.Run(_root, "add", "--", "live.txt");
        TestGit.Run(_root, "commit", "-m", "initial");
        File.WriteAllText(path, "new\r\nlast", encoding);

        var git = new GitService();
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(new AppSettings
        {
            Repositories = [_root],
            SelectedRepository = _root
        }));
        var owner = new MainWindow(viewModel);
        owner.Show();
        try
        {
            await UntilAsync(() => viewModel.BranchTree.Count > 0);
            viewModel.ShowCommitPanel();
            await viewModel.CommitPanel.RefreshAsync();
            owner.OpenWorkingDiff(Assert.Single(viewModel.CommitPanel.AllFiles));
            var window = Assert.Single(owner.OwnedWindows.OfType<DiffWindow>());
            var diff = Assert.IsType<DiffViewModel>(window.DataContext);
            var edit = window.FindControl<Button>("EditWorkingFileButton")!;
            await UntilAsync(() => edit.IsVisible);
            edit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var editor = window.FindControl<TextBox>("WorkingEditor")!;
            await UntilAsync(() => diff.IsEditing && editor.Text == "new\r\nlast");
            Assert.Equal("\r\n", editor.NewLine);
            Assert.Contains("old", diff.BeforeText);
            editor.Text = "edited\r\nlast";
            var save = window.FindControl<Button>("SaveWorkingFileButton")!;
            Assert.True(save.IsEnabled);
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => !diff.IsEditing && !diff.IsSaving);
            Assert.Equal(encoding.GetPreamble().Concat(encoding.GetBytes("edited\r\nlast")), File.ReadAllBytes(path));
            Assert.Equal("", TestGit.TryRun(_root, "diff", "--cached", "--", "live.txt").Stdout);
            Assert.Contains(diff.Document!.Hunks.SelectMany(h => h.Lines), line => line.Kind == DiffLineKind.Added && line.Text.Contains("edited"));
        }
        finally { owner.Close(); }
    }

    [Fact]
    public async Task WorkingFileEditRefusesToOverwriteExternalChanges()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "live.txt");
        File.WriteAllText(path, "original");
        var snapshot = await WorkingFileEdit.OpenAsync(_root, "live.txt", CancellationToken.None);
        File.WriteAllText(path, "external");
        await Assert.ThrowsAsync<IOException>(() => snapshot.SaveAsync("edited"));
        Assert.Equal("external", File.ReadAllText(path));
        Assert.Equal(path, Assert.Single(Directory.GetFiles(_root)));
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Assert.True(condition());
    }

    [AvaloniaFact]
    public async Task WorkingAndRevisionFilesSharePreviewWindow_AndImageLimitsApply()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "live.txt"), "live");
        using (var large = File.Create(Path.Combine(_root, "large.png"))) large.SetLength(20 * 1024 * 1024 + 1);
        var owner = new Window();
        owner.Show();
        try
        {
            var previews = new FilePreviewWindows(owner, new FileViewingSettings());
            var historic = new FileViewViewModel(new FakeGitService(), FakeGitService.RepoPath, "h01",
                new ChangedFile(ChangeKind.Modified, "old.txt"), false, 0, "commit");
            var window = previews.OpenFile(historic);
            var current = new FileViewViewModel(new ProjectFilesService(), _root, "live.txt");
            Assert.Same(window, previews.OpenFile(current));
            for (var i = 0; i < 100 && current.Content is null; i++)
            { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
            Assert.Equal(["live"], current.Content!.Lines);
            var image = new FileViewViewModel(new ProjectFilesService(), _root, "large.png");
            await image.LoadAsync();
            Assert.True(image.IsImage);
            Assert.False(image.IsLoading);
            Assert.Null(image.Images.After!.Bitmap);
        }
        finally { owner.Close(); }
    }
    [AvaloniaFact]
    public void ExplicitNewWindowDoesNotBecomeTheSharedHistoryPreview()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "live.txt"), "live");
        var owner = new Window(); owner.Show();
        try
        {
            var previews = new FilePreviewWindows(owner, new FileViewingSettings());
            var git = new FakeGitService();
            FileViewViewModel Revision(string name) => new(git, FakeGitService.RepoPath, "h01",
                new ChangedFile(ChangeKind.Modified, name), false, 0, "commit");
            var shared = previews.OpenFile(Revision("first.txt"));
            var current = new FileViewViewModel(new ProjectFilesService(), _root, "live.txt");
            var detached = previews.OpenFile(current, forceNewWindow: true);
            Assert.NotSame(shared, detached);
            Assert.Same(shared, previews.OpenFile(Revision("second.txt")));
            Assert.Same(current, detached.DataContext);
        }
        finally { owner.Close(); }
    }

}
