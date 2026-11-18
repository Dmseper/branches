using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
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
