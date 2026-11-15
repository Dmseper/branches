using System.Diagnostics;
using System.Text;
using Branches.App.Git;
using Branches.App.Git.Graph;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

/// <summary>
/// Real git on a large history with merges: read time, paging, and graph correctness on real data.
/// Size is set by BRANCHES_PERF_COMMITS (default 20,000; set it to test the 50,000 target).
/// </summary>
public sealed class LargeHistoryTests : IDisposable
{
    private static readonly int Commits = int.TryParse(Environment.GetEnvironmentVariable("BRANCHES_PERF_COMMITS"), out var n) ? n : 20_000;
    private readonly string _root = TestGit.NewRoot("Branches.Large.Tests");

    private string CreateLargeRepository()
    {
        var repo = Path.Combine(_root, "large");
        Directory.CreateDirectory(repo);
        TestGit.Run(repo, "init", "-b", "main");

        var info = new ProcessStartInfo("git", "fast-import --quiet")
        {
            WorkingDirectory = repo, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        using var process = Process.Start(info)!;
        var stream = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { NewLine = "\n" };

        // Main branch plus two side branches that periodically branch off and merge back: produces both parallel lines and merges.
        var random = new Random(42);
        var marks = new Dictionary<string, int> { ["main"] = 0, ["side-a"] = 0, ["side-b"] = 0 };
        var next = 1;
        var time = 1_700_000_000L;

        void Emit(string reference, string message, params string[] mergeFrom)
        {
            var mark = next++;
            var bytes = Encoding.UTF8.GetByteCount(message);
            stream.Write($"commit refs/heads/{reference}\nmark :{mark}\ncommitter Тест <t@example.invalid> {time += 60} +0000\ndata {bytes}\n{message}\n");
            if (marks[reference] != 0) stream.Write($"from :{marks[reference]}\n");
            foreach (var other in mergeFrom) stream.Write($"merge :{marks[other]}\n");
            stream.Write('\n');
            marks[reference] = mark;
        }

        Emit("main", "root");
        marks["side-a"] = marks["main"];
        marks["side-b"] = marks["main"];
        for (var i = 1; i < Commits; i++)
        {
            var roll = random.Next(100);
            if (roll < 55) Emit("main", $"main {i}");
            else if (roll < 75) Emit("side-a", $"a {i}");
            else if (roll < 90) Emit("side-b", $"b {i}");
            else if (roll < 95) { Emit("main", $"merge a {i}", "side-a"); marks["side-a"] = marks["main"]; }
            else { Emit("main", $"merge b {i}", "side-b"); marks["side-b"] = marks["main"]; }
        }
        stream.Flush();
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"fast-import failed: {error}");
        return repo;
    }

    [Fact]
    public async Task FirstPage_IsFastEvenOnALargeHistory()
    {
        var repo = CreateLargeRepository();
        var git = new GitService();

        var watch = Stopwatch.StartNew();
        var page = await git.GetLogAsync(repo, LogQuery.All, 0, 1000);
        watch.Stop();

        Assert.Equal(1000, page.Commits.Count);
        Assert.True(page.HasMore);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"Первая страница заняла {watch.Elapsed.TotalMilliseconds:F0} мс");
    }

    [Fact]
    public async Task WholeHistory_PagedAndLaidOut_HasNoBrokenLines()
    {
        var repo = CreateLargeRepository();
        var git = new GitService();
        var layout = new GraphLayoutBuilder();
        var rows = new List<GraphRow>();
        var seen = new HashSet<string>();
        var layoutTime = TimeSpan.Zero;

        for (var skip = 0; ; skip += 2000)
        {
            var page = await git.GetLogAsync(repo, LogQuery.All, skip, 2000);
            Assert.All(page.Commits, c => Assert.True(seen.Add(c.Hash), $"Дубликат коммита {c.Hash} на стыке страниц"));
            var watch = Stopwatch.StartNew();
            rows.AddRange(layout.Add(page.Commits.Select(c => new GraphCommit(c.Hash, c.Parents))));
            layoutTime += watch.Elapsed;
            if (!page.HasMore) break;
        }

        Assert.Equal(Commits, rows.Count);
        GraphAssertions.Continuity(rows);
        Assert.Equal(0, layout.OpenLanes);          // All lines are closed by the root commit.
        Assert.True(rows.Max(r => r.ColumnCount) < 40, $"Граф слишком широкий: {rows.Max(r => r.ColumnCount)} колонок");
        Assert.True(layoutTime < TimeSpan.FromSeconds(5), $"Раскладка заняла {layoutTime.TotalMilliseconds:F0} мс");
    }

    [Fact]
    public async Task EveryParentLinkInTheLog_IsPointingBackwardsInTheList()
    {
        var repo = CreateLargeRepository();
        var git = new GitService();
        var all = new List<CommitInfo>();
        for (var skip = 0; ; skip += 5000)
        {
            var page = await git.GetLogAsync(repo, LogQuery.All, skip, 5000);
            all.AddRange(page.Commits);
            if (!page.HasMore) break;
        }

        var position = all.Select((c, i) => (c.Hash, i)).ToDictionary(x => x.Hash, x => x.i);
        foreach (var commit in all)
            foreach (var parent in commit.Parents)
                Assert.True(position[parent] > position[commit.Hash], "date-order обязан ставить родителей после потомков");
    }

    [Fact]
    public async Task DeepPage_IsStillReadable()
    {
        var repo = CreateLargeRepository();
        var git = new GitService();

        var watch = Stopwatch.StartNew();
        var page = await git.GetLogAsync(repo, LogQuery.All, Commits - 500, 1000);
        watch.Stop();

        Assert.Equal(500, page.Commits.Count);
        Assert.False(page.HasMore);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Глубокая страница заняла {watch.Elapsed.TotalMilliseconds:F0} мс");
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);
}
