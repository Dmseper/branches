using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.Tests;

/// <summary>M5–M7 operation logic in the main model with a fake: which git commands run, their order, and what the user sees.</summary>
public sealed class OperationsFakeViewModelTests
{
    private static readonly string Repo = FakeGitService.RepoPath;

    private static async Task<MainWindowViewModel> OpenAsync(FakeGitService git, AppSettings? settings = null)
    {
        settings ??= new AppSettings();
        settings.Repositories = [Repo];
        settings.SelectedRepository = Repo;
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(settings));
        await viewModel.InitializeAsync();
        return viewModel;
    }

    private static GitOperationException LocalChangesError() =>
        new("Не удалось переключить ветку.", new GitResult(false, "",
            "error: Your local changes to the following files would be overwritten by checkout:\n\ta.cs\n\tb.cs\nAborting", 1));

    private static BranchInfo Branch(MainWindowViewModel viewModel, string name, BranchKind kind = BranchKind.Local) =>
        viewModel.AllBranches.Single(b => b.Name == name && b.Kind == kind);

    private static List<string> Calls(FakeGitService git, params string[] prefixes) =>
        git.Calls.Where(c => prefixes.Any(p => c.StartsWith(p + ":", StringComparison.Ordinal))).Select(c => c.Split(':')[0]).ToList();

    private static CommitInfo Commit(string hash, int parents = 1) =>
        new(hash, Enumerable.Range(0, parents).Select(i => $"p{i}").ToList(), "A", "a@x", DateTimeOffset.Now, [], "subject " + hash);

    // ---- Update and Pull ----

    [Fact]
    public async Task Update_FetchesThenPullsWithTheConfiguredMode()
    {
        var git = new FakeGitService();
        var viewModel = await OpenAsync(git, new AppSettings { Operations = new OperationSettings { UpdateMode = PullMode.Rebase, AutoStash = false } });

        await viewModel.UpdateCommand.ExecuteAsync(null);

        Assert.Equal(["fetch", "pull"], Calls(git, "fetch", "pull"));
        Assert.Contains($"pull:{Repo}:Rebase:False::", git.Calls);
        Assert.Equal("Обновление завершено", viewModel.StatusText);
        Assert.False(viewModel.HasError);
    }

    [Fact]
    public async Task Update_WithoutUpstream_OnlyFetches()
    {
        var git = new FakeGitService
        {
            StateFor = path => FakeGitService.DefaultState(path) with
            {
                Branches = [new BranchInfo("main", BranchKind.Local, true), new BranchInfo("origin/main", BranchKind.Remote)]
            }
        };
        var viewModel = await OpenAsync(git);

        await viewModel.UpdateCommand.ExecuteAsync(null);

        Assert.Equal(["fetch"], Calls(git, "fetch", "pull"));
        Assert.Contains("нет upstream", viewModel.StatusText);
    }

    [Fact]
    public async Task PullFromRemoteBranch_SplitsRemoteAndBranch()
    {
        var git = new FakeGitService();
        var viewModel = await OpenAsync(git);

        await viewModel.PullIntoCurrentAsync(PullMode.Merge, Branch(viewModel, "origin/feature/one", BranchKind.Remote));

        Assert.Contains($"pull:{Repo}:Merge:True:origin:feature/one", git.Calls);
        Assert.Equal("Pull завершён", viewModel.StatusText);
    }

    [Fact]
    public async Task PullFromCurrentUpstream_PassesNoRemote()
    {
        var git = new FakeGitService();
        var viewModel = await OpenAsync(git);
        await viewModel.PullIntoCurrentAsync(PullMode.Rebase);
        Assert.Contains($"pull:{Repo}:Rebase:True::", git.Calls);
    }

    [Fact]
    public async Task Update_CanBeCancelled_AndStopsBeforePull()
    {
        var git = new FakeGitService { FetchGate = new TaskCompletionSource() };
        var viewModel = await OpenAsync(git);

        var update = viewModel.UpdateCommand.ExecuteAsync(null);
        for (var i = 0; i < 200 && !viewModel.CanCancelOperation; i++) await Task.Delay(10);
        Assert.True(viewModel.CanCancelOperation);

        viewModel.CancelOperationCommand.Execute(null);
        await update;

        Assert.Equal("Операция отменена", viewModel.StatusText);
        Assert.False(viewModel.CanCancelOperation);
        Assert.False(viewModel.HasError);
        Assert.Empty(Calls(git, "pull"));
    }

    [Theory]
    [InlineData("main", "pull")]
    [InlineData("feature/one", "fastforward")]
    public async Task UpdateSelectedBranch_UsesOnlyThatBranch(string name, string operation)
    {
        var git = new FakeGitService();
        var viewModel = await OpenAsync(git, new AppSettings { Operations = new OperationSettings { UpdateMode = PullMode.Rebase, AutoStash = false } });
        await viewModel.UpdateBranchesAsync([Branch(viewModel, name)]);

        Assert.Equal(["fetch", operation], Calls(git, "fetch", "pull", "fastforward", "checkout"));
        Assert.Contains(name == "main" ? $"pull:{Repo}:Rebase:False::" : $"fastforward:{Repo}:feature/one", git.Calls);
        Assert.False(viewModel.HasError);
    }

    [Fact]
    public async Task UpdateSelectedBranch_UpstreamGoneAfterFetch_DoesNotChangeBranch()
    {
        var git = new FakeGitService();
        var viewModel = await OpenAsync(git);
        var branch = Branch(viewModel, "feature/one");
        git.StateFor = path => FakeGitService.DefaultState(path) with
        {
            Branches = FakeGitService.DefaultState(path).Branches.Select(b => b.Name == branch.Name ? b with { IsGone = true } : b).ToList()
        };
        await viewModel.UpdateBranchesAsync([branch]);
        Assert.Empty(Calls(git, "pull", "fastforward", "checkout"));
        Assert.False(viewModel.HasError);
    }

    // ---- Conflicts and banner ----

    [Fact]
    public async Task MergeStoppedOnConflicts_ShowsBannerWithFiles_InsteadOfAnError()
    {
        var operation = RepositoryOperation.None;
        var git = new FakeGitService
        {
            StateFor = path => FakeGitService.DefaultState(path) with { Operation = operation },
            OutcomeFor = call => call.StartsWith("merge:") ? new OperationOutcome(true, "CONFLICT") : OperationOutcome.Done()
        };
        var viewModel = await OpenAsync(git);
        Assert.False(viewModel.HasOperation);

        git.OutcomeFor = call =>
        {
            if (!call.StartsWith("merge:")) return OperationOutcome.Done();
            operation = RepositoryOperation.Merge;
            git.ConflictedFiles = ["src/a.cs"];
            return new OperationOutcome(true, "CONFLICT");
        };
        await viewModel.MergeAsync(Branch(viewModel, "feature/one"), MergeMode.NoFastForward);

        Assert.Contains($"merge:{Repo}:refs/heads/feature/one:NoFastForward", git.Calls);
        Assert.False(viewModel.HasError);
        Assert.Contains("конфликт", viewModel.StatusText);
        Assert.True(viewModel.HasOperation);
        Assert.Equal("Идёт слияние (merge)", viewModel.OperationTitle);
        Assert.False(viewModel.CanSkipOperation);
        Assert.Equal(["src/a.cs"], viewModel.ConflictedFiles.Select(f => f.Path));
        Assert.Contains("Конфликтов: 1", viewModel.OperationHint);

        viewModel.ConflictedFiles[0].MarkResolvedCommand.Execute(null);
        for (var i = 0; i < 200 && !git.Calls.Contains($"stage:{Repo}:src/a.cs"); i++) await Task.Delay(10);
        Assert.Contains($"stage:{Repo}:src/a.cs", git.Calls);

        git.ConflictedFiles = [];
        operation = RepositoryOperation.None;
        await viewModel.ContinueOperationAsync();
        Assert.Contains($"continue:{Repo}:Merge", git.Calls);
        Assert.False(viewModel.HasOperation);
        Assert.Empty(viewModel.ConflictedFiles);
    }

    [Theory]
    [InlineData(RepositoryOperation.Rebase, "Идёт перебазирование (rebase)", true)]
    [InlineData(RepositoryOperation.CherryPick, "Идёт cherry-pick", true)]
    [InlineData(RepositoryOperation.Revert, "Идёт revert", true)]
    [InlineData(RepositoryOperation.Merge, "Идёт слияние (merge)", false)]
    public async Task Banner_DescribesTheOperation_AndOffersSkipWhereGitHasIt(RepositoryOperation operation, string title, bool canSkip)
    {
        var git = new FakeGitService { StateFor = path => FakeGitService.DefaultState(path) with { Operation = operation } };
        var viewModel = await OpenAsync(git);

        Assert.Equal(title, viewModel.OperationTitle);
        Assert.Equal(canSkip, viewModel.CanSkipOperation);
        Assert.Contains("можно продолжить", viewModel.OperationHint);

        await viewModel.SkipOperationAsync();
        Assert.Equal(canSkip, git.Calls.Contains($"skip:{Repo}:{operation}"));
        await viewModel.AbortOperationAsync();
        Assert.Contains($"abort:{Repo}:{operation}", git.Calls);
    }

    [Fact]
    public async Task FailedOperation_ShowsError_AndStillRereadsTheRepository()
    {
        var git = new FakeGitService { OperationException = new GitOperationException("Не удалось выполнить rebase.", new GitResult(false, "", "fatal: boom", 128)) };
        var viewModel = await OpenAsync(git);
        var stateReads = git.Calls.Count(c => c.StartsWith("state:"));

        await viewModel.RebaseOntoAsync(Branch(viewModel, "feature/one"));

        Assert.Equal("Не удалось выполнить rebase.", viewModel.ErrorTitle);
        Assert.True(git.Calls.Count(c => c.StartsWith("state:")) > stateReads);
    }

    [Fact]
    public async Task SwitchingRepository_ClearsTheBanner()
    {
        var git = new FakeGitService
        {
            StateFor = path => FakeGitService.DefaultState(path) with { Operation = RepositoryOperation.Rebase },
            ConflictedFiles = ["x.cs"]
        };
        var viewModel = await OpenAsync(git);
        Assert.True(viewModel.HasOperation);

        viewModel.SelectedRepository = null;

        Assert.False(viewModel.HasOperation);
        Assert.Empty(viewModel.ConflictedFiles);
    }

    // ---- Smart Checkout ----

    [Fact]
    public async Task LocalChanges_SmartCheckout_ArchivesSwitchesAndRestores()
    {
        var git = new FakeGitService();
        git.CheckoutFailures.Enqueue(LocalChangesError());
        var viewModel = await OpenAsync(git);
        LocalChangesRequest? asked = null;
        viewModel.LocalChangesPrompt = request =>
        {
            asked = request;
            return Task.FromResult(LocalChangesChoice.Smart);
        };

        await viewModel.CheckoutBranchAsync(Branch(viewModel, "feature/one"));

        Assert.Equal(["checkout", "createcheckoutshelf", "checkout", "restorecheckoutshelf"], Calls(git, "checkout", "createcheckoutshelf", "restorecheckoutshelf", "forcecheckout"));
        Assert.Equal("feature/one", asked!.BranchName);
        Assert.Equal(["a.cs", "b.cs"], asked.Files);
        Assert.False(viewModel.HasError);
    }

    [Fact]
    public async Task LocalChanges_ForceCheckout_DiscardsWithoutStash()
    {
        var git = new FakeGitService();
        git.CheckoutFailures.Enqueue(LocalChangesError());
        var viewModel = await OpenAsync(git);
        viewModel.LocalChangesPrompt = _ => Task.FromResult(LocalChangesChoice.Force);

        await viewModel.CheckoutBranchAsync(Branch(viewModel, "feature/one"));

        Assert.Equal(["checkout", "forcecheckout"], Calls(git, "checkout", "createcheckoutshelf", "restorecheckoutshelf", "forcecheckout"));
    }

    [Fact]
    public async Task LocalChanges_Cancel_LeavesEverythingAlone()
    {
        var git = new FakeGitService();
        git.CheckoutFailures.Enqueue(LocalChangesError());
        var viewModel = await OpenAsync(git);
        viewModel.LocalChangesPrompt = _ => Task.FromResult(LocalChangesChoice.Cancel);

        await viewModel.CheckoutBranchAsync(Branch(viewModel, "feature/one"));

        Assert.Equal(["checkout"], Calls(git, "checkout", "createcheckoutshelf", "restorecheckoutshelf", "forcecheckout"));
        Assert.Equal("Переключение отменено", viewModel.StatusText);
        Assert.False(viewModel.HasError);
    }

    [Fact]
    public async Task SmartCheckout_WhenTheSecondSwitchFails_PutsChangesBack()
    {
        var git = new FakeGitService();
        git.CheckoutFailures.Enqueue(LocalChangesError());
        git.CheckoutFailures.Enqueue(new GitOperationException("Не удалось переключить ветку.", new GitResult(false, "", "fatal: something else", 128)));
        var viewModel = await OpenAsync(git);
        viewModel.LocalChangesPrompt = _ => Task.FromResult(LocalChangesChoice.Smart);

        await viewModel.CheckoutBranchAsync(Branch(viewModel, "feature/one"));

        Assert.Equal(["checkout", "createcheckoutshelf", "checkout", "restorecheckoutshelf"], Calls(git, "checkout", "createcheckoutshelf", "restorecheckoutshelf"));
        Assert.Equal("Не удалось переключить ветку.", viewModel.ErrorTitle);
    }

    [Fact]
    public async Task SmartCheckout_ReportsBothGitErrorsWhenRollbackFails()
    {
        var git = new FakeGitService
        {
            OperationException = new GitOperationException("Не удалось снять с полки.", new GitResult(false, "", "fixture restore failure", 1))
        };
        git.CheckoutFailures.Enqueue(LocalChangesError());
        git.CheckoutFailures.Enqueue(new GitOperationException("Не удалось переключить ветку.",
            new GitResult(false, "", "fixture switch failure", 128)));
        var viewModel = await OpenAsync(git);
        viewModel.LocalChangesPrompt = _ => Task.FromResult(LocalChangesChoice.Smart);

        await viewModel.CheckoutBranchAsync(Branch(viewModel, "feature/one"));

        Assert.Equal("Не удалось переключить ветку.", viewModel.ErrorTitle);
        Assert.Contains("fixture switch failure", viewModel.ErrorDetails);
        Assert.Contains("fixture restore failure", viewModel.ErrorDetails);
        Assert.Contains("на полке", viewModel.ErrorDetails);
    }

    [Fact]
    public async Task SmartCheckout_ConflictOnRestore_IsReportedAndKeepsTheShelf()
    {
        var git = new FakeGitService { OutcomeFor = call => call.StartsWith("restorecheckoutshelf:") ? new OperationOutcome(true, "CONFLICT (content)") : OperationOutcome.Done() };
        git.CheckoutFailures.Enqueue(LocalChangesError());
        var viewModel = await OpenAsync(git);
        viewModel.LocalChangesPrompt = _ => Task.FromResult(LocalChangesChoice.Smart);

        await viewModel.CheckoutBranchAsync(Branch(viewModel, "feature/one"));

        Assert.StartsWith("Smart Checkout", viewModel.ErrorTitle);
        Assert.Contains("на полке", viewModel.ErrorDetails);
        Assert.Contains("CONFLICT (content)", viewModel.ErrorDetails);
    }

    [Fact]
    public async Task SmartCheckout_WithNothingToArchive_DoesNotRestore()
    {
        var git = new FakeGitService { StashCreated = false };
        git.CheckoutFailures.Enqueue(LocalChangesError());
        var viewModel = await OpenAsync(git);
        viewModel.LocalChangesPrompt = _ => Task.FromResult(LocalChangesChoice.Smart);

        await viewModel.CheckoutBranchAsync(Branch(viewModel, "feature/one"));

        Assert.Equal(["checkout", "createcheckoutshelf", "checkout"], Calls(git, "checkout", "createcheckoutshelf", "restorecheckoutshelf"));
    }

    [Fact]
    public async Task CheckoutAndRebase_DoesNotRebaseWhenSmartCheckoutLeavesConflicts()
    {
        var git = new FakeGitService { OutcomeFor = call => call.StartsWith("restorecheckoutshelf:") ? new OperationOutcome(true, "fixture conflict") : OperationOutcome.Done() };
        git.CheckoutFailures.Enqueue(LocalChangesError());
        var viewModel = await OpenAsync(git);
        viewModel.LocalChangesPrompt = _ => Task.FromResult(LocalChangesChoice.Smart);

        await viewModel.CheckoutAndRebaseAsync(Branch(viewModel, "feature/one"));

        Assert.Equal(["checkout", "createcheckoutshelf", "checkout", "restorecheckoutshelf"],
            Calls(git, "checkout", "createcheckoutshelf", "restorecheckoutshelf", "rebase"));
        Assert.Contains("fixture conflict", viewModel.ErrorDetails);
    }

    [Fact]
    public async Task CheckoutAndRebase_SwitchesThenRebasesOntoThePreviousBranch()
    {
        var git = new FakeGitService();
        var viewModel = await OpenAsync(git);

        await viewModel.CheckoutAndRebaseAsync(Branch(viewModel, "feature/one"));

        Assert.Equal(["checkout", "rebase"], Calls(git, "checkout", "rebase"));
        Assert.Contains($"rebase:{Repo}:refs/heads/main", git.Calls);
    }

    // ---- Delete, Push ----

    [Fact]
    public async Task DeleteUnmerged_AsksWithCommits_ThenForceDeletes_OrStops()
    {
        var git = new FakeGitService
        {
            DeleteException = new GitOperationException("Не удалось удалить ветку.", new GitResult(false, "", "error: The branch 'feature/one' is not fully merged.", 1)),
            UnmergedCommits = [new CommitSummary("abcdef1234", "wip", "A", DateTimeOffset.Now)]
        };
        var viewModel = await OpenAsync(git);
        var answer = false;
        UnmergedDeleteRequest? asked = null;
        viewModel.UnmergedDeletePrompt = request =>
        {
            asked = request;
            return Task.FromResult(answer);
        };
        viewModel.SelectedBranch = FindNode(viewModel, "feature/one");

        await viewModel.DeleteSelectedAsync();
        Assert.Equal("wip", Assert.Single(asked!.Commits).Subject);
        Assert.Empty(Calls(git, "forcedelete"));
        Assert.Equal("Удаление отменено", viewModel.StatusText);

        answer = true;
        viewModel.SelectedBranch = FindNode(viewModel, "feature/one");
        await viewModel.DeleteSelectedAsync();
        Assert.Contains($"forcedelete:{Repo}:feature/one", git.Calls);
        Assert.False(viewModel.HasError);
    }

    private static BranchNodeViewModel FindNode(MainWindowViewModel viewModel, string name)
    {
        static IEnumerable<BranchNodeViewModel> All(IEnumerable<BranchNodeViewModel> nodes) =>
            nodes.SelectMany(n => new[] { n }.Concat(All(n.Children)));
        return All(viewModel.BranchTree).First(n => n.Branch is { Kind: BranchKind.Local } b && b.Name == name);
    }

    [Fact]
    public async Task Push_PassesTheRequest_AndReportsWhereItWent()
    {
        var git = new FakeGitService();
        var viewModel = await OpenAsync(git);

        await viewModel.PushAsync(new PushRequest("origin", "feature/one", "feature/one", SetUpstream: true, ForceWithLease: false));

        Assert.Contains($"push:{Repo}:origin:feature/one:feature/one:True:False", git.Calls);
        Assert.Contains("origin/feature/one", viewModel.StatusText);
    }

    [Fact]
    public async Task DeleteRemoteBranch_CallsGitAndForgetsTheFavorite()
    {
        var git = new FakeGitService();
        var settings = new AppSettings
        {
            Favorites = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase) { [Repo] = ["Remote:origin/feature/one"] }
        };
        var viewModel = await OpenAsync(git, settings);

        await viewModel.DeleteRemoteBranchAsync(Branch(viewModel, "origin/feature/one", BranchKind.Remote));

        Assert.Contains($"deleteremote:{Repo}:origin/feature/one", git.Calls);
        Assert.DoesNotContain("Remote:origin/feature/one", settings.Favorites[Repo]);
    }

    // ---- Comparison ----

    [Fact]
    public async Task Compare_UsesFriendlyNames_AndDiffsAgainstTheMergeBase()
    {
        List<ChangedFile> files = [new(ChangeKind.Modified, "a.cs")];
        var git = new FakeGitService { CompareResultFor = new CompareResult("HEAD", "refs/heads/feature/one", "aaaa1111", "bbbb2222", "cccc3333", [], [], files, false) };
        var viewModel = await OpenAsync(git);

        var result = await viewModel.LoadCompareAsync(Branch(viewModel, "feature/one"));
        Assert.Contains($"compare:{Repo}:HEAD:refs/heads/feature/one", git.Calls);
        Assert.Equal("main", result!.LeftName);
        Assert.Equal("feature/one", result.RightName);

        var view = viewModel.CreateCompareView(result)!;
        Assert.True(view.ShowCommits);
        Assert.Equal("main ⇄ feature/one", view.Title);
        var diff = view.CreateDiff(view.Files[0].Children.Single(n => n.IsFile) is { } node ? node : view.Files[0])!;
        Assert.Equal("bbbb2222", diff.Request.CommitHash);
        Assert.Equal("cccc3333", diff.Request.BaseRevision);
    }

    [Fact]
    public async Task WorkingTreeComparison_DiffsAgainstTheWorkingCopy()
    {
        List<ChangedFile> files = [new(ChangeKind.Modified, "a.cs")];
        var git = new FakeGitService { WorkingTreeFor = _ => (files, "dddd4444") };
        var viewModel = await OpenAsync(git);

        var changes = await viewModel.LoadWorkingTreeChangesAsync("c1");
        Assert.Contains($"worktree:{Repo}:c1", git.Calls);
        var view = viewModel.CreateWorkingTreeView("c1", changes!.Value.Files, changes.Value.Hash)!;

        Assert.False(view.ShowCommits);
        var file = view.Files[0].Children.Single(n => n.IsFile);
        var diff = view.CreateDiff(file)!;
        Assert.True(diff.Request.WorkingTree);
        Assert.Equal("dddd4444", diff.Request.CommitHash);
        Assert.Null(view.CreateDiff(view.Files[0]));
    }

    // ---- Commit actions ----

    [Fact]
    public async Task CherryPick_GoesOldestFirst_Revert_NewestFirst()
    {
        var git = new FakeGitService();
        var viewModel = await OpenAsync(git);
        CommitInfo[] logOrder = [Commit("c0"), Commit("c2")];

        await viewModel.CherryPickAsync(logOrder);
        await viewModel.RevertAsync(logOrder);

        Assert.Contains($"cherrypick:{Repo}:c2,c0:False", git.Calls);
        Assert.Contains($"revert:{Repo}:c0,c2:False", git.Calls);
    }

    [Fact]
    public async Task Merges_UseTheFirstParent_AndCannotBeMixedWithPlainCommits()
    {
        var git = new FakeGitService();
        var viewModel = await OpenAsync(git);

        await viewModel.CherryPickAsync([Commit("m1", parents: 2)]);
        Assert.Contains($"cherrypick:{Repo}:m1:True", git.Calls);

        await viewModel.CherryPickAsync([Commit("m1", parents: 2), Commit("c1")]);
        Assert.Equal("Нельзя выбрать слияния вместе с обычными коммитами", viewModel.ErrorTitle);
        Assert.Single(git.Calls, c => c.StartsWith("cherrypick:"));
    }

    [Fact]
    public async Task ResetTagAndPatch_PassTheirArguments()
    {
        var git = new FakeGitService { PatchText = "PATCH" };
        var viewModel = await OpenAsync(git);

        await viewModel.ResetAsync("c3", ResetMode.Keep);
        Assert.Contains("keep", viewModel.StatusText);
        await viewModel.CreateTagAsync("v1.0", "c3", "notes");
        var patch = await viewModel.CreatePatchAsync([Commit("c0"), Commit("c2")]);

        Assert.Contains($"reset:{Repo}:c3:Keep", git.Calls);
        Assert.Contains($"tag:{Repo}:v1.0:c3:notes", git.Calls);
        Assert.Contains($"patch:{Repo}:c2,c0", git.Calls);
        Assert.Equal("PATCH", patch);
        Assert.Contains("v1.0", viewModel.StatusText);
    }

    [Fact]
    public async Task CheckoutRevision_UsesTheSameLocalChangesChoice()
    {
        var git = new FakeGitService();
        git.CheckoutFailures.Enqueue(LocalChangesError());
        var viewModel = await OpenAsync(git);
        viewModel.LocalChangesPrompt = _ => Task.FromResult(LocalChangesChoice.Force);

        await viewModel.CheckoutRevisionAsync("c1abcdef99");

        Assert.Equal([$"checkoutrevision:{Repo}:c1abcdef99:False", $"checkoutrevision:{Repo}:c1abcdef99:True"],
            git.Calls.Where(c => c.StartsWith("checkoutrevision:")));
        Assert.Contains("c1abcdef", viewModel.StatusText);
    }

    [Fact]
    public async Task RevisionFileView_OpensTheFileAtThatRevision()
    {
        var git = new FakeGitService();
        var viewModel = await OpenAsync(git);
        Assert.Equal(["README.md", "src/App.cs"], await viewModel.LoadRevisionFilesAsync("c1"));
        var view = viewModel.CreateRevisionFileView("c1abcdef99", "src/App.cs")!;
        Assert.Equal("src/App.cs", view.Title);
        Assert.Contains("c1abcdef", view.Subtitle);
    }

    // ---- Empty state and shortcuts ----

    [Fact]
    public async Task Welcome_ShowsOnlyAfterLoadingAndOnlyWithoutRepositories()
    {
        var viewModel = new MainWindowViewModel(new FakeGitService(), new MemorySettingsService(new AppSettings()));
        Assert.False(viewModel.ShowWelcome);

        await viewModel.InitializeAsync();
        Assert.True(viewModel.ShowWelcome);

        await viewModel.AddRepositoryAsync(Repo);
        Assert.False(viewModel.ShowWelcome);

        await viewModel.RemoveRepositoryCommand.ExecuteAsync(null);
        Assert.True(viewModel.ShowWelcome);
    }

    [Fact]
    public async Task KeyBindings_ComeFromSettings()
    {
        var settings = new AppSettings { KeyBindings = new Dictionary<string, string> { [KeyCommand.Push] = "Ctrl+Alt+P" } };
        var viewModel = await OpenAsync(new FakeGitService(), settings);
        Assert.Equal(KeyBindingMap.Pretty("Ctrl+Alt+P"), viewModel.Keys.Describe(KeyCommand.Push));
        Assert.Equal("F5", viewModel.Keys.Describe(KeyCommand.Refresh));
    }
}
