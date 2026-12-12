using System.Diagnostics;
using Branches.App.Git.Graph;
using Branches.App.Models;
using Branches.App.Services;
using Xunit;

namespace Branches.Tests;

/// <summary>
/// Optional read-only check against a real repository. Runs when BRANCHES_REAL_REPO is set,
/// for example: BRANCHES_REAL_REPO=\\wsl.localhost\Ubuntu\home\me\projects\app. Without the variable, these tests do nothing.
/// </summary>
public sealed class RealRepositoryTests(ITestOutputHelper output)
{
    private static readonly string? Repo = Environment.GetEnvironmentVariable("BRANCHES_REAL_REPO");

    [Fact]
    public async Task RealRepository_StateLogAndGraphAreConsistent()
    {
        if (Repo is null) return;
        var git = new GitService();

        var watch = Stopwatch.StartNew();
        var state = await git.GetStateAsync(Repo);
        var stateTime = watch.Elapsed;
        var all = new List<CommitInfo>();
        var layout = new GraphLayoutBuilder();
        var rows = new List<GraphRow>();
        watch.Restart();
        var first = await git.GetLogAsync(Repo, LogQuery.All, 0, 1000);
        var firstPageTime = watch.Elapsed;
        for (var skip = 0; ; skip += 1000)
        {
            var page = skip == 0 ? first : await git.GetLogAsync(Repo, LogQuery.All, skip, 1000);
            all.AddRange(page.Commits);
            rows.AddRange(layout.Add(page.Commits.Select(c => new GraphCommit(c.Hash, c.Parents))));
            if (!page.HasMore || all.Count >= 20_000) break;
        }

        output.WriteLine($"Репозиторий: {Repo}");
        output.WriteLine($"Состояние: {stateTime.TotalMilliseconds:F0} мс; веток: {state.Branches.Count(b => b.Kind == BranchKind.Local)}, remote: {state.Branches.Count(b => b.Kind == BranchKind.Remote)}, тегов: {state.Branches.Count(b => b.Kind == BranchKind.Tag)}");
        output.WriteLine($"Текущая: {state.CurrentBranch ?? "(detached)"}, HEAD {state.HeadCommit?[..8]}, операция: {state.Operation}");
        output.WriteLine($"Первая страница (1000): {firstPageTime.TotalMilliseconds:F0} мс; загружено коммитов: {all.Count}; колонок графа макс.: {rows.Max(r => r.ColumnCount)}");
        output.WriteLine($"Слияний: {all.Count(c => c.Parents.Count > 1)}; с метками: {all.Count(c => c.Refs.Count > 0)}");

        Assert.NotEmpty(all);
        Assert.Equal(all.Count, rows.Count);
        // The graph from real data must be connected within the loaded portion.
        GraphAssertions.Continuity(rows);
        Assert.Contains(all[0].Refs, r => r.Kind == RefKind.Head);
        Assert.Equal(state.HeadCommit, all.First(c => c.Refs.Any(r => r.Kind == RefKind.Head)).Hash);
    }
}
