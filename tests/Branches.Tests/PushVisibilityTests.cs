using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

public sealed class PushVisibilityTests
{
    private static FakeGitService Git(int ahead, int behind, bool upstream = true, int unpublished = 0) => new()
    {
        StateFor = path => FakeGitService.DefaultState(path) with
        {
            Branches = [new BranchInfo("main", BranchKind.Local, true, upstream ? "origin/main" : null, Ahead: ahead, Behind: behind),
                new BranchInfo("other", BranchKind.Local, false, "origin/other", Ahead: 5), new BranchInfo("origin/main", BranchKind.Remote)]
        },
        PushPreviewResult = new(["origin"], null, null,
            Enumerable.Range(0, unpublished).Select(i => new CommitSummary("h" + i, "local", "A", DateTimeOffset.Now)).ToList(), false)
    };

    [AvaloniaTheory]
    [InlineData(0, 0, true, 0, false)]
    [InlineData(0, 2, true, 0, false)]
    [InlineData(1, 0, true, 0, true)]
    [InlineData(2, 3, true, 0, true)]
    [InlineData(0, 0, false, 0, false)]
    [InlineData(0, 0, false, 1, true)]
    public async Task CommitPushIsVisibleOnlyForCurrentUnpublishedCommits(int ahead, int behind, bool upstream, int unpublished, bool expected)
    {
        var vm = new MainWindowViewModel(Git(ahead, behind, upstream, unpublished), new MemorySettingsService(new AppSettings
        {
            Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath
        }));
        var window = new MainWindow(vm);
        window.Show();
        try
        {
            for (var i = 0; i < 200 && (vm.Log.Rows.Count == 0 || vm.IsBusy); i++)
            { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
            Assert.Equal(expected, vm.HasUnpushedCommits);
            var panel = window.FindControl<CommitPanelView>("CommitPanelView")!;
            Assert.Equal(expected, panel.FindControl<Button>("PushButton")!.IsVisible);
            vm.SelectedRepository = null;
            Assert.False(vm.HasUnpushedCommits);
            Assert.False(panel.FindControl<Button>("PushButton")!.IsVisible);
        }
        finally { window.Close(); }
    }

    [Fact]
    public async Task RealRemote_OnlyNewCommitsNeedPush_AndSuccessfulPushClearsTheFlag()
    {
        var root = TestGit.NewRoot("push-visibility");
        try
        {
            var repo = TestGit.CreateRepository(root, "repo");
            var remote = Path.Combine(root, "remote.git");
            TestGit.Run(null, "init", "--bare", remote);
            TestGit.Run(repo, "remote", "add", "origin", remote);
            TestGit.Run(repo, "push", "-u", "origin", "main");
            // An untracked local branch at a remote tip has no commits to publish.
            TestGit.Run(repo, "switch", "-c", "topic");
            var vm = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
            {
                Repositories = [repo], SelectedRepository = repo
            }));
            await vm.InitializeAsync();
            Assert.False(vm.HasUnpushedCommits);
            TestGit.Commit(repo, "local work", "A", DateTime.Now);
            await vm.RefreshAsync();
            Assert.True(vm.HasUnpushedCommits);
            await vm.PushAsync(new PushRequest("origin", "topic", "topic", true, false, repo));
            Assert.False(vm.HasUnpushedCommits);
            Assert.False(vm.CanPushFromCommit);
        }
        finally { TestGit.DeleteDirectory(root); }
    }

    [Fact]
    public async Task RealRemote_PushFromSymlinkedRepositoryPublishesTheBranch()
    {
        if (OperatingSystem.IsWindows()) return; // Directory symlinks require privileges on Windows.
        var root = TestGit.NewRoot("push-symlink");
        try
        {
            var realParent = Path.Combine(root, "real");
            TestGit.CreateRepository(realParent, "repo");
            var link = Path.Combine(root, "link");
            Directory.CreateSymbolicLink(link, realParent);
            var repo = Path.Combine(link, "repo");
            var remote = Path.Combine(root, "remote.git");
            TestGit.Run(null, "init", "--bare", remote);
            TestGit.Run(repo, "remote", "add", "origin", remote);
            var vm = new MainWindowViewModel(new GitService(), new MemorySettingsService(new AppSettings
            {
                Repositories = [repo], SelectedRepository = repo
            }));
            await vm.InitializeAsync();
            Assert.True(vm.HasUnpushedCommits);

            await vm.PushAsync(new PushRequest("origin", "main", "main", true, false, repo));

            Assert.False(vm.HasError, vm.ErrorDetails);
            Assert.False(vm.HasUnpushedCommits);
            Assert.False(vm.CanPushFromCommit);
            TestGit.Run(remote, "show-ref", "--verify", "refs/heads/main");
            await vm.Log.ReloadAsync();
        }
        finally { TestGit.DeleteDirectory(root); }
    }
}
