using Branches.App.Models;
using Branches.App.ViewModels;

namespace Branches.Tests;

public sealed class CommitDetailsViewModelTests
{
    private static readonly string Repo = FakeGitService.RepoPath;

    private static CommitDetailsViewModel Create(FakeGitService git, TimeSpan? debounce = null) => new(git, debounce ?? TimeSpan.Zero);

    private static CommitInfo Commit(string hash) =>
        new(hash, ["p1"], "A", "a@x", new DateTimeOffset(2026, 10, 19, 12, 0, 0, TimeSpan.Zero), [], "subject " + hash);

    private static CommitDetails Details(string hash, int parents = 1, string author = "Dmitry", string committer = "Dmitry", params ChangedFile[] files) =>
        new(hash, Enumerable.Range(1, parents).Select(i => $"parent{i}abcdef").ToList(), "Тема " + hash, "Тело\n\nвторая строка", author, "d@x",
            new DateTimeOffset(2026, 10, 19, 12, 0, 0, TimeSpan.Zero), committer, "d@x", new DateTimeOffset(2026, 10, 19, 12, 5, 0, TimeSpan.Zero),
            files.Length == 0 ? [new ChangedFile(ChangeKind.Modified, "src/a.cs"), new ChangedFile(ChangeKind.Added, "src/b.cs")] : files, 0);

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition(), "Условие не выполнилось вовремя");
    }

    [Fact]
    public async Task ReturningToDisplayedCommitCancelsPendingSelection()
    {
        var model = Create(new FakeGitService { DetailsFor = (hash, _) => Details(hash) }, TimeSpan.FromMilliseconds(30));
        await model.ShowAsync(Repo, Commit("aaaaaaaa"));
        var pending = model.ShowAsync(Repo, Commit("bbbbbbbb"));
        await model.ShowAsync(Repo, Commit("aaaaaaaa"));
        await pending;
        Assert.Equal("aaaaaaaa", model.Commit!.Hash);
        Assert.False(model.IsLoading);
    }

    [Fact]
    public async Task Show_LoadsMessageAuthorAndFileTree()
    {
        var git = new FakeGitService { DetailsFor = (h, _) => Details(h) };
        var viewModel = Create(git);

        await viewModel.ShowAsync(Repo, Commit("abc12345"));

        Assert.True(viewModel.HasCommit);
        Assert.Equal("Тема abc12345", viewModel.Subject);
        Assert.Equal("Тело\n\nвторая строка", viewModel.Body);
        Assert.True(viewModel.HasBody);
        Assert.Equal("abc12345", viewModel.ShortHash);
        Assert.Contains("Dmitry <d@x>", viewModel.AuthorLine);
        Assert.Equal("2 файла", viewModel.FilesHeader);
        var root = Assert.Single(viewModel.Files);
        Assert.Equal("repo", root.Title);
        Assert.False(viewModel.IsLoading);
        Assert.False(viewModel.ShowEmptyHint);
    }

    [Fact]
    public async Task BeforeAnySelection_ShowsTheHint()
    {
        var viewModel = Create(new FakeGitService());

        Assert.True(viewModel.ShowEmptyHint);
        Assert.False(viewModel.HasCommit);
    }

    [Fact]
    public async Task CommitterLine_AppearsOnlyWhenTheCommitterDiffers()
    {
        var git = new FakeGitService();
        var viewModel = Create(git);

        git.DetailsFor = (h, _) => Details(h, committer: "Dmitry");
        await viewModel.ShowAsync(Repo, Commit("aaa11111"));
        Assert.False(viewModel.HasCommitterLine);

        git.DetailsFor = (h, _) => Details(h, committer: "Борис");
        await viewModel.ShowAsync(Repo, Commit("bbb22222"));
        Assert.True(viewModel.HasCommitterLine);
        Assert.Contains("Борис", viewModel.CommitterLine);
    }

    [Fact]
    public async Task OnlyTheLatestSelectionWins_EvenIfAnEarlierOneAnswersLater()
    {
        var gate = new TaskCompletionSource();
        var git = new FakeGitService { DetailsGate = gate, DetailsFor = (h, _) => Details(h) };
        var viewModel = Create(git);

        var first = viewModel.ShowAsync(Repo, Commit("11111111"));   // Blocked on gate.
        git.DetailsGate = null;
        await viewModel.ShowAsync(Repo, Commit("22222222"));
        gate.SetResult();
        await first;

        Assert.Equal("22222222", viewModel.Commit!.Hash);
        Assert.False(viewModel.IsLoading);
    }

    [Fact]
    public async Task HoldingAnArrowKey_OnlyLoadsTheCommitWhereTheSelectionStops()
    {
        var git = new FakeGitService { DetailsFor = (h, _) => Details(h) };
        var viewModel = Create(git, debounce: TimeSpan.FromMilliseconds(80));

        var tasks = Enumerable.Range(1, 6).Select(i => viewModel.ShowAsync(Repo, Commit($"c{i:D7}"))).ToList();
        await Task.WhenAll(tasks);
        await WaitUntil(() => viewModel.Commit is not null);

        Assert.Equal("c0000006", viewModel.Commit!.Hash);
        Assert.Equal(1, git.Calls.Count(c => c.StartsWith("details:")));
    }

    [Fact]
    public async Task ShowingTheSameCommitAgain_DoesNotReload()
    {
        var git = new FakeGitService { DetailsFor = (h, _) => Details(h) };
        var viewModel = Create(git);

        await viewModel.ShowAsync(Repo, Commit("abc12345"));
        await viewModel.ShowAsync(Repo, Commit("abc12345"));

        Assert.Equal(1, git.Calls.Count(c => c.StartsWith("details:")));
    }

    [Fact]
    public async Task Clear_ResetsEverythingAndCancelsLoading()
    {
        var gate = new TaskCompletionSource();
        var git = new FakeGitService { DetailsGate = gate, DetailsFor = (h, _) => Details(h) };
        var viewModel = Create(git);
        var pending = viewModel.ShowAsync(Repo, Commit("abc12345"));

        viewModel.Clear();
        gate.SetResult();
        await pending;

        Assert.False(viewModel.HasCommit);
        Assert.Empty(viewModel.Files);
        Assert.False(viewModel.IsLoading);
        Assert.True(viewModel.ShowEmptyHint);
    }

    [Fact]
    public async Task Failure_ShowsAnErrorAndNoStaleFiles()
    {
        var git = new FakeGitService { DetailsFor = (h, _) => Details(h) };
        var viewModel = Create(git);
        await viewModel.ShowAsync(Repo, Commit("aaa11111"));

        git.DetailsException = new GitOperationException("Не удалось прочитать коммит.", new GitResult(false, "", "fatal: bad object", 128));
        await viewModel.ShowAsync(Repo, Commit("bbb22222"));

        Assert.True(viewModel.HasError);
        Assert.Equal("Не удалось прочитать коммит.", viewModel.Error);
        Assert.False(viewModel.HasCommit);
        Assert.Empty(viewModel.Files);
        Assert.False(viewModel.ShowEmptyHint);
    }

    [Fact]
    public async Task AfterAFailure_TheSameCommitCanBeRetried()
    {
        var git = new FakeGitService { DetailsFor = (h, _) => Details(h), DetailsException = new InvalidOperationException("boom") };
        var viewModel = Create(git);
        await viewModel.ShowAsync(Repo, Commit("aaa11111"));
        Assert.True(viewModel.HasError);

        git.DetailsException = null;
        await viewModel.ShowAsync(Repo, Commit("aaa11111"));

        Assert.False(viewModel.HasError);
        Assert.True(viewModel.HasCommit);
    }

    [Fact]
    public async Task CommitWithoutFiles_SaysSo()
    {
        var git = new FakeGitService { DetailsFor = (h, _) => Details(h) with { Files = [] } };
        var viewModel = Create(git);

        await viewModel.ShowAsync(Repo, Commit("aaa11111"));

        Assert.True(viewModel.NoFiles);
        Assert.Equal("Нет изменённых файлов", viewModel.FilesHeader);
        Assert.Empty(viewModel.Files);
    }

    [Fact]
    public async Task MergeCommit_OffersParentsAndReloadsAgainstTheChosenOne()
    {
        var git = new FakeGitService
        {
            DetailsFor = (h, parent) => Details(h, parents: 2, files: parent == 0
                ? [new ChangedFile(ChangeKind.Added, "from-feature.txt")]
                : [new ChangedFile(ChangeKind.Added, "from-main.txt")]) with { ParentIndex = parent }
        };
        var viewModel = Create(git);
        await viewModel.ShowAsync(Repo, Commit("merge111"));
        Assert.True(viewModel.IsMerge);
        Assert.Equal(2, viewModel.ParentOptions.Count);
        Assert.StartsWith("Относительно родителя 1", viewModel.ParentOptions[0]);

        viewModel.SelectedParentIndex = 1;
        await WaitUntil(() => viewModel.Commit?.ParentIndex == 1);

        Assert.Contains($"details:merge111:1", git.Calls);
        Assert.Equal("from-main.txt", viewModel.Files.Single().Children.Single().Title);
    }

    [Fact]
    public async Task OrdinaryCommit_HasNoParentChoices()
    {
        var git = new FakeGitService { DetailsFor = (h, _) => Details(h) };
        var viewModel = Create(git);

        await viewModel.ShowAsync(Repo, Commit("abc12345"));

        Assert.Empty(viewModel.ParentOptions);
        Assert.False(viewModel.IsMerge);
    }

    [Fact]
    public async Task FlatMode_RebuildsTheTreeAndKeepsTheSelectedFile()
    {
        var git = new FakeGitService { DetailsFor = (h, _) => Details(h) };
        var viewModel = Create(git);
        await viewModel.ShowAsync(Repo, Commit("abc12345"));
        viewModel.SelectedFile = viewModel.Files.Single().Children.Single().Children.First();
        var selectedPath = viewModel.SelectedFile.File!.Path;

        viewModel.FlatFiles = true;

        Assert.All(viewModel.Files, n => Assert.True(n.IsFile));
        Assert.Equal(2, viewModel.Files.Count);
        Assert.Equal(selectedPath, viewModel.SelectedFile!.File!.Path);
    }

    [Fact]
    public async Task ContainingRefs_AreSummarisedLazily()
    {
        var git = new FakeGitService { DetailsFor = (h, _) => Details(h), ContainingRefs = ["HEAD", "release_26_20", "origin/release_26_20"] };
        var viewModel = Create(git);

        await viewModel.ShowAsync(Repo, Commit("abc12345"));
        await WaitUntil(() => viewModel.ContainingText.StartsWith("В 3"));

        Assert.Equal("В 3 ветках: HEAD, release_26_20, origin/release_26_20", viewModel.ContainingText);
        Assert.True(viewModel.HasContainingText);
    }

    [Theory]
    [InlineData(1, "В 1 ветке: b0")]
    [InlineData(0, "Не входит ни в одну ветку")]
    public async Task ContainingRefs_UseTheRightWording(int count, string expected)
    {
        var git = new FakeGitService { DetailsFor = (h, _) => Details(h), ContainingRefs = Enumerable.Range(0, count).Select(i => $"b{i}").ToList() };
        var viewModel = Create(git);

        await viewModel.ShowAsync(Repo, Commit("abc12345"));
        await WaitUntil(() => viewModel.ContainingText.Length > 0 && !viewModel.ContainingText.StartsWith("Определяю"));

        Assert.Equal(expected, viewModel.ContainingText);
    }

    [Fact]
    public async Task ManyContainingRefs_AreTruncated()
    {
        var git = new FakeGitService { DetailsFor = (h, _) => Details(h), ContainingRefs = Enumerable.Range(0, 12).Select(i => $"b{i}").ToList() };
        var viewModel = Create(git);

        await viewModel.ShowAsync(Repo, Commit("abc12345"));
        await WaitUntil(() => viewModel.ContainingText.StartsWith("В 12"));

        Assert.EndsWith("и ещё 4", viewModel.ContainingText);
        Assert.DoesNotContain("b8", viewModel.ContainingText);
    }

    [Fact]
    public async Task ContainingRefsFailure_DoesNotHideTheCommit()
    {
        var git = new FakeGitService { DetailsFor = (h, _) => Details(h), ContainingRefsException = new InvalidOperationException("slow") };
        var viewModel = Create(git);

        await viewModel.ShowAsync(Repo, Commit("abc12345"));
        await Task.Delay(100);

        Assert.True(viewModel.HasCommit);
        Assert.False(viewModel.HasError);
        Assert.Equal("", viewModel.ContainingText);
    }

    [Fact]
    public async Task Labels_AreExposedForTheChips()
    {
        var git = new FakeGitService { DetailsFor = (h, _) => Details(h) };
        var viewModel = Create(git);
        var labels = RefLabels.Build([new CommitRef(RefKind.LocalBranch, "main", true), new CommitRef(RefKind.Tag, "v1")]);

        await viewModel.ShowAsync(Repo, Commit("abc12345"), labels);

        Assert.Equal(["main", "v1"], viewModel.Labels.Select(l => l.Text));
        Assert.True(viewModel.HasLabels);
    }

    [Fact]
    public async Task DiffRequest_IsBuiltForFilesOnly()
    {
        var git = new FakeGitService { DetailsFor = (h, _) => Details(h) };
        var viewModel = Create(git);
        await viewModel.ShowAsync(Repo, Commit("abc12345"));
        var folder = viewModel.Files.Single();
        var file = folder.Children.Single().Children.First();

        var request = viewModel.CreateDiffRequest(file);

        Assert.NotNull(request);
        Assert.Equal(Repo, request.Value.RepositoryPath);
        Assert.Equal("abc12345", request.Value.Request.CommitHash);
        Assert.Equal(file.File, request.Value.Request.File);
        Assert.Contains("Тема abc12345", request.Value.Title);
        Assert.Null(viewModel.CreateDiffRequest(folder));
        Assert.Null(viewModel.CreateDiffRequest(null));
    }

    [Fact]
    public void DiffRequest_WithoutACommit_IsNull()
    {
        var viewModel = Create(new FakeGitService());

        Assert.Null(viewModel.CreateDiffRequest(new FileNodeViewModel("f", new ChangedFile(ChangeKind.Added, "f"))));
    }
}
