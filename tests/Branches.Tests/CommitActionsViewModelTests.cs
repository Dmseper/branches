using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.Tests;

/// <summary>End-to-end M6 checks: ViewModel with real git (batch cherry-pick and revert, reset, tags, checkout revision).</summary>
public sealed class CommitActionsViewModelTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-commitvm");

    public void Dispose()
    {
        // A background log reload may still have git running in the repository directory: retry deletion several times.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                TestGit.DeleteDirectory(Path.GetDirectoryName(_root)!);
                return;
            }
            catch (IOException) when (attempt < 40)
            {
                Thread.Sleep(100);
            }
        }
    }

    private static async Task<MainWindowViewModel> OpenAsync(string repo)
    {
        var settings = new AppSettings { Repositories = [repo], SelectedRepository = repo };
        var viewModel = new MainWindowViewModel(new GitService(), new MemorySettingsService(settings));
        await viewModel.InitializeAsync();
        return viewModel;
    }

    private static CommitInfo Commit(string repo, string rev)
    {
        var (_, output, _) = TestGit.TryRun(repo, "log", "-1", "--format=%H%x1f%P%x1f%s", rev);
        var parts = output.Trim().Split('\u001f');
        return new CommitInfo(parts[0], parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries), "A", "a@x", DateTimeOffset.Now, [], parts[2]);
    }

    private static string Subjects(string repo, int count) =>
        string.Join("|", TestGit.TryRun(repo, "log", $"-{count}", "--format=%s").Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries));

    [Fact]
    public async Task CherryPickSeveral_AppliesInChronologicalOrder_WhateverTheSelectionOrder()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.Run(repo, "switch", "-c", "topic");
        TestGit.Commit(repo, "one", "A", DateTime.Now.AddMinutes(-3), "one.txt", "1");
        TestGit.Commit(repo, "two", "A", DateTime.Now.AddMinutes(-2), "two.txt", "2");
        TestGit.Commit(repo, "three", "A", DateTime.Now.AddMinutes(-1), "three.txt", "3");
        var picked = new[] { Commit(repo, "topic"), Commit(repo, "topic~2") }; // Log order: newest first.
        TestGit.Run(repo, "switch", "main");

        var viewModel = await OpenAsync(repo);
        await viewModel.CherryPickAsync(picked);

        Assert.False(viewModel.HasError);
        Assert.Equal("three|one|initial", Subjects(repo, 3));
        Assert.False(viewModel.HasOperation);
    }

    [Fact]
    public async Task CherryPickConflict_GoesToBanner_ThenSkip()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.PrepareConflict(repo);
        var viewModel = await OpenAsync(repo);

        await viewModel.CherryPickAsync([Commit(repo, "other")]);

        Assert.Equal(RepositoryOperation.CherryPick, viewModel.ActiveOperation);
        Assert.Equal(["file.txt"], viewModel.ConflictedFiles.Select(f => f.Path));
        Assert.True(viewModel.CanSkipOperation);
        await viewModel.SkipOperationAsync();
        Assert.False(viewModel.HasOperation);
    }

    [Fact]
    public async Task MixingMergesAndPlainCommits_IsRefusedWithoutTouchingGit()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        var viewModel = await OpenAsync(repo);
        var plain = Commit(repo, "HEAD");
        var merge = plain with { Parents = ["aaaa", "bbbb"] };

        await viewModel.RevertAsync([merge, plain]);

        Assert.Equal("Нельзя выбрать слияния вместе с обычными коммитами", viewModel.ErrorTitle);
        Assert.Equal("initial", Subjects(repo, 1));
    }

    [Fact]
    public async Task RevertSeveral_UndoesNewestFirst()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.Commit(repo, "add a", "A", DateTime.Now.AddMinutes(-2), "a.txt", "a");
        TestGit.Commit(repo, "add b", "A", DateTime.Now.AddMinutes(-1), "b.txt", "b");
        var selected = new[] { Commit(repo, "HEAD"), Commit(repo, "HEAD~1") };

        var viewModel = await OpenAsync(repo);
        await viewModel.RevertAsync(selected);

        Assert.False(viewModel.HasError);
        Assert.False(File.Exists(Path.Combine(repo, "a.txt")));
        Assert.False(File.Exists(Path.Combine(repo, "b.txt")));
        Assert.StartsWith("Revert \"add a\"|Revert \"add b\"", Subjects(repo, 2));
    }

    [Fact]
    public async Task Reset_Tag_AndCheckoutRevision()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        var first = Commit(repo, "HEAD");
        TestGit.Commit(repo, "second", "A", DateTime.Now, "second.txt", "2");

        var viewModel = await OpenAsync(repo);
        await viewModel.CreateTagAsync("v1.0", first.Hash, "первый релиз");
        Assert.False(viewModel.HasError);
        Assert.Equal("tag", TestGit.TryRun(repo, "cat-file", "-t", "v1.0").Stdout.Trim());

        await viewModel.ResetAsync(first.Hash, ResetMode.Hard);
        Assert.Equal("initial", Subjects(repo, 1));
        Assert.False(File.Exists(Path.Combine(repo, "second.txt")));

        await viewModel.CheckoutRevisionAsync(first.Hash);
        Assert.False(viewModel.HasError);
        Assert.Contains("отсоединён", viewModel.StatusText);
        Assert.Equal("HEAD", TestGit.TryRun(repo, "rev-parse", "--abbrev-ref", "HEAD").Stdout.Trim());
    }

    [Fact]
    public async Task CheckoutRevision_WithLocalChanges_AsksAndSmartCarriesThemAcross()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        var first = Commit(repo, "HEAD");
        TestGit.Commit(repo, "second", "A", DateTime.Now, "unrelated.txt", "x");
        TestGit.Commit(repo, "third", "A", DateTime.Now, "file.txt", "v3");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "local edit");

        var viewModel = await OpenAsync(repo);
        LocalChangesRequest? asked = null;
        viewModel.LocalChangesPrompt = request =>
        {
            asked = request;
            return Task.FromResult(LocalChangesChoice.Cancel);
        };

        await viewModel.CheckoutRevisionAsync(first.Hash);

        Assert.NotNull(asked);
        Assert.Equal("main", viewModel.CurrentBranchName);
        Assert.Equal("local edit", File.ReadAllText(Path.Combine(repo, "file.txt")));
        Assert.False(viewModel.HasError);
    }

    [Fact]
    public async Task SelectedCommits_FollowsLogSelection()
    {
        var repo = TestGit.CreateRepository(_root, "r");
        TestGit.Commit(repo, "second", "A", DateTime.Now, "second.txt", "2");
        var viewModel = await OpenAsync(repo);
        for (var i = 0; i < 200 && viewModel.Log.Rows.Count < 2; i++) await Task.Delay(25);

        viewModel.Log.SelectedRow = viewModel.Log.Rows[0];
        Assert.Equal(["second"], viewModel.SelectedCommits.Select(c => c.Subject));

        viewModel.Log.SetSelection(viewModel.Log.Rows);
        Assert.Equal(["second", "initial"], viewModel.SelectedCommits.Select(c => c.Subject));
    }
}
