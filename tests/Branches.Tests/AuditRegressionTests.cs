using System.Text;
using Branches.App.Git;
using Branches.App.Highlight;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.Tests;

public sealed class AuditRegressionTests
{
    [Fact]
    public async Task ProjectLog_RefreshAfterPaging_DoesNotRepeatPreviouslyLoadedRows()
    {
        var git = new FakeGitService { LogCommits = FakeGitService.LinearCommits(12) };
        var log = new LogViewModel(git, pageSize: 3);
        log.SetSources([new LogSource("a", "a", 0), new LogSource("b", "b", 1)]);
        await log.ReloadAsync();
        await log.LoadMoreAsync();
        var keys = log.Rows.Select(r => r.Key).ToArray();

        await log.ReloadAsync(preserve: true);
        Assert.Equal(keys, log.Rows.Select(r => r.Key));
        await log.LoadMoreAsync();

        Assert.Equal(9, log.Rows.Count);
        Assert.Equal(log.Rows.Count, log.Rows.Select(r => r.Key).Distinct().Count());
    }

    [Fact]
    public async Task ProjectLog_RefreshAfterHistoryShrinks_RemovesStaleTail()
    {
        var git = new FakeGitService { LogCommits = FakeGitService.LinearCommits(3) };
        var log = new LogViewModel(git, pageSize: 3);
        log.SetSources([new LogSource("a", "a", 0), new LogSource("b", "b", 1)]);
        await log.ReloadAsync();
        await log.LoadMoreAsync();
        Assert.Equal(6, log.Rows.Count);
        git.LogCommits = git.LogCommits.Take(1).ToList();

        await log.ReloadAsync(preserve: true);

        Assert.Equal(2, log.Rows.Count);
        Assert.False(log.HasMore);
    }

    [Fact]
    public void LongLine_HighlightingDoesNotAllocateQuadraticIntermediateStrings()
    {
        var text = string.Concat(Enumerable.Repeat("/**/", 8000));
        var tokens = SyntaxHighlighter.HighlightLines([text], Languages.ForPath("a.cs"))[0];
        RunBuilder.Build("warmup", null, null, null, false);
        var before = GC.GetAllocatedBytesForCurrentThread();

        var runs = RunBuilder.Build(text, tokens, null, null, false);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(text, Assert.Single(runs).Text);
        Assert.True(allocated < 8_000_000, $"Allocated {allocated:N0} bytes for a 32K line");
    }

    [Fact]
    public void ReloadedDiff_WithDifferentContentAndSameHunkCount_DiscardsOldSelection()
    {
        var notifications = 0;
        var selection = new HunkSelection(null, _ => notifications++);
        selection.Reset(2, "first");
        selection.Toggles[1].IsIncluded = false;

        selection.Reset(2, "second");

        Assert.Empty(selection.Selected);
        Assert.Equal("second", selection.Fingerprint);
        Assert.Equal(2, notifications);
    }
}

public sealed class AuditGitRegressionTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-audit-regressions");
    private readonly GitService _git = new();

    private string Repo()
    {
        var path = TestGit.CreateRepository(_root, Guid.NewGuid().ToString("N"));
        TestGit.Run(path, "config", "core.autocrlf", "false");
        return path;
    }

    private static CommitPanelViewModel Panel(string path, IGitService git) =>
        new(git, () => [new ProjectMember(path, "repo", 0) { State = new RepositoryState(path, "repo", "main", false, true, []) }]);

    private static string[] PrepareTwoHunks(string path)
    {
        var lines = Enumerable.Range(0, 60).Select(i => $"line {i}").ToArray();
        File.WriteAllText(Path.Combine(path, "long.cs"), string.Join('\n', lines) + "\n");
        TestGit.Run(path, "add", ".");
        TestGit.Run(path, "commit", "-m", "base");
        lines[15] = "first change";
        lines[45] = "second change";
        File.WriteAllText(Path.Combine(path, "long.cs"), string.Join('\n', lines) + "\n");
        return lines;
    }

    [Fact]
    public async Task PartialSelection_AfterTreeRefresh_CommitsOnlySelectedHunk()
    {
        var path = Repo();
        PrepareTwoHunks(path);
        var panel = Panel(path, _git);
        await panel.RefreshAsync();
        var oldNode = Assert.Single(panel.AllFiles);
        var head = TestGit.TryRun(path, "rev-parse", "HEAD").Stdout.Trim();
        var document = await _git.GetDiffAsync(path, new DiffRequest(head, oldNode.Change!.AsChangedFile(), WorkingTree: true));
        Assert.Equal(2, document.Hunks.Count);
        await panel.RefreshAsync();

        panel.SetPartial(oldNode, [1], 2, document.PatchFingerprint);
        Assert.Null(Assert.Single(panel.AllFiles).IsChecked);
        var selection = Assert.Single(await panel.BuildSelectionAsync()).Selection;
        Assert.Empty(selection.WholeFiles);
        Assert.Single(selection.PartialFiles);
        await _git.CommitAsync(path, selection, "second only", false);

        var committed = TestGit.TryRun(path, "show", "HEAD:long.cs").Stdout;
        Assert.Contains("second change", committed);
        Assert.DoesNotContain("first change", committed);
        Assert.Contains("first change", File.ReadAllText(Path.Combine(path, "long.cs")));
    }

    [Fact]
    public async Task PartialSelection_AfterExternalEdit_RefusesToCommitDifferentHunk()
    {
        var path = Repo();
        var lines = PrepareTwoHunks(path);
        var panel = Panel(path, _git);
        await panel.RefreshAsync();
        var node = Assert.Single(panel.AllFiles);
        var raw = await _git.GetWorkingFilePatchAsync(path, "long.cs");
        panel.SetPartial(node, [0], 2, PatchBuilder.Fingerprint(raw));
        lines[0] = "new earlier hunk";
        File.WriteAllText(Path.Combine(path, "long.cs"), string.Join('\n', lines) + "\n");

        await Assert.ThrowsAsync<InvalidOperationException>(() => panel.BuildSelectionAsync());
        Assert.Empty(TestGit.TryRun(path, "diff", "--cached").Stdout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PartialSelection_PreservesAndChecksNonUtf8PatchBytes(bool changedAfterPreview)
    {
        var path = Repo();
        var lines = PrepareTwoHunks(path);
        var file = Path.Combine(path, "long.cs");
        lines[15] = "café";
        await File.WriteAllTextAsync(file, string.Join('\n', lines) + "\n", Encoding.Latin1);
        var panel = Panel(path, _git);
        await panel.RefreshAsync();
        var node = Assert.Single(panel.AllFiles);
        var head = TestGit.TryRun(path, "rev-parse", "HEAD").Stdout.Trim();
        var document = await _git.GetDiffAsync(path, new DiffRequest(head, node.Change!.AsChangedFile(), WorkingTree: true));
        Assert.Equal(2, document.Hunks.Count);
        panel.SetPartial(node, [0], 2, document.PatchFingerprint);

        if (changedAfterPreview)
        {
            // UTF-8 display replaces both bytes with the same character.
            lines[15] = "cafè";
            await File.WriteAllTextAsync(file, string.Join('\n', lines) + "\n", Encoding.Latin1);

            await Assert.ThrowsAsync<InvalidOperationException>(() => panel.BuildSelectionAsync());
            Assert.Empty(TestGit.TryRun(path, "diff", "--cached").Stdout);
            return;
        }

        var selection = Assert.Single(await panel.BuildSelectionAsync()).Selection;
        await _git.CommitAsync(path, selection, "first hunk only", amend: false);

        var result = await new NativeGitRunner().RunBinaryAsync(path, ["show", "HEAD:long.cs"], TimeSpan.FromSeconds(10), default, 4096);
        Assert.True(result.Success, result.StandardError);
        var committed = Encoding.Latin1.GetString(result.StandardOutput).Split('\n');
        Assert.Equal("café", committed[15]);
        Assert.Equal("line 45", committed[45]);
        Assert.Contains("second change", await File.ReadAllTextAsync(file, Encoding.Latin1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PartialSelection_ProtectsExistingStagedHunksOfTheSameFile(bool overlaps)
    {
        var path = Repo();
        var working = PrepareTwoHunks(path);
        var staged = working.ToArray();
        staged[15] = "staged first version";
        staged[45] = "line 45";
        var file = Path.Combine(path, "long.cs");
        await File.WriteAllTextAsync(file, string.Join('\n', staged) + "\n");
        TestGit.Run(path, "add", "long.cs");
        await File.WriteAllTextAsync(file, string.Join('\n', working) + "\n");
        var panel = Panel(path, _git);
        await panel.RefreshAsync();
        var node = Assert.Single(panel.AllFiles);
        var head = TestGit.TryRun(path, "rev-parse", "HEAD").Stdout.Trim();
        var doc = await _git.GetDiffAsync(path, new DiffRequest(head, node.Change!.AsChangedFile(), WorkingTree: true));
        panel.SetPartial(node, [overlaps ? 0 : 1], 2, doc.PatchFingerprint);
        var selection = Assert.Single(await panel.BuildSelectionAsync()).Selection;

        if (overlaps)
        {
            await Assert.ThrowsAsync<GitOperationException>(() => _git.CommitAsync(path, selection, "conflicting first change", amend: false));
            Assert.Equal(head, TestGit.TryRun(path, "rev-parse", "HEAD").Stdout.Trim());
            Assert.Contains("staged first version", TestGit.TryRun(path, "show", ":long.cs").Stdout);
            Assert.Contains("first change", await File.ReadAllTextAsync(file));
            return;
        }

        await _git.CommitAsync(path, selection, "second change only", amend: false);

        var committed = TestGit.TryRun(path, "show", "HEAD:long.cs").Stdout.Split('\n');
        var index = TestGit.TryRun(path, "show", ":long.cs").Stdout.Split('\n');
        Assert.Equal("line 15", committed[15]);
        Assert.Equal("second change", committed[45]);
        Assert.Equal("staged first version", index[15]);
        Assert.Equal("second change", index[45]);
        Assert.Contains("first change", await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task PartialSelection_PreservesPostCommitHunkChangesWhileRestoringUnselectedStaging()
    {
        var path = Repo();
        PrepareTwoHunks(path);
        TestGit.Run(path, "add", "long.cs");
        var hook = Path.Combine(path, ".git", "hooks", "post-commit");
        await File.WriteAllTextAsync(hook, "#!/bin/sh\ngit show HEAD^:long.cs > long.cs\ngit add long.cs\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        TestGit.Run(path, "config", "core.hooksPath", Path.GetDirectoryName(hook)!);
        var panel = Panel(path, _git);
        await panel.RefreshAsync();
        var node = Assert.Single(panel.AllFiles);
        var head = TestGit.TryRun(path, "rev-parse", "HEAD").Stdout.Trim();
        var doc = await _git.GetDiffAsync(path, new DiffRequest(head, node.Change!.AsChangedFile(), WorkingTree: true));
        panel.SetPartial(node, [0], 2, doc.PatchFingerprint);
        var selection = Assert.Single(await panel.BuildSelectionAsync()).Selection;

        await _git.CommitAsync(path, selection, "first change only", amend: false);

        var committed = TestGit.TryRun(path, "show", "HEAD:long.cs").Stdout.Split('\n');
        var index = TestGit.TryRun(path, "show", ":long.cs").Stdout.Split('\n');
        Assert.Equal("first change", committed[15]);
        Assert.Equal("line 45", committed[45]);
        Assert.Equal("line 15", index[15]);
        Assert.Equal("second change", index[45]);
    }

    [Fact]
    public async Task Merge_Autocrlf_UsesWorkingCopyLineEndings()
    {
        var path = Repo();
        TestGit.Run(path, "config", "core.autocrlf", "true");
        TestGit.PrepareConflict(path);
        TestGit.TryRun(path, "merge", "other");
        var file = Assert.Single(await _git.GetConflictedFilesAsync(path));
        // Even with LF in the index, the working tree must retain CRLF.
        var working = Path.Combine(path, file);
        var text = (await File.ReadAllTextAsync(working)).Replace("\r\n", "\n").Replace("\n", "\r\n");
        await File.WriteAllTextAsync(working, text, new UTF8Encoding(true));
        var data = await _git.GetMergeConflictAsync(path, file);
        Assert.Equal("\r\n", data.LineEnding);
        Assert.True(data.HasBom);
        var document = MergeDocument.Parse(data.Merged);
        foreach (var conflict in document.Conflicts) conflict.Resolution = MergeResolution.Ours;
        await _git.SaveMergeResultAsync(path, file, document.Result(data.LineEnding)!, data.HasBom);
        var bytes = await File.ReadAllBytesAsync(working);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3));
        var saved = Encoding.UTF8.GetString(bytes);
        Assert.Contains("\r\n", saved);
        Assert.DoesNotContain("\n", saved.Replace("\r\n", ""));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorktreeWatcher_SeesChangesInSharedRefs(bool poll)
    {
        var path = Repo();
        var worktree = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        TestGit.Run(path, "worktree", "add", "-b", "linked", worktree);
        var gitDir = TestGit.TryRun(worktree, "rev-parse", "--absolute-git-dir").Stdout.Trim();
        using var watcher = new RepositoryWatcher(gitDir, poll, TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100));
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.Changed += () => changed.TrySetResult();

        TestGit.Run(path, "branch", "created-outside-worktree");

        await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task CommitDuringRebaseEdit_PreservesFutureRewordMessages()
    {
        var path = Repo();
        TestGit.Commit(path, "A", "Dev", DateTime.Now, "a.txt", "a");
        TestGit.Commit(path, "B", "Dev", DateTime.Now, "b.txt", "b");
        var history = await _git.GetHistorySinceAsync(path, TestGit.TryRun(path, "rev-parse", "HEAD~1").Stdout.Trim());
        await _git.RewriteHistoryAsync(path, history[0].Hash,
            [new RewriteStep(history[0].Hash, RewriteAction.Edit), new RewriteStep(history[1].Hash, RewriteAction.Reword, "B renamed")]);
        Assert.True(Directory.Exists(Path.Combine(path, ".git", "rebase-merge")));
        await File.WriteAllTextAsync(Path.Combine(path, "a.txt"), "amended");
        var changes = await _git.GetWorkingChangesAsync(path);

        await _git.CommitAsync(path, new CommitSelection(changes, []), "A amended", amend: true);
        await _git.ContinueOperationAsync(path, RepositoryOperation.Rebase);

        Assert.False(Directory.Exists(Path.Combine(path, ".git", "rebase-merge")));
        Assert.Equal("B renamed", TestGit.TryRun(path, "log", "-1", "--format=%s").Stdout.Trim());
    }

    [Fact]
    public async Task OversizedShelf_IsRejectedWithoutDiscardingUntrackedFile()
    {
        var path = Repo();
        var file = Path.Combine(path, "large.txt");
        await File.WriteAllTextAsync(file, new string('x', GitService.MaxShelfPatchCharacters + 1));
        var changes = await _git.GetWorkingChangesAsync(path);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _git.ShelveAsync(path, "large", changes));

        Assert.True(File.Exists(file));
        Assert.True(Assert.Single(await _git.GetWorkingChangesAsync(path)).IsUntracked);
        Assert.Empty(await _git.GetShelvesAsync(path));
    }

    [Fact]
    public async Task OversizedExistingShelf_IsRejectedBeforeApply_AndRemainsOnDisk()
    {
        var path = Repo();
        var folder = Path.Combine(path, ".git", "branches-shelf", "legacy");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "changes.patch"), new string('x', GitService.MaxShelfPatchCharacters + 1));
        var before = TestGit.TryRun(path, "rev-parse", "HEAD").Stdout;

        await Assert.ThrowsAsync<InvalidOperationException>(() => _git.UnshelveAsync(path, "legacy", remove: true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _git.GetShelfChangesAsync(path, "legacy"));

        Assert.Equal(before, TestGit.TryRun(path, "rev-parse", "HEAD").Stdout);
        Assert.Empty(await _git.GetWorkingChangesAsync(path));
        Assert.True(File.Exists(Path.Combine(folder, "changes.patch")));
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);
}
