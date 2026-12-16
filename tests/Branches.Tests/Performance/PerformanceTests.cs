using System.Diagnostics;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.Tests;

/// <summary>
/// Performance measurements on a large repository (100,000 commits, 1,000 branches). Not executed in a normal run:
/// requires a repository from <c>scripts/make-perf-repo.py</c>, with its path set in BRANCHES_PERF_REPO.
/// Thresholds are deliberately generous: catch order-of-magnitude regressions rather than machine variability.
/// </summary>
public sealed class PerformanceTests(ITestOutputHelper output)
{
    private static readonly string? RepositoryPath = Environment.GetEnvironmentVariable("BRANCHES_PERF_REPO");

    private static Stopwatch Start() => Stopwatch.StartNew();

    private void Report(string what, Stopwatch watch) => output.WriteLine($"{what}: {watch.ElapsedMilliseconds} мс");

    [Fact]
    public async Task GitCalls_OnLargeRepository()
    {
        Assert.SkipWhen(RepositoryPath is null, "Set BRANCHES_PERF_REPO to the performance fixture.");
        var git = new GitService();

        var watch = Start();
        var state = await git.GetStateAsync(RepositoryPath);
        Report($"GetState ({state.Branches.Count} ссылок)", watch);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), "состояние репозитория читается слишком долго");

        watch = Start();
        var page = await git.GetLogAsync(RepositoryPath, LogQuery.All, 0, 1000);
        Report($"первая страница журнала ({page.Commits.Count} коммитов)", watch);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), "первая страница журнала грузится слишком долго");

        watch = Start();
        var deep = await git.GetLogAsync(RepositoryPath, LogQuery.All, 50_000, 1000);
        Report($"страница журнала со смещением 50 000 ({deep.Commits.Count} коммитов)", watch);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));

        watch = Start();
        var found = await git.GetLogAsync(RepositoryPath, new LogQuery([], Text: "изменение номер 99999"), 0, 1000);
        Report($"поиск по тексту ({found.Commits.Count} найдено)", watch);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task ViewModel_OpensAndPagesThroughLargeLog()
    {
        Assert.SkipWhen(RepositoryPath is null, "Set BRANCHES_PERF_REPO to the performance fixture.");
        var settings = new AppSettings { Repositories = [RepositoryPath], SelectedRepository = RepositoryPath };
        var viewModel = new MainWindowViewModel(new GitService(), new MemorySettingsService(settings));

        var watch = Start();
        await viewModel.InitializeAsync();
        Report("открытие репозитория (состояние и дерево веток)", watch);
        Assert.True(viewModel.BranchTree.Count > 0);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8));

        watch = Start();
        // Publishing rows precedes completion of the first load. LoadMoreAsync ignores requests while busy.
        while ((viewModel.Log.Rows.Count == 0 || viewModel.Log.IsLoading) && watch.Elapsed < TimeSpan.FromSeconds(30))
            await Task.Delay(20);
        Assert.False(viewModel.Log.IsLoading);
        Report($"первые строки журнала ({viewModel.Log.Rows.Count})", watch);
        Assert.True(viewModel.Log.Rows.Count > 0);

        // Page loading: the time per page must not grow as rows accumulate.
        var pageTimes = new List<long>();
        for (var i = 0; i < 20 && viewModel.Log.HasMore; i++)
        {
            watch = Start();
            await viewModel.Log.LoadMoreAsync();
            pageTimes.Add(watch.ElapsedMilliseconds);
        }
        output.WriteLine($"строк в журнале: {viewModel.Log.Rows.Count}; время страниц, мс: {string.Join(' ', pageTimes)}");
        Assert.True(viewModel.Log.Rows.Count >= 15_000);
        Assert.True(pageTimes.Max() < 10_000, "подгрузка страницы слишком медленная");
        Assert.True(pageTimes[^5..].Average() < Math.Max(2_000, pageTimes[..5].Average() * 8), "время подгрузки растёт вместе с накоплением строк");

        watch = Start();
        var deepHash = viewModel.Log.Rows[14_000].Commit.Hash;
        Assert.True(viewModel.Log.TrySelectHash(deepHash));
        Report("переход к хешу среди загруженных строк", watch);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1));

        output.WriteLine($"память после загрузки: {GC.GetTotalMemory(forceFullCollection: true) / 1024 / 1024} МБ");
    }
}
