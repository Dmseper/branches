using Avalonia.Headless;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

/// <summary>Commit links, rewrite step lists, interactive rebase window, and menu item availability.</summary>
public sealed class HistoryPlanTests
{
    private static HistoryCommit C(string hash, string message = "") =>
        new(hash, message.Split('\n')[0], message.Length > 0 ? message : hash, "Dev", DateTimeOffset.Now, 1);

    private static readonly IReadOnlyList<HistoryCommit> History = [C("aaaaaaa1"), C("bbbbbbb2"), C("ccccccc3"), C("ddddddd4")];

    [Theory]
    [InlineData("git@github.com:owner/repo.git", "https://github.com/owner/repo/commit/abc1234")]
    [InlineData("https://github.com/owner/repo", "https://github.com/owner/repo/commit/abc1234")]
    [InlineData("https://user@gitlab.example.com/group/sub/repo.git", "https://gitlab.example.com/group/sub/repo/-/commit/abc1234")]
    [InlineData("ssh://git@gitlab.com:2222/group/repo.git", "https://gitlab.com/group/repo/-/commit/abc1234")]
    [InlineData("git@bitbucket.org:team/repo.git", "https://bitbucket.org/team/repo/commits/abc1234")]
    [InlineData("git@ssh.dev.azure.com:v3/org/project/repo", "https://dev.azure.com/org/project/_git/repo/commit/abc1234")]
    [InlineData(@"C:\repos\remote.git", null)]
    [InlineData("C:/repos/remote.git", null)]
    [InlineData("/srv/git/repo.git", null)]
    [InlineData("", null)]
    public void WebUrl_IsBuiltFromTheRemote(string remote, string? expected) =>
        Assert.Equal(expected, CommitWebUrl.Build(remote, "abc1234"));

    [Fact]
    public void WebUrl_RejectsSomethingThatIsNotAHash() =>
        Assert.Null(CommitWebUrl.Build("git@github.com:owner/repo.git", "main; rm -rf"));

    [Fact]
    public void Drop_KeepsOtherCommitsInOrder_AndRefusesToDropEverything()
    {
        var steps = HistoryPlans.Drop(History, ["bbbbbbb2"]);
        Assert.Equal(["Pick", "Drop", "Pick", "Pick"], steps.Select(s => s.Action.ToString()));
        Assert.Throws<ArgumentException>(() => HistoryPlans.Drop(History, History.Select(c => c.Hash).ToList()));
        Assert.Throws<ArgumentException>(() => HistoryPlans.Drop(History, ["eeeeeee5"]));
    }

    [Fact]
    public void Squash_MovesSelectedCommitsUnderTheOldest_MessageOnTheLast()
    {
        var steps = HistoryPlans.Squash(History, ["ddddddd4", "bbbbbbb2"], "together");
        Assert.Equal(["aaaaaaa1", "bbbbbbb2", "ddddddd4", "ccccccc3"], steps.Select(s => s.Hash));
        Assert.Equal([RewriteAction.Pick, RewriteAction.Pick, RewriteAction.Squash, RewriteAction.Pick], steps.Select(s => s.Action));
        Assert.Equal("together", steps[2].Message);
        Assert.Throws<ArgumentException>(() => HistoryPlans.Squash(History, ["bbbbbbb2"], "x"));
    }

    [Fact]
    public void Fixup_GoesRightAfterTheTarget()
    {
        IReadOnlyList<HistoryCommit> withNew = [.. History, C("fffffff6")];
        var steps = HistoryPlans.Fixup(withNew, "bbbbbbb2", "fffffff6", null);
        Assert.Equal(["aaaaaaa1", "bbbbbbb2", "fffffff6", "ccccccc3", "ddddddd4"], steps.Select(s => s.Hash));
        Assert.Equal(RewriteAction.Fixup, steps[2].Action);
        Assert.Equal(RewriteAction.Squash, HistoryPlans.Fixup(withNew, "bbbbbbb2", "fffffff6", "msg")[2].Action);
    }

    [Fact]
    public void GroupMessage_IsWrittenOnceAfterTheWholeGroup_SkippingDroppedCommits()
    {
        RewriteStep[] steps =
        [
            new("aaaaaaa1", RewriteAction.Reword, "reworded"),
            new("bbbbbbb2", RewriteAction.Drop),
            new("ccccccc3", RewriteAction.Fixup),
            new("ddddddd4", RewriteAction.Pick)
        ];
        Assert.Equal("reworded", GitService.GroupMessage(steps, 2));
        Assert.Null(GitService.GroupMessage(steps, 3));
    }

    [Fact]
    public void RebaseDialogModel_ValidatesAndBuildsSteps()
    {
        var model = new InteractiveRebaseViewModel([C("aaaaaaa1", "A"), C("bbbbbbb2", "B"), C("ccccccc3", "C")]);
        Assert.False(model.HasChanges);
        Assert.Null(model.Error);

        model.Rows[0].SetAction(RewriteAction.Squash);
        Assert.NotNull(model.Error);
        model.Rows[0].SetAction(RewriteAction.Pick);

        // Squash inserts the group's messages, which can be edited.
        model.Rows[1].SetAction(RewriteAction.Squash);
        Assert.Equal("A\n\nB", model.Rows[1].Message);
        model.Rows[1].Message = "A and B";

        model.SelectedRow = model.Rows[2];
        model.MoveUpCommand.Execute(null);
        Assert.Equal(["aaaaaaa1", "ccccccc3", "bbbbbbb2"], model.Rows.Select(r => r.Commit.Hash));
        Assert.Equal("aaaaaaa1", model.OldestHash);
        Assert.True(model.HasChanges);
        Assert.Null(model.Error);

        var steps = model.Steps();
        Assert.Equal(new RewriteStep("bbbbbbb2", RewriteAction.Squash, "A and B"), steps[2]);
        Assert.Null(steps[1].Message);

        foreach (var row in model.Rows) row.SetAction(RewriteAction.Drop);
        Assert.NotNull(model.Error);
    }

    /// <summary>Screenshot of the interactive rebase window (only when BRANCHES_SCREENSHOT_DIR is set).</summary>
    [AvaloniaFact]
    public void Screenshot_InteractiveRebaseDialog()
    {
        var directory = Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR");
        if (directory is null) return;
        var model = new InteractiveRebaseViewModel(
        [
            new HistoryCommit("1a2b3c4d5e", "feat(RFS-1124): карточки новостей турнира", "feat(RFS-1124): карточки новостей турнира", "Dmitry", DateTimeOffset.Now, 1),
            new HistoryCommit("2b3c4d5e6f", "fix(RFS-1124): отступы в карточке", "fix(RFS-1124): отступы в карточке", "Dmitry", DateTimeOffset.Now, 1),
            new HistoryCommit("3c4d5e6f70", "wip", "wip", "Dmitry", DateTimeOffset.Now, 1),
            new HistoryCommit("4d5e6f7081", "fix(RFS-1125): опечатка", "fix(RFS-1125): опечатка", "Dmitry", DateTimeOffset.Now, 1)
        ]);
        model.Rows[1].SetAction(RewriteAction.Squash);
        model.Rows[2].SetAction(RewriteAction.Drop);
        model.SelectedRow = model.Rows[1];
        var dialog = new InteractiveRebaseDialog(model, "4 коммита от 1a2b3c4d до HEAD", "");
        dialog.Show();
        for (var i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); dialog.UpdateLayout(); }
#pragma warning disable CS0618
        dialog.CaptureRenderedFrame()!.Save(Path.Combine(directory, "interactive-rebase.png"));
#pragma warning restore CS0618
        dialog.Close();
    }

    [AvaloniaFact]
    public async Task Menu_EnablesHistoryItems_FromTheCommitContext()
    {
        var git = new FakeGitService { BrowseRemoteUrl = "git@github.com:owner/repo.git" };
        // A browser link is built only for a real hash.
        git.LogCommits = FakeGitService.LinearCommits(5)
            .Select((c, i) => c with { Hash = $"abcdef{i}0", Parents = i < 4 ? [$"abcdef{i + 1}0"] : [] }).ToList();
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(new AppSettings { Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath }));
        var window = new MainWindow(viewModel);
        window.Show();
        await viewModel.InitializeAsync();
        for (var i = 0; i < 200 && (viewModel.Log.Rows.Count == 0 || viewModel.IsBusy); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
        viewModel.Log.SelectedRow = viewModel.Log.Rows[0];

        async Task OpenMenu()
        {
            typeof(MainWindow).GetMethod("LogMenu_Opening", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window, [null, new System.ComponentModel.CancelEventArgs()]);
            // Items are enabled after the asynchronous commit check; the browser link always exists in this test, so it shows when the check has finished.
            for (var i = 0; i < 300 && !window.FindControl<MenuItem>("LogBrowseItem")!.IsEnabled; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(5); }
        }

        MenuItem Item(string name) => window.FindControl<MenuItem>(name)!;

        // Current branch tip, not yet pushed.
        git.HistoryContextFor = _ => new HistoryContext(true, true, true, false, false, "origin/main", false);
        await OpenMenu();
        Assert.True(Item("LogUndoItem").IsEnabled);
        Assert.True(Item("LogEditMessageItem").IsEnabled);
        Assert.True(Item("LogInteractiveRebaseItem").IsEnabled);
        Assert.True(Item("LogPushUpToItem").IsEnabled);
        Assert.True(Item("LogUndoItem").IsEnabled);
        Assert.False(Item("LogSquashItem").IsEnabled);

        // Already on the server: undo is unavailable, rewriting is allowed (with a warning), and there is nothing to push.
        git.HistoryContextFor = _ => new HistoryContext(true, true, true, false, true, "origin/main", true);
        await OpenMenu();
        Assert.False(Item("LogUndoItem").IsEnabled);
        Assert.True(Item("LogEditMessageItem").IsEnabled);
        Assert.False(Item("LogPushUpToItem").IsEnabled);

        // There are merges after the commit: rewriting is unavailable.
        git.HistoryContextFor = _ => new HistoryContext(true, true, false, true, false, null, false);
        await OpenMenu();
        Assert.False(Item("LogDropItem").IsEnabled);
        Assert.False(Item("LogFixupItem").IsEnabled);
        window.Close();
    }
}
